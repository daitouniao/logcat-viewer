//! 压缩源识别与解压（压缩 change D1 / D2 / D5）：魔数先于 DLT 判定与文本嗅探，
//! 扩展名不参与识别。容器按列举形态分两类：目录列举型（zip / 7z）plan 解析目录
//! 即时返回清单；流式列举型（tar.gz）清单与时间范围由扫描任务渐进上报。
//! 解压统一走前向流式（deflate / lzma 均不可中途起流），落盘与进度归 source 装载面。

use std::fs::File;
use std::io::{Read, Seek, SeekFrom};
use std::path::Path;

use serde_json::Value;

use crate::error::{
    CoreError, CoreResult, CLOSED, ENTRY_NOT_FOUND, ENTRY_UNSUPPORTED, UNSUPPORTED_FORMAT,
};

/// gzip 魔数。
pub const GZIP_MAGIC: [u8; 2] = [0x1F, 0x8B];
/// zip 本地文件头魔数。
pub const ZIP_MAGIC: [u8; 4] = [0x50, 0x4B, 0x03, 0x04];
/// zip 空包（仅 EOCD）魔数。
pub const ZIP_EMPTY_MAGIC: [u8; 4] = [0x50, 0x4B, 0x05, 0x06];
/// 7z 魔数。
pub const SEVENZ_MAGIC: [u8; 6] = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
/// tar 头 ustar 标识（GNU 与 POSIX 形态均以其开头，位于偏移 257）。
const TAR_USTAR: &[u8] = b"ustar";
/// tar 头定长块。
const TAR_BLOCK: usize = 512;

/// 压缩形态（压缩 change D1）。tar.gz 由 gzip 魔数 + 内层 tar 头联合判定，不单列魔数。
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Kind {
    Gzip,
    TarGz,
    Zip,
    SevenZ,
}

