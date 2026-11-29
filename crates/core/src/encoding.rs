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

/// 判定编码：窗口严格可解为 UTF-8（末尾截断的多字节前缀不算错）→ `Utf8`；
/// 否则按 GBK 解码，中日韩表意文字（含扩展 A）与中文标点/全角字符数严格大于
/// 替换字符数 → `Gbk`；其余（含空窗口）→ `Utf8`。
pub fn detect(sample: &[u8]) -> Encoding {
    if sample.is_empty() {
        return Encoding::Utf8;
    }
    match std::str::from_utf8(sample) {
        Ok(_) => return Encoding::Utf8,
        // `error_len` 为空表示只剩被窗口截断的完整前缀，不视为解码错误
        Err(e) if e.error_len().is_none() => return Encoding::Utf8,
        Err(_) => {}
    }
    let (text, _, _) = encoding_rs::GBK.decode(sample_for_count(sample));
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
}
