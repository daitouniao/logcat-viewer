//! 格式判定（design D14 / D15）：魔数先于文本嗅探，DLT 判出走本地解码。
//!
//! `detect_format` 只认已知魔数并返回三态判出；文本与二进制的收敛判据归 `probe`。
//! `looks_like_dlt_export` 供 plan 阶段对已判为文本的样本做 DLT 导出行首形态匹配
//! （锁定 dlt-viewer 2.31.0 实测形态）。

/// DLT 文件魔数。
pub const DLT_MAGIC: [u8; 4] = [0x44, 0x4C, 0x54, 0x01];

pub mod dlt {
    pub mod ctxt;
    pub mod decode;
    #[cfg(test)]
    pub mod gen;
}

/// plan 阶段格式判定三态（design D14）。
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum FormatDetect {
    /// 魔数命中，本地解码。
    Dlt,
    /// 魔数未命中且嗅探判非文本，拒收。
    Binary,
    /// 嗅探判文本，按日志文本直读（可能为 logcat 或 DLT 导出文本）。
    Text,
}

/// 魔数命中返回 `Dlt`；未命中返回 `None`，由调用方嗅探收敛为 `Text` / `Binary`。
pub fn detect_format(sample: &[u8]) -> Option<FormatDetect> {
    if sample.len() >= DLT_MAGIC.len() && sample[..DLT_MAGIC.len()] == DLT_MAGIC {
        return Some(FormatDetect::Dlt);
    }
    None
}

/// DLT 导出文本行首形态（design D15）：可选数字索引 + 空格 + `yyyy/MM/dd` 斜杠日期。
/// 只对样本首行做模式判定；logcat 行首为连字符日期，与本形态互不误判。
pub fn looks_like_dlt_export(sample: &[u8]) -> bool {
    let line_end = sample
        .iter()
        .position(|&b| b == b'\n')
        .unwrap_or(sample.len());
    let line = &sample[..line_end];
    let mut i = 0;
    while i < line.len() && line[i].is_ascii_digit() {
        i += 1;
    }
    if i > 0 && line.get(i) == Some(&b'/') {
        // 数字后为 '/'：数字即年份起始（无索引形态），日期从行首起
        i = 0;
    } else if i > 0 {
        // 数字为索引，其后须为空格
        if line.get(i) != Some(&b' ') {
            return false;
        }
        i += 1;
        while line.get(i) == Some(&b' ') {
            i += 1;
        }
    }
    line.len() >= i + 10
        && line[i..i + 4].iter().all(u8::is_ascii_digit)
        && line[i + 4] == b'/'
        && line[i + 5..i + 7].iter().all(u8::is_ascii_digit)
        && line[i + 7] == b'/'
        && line[i + 8..i + 10].iter().all(u8::is_ascii_digit)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn format_detects_dlt_magic() {
        let mut bytes = DLT_MAGIC.to_vec();
        bytes.extend([0u8; 64]);
        assert_eq!(detect_format(&bytes), Some(FormatDetect::Dlt));
    }

    #[test]
    fn format_requires_four_magic_bytes() {
        assert_eq!(detect_format(&[]), None);
        assert_eq!(detect_format(&[0x44, 0x4C, 0x54]), None);
        assert_eq!(detect_format(&[0x44, 0x4C, 0x54, 0x02]), None);
    }

    #[test]
    fn format_plain_text_is_none() {
        assert_eq!(
            detect_format(b"11-14 12:00:01.123  1  2 I Tag: hello\n"),
            None
        );
    }

    #[test]
    fn dlt_export_form_matches_index_and_slash_date() {
        // 实测 2.31.0 形态：索引 + 斜杠日期
        assert!(looks_like_dlt_export(
            b"2 2026/10/13 08:00:02.000222 3.0000 2 TEST TAPP TCTX 1 log info verbose 0 msg\nmore"
        ));
        // 无索引（可选）
        assert!(looks_like_dlt_export(b"2026/10/13 08:00:02.000222 3.0000 2 TEST log info verbose 0 msg"));
        // 索引后允许多个空格
        assert!(looks_like_dlt_export(b"2  2026/10/13 08:00:02.000222 msg"));
        // logcat 连字符日期不命中
        assert!(!looks_like_dlt_export(b"11-14 12:00:01.123  1  2 I Tag: hello"));
        assert!(!looks_like_dlt_export(b"2026-10-13 08:00:02.000222 [log] [info] msg"));
        // 位数不足 / 分隔符错不命中
        assert!(!looks_like_dlt_export(b"2 2026-10-13 08:00:02"));
        assert!(!looks_like_dlt_export(b"2 20261/10/13"));
        assert!(!looks_like_dlt_export(b"2 20/10/13"));
        // 索引后无空格不命中
        assert!(!looks_like_dlt_export(b"22026/10/13 08:00:02"));
        // 短样本 / 空样本不命中
        assert!(!looks_like_dlt_export(b""));
        assert!(!looks_like_dlt_export(b"2 2026/10/1"));
    }
}