impl Kind {
    pub fn wire(self) -> &'static str {
        match self {
            Kind::Gzip => "Gzip",
            Kind::TarGz => "TarGz",
            Kind::Zip => "Zip",
            Kind::SevenZ => "SevenZ",
        }
    }

    /// 列举形态（design D4）：目录列举型 plan 即时返回完整清单；
    /// 流式列举型 tar 无容器目录，清单随扫描任务渐进上报。
    pub fn listing(self) -> Listing {
        match self {
            Kind::Zip | Kind::SevenZ => Listing::Directory,
            Kind::Gzip | Kind::TarGz => Listing::Stream,
        }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Listing {
    Directory,
    Stream,
}

/// 魔数家族（TarGz 在此不区分，由 [`classify_gzip`] 联合判定）。
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Family {
    Gzip,
    Zip,
    SevenZ,
}

/// 容器 entry 元数据（目录列举 / 扫描共用）。
#[derive(Clone, Debug)]
pub struct EntryInfo {
    pub name: String,
    /// 未压缩大小；流式列举型在 tar 头 / 7z 元数据中同样可得。
    pub size: u64,
    pub encrypted: bool,
    /// 压缩方法是否在支持面（deflate / store）。
    pub supported: bool,
}

/// 魔数判定：样本头部命中压缩家族返回 `Some`；未命中返回 `None`（原判定链继续）。
pub fn detect_family(sample: &[u8]) -> Option<Family> {
    if sample.len() >= GZIP_MAGIC.len() && sample[..2] == GZIP_MAGIC {
        return Some(Family::Gzip);
    }
    if sample.len() >= 4 && (sample[..4] == ZIP_MAGIC || sample[..4] == ZIP_EMPTY_MAGIC) {
        return Some(Family::Zip);
    }
    if sample.len() >= SEVENZ_MAGIC.len() && sample[..6] == SEVENZ_MAGIC {
        return Some(Family::SevenZ);
    }
    None
}

/// tar 头判定：块定长且偏移 257 起 5 字节为 `ustar`（GNU / POSIX 形态统一）。
pub fn is_tar_header(block: &[u8]) -> bool {
    block.len() >= TAR_BLOCK && &block[257..257 + TAR_USTAR.len()] == TAR_USTAR
}

/// gzip 内层分类：解压样本首块判 tar 头 → `TarGz`；否则流式 `Gzip`。
/// 解压失败返回 `None`（调用方按损坏拒收）。
pub fn classify_gzip(sample: &[u8]) -> Option<Kind> {
    let mut decoder = flate2::read::MultiGzDecoder::new(sample);
    let mut block = vec![0u8; TAR_BLOCK];
    let filled = decoder
        .read(&mut block)
        .ok()?;
    block.truncate(filled);
    if is_tar_header(&block) {
        Some(Kind::TarGz)
    } else {
        Some(Kind::Gzip)
    }
}

fn unsupported(format: &'static str) -> CoreError {
    CoreError::new(UNSUPPORTED_FORMAT).with("format", Value::from(format))
}

fn entry_unsupported(name: &str, reason: &'static str) -> CoreError {
    CoreError::new(ENTRY_UNSUPPORTED)
        .with("entry", Value::from(name))
        .with("reason", Value::from(reason))
}

fn entry_not_found(name: &str) -> CoreError {
    CoreError::new(ENTRY_NOT_FOUND).with("entry", Value::from(name))
}

/// 取消以 Io(Interrupted) 形态穿透容器库回调，再还原为 CLOSED。
fn cancelled_err() -> sevenz_rust::Error {
    sevenz_rust::Error::Io(
        std::io::Error::new(std::io::ErrorKind::Interrupted, "cancelled"),
        "cancelled".into(),
    )
}

/// 把 zip crate 的错误映射为 core 错误：密码要求 → 成员不支持（加密），
/// 归档结构不可解析 → 格式不支持；其余按 IO 语义透传为格式不支持（容器损坏）。
fn map_zip_err(e: zip::result::ZipError) -> CoreError {
    use zip::result::ZipError as Z;
    match e {
        Z::InvalidArchive(_) | Z::UnsupportedArchive(_) | Z::FileNotFound => unsupported("Zip"),
        Z::Io(_) => unsupported("Zip"),
        _ => unsupported("Zip"),
    }
}

/// zip 目录列举：解析中央目录返回完整清单，读取止于目录（不触碰 entry 数据）。
/// 目录条目（名称以 `/` 结尾）不进清单。
pub fn list_zip(path: &Path) -> CoreResult<Vec<EntryInfo>> {
    let file = File::open(path).map_err(|_| unsupported("Zip"))?;
    let mut archive = zip::ZipArchive::new(file).map_err(map_zip_err)?;
    let mut out = Vec::with_capacity(archive.len());
    for i in 0..archive.len() {
        // by_index_raw 不触发解压准备：加密 entry 的元数据照常可读（列举可见，选中拒收）
        let file = archive.by_index_raw(i).map_err(map_zip_err)?;
        if file.is_dir() {
            continue;
        }
        let supported = matches!(
            file.compression(),
            zip::CompressionMethod::Deflated | zip::CompressionMethod::Stored
        );
        out.push(EntryInfo {
            name: file.name().to_string(),
            size: file.size(),
            encrypted: file.encrypted(),
            supported,
        });
    }
    Ok(out)
}

/// 7z 目录列举：解析头部元数据返回完整清单。目录条目不进清单。
pub fn list_7z(path: &Path) -> CoreResult<Vec<EntryInfo>> {
    let mut sz = sevenz_rust::SevenZReader::open(path, sevenz_rust::Password::empty())
        .map_err(|_| unsupported("SevenZ"))?;
    let mut out = Vec::new();
    for entry in &sz.archive().files {
        if entry.is_directory || !entry.has_stream {
            continue;
        }
        out.push(EntryInfo {
            name: entry.name.clone(),
            size: entry.size,
            // 7z 加密在编码头层面，元数据列举不展开；选中装载时按解压失败拒收
            encrypted: false,
            supported: true,
        });
    }
    Ok(out)
}

/// gzip 解压后大小估算：取尾部 ISIZE（单成员精确；多成员为末成员值，取压缩大小兜底）。
/// 估算不可得返回 `None`（跳过预检，以运行期写失败兜底）。
pub fn estimate_gzip_size(path: &Path) -> Option<u64> {
    let mut file = File::open(path).ok()?;
    let meta = file.metadata().ok()?;
    let size = meta.len();
    if size < 4 {
        return None;
    }
    file.seek(SeekFrom::End(-4)).ok()?;
    let mut buf = [0u8; 4];
    file.read_exact(&mut buf).ok()?;
    let isize = u32::from_le_bytes(buf) as u64;
    Some(isize.max(size))
}

/// 流式解压 zip 单个 entry：分块交给 `sink`（前向流式，deflate 不可中途起流）。
/// 加密 / 不支持压缩方法按成员不支持拒收（含定位信息）；entry 不存在按专属码拒收。
pub fn stream_zip_entry(
    path: &Path,
    name: &str,
    sink: &mut dyn FnMut(&[u8]) -> CoreResult<()>,
    progress: &mut dyn FnMut(u64),
    cancelled: &dyn Fn() -> bool,
) -> CoreResult<()> {
    let file = File::open(path).map_err(|_| unsupported("Zip"))?;
    let mut archive = zip::ZipArchive::new(file).map_err(map_zip_err)?;
    let mut entry = archive.by_name(name).map_err(|e| match e {
        zip::result::ZipError::FileNotFound => entry_not_found(name),
        // 加密成员 by_name 即拒：zip 2.6 报 UnsupportedArchive("Password required ...")，
        // 统一映射为成员级不支持，保住 entry 定位信息（勿落容器级格式拒收）
        zip::result::ZipError::UnsupportedArchive(msg)
            if msg.contains("Password") || msg.contains("decrypt") =>
        {
            entry_unsupported(name, "encrypted")
        }
        zip::result::ZipError::InvalidPassword => entry_unsupported(name, "encrypted"),
        other => map_zip_err(other),
    })?;
    // 加密 / 不支持压缩方法：选中即拒收（含定位信息），不进解压循环
    if entry.encrypted() {
        return Err(entry_unsupported(name, "encrypted"));
    }
    if !matches!(
        entry.compression(),
        zip::CompressionMethod::Deflated | zip::CompressionMethod::Stored
    ) {
        return Err(entry_unsupported(name, "compressionMethod"));
    }
    let total = entry.size();
    let mut written: u64 = 0;
    let mut buf = vec![0u8; 256 * 1024];
    loop {
        if cancelled() {
            return Err(CoreError::new(CLOSED));
        }
        let n = entry.read(&mut buf).map_err(map_zip_io(name))?;
        if n == 0 {
            break;
        }
        sink(&buf[..n])?;
        written += n as u64;
        progress(written);
    }
    let _ = total;
    Ok(())
}

fn map_zip_io(
    name: &str,
) -> impl Fn(std::io::Error) -> CoreError + '_ {
    move |e: std::io::Error| {
        let text = e.to_string();
        if text.contains("assword") || text.contains("ncrypt") {
            entry_unsupported(name, "encrypted")
        } else {
            entry_unsupported(name, "compressionMethod")
        }
    }
}

