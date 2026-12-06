//! 文件源编码判定与文本归一（design D1–D4、D9–D11）。
//!
//! 判定使用固定 64 KiB 头部窗口（不随宿主嗅探窗口配置变化）；`Utf8` 源零拷贝、
//! 行为不变，`Gbk` / `Utf16Le` / `Utf16Be` 源把行文本解码为 UTF-8，不可解码字节
//! 归一为替换字符。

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
    Utf16Le,
    Utf16Be,
}

impl Encoding {
    pub fn wire(self) -> &'static str {
        match self {
            Encoding::Utf8 => "Utf8",
            Encoding::Gbk => "Gbk",
            Encoding::Utf16Le => "Utf16Le",
            Encoding::Utf16Be => "Utf16Be",
        }
    }

    pub fn is_utf16(self) -> bool {
        matches!(self, Encoding::Utf16Le | Encoding::Utf16Be)
    }

    /// 行文本归一：`Utf8` 零拷贝借用；其余编码解码为 owned UTF-8。
    pub fn normalize<'a>(self, bytes: &'a [u8]) -> Cow<'a, [u8]> {
        match self {
            Encoding::Utf8 => Cow::Borrowed(bytes),
            _ => Cow::Owned(self.decode(bytes).into_owned().into_bytes()),
        }
    }

    /// 归一为字符串；`Utf8` 沿既有 lossy 口径。UTF-16 使用冻结方向的解码器，
    /// 不做 BOM 嗅探切换（BOM 已在行切分首行剥离，design D4）。
    pub fn decode<'a>(self, bytes: &'a [u8]) -> Cow<'a, str> {
        match self {
            Encoding::Utf8 => String::from_utf8_lossy(bytes),
            Encoding::Gbk => encoding_rs::GBK.decode(bytes).0,
            Encoding::Utf16Le => encoding_rs::UTF_16LE.decode_without_bom_handling(bytes).0,
            Encoding::Utf16Be => encoding_rs::UTF_16BE.decode_without_bom_handling(bytes).0,
        }
    }
}

/// UTF-32 BOM：本期不支持，嗅探与判定都不得落入 UTF-16 分支。
pub(crate) fn is_utf32_bom(sample: &[u8]) -> bool {
    sample.starts_with(&[0xFF, 0xFE, 0x00, 0x00]) || sample.starts_with(&[0x00, 0x00, 0xFE, 0xFF])
}

