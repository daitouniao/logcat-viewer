//! 文本嗅探（D5 / spec「文本嗅探规则」）：固定窗口读头部，统计控制字符占比，
//! 严格大于阈值判非文本；空文件判文本；宽字符按可解码性判定，UTF-32 BOM 拒收。

use std::fs::File;
use std::io::Read;

use crate::encoding::{is_utf32_bom, utf16_bom, wide_direction};

/// 白名单之外的控制字符与删除符计入「非文本」证据。
pub fn is_control_byte(b: u8) -> bool {
    (b < 0x20 && !matches!(b, 0x09 | 0x0A | 0x0C | 0x0D)) || b == 0x7F
}

/// 判定一段样本是否为文本。空样本（空文件）判文本。
pub fn sample_is_text(sample: &[u8], threshold: f64) -> bool {
    if sample.is_empty() {
        return true;
    }
    if is_utf32_bom(sample) {
        return false;
    }
    if utf16_bom(sample).is_some() {
        return true;
    }
    // 无 BOM：零字节排布稳定且按冻结方向可解码（无未配对代理、控制字符不超阈值）。
    if wide_direction(sample, 0, threshold).is_some() {
        return true;
    }
    let control = sample.iter().filter(|b| is_control_byte(**b)).count();
    let ratio = control as f64 / sample.len() as f64;
    // 严格大于阈值才判非文本
    ratio <= threshold
}

/// 从文件头部读取至多 `window` 字节（读满窗口或到 EOF 为止）。
pub fn read_window(file: &mut File, window: usize) -> std::io::Result<Vec<u8>> {
    let mut buf = vec![0u8; window.max(1)];
    let mut filled = 0usize;
    while filled < buf.len() {
        match file.read(&mut buf[filled..])? {
            0 => break,
            n => filled += n,
        }
    }
    buf.truncate(filled);
    Ok(buf)
}

/// 从已打开的文件读窗口并判定。
pub fn probe_open_file(file: &mut File, window: usize, threshold: f64) -> std::io::Result<bool> {
    let sample = read_window(file, window)?;
    Ok(sample_is_text(&sample, threshold))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;

    fn temp_file(name: &str, bytes: &[u8]) -> std::path::PathBuf {
        let dir = std::env::temp_dir().join(format!(
            "logcore-probe-{}-{}",
            std::process::id(),
            name
        ));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("sample.log");
        std::fs::write(&path, bytes).unwrap();
        path
    }

    #[test]
    fn probe_window_boundary_and_truncation() {
        // 前 8 KB 是文本，之后全是控制字符：只看窗口
        let mut bytes = vec![b'a'; 8192];
        bytes.extend(std::iter::repeat(0x01).take(4096));
        assert!(sample_is_text(&bytes[..8192], 0.10));

        let path = temp_file("window", &bytes);
        let mut f = std::fs::File::open(&path).unwrap();
        assert!(probe_open_file(&mut f, 8192, 0.10).unwrap());
        let mut f = std::fs::File::open(&path).unwrap();
        assert!(!probe_open_file(&mut f, 16384, 0.10).unwrap());

        // 小于窗口的文件按实际长度判定
        let path = temp_file("small", b"hello\n");
        let mut f = std::fs::File::open(&path).unwrap();
        assert!(probe_open_file(&mut f, 8192, 0.10).unwrap());
    }

    #[test]
    fn probe_control_char_whitelist() {
        // 09 / 0A / 0C / 0D 不计入；7F 计入
        let whitelisted = b"a\tb\nc\x0cd\r\n";
        assert!(sample_is_text(whitelisted, 0.0));
        for b in [0x09u8, 0x0A, 0x0C, 0x0D] {
            assert!(!is_control_byte(b));
        }
        assert!(is_control_byte(0x7F));
        assert!(is_control_byte(0x00));
        assert!(!is_control_byte(b'a'));
        assert!(!sample_is_text(&[0x7F; 100], 0.10));
    }

    #[test]
    fn probe_strictly_greater_than_threshold() {
        // 占比恰为 10%：判文本
        let mut bytes = vec![b'a'; 90];
        bytes.extend(std::iter::repeat(0x01).take(10));
        assert_eq!(bytes.len(), 100);
        assert!(sample_is_text(&bytes, 0.10));
        // 略高于 10%：判非文本
        let mut bytes = vec![b'a'; 89];
        bytes.extend(std::iter::repeat(0x01).take(11));
        assert!(!sample_is_text(&bytes, 0.10));
    }

    #[test]
    fn probe_empty_file_is_text() {
        assert!(sample_is_text(&[], 0.10));
        let path = temp_file("empty", b"");
        let mut f = std::fs::File::open(&path).unwrap();
        assert!(probe_open_file(&mut f, 8192, 0.10).unwrap());
    }

    #[test]
    fn probe_utf16_bom_is_text() {
        let mut bom = vec![0xFF, 0xFE];
        bom.extend_from_slice(b"h\0e\0l\0l\0o\0");
        assert!(sample_is_text(&bom, 0.10));
        let mut be = vec![0xFE, 0xFF];
        be.extend_from_slice(b"\0h\0e\0l\0l\0o");
        assert!(sample_is_text(&be, 0.10));
    }

    #[test]
    fn probe_bomless_utf16_is_text() {
        let le = b"h\0e\0l\0l\0o\0 \0w\0o\0r\0l\0d\0";
        assert!(sample_is_text(le, 0.10));
        // 普通 UTF-8 中文不受影响
        assert!(sample_is_text("中文日志\n".as_bytes(), 0.10));
    }

    #[test]
    fn probe_utf16_unpaired_surrogate_is_binary() {
        // 稳定零字节排布，但含不在窗口尾部的孤立高代理：不判文本。
        let sample = [0x3Du8, 0xD8, 0x41, 0x00, 0x42, 0x00];
        assert!(!sample_is_text(&sample, 0.10));
    }

    #[test]
    fn probe_utf32_bom_is_binary() {
        let sample = [0xFFu8, 0xFE, 0x00, 0x00, 0x41, 0x00, 0x00, 0x00];
        assert!(!sample_is_text(&sample, 0.10));
        let be = [0x00u8, 0x00, 0xFE, 0xFF, 0x00, 0x00, 0x00, 0x41];
        assert!(!sample_is_text(&be, 0.10));
    }

    #[test]
    fn read_window_truncates_at_eof() {
        let path = temp_file("read-window", b"hello\nworld\n");
        let mut f = std::fs::File::open(&path).unwrap();
        assert_eq!(read_window(&mut f, 8192).unwrap(), b"hello\nworld\n");
        let mut f = std::fs::File::open(&path).unwrap();
        assert_eq!(read_window(&mut f, 5).unwrap(), b"hello");
    }

    #[test]
    fn probe_reads_whole_file_via_writer() {
        let path = temp_file("write", b"");
        let mut f = std::fs::OpenOptions::new().append(true).open(&path).unwrap();
        f.write_all(b"line1\nline2\n").unwrap();
        let mut r = std::fs::File::open(&path).unwrap();
        assert!(probe_open_file(&mut r, 8192, 0.10).unwrap());
    }
}