/// 流式解压 7z 单个 entry：顺序遍历 entries（solid 与非 solid 统一前向）。
pub fn stream_7z_entry(
    path: &Path,
    name: &str,
    sink: &mut dyn FnMut(&[u8]) -> CoreResult<()>,
    progress: &mut dyn FnMut(u64),
    cancelled: &dyn Fn() -> bool,
) -> CoreResult<()> {
    let mut sz = sevenz_rust::SevenZReader::open(path, sevenz_rust::Password::empty())
        .map_err(|_| unsupported("SevenZ"))?;
    let mut written: u64 = 0;
    let mut found = false;
    let mut sink_err: Option<CoreError> = None;
    let result = sz.for_each_entries(|entry, data| {
        if entry.name == name && !entry.is_directory && entry.has_stream {
            found = true;
            let mut buf = vec![0u8; 256 * 1024];
            loop {
                if cancelled() {
                    return Err(cancelled_err());
                }
                let n = data
                    .read(&mut buf)
                    .map_err(|e| sevenz_rust::Error::Io(e, "entry-read".into()))?;
                if n == 0 {
                    break;
                }
                match sink(&buf[..n]) {
                    Ok(()) => {}
                    Err(e) => {
                        sink_err = Some(e);
                        return Err(cancelled_err());
                    }
                }
                written += n as u64;
                progress(written);
            }
        }
        Ok(true)
    });
    if let Some(e) = sink_err {
        return Err(e);
    }
    result.map_err(|e| match e {
        sevenz_rust::Error::Io(io, _) if io.kind() == std::io::ErrorKind::Interrupted => {
            CoreError::new(CLOSED)
        }
        other => {
            let text = other.to_string();
            if text.contains("assword") || text.contains("ncrypt") {
                entry_unsupported(name, "encrypted")
            } else {
                entry_unsupported(name, "compressionMethod")
            }
        }
    })?;
    if !found {
        return Err(entry_not_found(name));
    }
    Ok(())
}