/// UTF-16 BOM 指示方向；`FF FE 00 00`（UTF-32LE）不算 UTF-16。
pub(crate) fn utf16_bom(sample: &[u8]) -> Option<Encoding> {
    if is_utf32_bom(sample) {
        return None;
    }
    if sample.starts_with(&[0xFF, 0xFE]) {
        Some(Encoding::Utf16Le)
    } else if sample.starts_with(&[0xFE, 0xFF]) {
        Some(Encoding::Utf16Be)
    } else {
        None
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

/// 判定编码（单窗口，等价于起点 0 的窗口）：UTF-16 BOM 或可解码宽字符排布优先，
/// 其次窗口严格可解为 UTF-8（末尾截断的多字节前缀不算错）→ `Utf8`；否则按 GBK
/// 解码，中日韩表意文字（含扩展 A）与中文标点/全角字符数严格大于替换字符数 →
/// `Gbk`；其余（含空窗口）→ `Utf8`。
pub fn detect(sample: &[u8], threshold: f64) -> Encoding {
    judge(sample, 0, None, threshold)
}

/// 多窗口聚合：任一窗口判出 UTF-16 时取该方向（方向冲突以头部窗口为准），
/// 否则任一窗口判 `Gbk` 即整体 `Gbk`，全部 `Utf8`（含无窗口）才整体 `Utf8`。
pub fn detect_windows(windows: &[SampleWindow], threshold: f64) -> Encoding {
    let mut head_utf16 = None;
    let mut any_utf16 = None;
    let mut any_gbk = false;
    for w in windows {
        match judge(&w.bytes, w.start, w.prev, threshold) {
            Encoding::Utf16Le => {
                if w.start == 0 {
                    head_utf16 = Some(Encoding::Utf16Le);
                }
                any_utf16.get_or_insert(Encoding::Utf16Le);
            }
            Encoding::Utf16Be => {
                if w.start == 0 {
                    head_utf16 = Some(Encoding::Utf16Be);
                }
                any_utf16.get_or_insert(Encoding::Utf16Be);
            }
            Encoding::Gbk => any_gbk = true,
            Encoding::Utf8 => {}
        }
    }
    if let Some(enc) = head_utf16.or(any_utf16) {
        return enc;
    }
    if any_gbk {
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

fn judge(bytes: &[u8], start: u64, prev: Option<u8>, threshold: f64) -> Encoding {
    if start == 0 {
        if is_utf32_bom(bytes) {
            // 不支持的宽字符编码：不落入 UTF-16 分支；文件已在嗅探阶段被拒收。
            return Encoding::Utf8;
        }
        if let Some(enc) = utf16_bom(bytes) {
            return enc;
        }
    }
    if let Some(enc) = wide_direction(bytes, start, threshold) {
        return enc;
    }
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

/// 无 BOM 的宽字符方向识别：按窗口内稳定的零字节排布猜方向，再用冻结方向的
/// 解码器验证可读性（无未配对代理、控制字符占比不超过阈值）。窗口起点可能落在
/// 奇数偏移，先对齐到偶数；尾部不足一个代码单元的字节不计入。
pub(crate) fn wide_direction(bytes: &[u8], start: u64, threshold: f64) -> Option<Encoding> {
    let off = if start % 2 == 1 { 1 } else { 0 };
    let slice = bytes.get(off..)?;
    let even_len = slice.len() & !1;
    if even_len < 4 {
        return None;
    }
    let sample = &slice[..even_len];
    let pairs = sample.len() / 2;
    let le_zeros = sample.iter().skip(1).step_by(2).filter(|b| **b == 0).count();
    let be_zeros = sample.iter().step_by(2).filter(|b| **b == 0).count();
    let le = le_zeros * 2 >= pairs;
    let be = be_zeros * 2 >= pairs;
    let enc = match (le, be) {
        (true, false) => Encoding::Utf16Le,
        (false, true) => Encoding::Utf16Be,
        (true, true) if le_zeros > be_zeros => Encoding::Utf16Le,
        (true, true) if be_zeros > le_zeros => Encoding::Utf16Be,
        _ => return None,
    };
    if utf16_readable(sample, enc, threshold) {
        return Some(enc);
    }
    // 窗口尾部可能恰好截断代理对：丢弃最后一个代码单元重试一次。
    if sample.len() >= 4 && utf16_readable(&sample[..sample.len() - 2], enc, threshold) {
        return Some(enc);
    }
    None
}

fn utf16_readable(bytes: &[u8], enc: Encoding, threshold: f64) -> bool {
    let (text, had_errors) = match enc {
        Encoding::Utf16Le => encoding_rs::UTF_16LE.decode_without_bom_handling(bytes),
        Encoding::Utf16Be => encoding_rs::UTF_16BE.decode_without_bom_handling(bytes),
        _ => return false,
    };
    if had_errors {
        return false;
    }
    if text.is_empty() {
        return true;
    }
    let mut total = 0usize;
    let mut control = 0usize;
    for ch in text.chars() {
        total += 1;
        if is_control_char(ch) {
            control += 1;
        }
    }
    control as f64 / total as f64 <= threshold
}

fn is_control_char(ch: char) -> bool {
    (ch < '\u{20}' && !matches!(ch, '\t' | '\n' | '\u{c}' | '\r')) || ch == '\u{7f}'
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

    const TEST_THRESHOLD: f64 = 0.10;

    fn detect(sample: &[u8]) -> Encoding {
        super::detect(sample, TEST_THRESHOLD)
    }

    fn detect_windows(windows: &[SampleWindow]) -> Encoding {
        super::detect_windows(windows, TEST_THRESHOLD)
    }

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

    // UTF-16 字节字面量（不经编码器生成，避免同库自证）：
    // "中文" LE = 2D 4E 87 65，BE = 4E 2D 65 87。
    const UTF16LE_ZHONGWEN: &[u8] = &[0x2D, 0x4E, 0x87, 0x65];
    const UTF16BE_ZHONGWEN: &[u8] = &[0x4E, 0x2D, 0x65, 0x87];

    #[test]
    fn encoding_wire_values_utf16() {
        assert_eq!(Encoding::Utf8.wire(), "Utf8");
        assert_eq!(Encoding::Gbk.wire(), "Gbk");
        assert_eq!(Encoding::Utf16Le.wire(), "Utf16Le");
        assert_eq!(Encoding::Utf16Be.wire(), "Utf16Be");
    }

    #[test]
    fn utf16le_bom_judged_utf16le() {
        let mut sample = vec![0xFF, 0xFE];
        sample.extend_from_slice(UTF16LE_ZHONGWEN);
        assert_eq!(detect(&sample), Encoding::Utf16Le);
    }

    #[test]
    fn utf16be_bom_judged_utf16be() {
        let mut sample = vec![0xFE, 0xFF];
        sample.extend_from_slice(UTF16BE_ZHONGWEN);
        assert_eq!(detect(&sample), Encoding::Utf16Be);
    }

    #[test]
    fn bomless_utf16le_zero_pattern_judged_utf16le() {
        let sample = b"h\0e\0l\0l\0o\0 \0w\0o\0r\0l\0d\0";
        assert_eq!(detect(sample), Encoding::Utf16Le);
    }

    #[test]
    fn utf16_window_tail_truncated_surrogate_ok() {
        // 😀 U+1F600 = D83D DE00；UTF-16LE 为 3D D8 00 DE，去掉末尾 2 字节。
        let sample = [0x41, 0x00, 0x3D, 0xD8, 0x00];
        assert_eq!(detect(&sample), Encoding::Utf16Le);
    }

    #[test]
    fn utf16_window_start_odd_aligned() {
        let mut bytes = vec![0x41];
        bytes.extend_from_slice(b"h\0e\0l\0l\0o\0");
        assert_eq!(detect_windows(&[window(1, bytes, Some(0x00))]), Encoding::Utf16Le);
    }

    #[test]
    fn utf16_window_direction_conflict_head_wins() {
        let mut head = vec![0xFF, 0xFE];
        head.extend_from_slice(UTF16LE_ZHONGWEN);
        // 无 BOM 的 UTF-16BE ASCII：每两字节首个为 00。
        let tail = b"\x00h\x00i\x00 \x00x".to_vec();
        let windows = [
            window(0, head, None),
            window(SAMPLE_BYTES as u64, tail, Some(0x00)),
        ];
        assert_eq!(detect_windows(&windows), Encoding::Utf16Le);
    }

    #[test]
    fn utf16_low_control_ratio_required() {
        // 零字节排布稳定，但解码全是控制字符：不判 UTF-16。
        let sample = [0x01u8, 0x00, 0x01, 0x00, 0x01, 0x00, 0x01, 0x00];
        assert_eq!(detect(&sample), Encoding::Utf8);
    }

    #[test]
    fn utf32_bom_not_utf16() {
        let sample = [0xFF, 0xFE, 0x00, 0x00, 0x41, 0x00, 0x00, 0x00];
        let judged = detect(&sample);
        assert_ne!(judged, Encoding::Utf16Le);
        assert_ne!(judged, Encoding::Utf16Be);
    }

    #[test]
    fn utf16_line_normalizes_to_utf8() {
        assert_eq!(&*Encoding::Utf16Le.normalize(UTF16LE_ZHONGWEN), "中文".as_bytes());
        assert_eq!(&*Encoding::Utf16Be.normalize(UTF16BE_ZHONGWEN), "中文".as_bytes());
    }

    #[test]
    fn utf16_unpaired_surrogate_replaced() {
        // 孤立高代理 D83D（LE: 3D D8），解码归一为替换字符。
        let decoded = Encoding::Utf16Le.decode(&[0x3D, 0xD8]);
        assert_eq!(&*decoded, "\u{FFFD}");
    }
}
