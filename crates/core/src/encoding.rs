//! 文件源编码判定与文本归一（design D1–D3）。
//!
//! 判定使用固定 64 KiB 头部窗口（不随宿主嗅探窗口配置变化）；`Utf8` 源零拷贝、
//! 行为不变，`Gbk` 源把行文本按 GBK 解码为 UTF-8，不可解码字节归一为替换字符。

use std::borrow::Cow;
use std::fs::File;

use crate::identity::read_exact_at;

/// 判定窗口固定大小：与索引身份头部窗口同量级。
pub const SAMPLE_BYTES: usize = 64 * 1024;

#[derive(Clone, Copy, PartialEq, Eq, Debug, Default)]
pub enum Encoding {
    #[default]
    Utf8,
    Gbk,
}

impl Encoding {
    pub fn wire(self) -> &'static str {
        match self {
            Encoding::Utf8 => "Utf8",
            Encoding::Gbk => "Gbk",
        }
    }

    /// 行文本归一：`Utf8` 零拷贝借用；`Gbk` 解码为 owned UTF-8。
    pub fn normalize<'a>(self, bytes: &'a [u8]) -> Cow<'a, [u8]> {
        match self {
            Encoding::Utf8 => Cow::Borrowed(bytes),
            Encoding::Gbk => Cow::Owned(self.decode(bytes).into_owned().into_bytes()),
        }
    }

    /// 归一为字符串；`Utf8` 沿既有 lossy 口径。
    pub fn decode<'a>(self, bytes: &'a [u8]) -> Cow<'a, str> {
        match self {
            Encoding::Utf8 => String::from_utf8_lossy(bytes),
            Encoding::Gbk => encoding_rs::GBK.decode(bytes).0,
        }
    }
}

/// 一个判定窗口：`start` 为在文件中的起点，`prev` 为起点前一字节
/// （`start == 0` 时无前字节），用于区分「窗口首字节是独立 ASCII」与
/// 「是前一个 GBK 字符的尾字节」。
#[derive(Clone, Debug)]
pub struct SampleWindow {
    pub start: u64,
    pub bytes: Vec<u8>,
    pub prev: Option<u8>,
}

/// 判定编码（单窗口，等价于起点 0 的窗口）：窗口严格可解为 UTF-8
/// （末尾截断的多字节前缀不算错）→ `Utf8`；否则按 GBK 解码，中日韩表意文字
/// （含扩展 A）与中文标点/全角字符数严格大于替换字符数 → `Gbk`；
/// 其余（含空窗口）→ `Utf8`。
pub fn detect(sample: &[u8]) -> Encoding {
    judge(sample, 0, None)
}

/// 多窗口聚合：任一窗口判 `Gbk` 即整体 `Gbk`，全部 `Utf8`（含无窗口）才整体 `Utf8`。
pub fn detect_windows(windows: &[SampleWindow]) -> Encoding {
    if windows
        .iter()
        .any(|w| judge(&w.bytes, w.start, w.prev) == Encoding::Gbk)
    {
        Encoding::Gbk
    } else {
        Encoding::Utf8
    }
}

/// 窗口起点：文件起点、中点附近、末尾；起点相同视为同一窗口并去重，
/// 文件不足一个窗口时只取起点 `0`。
pub fn window_starts(size: u64) -> Vec<u64> {
    let span = SAMPLE_BYTES as u64;
    let mut starts = vec![0u64];
    if size > span {
        let mid = (size - span) / 2;
        let tail = size - span;
        if mid != 0 {
            starts.push(mid);
        }
        if tail != *starts.last().expect("起点列表非空") {
            starts.push(tail);
        }
    }
    starts
}

/// 读取全部判定窗口；不足一个窗口时按实际长度，窗口起点前一字节一并读出。
pub fn read_windows(file: &File, size: u64) -> std::io::Result<Vec<SampleWindow>> {
    let mut windows = Vec::new();
    for start in window_starts(size) {
        let want = (size - start).min(SAMPLE_BYTES as u64) as usize;
        let mut bytes = vec![0u8; want];
        if want > 0 {
            read_exact_at(file, &mut bytes, start)?;
        }
        let prev = if start > 0 {
            let mut p = [0u8; 1];
            read_exact_at(file, &mut p, start - 1)?;
            Some(p[0])
        } else {
            None
        };
        windows.push(SampleWindow { start, bytes, prev });
    }
    Ok(windows)
}