/// 流式解压 gzip（多成员全量）：分块交给 `sink`。进度以解压输出字节计，取消逐块检查。
pub fn stream_gzip(
    file: File,
    sink: &mut dyn FnMut(&[u8]) -> CoreResult<()>,
    progress: &mut dyn FnMut(u64),
    cancelled: &dyn Fn() -> bool,
) -> CoreResult<()> {
    let mut decoder = flate2::read::MultiGzDecoder::new(file);
    let mut buf = vec![0u8; 256 * 1024];
    loop {
        if cancelled() {
            return Err(CoreError::new(CLOSED));
        }
        let n = decoder
            .read(&mut buf)
            .map_err(|_| unsupported("Gzip"))?;
        if n == 0 {
            break;
        }
        sink(&buf[..n])?;
        progress(buf.len() as u64);
    }
    Ok(())
}

/// 流式解压 tar.gz 单个 entry：一次全量解压顺带遍历，命中目标后停止。
pub fn stream_tar_entry(
    path: &Path,
    name: &str,
    sink: &mut dyn FnMut(&[u8]) -> CoreResult<()>,
    progress: &mut dyn FnMut(u64),
    cancelled: &dyn Fn() -> bool,
) -> CoreResult<()> {
    use std::io::Read as _;
    let file = File::open(path).map_err(|_| unsupported("TarGz"))?;
    let mut archive = tar::Archive::new(flate2::read::MultiGzDecoder::new(file));
    let entries = archive.entries().map_err(|_| unsupported("TarGz"))?;
    let mut found = false;
    let mut sink_err: Option<CoreError> = None;
    for entry in entries {
        if cancelled() {
            return Err(CoreError::new(CLOSED));
        }
        let mut entry = entry.map_err(|_| unsupported("TarGz"))?;
        if entry.header().entry_type().is_dir() {
            continue;
        }
        let ename = entry
            .path()
            .map_err(|_| unsupported("TarGz"))?
            .to_string_lossy()
            .to_string();
        if !found && ename == name {
            found = true;
            let mut buf = vec![0u8; 256 * 1024];
            loop {
                if cancelled() {
                    return Err(CoreError::new(CLOSED));
                }
                let n = entry.read(&mut buf).map_err(|_| unsupported("TarGz"))?;
                if n == 0 {
                    break;
                }
                match sink(&buf[..n]) {
                    Ok(()) => {}
                    Err(e) => {
                        sink_err = Some(e);
                        return Err(CoreError::new(CLOSED));
                    }
                }
                progress(buf.len() as u64);
            }
            break;
        }
    }
    if let Some(e) = sink_err {
        return Err(e);
    }
    if !found {
        return Err(entry_not_found(name));
    }
    Ok(())
}

/// 打开 tar.gz 的顺序 entry 迭代：一次全量解压顺带遍历（design D4 顺序流式口径）。
pub(crate) struct TarEntries {
    archive: tar::Archive<flate2::read::MultiGzDecoder<File>>,
}

impl TarEntries {
    pub fn open(path: &Path) -> CoreResult<Self> {
        let file = File::open(path).map_err(|_| unsupported("TarGz"))?;
        let archive = tar::Archive::new(flate2::read::MultiGzDecoder::new(file));
        Ok(Self { archive })
    }