fn judge(bytes: &[u8], start: u64, prev: Option<u8>) -> Encoding {
    let utf8_view = if start > 0 {
        skip_leading_continuations(bytes)
    } else {
        bytes
    };
    if utf8_view.is_empty() {
        return Encoding::Utf8;
    }
    match std::str::from_utf8(utf8_view) {
        Ok(_) => return Encoding::Utf8,
        // `error_len` 为空表示只剩被窗口截断的完整前缀，不视为解码错误
        Err(e) if e.error_len().is_none() => return Encoding::Utf8,
        Err(_) => {}
    }
    let (text, _, _) = encoding_rs::GBK.decode(gbk_count_slice(bytes, start, prev));
    let mut cjk = 0usize;
    let mut replacement = 0usize;
    for ch in text.chars() {
        if is_cjk(ch) {
            cjk += 1;
        } else if ch == '\u{FFFD}' {
            replacement += 1;
        }
    }
    if cjk > replacement {
        Encoding::Gbk
    } else {
        Encoding::Utf8
    }
}

/// 窗口起点非 0 时跳过起点处最多 3 个 UTF-8 续字节（`0x80`–`0xBF`），
/// 这些字节只可能来自被窗口边界截断的多字节字符。
fn skip_leading_continuations(bytes: &[u8]) -> &[u8] {
    let mut i = 0;
    while i < bytes.len() && i < 3 && (0x80..=0xBF).contains(&bytes[i]) {
        i += 1;
    }
    &bytes[i..]
}

/// GBK 计数样本：窗口首字节若是前一个 GBK 字符的尾字节则丢弃，
/// 窗口末尾残留的单个前导字节也不计入替换字符。
fn gbk_count_slice<'a>(bytes: &'a [u8], start: u64, prev: Option<u8>) -> &'a [u8] {
    let mut slice = bytes;
    if start > 0 {
        if let (Some(p), Some(&first)) = (prev, bytes.first()) {
            if is_gbk_lead(p) && is_gbk_trail(first) {
                slice = &bytes[1..];
            }
        }
    }
    sample_for_count(slice)
}

/// 计数样本：窗口末尾残留的单个 GBK 前导字节不计入替换字符。
fn sample_for_count(sample: &[u8]) -> &[u8] {
    let Some(&last) = sample.last() else {
        return sample;
    };
    let paired = sample.len() >= 2
        && is_gbk_lead(sample[sample.len() - 2])
        && is_gbk_trail(last);
    if !paired && is_gbk_lead(last) {
        &sample[..sample.len() - 1]
    } else {
        sample
    }
}

fn is_gbk_lead(b: u8) -> bool {
    (0x81..=0xFE).contains(&b)
}

fn is_gbk_trail(b: u8) -> bool {
    (0x40..=0xFE).contains(&b) && b != 0x7F
}

/// 中日韩统一表意文字（含扩展 A）、中日韩标点与全角字符。
fn is_cjk(ch: char) -> bool {
    matches!(
        ch as u32,
        0x4E00..=0x9FFF | 0x3400..=0x4DBF | 0x3000..=0x303F | 0xFF00..=0xFFEF
    )
}

/// 读固定判定窗口：文件不足 `SAMPLE_BYTES` 时按实际长度。
pub fn read_sample(file: &File, size: u64) -> std::io::Result<Vec<u8>> {
    let want = size.min(SAMPLE_BYTES as u64) as usize;
    let mut buf = vec![0u8; want];
    if want > 0 {
        read_exact_at(file, &mut buf, 0)?;
    }
    Ok(buf)
}

#[cfg(test)]
mod tests {
    use super::*;

    // GBK 字节字面量（不经编码器生成，避免同库自证）：
    // "中文" = D6 D0 CE C4，"日志" = C8 D5 D6 BE。
    const GBK_ZHONGWEN: &[u8] = b"\xd6\xd0\xce\xc4";

    #[test]
    fn utf8_chinese_judged_utf8() {
        assert_eq!(detect("11-14 12:00:01.123 1 2 I 标签: 中文日志\n".as_bytes()), Encoding::Utf8);
    }

    #[test]
    fn gbk_chinese_judged_gbk() {
        let mut line = b"11-14 12:00:01.123 1 2 I ".to_vec();
        line.extend_from_slice(GBK_ZHONGWEN);
        line.extend_from_slice(b"\n");
        assert_eq!(detect(&line), Encoding::Gbk);
    }

    #[test]
    fn gbk_extended_a_judged_gbk() {
        // GB18030 四字节区（解码器为 GB18030 超集）：U+3400 的字节序列。
        let sample = [0x82u8, 0x30, 0xBB, 0x34];
        assert_eq!(detect(&sample), Encoding::Gbk);
    }

    #[test]
    fn ascii_judged_utf8() {
        assert_eq!(detect(b"hello world\n"), Encoding::Utf8);
    }

    #[test]
    fn empty_judged_utf8() {
        assert_eq!(detect(&[]), Encoding::Utf8);
    }

    #[test]
    fn invalid_without_cjk_judged_utf8() {
        assert_eq!(detect(b"\xff\xff\xff"), Encoding::Utf8);
    }

    #[test]
    fn window_tail_truncated_multibyte_ok() {
        let utf8 = "中文".as_bytes();
        assert_eq!(detect(&utf8[..utf8.len() - 1]), Encoding::Utf8);
    }

    #[test]
    fn window_tail_partial_leading_byte_ignored() {
        let mut sample = GBK_ZHONGWEN.to_vec();
        sample.push(0xD6);
        assert_eq!(detect(&sample), Encoding::Gbk);
    }

    #[test]
    fn gbk_line_normalizes_to_utf8() {
        let decoded = Encoding::Gbk.normalize(GBK_ZHONGWEN);
        assert_eq!(&*decoded, "中文".as_bytes());
        let borrowed = Encoding::Utf8.normalize(b"abc");
        assert!(matches!(borrowed, Cow::Borrowed(_)));
    }

    fn window(start: u64, bytes: Vec<u8>, prev: Option<u8>) -> SampleWindow {
        SampleWindow { start, bytes, prev }
    }

    #[test]
    fn late_gbk_tail_judged_gbk() {
        // 前段 ASCII、尾部 GBK 中文：只看头部会误判 Utf8，尾部窗口须给出 GBK 票。
        let head = window(0, b"11-14 12:00:01.123 1 2 I ascii only\n".to_vec(), None);
        let mut tail = b"11-14 12:00:02.456 1 2 I ".to_vec();
        tail.extend_from_slice(GBK_ZHONGWEN);
        let tail = window(SAMPLE_BYTES as u64, tail, Some(b'\n'));
        assert_eq!(detect_windows(&[head, tail]), Encoding::Gbk);
    }

    #[test]
    fn all_windows_utf8_judged_utf8() {
        let sample = "11-14 12:00:01.123 1 2 I 中文日志\n".as_bytes().to_vec();
        let windows = [window(0, sample.clone(), None), window(100, sample.clone(), Some(b'\n')), window(200, sample, Some(b'\n'))];
        assert_eq!(detect_windows(&windows), Encoding::Utf8);
    }

    #[test]
    fn small_file_single_window_unchanged() {
        assert_eq!(window_starts(0), vec![0]);
        assert_eq!(window_starts(SAMPLE_BYTES as u64), vec![0]);
        let small = "中文日志".as_bytes();
        let judged = detect_windows(&[window(0, small.to_vec(), None)]);
        assert_eq!(judged, detect(small));
        assert_eq!(judged, Encoding::Utf8);
    }

    #[test]
    fn small_file_windows_distinct() {
        // 略超一个窗口时中点起点与起点 0 重合，须去重。
        assert_eq!(window_starts(SAMPLE_BYTES as u64 + 1), vec![0, 1]);
        // 四个窗口长度：起点依次为 0、1.5 窗口、3 窗口，互不相同。
        let span = SAMPLE_BYTES as u64;
        assert_eq!(window_starts(span * 4), vec![0, span * 3 / 2, span * 3]);
        for size in [0, span, span + 1, span * 2, span * 4] {
            let starts = window_starts(size);
            let mut unique = starts.clone();
            unique.sort_unstable();
            unique.dedup();
            assert_eq!(unique.len(), starts.len(), "size={size} 起点须互不相同");
        }
    }

    #[test]
    fn window_edge_truncation_tolerated() {
        // 起点落在“中”的续字节上，尾部又截断“文”（E6 96 87 缺末字节）。
        let w = window(1, vec![0xB8, 0xAD, 0xE6, 0x96], Some(0xE4));
        assert_eq!(detect_windows(&[w]), Encoding::Utf8);
    }

    #[test]
    fn window_head_truncated_gbk_ignored() {
        // 文件 = B0 C4 20 D6 D0；窗口从 C4 开始，C4 是前一个 GBK 字符的尾字节。
        // 不裁首字节时 C4 20 产生一个替换字符，中文数与替换数相等（误判 Utf8）；
        // 裁掉首字节后仅剩空格与“中”，判 Gbk。
        let w = window(1, vec![0xC4, 0x20, 0xD6, 0xD0], Some(0xB0));
        assert_eq!(detect_windows(&[w]), Encoding::Gbk);
    }
}