    /// 遍历非目录 entry：回调拿到（名称、大小、内容读取端）。返回 `false` 表示取消。
    pub fn for_each(
        &mut self,
        mut f: impl FnMut(&str, u64, &mut dyn Read) -> bool,
    ) -> CoreResult<()> {
        let entries = self
            .archive
            .entries()
            .map_err(|_| unsupported("TarGz"))?;
        for entry in entries {
            let mut entry = entry.map_err(|_| unsupported("TarGz"))?;
            if entry.header().entry_type().is_dir() {
                continue;
            }
            let name = entry
                .path()
                .map_err(|_| unsupported("TarGz"))?
                .to_string_lossy()
                .to_string();
            let size = entry.header().size().unwrap_or(0);
            if !f(&name, size, &mut entry) {
                return Err(CoreError::new(CLOSED));
            }
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write as _;

    fn gz(bytes: &[u8]) -> Vec<u8> {
        let mut enc = flate2::write::GzEncoder::new(
            Vec::new(),
            flate2::Compression::default(),
        );
        enc.write_all(bytes).unwrap();
        enc.finish().unwrap()
    }

    #[test]
    fn detect_family_hits_each_magic() {
        assert_eq!(detect_family(&[0x1F, 0x8B, 8, 0]), Some(Family::Gzip));
        assert_eq!(detect_family(&[0x50, 0x4B, 0x03, 0x04]), Some(Family::Zip));
        assert_eq!(detect_family(&[0x50, 0x4B, 0x05, 0x06, 0, 0]), Some(Family::Zip));
        assert_eq!(
            detect_family(&[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]),
            Some(Family::SevenZ)
        );
        // 短样本不误判
        assert_eq!(detect_family(&[0x50, 0x4B]), None);
        assert_eq!(detect_family(&[0x1F]), None);
    }

    #[test]
    fn detect_family_misses_keeps_original_chain() {
        assert_eq!(detect_family(b"11-14 12:00:01 log\n"), None);
        assert_eq!(detect_family(&[0x44, 0x4C, 0x54, 0x01]), None, "DLT 魔数不判压缩");
        assert_eq!(detect_family(&[]), None);
    }

    #[test]
    fn classify_gzip_inner_text_is_stream() {
        let gz = gz(b"11-14 12:00:01.123  1  2 I Tag: hello\n");
        assert_eq!(classify_gzip(&gz), Some(Kind::Gzip));
    }

    #[test]
    fn classify_gzip_inner_tar_is_targz() {
        // 构造一个含 ustar 头的 tar 块再压缩
        let mut block = vec![0u8; TAR_BLOCK];
        block[..6].copy_from_slice(b"app.lg");
        block[257..257 + TAR_USTAR.len()].copy_from_slice(TAR_USTAR);
        // tar 规范要求整块；再补一个 1024 结尾块
        block.extend_from_slice(&vec![0u8; TAR_BLOCK]);
        block.extend_from_slice(&vec![0u8; TAR_BLOCK]);
        let gz = gz(&block);
        assert_eq!(classify_gzip(&gz), Some(Kind::TarGz));
    }

    #[test]
    fn classify_gzip_corrupt_is_none() {
        assert_eq!(classify_gzip(&[0x1F, 0x8B, 0xFF, 0xFF, 0x00]), None);
    }

    #[test]
    fn is_tar_header_requires_magic_at_257() {
        let mut block = vec![0u8; TAR_BLOCK];
        block[257..257 + TAR_USTAR.len()].copy_from_slice(TAR_USTAR);
        assert!(is_tar_header(&block));
        let mut short = vec![0u8; 300];
        short[257..257 + TAR_USTAR.len()].copy_from_slice(TAR_USTAR);
        assert!(!is_tar_header(&short));
        let mut wrong = vec![0u8; TAR_BLOCK];
        wrong[258..258 + TAR_USTAR.len()].copy_from_slice(TAR_USTAR);
        assert!(!is_tar_header(&wrong));
    }

    #[test]
    fn list_zip_reports_entries_sizes_and_skips_dirs() {
        let dir = std::env::temp_dir().join(format!("logcore-compress-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("t.zip");
        let _ = std::fs::remove_file(&path);
        let file = File::create(&path).unwrap();
        let mut zip = zip::ZipWriter::new(file);
        let opts: zip::write::SimpleFileOptions = Default::default();
        zip.start_file("a.log", opts).unwrap();
        zip.write_all(b"line1\nline2\n").unwrap();
        zip.start_file("dir/", opts).unwrap();
        zip.start_file("b.log", opts).unwrap();
        zip.write_all(b"other\n").unwrap();
        zip.finish().unwrap();

        let entries = list_zip(&path).unwrap();
        assert_eq!(entries.len(), 2, "目录条目不进清单");
        assert!(entries.iter().any(|e| e.name == "a.log" && e.size == 12));
        assert!(entries.iter().any(|e| e.name == "b.log"));
        let _ = std::fs::remove_file(&path);
    }

    #[test]
    fn list_zip_empty_archive_is_empty_list() {
        let dir = std::env::temp_dir().join(format!("logcore-compress-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("empty.zip");
        let _ = std::fs::remove_file(&path);
        let file = File::create(&path).unwrap();
        let zip = zip::ZipWriter::new(file);
        zip.finish().unwrap();
        let entries = list_zip(&path).unwrap();
        assert!(entries.is_empty());
        let _ = std::fs::remove_file(&path);
    }

    #[test]
    fn list_zip_corrupt_directory_rejected() {
        // zip 魔数 + 垃圾尾：中央目录不可解析
        let mut bytes = ZIP_MAGIC.to_vec();
        bytes.extend(std::iter::repeat(0xABu8).take(256));
        let dir = std::env::temp_dir().join(format!("logcore-compress-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("corrupt.zip");
        std::fs::write(&path, &bytes).unwrap();
        assert!(list_zip(&path).is_err());
        let _ = std::fs::remove_file(&path);
    }

    #[test]
    fn extract_zip_entry_roundtrip_and_missing_entry() {
        let dir = std::env::temp_dir().join(format!("logcore-compress-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("rt.zip");
        let _ = std::fs::remove_file(&path);
        let file = File::create(&path).unwrap();
        let mut zip = zip::ZipWriter::new(file);
        let opts: zip::write::SimpleFileOptions = Default::default();
        zip.start_file("a.log", opts).unwrap();
        zip.write_all(b"hello\nworld\n").unwrap();
        zip.finish().unwrap();

        let mut out = Vec::new();
        {
            let mut sink = |c: &[u8]| -> CoreResult<()> {
                out.extend_from_slice(c);
                Ok(())
            };
            stream_zip_entry(&path, "a.log", &mut sink, &mut |_| {}, &|| false).unwrap();
        }
        assert_eq!(out, b"hello\nworld\n");

        let err = {
            let mut sink = |_: &[u8]| -> CoreResult<()> { Ok(()) };
            stream_zip_entry(&path, "nope", &mut sink, &mut |_| {}, &|| false).unwrap_err()
        };
        assert_eq!(err.code, ENTRY_NOT_FOUND);
        let _ = std::fs::remove_file(&path);
    }

    #[test]
    fn extract_gzip_multimember_covers_all() {
        let mut bytes = gz(b"one\n");
        bytes.extend(gz(b"two\n"));
        bytes.extend(gz(b"three\n"));
        let dir = std::env::temp_dir().join(format!("logcore-compress-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("multi.gz");
        std::fs::write(&path, &bytes).unwrap();
        let mut out = Vec::new();
        {
            let mut sink = |c: &[u8]| -> CoreResult<()> {
                out.extend_from_slice(c);
                Ok(())
            };
            stream_gzip(File::open(&path).unwrap(), &mut sink, &mut |_| {}, &|| false).unwrap();
        }
        assert_eq!(out, b"one\ntwo\nthree\n");
        let _ = std::fs::remove_file(&path);
    }

    #[test]
    fn extract_gzip_corrupt_fails() {
        let dir = std::env::temp_dir().join(format!("logcore-compress-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("bad.gz");
        let mut bytes = gz(b"good\n");
        bytes.extend_from_slice(&[0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x01, 0x02]);
        std::fs::write(&path, &bytes).unwrap();
        let mut out = Vec::new();
        assert!({
            let mut sink = |c: &[u8]| -> CoreResult<()> {
                out.extend_from_slice(c);
                Ok(())
            };
            stream_gzip(File::open(&path).unwrap(), &mut sink, &mut |_| {}, &|| false).is_err()
        });
        let _ = std::fs::remove_file(&path);
    }

    #[test]
    fn tar_entries_roundtrip() {
        let dir = std::env::temp_dir().join(format!("logcore-compress-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("t.tar.gz");
        let _ = std::fs::remove_file(&path);
        let gzfile = File::create(&path).unwrap();
        let enc = flate2::write::GzEncoder::new(gzfile, flate2::Compression::default());
        {
            let mut builder = tar::Builder::new(enc);
            let mut add = |name: &str, data: &[u8]| {
                let mut h = tar::Header::new_gnu();
                h.set_size(data.len() as u64);
                h.set_mode(0o644);
                h.set_cksum();
                builder.append_data(&mut h, name, data).unwrap();
            };
            add("a.log", b"first\nsecond\n");
            add("b.log", b"third\n");
            builder.into_inner().unwrap().finish().unwrap();
        }

        let mut seen = Vec::new();
        TarEntries::open(&path)
            .unwrap()
            .for_each(|name, size, data| {
                let mut buf = Vec::new();
                data.read_to_end(&mut buf).unwrap();
                seen.push((name.to_string(), size, buf));
                true
            })
            .unwrap();
        assert_eq!(seen.len(), 2);
        assert_eq!(seen[0], ("a.log".to_string(), 13, b"first\nsecond\n".to_vec()));
        assert_eq!(seen[1], ("b.log".to_string(), 6, b"third\n".to_vec()));
        let _ = std::fs::remove_file(&path);
    }

    #[test]
    fn estimate_gzip_size_matches_isize() {
        let dir = std::env::temp_dir().join(format!("logcore-compress-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("est.gz");
        let payload = "x".repeat(10_000);
        std::fs::write(&path, gz(payload.as_bytes())).unwrap();
        let est = estimate_gzip_size(&path).unwrap();
        assert_eq!(est, 10_000);
        let _ = std::fs::remove_file(&path);
    }
}
