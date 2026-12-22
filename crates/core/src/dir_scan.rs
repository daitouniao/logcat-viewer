//! 目录级时间覆盖扫描（dir-timeline D1 / D5 / D10）：递归枚举 + 内容分类 + 时间探针，
//! 全程不装载、不建源句柄、不写盘。事件经轮询通道渐进上报，终态恰为最后一条；
//! 取消为异步置位，置位后不再产生任何上报。
//!
//! 顺序口径（D5）：递归枚举先行（纯目录遍历，轻量），再按文件大小升序逐个扫描；
//! 子目录不可读上报错误项不中断，根目录不可读以错误终结。

use std::fs::{self, File};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use std::thread::JoinHandle;

use serde_json::{json, Value};

use crate::compress::{self, Family, Kind};
use crate::error::{CoreError, CoreResult, CLOSED, NOT_FOUND, SPLIT_ARCHIVE, UNSUPPORTED_FORMAT};
use crate::format::{self, FormatDetect};
use crate::probe;
use crate::request::{DEFAULT_PROBE_THRESHOLD, DEFAULT_PROBE_WINDOW};
use crate::scan::{self, EventQueue, QueuedEvent};

/// 文件类别（事件 `category` 取值）：文本、DLT 二进制、压缩家族与不支持。
pub const CATEGORY_TEXT: &str = "text";
pub const CATEGORY_DLT: &str = "dlt";
pub const CATEGORY_UNSUPPORTED: &str = "unsupported";

/// 容器清单项（目录列举型随文件项上报；流式列举型由 range 事件带到）。
#[derive(Clone, Debug)]
pub struct DirEntryInfo {
    pub name: String,
    pub size: u64,
    pub encrypted: bool,
    pub supported: bool,
}

/// 目录扫描事件：文件项 → 范围项（渐进补齐）→ 终态。
#[derive(Clone, Debug)]
pub enum DirEvent {
    /// 文件清单项：分类完成即可上报，时间范围随后以 `Range` 补齐。
    File {
        path: String,
        size: u64,
        category: &'static str,
        /// 容器列举形态（`directory` / `stream`）；非容器为 `None`。
        listing: Option<&'static str>,
        entries: Vec<DirEntryInfo>,
    },
    /// 时间范围：散装文件（`entry` 与 `aggregate` 均空）、容器 entry、容器聚合。
    Range {
        path: String,
        entry: Option<String>,
        first: Option<String>,
        last: Option<String>,
        aggregate: bool,
    },
    /// 项级错误（不中断扫描）：不可读子目录、分卷拒收、容器损坏。
    ItemError {
        path: String,
        entry: Option<String>,
        error: CoreError,
    },
    Done,
    Cancelled,
    Error(CoreError),
}

impl QueuedEvent for DirEvent {
    fn to_json(&self) -> Value {
        match self {
            DirEvent::File {
                path,
                size,
                category,
                listing,
                entries,
            } => json!({
                "type": "file",
                "path": path,
                "size": size,
                "category": category,
                "listing": listing,
                "entries": entries.iter().map(|e| json!({
                    "name": e.name,
                    "size": e.size,
                    "encrypted": e.encrypted,
                    "supported": e.supported,
                })).collect::<Vec<_>>(),
            }),
            DirEvent::Range {
                path,
                entry,
                first,
                last,
                aggregate,
            } => json!({
                "type": "range",
                "path": path,
                "entry": entry,
                "first": first,
                "last": last,
                "aggregate": aggregate,
            }),
            DirEvent::ItemError { path, entry, error } => json!({
                "type": "itemError",
                "path": path,
                "entry": entry,
                "code": error.code,
                "params": error.params,
            }),
            DirEvent::Done => json!({ "type": "done" }),
            DirEvent::Cancelled => json!({ "type": "cancelled" }),
            DirEvent::Error(e) => json!({ "type": "error", "code": e.code, "params": e.params }),
        }
    }

    fn is_terminal(&self) -> bool {
        matches!(
            self,
            DirEvent::Done | DirEvent::Cancelled | DirEvent::Error(_)
        )
    }
}

/// 目录扫描任务共享状态：取消由宿主置位，扫描线程在下一个检查点停止。
pub struct DirScanState {
    events: EventQueue<DirEvent>,
    cancel: AtomicBool,
}

impl DirScanState {
    /// 取消为异步：置位即返回，扫描线程在下一个检查点停止。
    pub fn cancel(&self) {
        self.cancel.store(true, Ordering::SeqCst);
    }

    fn cancelled(&self) -> bool {
        self.cancel.load(Ordering::SeqCst)
    }

    /// 取走全部待处理事件（JSON 数组）；无事件返回空数组。
    pub fn poll_events(&self) -> Value {
        self.events.drain_json()
    }
}

/// 目录扫描作业句柄（cabi 层持有）：释放即取消并等待扫描线程结束（`Drop`）。
pub struct DirScanJob {
    state: Arc<DirScanState>,
    worker: Option<JoinHandle<()>>,
}

impl DirScanJob {
    pub fn poll_events(&self) -> Value {
        self.state.poll_events()
    }

    pub fn cancel(&self) {
        self.state.cancel();
    }
}

impl Drop for DirScanJob {
    fn drop(&mut self) {
        self.state.cancel();
        if let Some(worker) = self.worker.take() {
            let _ = worker.join();
        }
    }
}

/// 发起目录扫描任务：worker 线程同步启动，事件与取消经共享状态。
pub fn begin(root: PathBuf) -> DirScanJob {
    let state = Arc::new(DirScanState {
        events: EventQueue::default(),
        cancel: AtomicBool::new(false),
    });
    let worker_state = Arc::clone(&state);
    let worker = std::thread::spawn(move || run_scan(worker_state, root));
    DirScanJob {
        state,
        worker: Some(worker),
    }
}

/// 在扫描线程内跑枚举与时间探针；终态事件恰好一条。
fn run_scan(state: Arc<DirScanState>, root: PathBuf) {
    let outcome = scan_root(&state, &root);
    match outcome {
        Ok(()) => {
            if state.cancelled() {
                state.events.push(DirEvent::Cancelled);
            } else {
                state.events.push(DirEvent::Done);
            }
        }
        Err(e) if e.code == CLOSED => state.events.push(DirEvent::Cancelled),
        Err(e) => state.events.push(DirEvent::Error(e)),
    }
}

/// 枚举产物：待扫描文件（相对路径 + 绝对路径 + 大小）。
struct FileItem {
    abs: PathBuf,
    rel: String,
    size: u64,
}

fn scan_root(state: &DirScanState, root: &Path) -> CoreResult<()> {
    let meta = fs::metadata(root).map_err(|e| path_error(root, &e))?;
    if !meta.is_dir() {
        return Err(CoreError::new(NOT_FOUND).with("path", Value::from(root.display().to_string())));
    }

    let mut files = Vec::new();
    let mut errors = Vec::new();
    enumerate(state, root, root, &mut files, &mut errors)?;
    if state.cancelled() {
        return Ok(());
    }

    // 子目录不可读：上报错误项，其余文件照常扫描（spec「子目录不可读不中断」）。
    for (path, error) in errors {
        state.events.push(DirEvent::ItemError {
            path,
            entry: None,
            error,
        });
    }

    // 小文件先出结果（D5）；同大小按相对路径定序，保证结果可复现。
    files.sort_by(|a, b| a.size.cmp(&b.size).then_with(|| a.rel.cmp(&b.rel)));
    for item in files {
        if state.cancelled() {
            return Ok(());
        }
        scan_file(state, &item)?;
    }
    Ok(())
}

/// 递归枚举：符号链接与连接点不跟随（防循环、防跨盘逃逸）。
fn enumerate(
    state: &DirScanState,
    root: &Path,
    dir: &Path,
    files: &mut Vec<FileItem>,
    errors: &mut Vec<(String, CoreError)>,
) -> CoreResult<()> {
    let read = match fs::read_dir(dir) {
        Ok(reader) => reader,
        Err(e) => {
            if dir == root {
                return Err(path_error(dir, &e));
            }
            errors.push((relative(root, dir), path_error(dir, &e)));
            return Ok(());
        }
    };

    for entry in read {
        if state.cancelled() {
            return Ok(());
        }
        let entry = match entry {
            Ok(value) => value,
            Err(e) => {
                errors.push((relative(root, dir), path_error(dir, &e)));
                continue;
            }
        };
        let path = entry.path();
        let meta = match fs::symlink_metadata(&path) {
            Ok(value) => value,
            Err(e) => {
                errors.push((relative(root, &path), path_error(&path, &e)));
                continue;
            }
        };
        if is_link_like(&meta) {
            continue;
        }
        if meta.is_dir() {
            enumerate(state, root, &path, files, errors)?;
        } else {
            let size = meta.len();
            files.push(FileItem {
                rel: relative(root, &path),
                abs: path,
                size,
            });
        }
    }
    Ok(())
}

/// 链接形态判定：符号链接与 Windows 连接点（重解析点目录）一律不跟随。
fn is_link_like(meta: &fs::Metadata) -> bool {
    if meta.file_type().is_symlink() {
        return true;
    }
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x400;
        // 仅对目录抑制跟随：文件级重解析点（如云占位）仍按普通文件扫描。
        if meta.is_dir() && (meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT) != 0 {
            return true;
        }
    }
    false
}

/// 相对扫描根的展示路径（统一 `/` 分隔，UI 按段展示）。
fn relative(root: &Path, path: &Path) -> String {
    let rel = path.strip_prefix(root).unwrap_or(path);
    rel.components()
        .map(|part| part.as_os_str().to_string_lossy().to_string())
        .collect::<Vec<_>>()
        .join("/")
}

fn path_error(path: &Path, e: &std::io::Error) -> CoreError {
    crate::error::io_error(path.display().to_string(), e)
}

fn unsupported(format: &'static str) -> CoreError {
    CoreError::new(UNSUPPORTED_FORMAT).with("format", Value::from(format))
}

/// 分类判定链（魔数优先 > DLT 魔数 > 文本嗅探；扩展名不参与）。
enum FileClass {
    Text,
    Dlt,
    Gzip,
    TarGz,
    Zip,
    SevenZ,
    Unsupported,
}

impl FileClass {
    fn category(&self) -> &'static str {
        match self {
            FileClass::Text => CATEGORY_TEXT,
            FileClass::Dlt => CATEGORY_DLT,
            FileClass::Gzip => "gzip",
            FileClass::TarGz => "tarGz",
            FileClass::Zip => "zip",
            FileClass::SevenZ => "sevenZ",
            FileClass::Unsupported => CATEGORY_UNSUPPORTED,
        }
    }

    fn listing(&self) -> Option<&'static str> {
        match self {
            FileClass::Zip | FileClass::SevenZ => Some("directory"),
            FileClass::TarGz => Some("stream"),
            _ => None,
        }
    }
}

fn classify(item: &FileItem) -> CoreResult<FileClass> {
    if let Some(family) = split_family(&item.rel) {
        return Err(CoreError::new(SPLIT_ARCHIVE)
            .with("path", Value::from(item.rel.clone()))
            .with("family", Value::from(family)));
    }

    let mut file = match File::open(&item.abs) {
        Ok(value) => value,
        Err(e) => return Err(path_error(&item.abs, &e)),
    };
    let sample = match probe::read_window(&mut file, DEFAULT_PROBE_WINDOW) {
        Ok(value) => value,
        Err(e) => return Err(path_error(&item.abs, &e)),
    };

    if let Some(family) = compress::detect_family(&sample) {
        return match family {
            Family::Zip => Ok(FileClass::Zip),
            Family::SevenZ => Ok(FileClass::SevenZ),
            Family::Gzip => match compress::classify_gzip(&sample) {
                Some(Kind::TarGz) => Ok(FileClass::TarGz),
                Some(Kind::Gzip) => Ok(FileClass::Gzip),
                _ => Ok(FileClass::Unsupported),
            },
        };
    }
    if format::detect_format(&sample) == Some(FormatDetect::Dlt) {
        return Ok(FileClass::Dlt);
    }
    if probe::sample_is_text(&sample, DEFAULT_PROBE_THRESHOLD) {
        Ok(FileClass::Text)
    } else {
        Ok(FileClass::Unsupported)
    }
}

/// 分卷压缩形态识别（名称约定，内容无魔数可判）：`.7z.001` 序列与 `.z01` 序列。
fn split_family(name: &str) -> Option<&'static str> {
    let lower = name.to_ascii_lowercase();
    let tail = lower.rsplit('/').next().unwrap_or(&lower);

    if let Some(dot) = tail.rfind('.') {
        let ext = &tail[dot + 1..];
        if ext.len() == 3 && ext.as_bytes()[0] == b'z' && ext[1..].bytes().all(|b| b.is_ascii_digit()) {
            return Some("zip");
        }
    }
    let (base, digits) = match tail.rfind('.') {
        Some(pos) => (&tail[..pos], &tail[pos + 1..]),
        None => return None,
    };
    if digits.len() == 3 && digits.bytes().all(|b| b.is_ascii_digit()) && base.ends_with(".7z") {
        return Some("7z");
    }
    if digits.len() == 3 && digits.bytes().all(|b| b.is_ascii_digit()) && base.ends_with(".zip") {
        return Some("zip");
    }
    None
}

fn scan_file(state: &DirScanState, item: &FileItem) -> CoreResult<()> {
    let class = match classify(item) {
        Ok(value) => value,
        Err(e) if e.code == CLOSED => return Err(e),
        Err(e) => {
            if state.cancelled() {
                return Ok(());
            }
            state.events.push(DirEvent::ItemError {
                path: item.rel.clone(),
                entry: None,
                error: e,
            });
            return Ok(());
        }
    };

    match class {
        FileClass::Unsupported => {
            state.events.push(DirEvent::File {
                path: item.rel.clone(),
                size: item.size,
                category: class.category(),
                listing: None,
                entries: Vec::new(),
            });
            Ok(())
        }
        FileClass::Text | FileClass::Dlt | FileClass::Gzip => scan_stream_file(state, item, &class),
        FileClass::Zip => scan_zip(state, item),
        FileClass::SevenZ => scan_7z(state, item),
        FileClass::TarGz => scan_targz(state, item),
    }
}

/// 清单项先行上报，时间范围随后补齐（面板「清单先呈现」）。
fn push_file(state: &DirScanState, item: &FileItem, class: &FileClass, entries: Vec<DirEntryInfo>) {
    if state.cancelled() {
        return;
    }
    state.events.push(DirEvent::File {
        path: item.rel.clone(),
        size: item.size,
        category: class.category(),
        listing: class.listing(),
        entries,
    });
}

fn push_range(
    state: &DirScanState,
    path: &str,
    entry: Option<String>,
    first: Option<String>,
    last: Option<String>,
    aggregate: bool,
) {
    if state.cancelled() {
        return;
    }
    state.events.push(DirEvent::Range {
        path: path.to_string(),
        entry,
        first,
        last,
        aggregate,
    });
}

/// 散装文件（文本 / DLT / 单文件 gzip）与流式压缩源：前向一遍取首末时间。
fn scan_stream_file(state: &DirScanState, item: &FileItem, class: &FileClass) -> CoreResult<()> {
    push_file(state, item, class, Vec::new());
    let (first, last) = match class {
        FileClass::Gzip => {
            let file = match File::open(&item.abs) {
                Ok(value) => value,
                Err(e) => return item_error(state, item, path_error(&item.abs, &e)),
            };
            let mut decoder = flate2::read::MultiGzDecoder::new(file);
            scan::probe_stream(&mut decoder, &|| state.cancelled())
        }
        _ => {
            let mut file = match File::open(&item.abs) {
                Ok(value) => value,
                Err(e) => return item_error(state, item, path_error(&item.abs, &e)),
            };
            scan::probe_stream(&mut file, &|| state.cancelled())
        }
    };
    if state.cancelled() {
        return Ok(());
    }
    push_range(state, &item.rel, None, first, last, false);
    Ok(())
}

fn item_error(state: &DirScanState, item: &FileItem, error: CoreError) -> CoreResult<()> {
    if state.cancelled() {
        return Ok(());
    }
    state.events.push(DirEvent::ItemError {
        path: item.rel.clone(),
        entry: None,
        error,
    });
    Ok(())
}

fn scan_zip(state: &DirScanState, item: &FileItem) -> CoreResult<()> {
    let entries = match compress::list_zip(&item.abs) {
        Ok(value) => value,
        Err(e) if e.code == CLOSED => return Err(e),
        Err(e) => return item_error(state, item, e),
    };
    push_file(
        state,
        item,
        &FileClass::Zip,
        entries
            .iter()
            .map(|e| DirEntryInfo {
                name: e.name.clone(),
                size: e.size,
                encrypted: e.encrypted,
                supported: e.supported,
            })
            .collect(),
    );

    let mut union: Option<(Option<String>, Option<String>)> = None;
    for entry in entries {
        if state.cancelled() {
            return Ok(());
        }
        // 加密 / 不支持压缩方法的 entry 按时间不可用上报（装载契约才拒收）。
        let (first, last) = if entry.encrypted || !entry.supported {
            (None, None)
        } else {
            scan::scan_zip_entry(&item.abs, &entry.name, &|| state.cancelled())
        };
        if state.cancelled() {
            return Ok(());
        }
        union = union_range(union, &first, &last);
        push_range(state, &item.rel, Some(entry.name), first, last, false);
    }
    let (first, last) = union.unwrap_or((None, None));
    push_range(state, &item.rel, None, first, last, true);
    Ok(())
}

fn scan_7z(state: &DirScanState, item: &FileItem) -> CoreResult<()> {
    let entries = match compress::list_7z(&item.abs) {
        Ok(value) => value,
        Err(e) if e.code == CLOSED => return Err(e),
        Err(e) => return item_error(state, item, e),
    };
    push_file(
        state,
        item,
        &FileClass::SevenZ,
        entries
            .iter()
            .map(|e| DirEntryInfo {
                name: e.name.clone(),
                size: e.size,
                encrypted: e.encrypted,
                supported: e.supported,
            })
            .collect(),
    );

    let mut union: Option<(Option<String>, Option<String>)> = None;
    let mut seen = 0usize;
    let mut reader = match sevenz_rust::SevenZReader::open(
        &item.abs,
        sevenz_rust::Password::empty(),
    ) {
        Ok(value) => value,
        Err(_) => {
            for entry in &entries {
                push_range(state, &item.rel, Some(entry.name.clone()), None, None, false);
            }
            push_range(state, &item.rel, None, None, None, true);
            return item_error(state, item, unsupported("SevenZ"));
        }
    };

    let result = reader.for_each_entries(|entry, data| {
        if state.cancelled() {
            return Err(cancelled_through());
        }
        if entry.is_directory || !entry.has_stream {
            return Ok(true);
        }
        let (first, last) = scan::probe_stream(data, &|| state.cancelled());
        if state.cancelled() {
            return Err(cancelled_through());
        }
        union = union_range(union.take(), &first, &last);
        seen += 1;
        push_range(state, &item.rel, Some(entry.name.clone()), first, last, false);
        Ok(true)
    });

    if state.cancelled() {
        return Ok(());
    }
    match result {
        Ok(()) => {}
        Err(sevenz_rust::Error::Io(io, _)) if io.kind() == std::io::ErrorKind::Interrupted => {
            return Ok(());
        }
        Err(_) => {
            // 损坏 / 加密：已读 entry 保留，其余按不可用补齐并上报容器错误项。
            for entry in entries.iter().skip(seen) {
                push_range(state, &item.rel, Some(entry.name.clone()), None, None, false);
            }
            let (first, last) = union.unwrap_or((None, None));
            push_range(state, &item.rel, None, first, last, true);
            return item_error(state, item, unsupported("SevenZ"));
        }
    }
    let (first, last) = union.unwrap_or((None, None));
    push_range(state, &item.rel, None, first, last, true);
    Ok(())
}

fn scan_targz(state: &DirScanState, item: &FileItem) -> CoreResult<()> {
    push_file(state, item, &FileClass::TarGz, Vec::new());
    let mut tar = match compress::TarEntries::open(&item.abs) {
        Ok(value) => value,
        Err(e) if e.code == CLOSED => return Err(e),
        Err(e) => return item_error(state, item, e),
    };
    let mut union: Option<(Option<String>, Option<String>)> = None;
    let result = tar.for_each(|name, _size, data| {
        let (first, last) = scan::probe_stream(data, &|| state.cancelled());
        if state.cancelled() {
            // 取消贯穿：不再上报，终态由 worker 统一给出。
            return false;
        }
        union = union_range(union.take(), &first, &last);
        push_range(state, &item.rel, Some(name.to_string()), first, last, false);
        true
    });
    if state.cancelled() {
        return Ok(());
    }
    match result {
        Ok(()) => {
            let (first, last) = union.unwrap_or((None, None));
            push_range(state, &item.rel, None, first, last, true);
            Ok(())
        }
        Err(e) if e.code == CLOSED => Ok(()),
        Err(e) => {
            // 容器损坏：已上报 entry 保留，聚合按已得范围收口，并补容器错误项。
            let (first, last) = union.unwrap_or((None, None));
            push_range(state, &item.rel, None, first, last, true);
            item_error(state, item, e)
        }
    }
}

/// 聚合范围并集：首取最小、末取最大；空集保持不可用。
fn union_range(
    current: Option<(Option<String>, Option<String>)>,
    first: &Option<String>,
    last: &Option<String>,
) -> Option<(Option<String>, Option<String>)> {
    let merge = |a: &Option<String>, b: &Option<String>, keep_min: bool| match (a, b) {
        (Some(x), Some(y)) => {
            let take_y = if keep_min { y < x } else { y > x };
            Some(if take_y { y.clone() } else { x.clone() })
        }
        (Some(x), None) => Some(x.clone()),
        (None, Some(y)) => Some(y.clone()),
        (None, None) => None,
    };
    match current {
        None => Some((first.clone(), last.clone())),
        Some((f, l)) => Some((merge(&f, first, true), merge(&l, last, false))),
    }
}

fn cancelled_through() -> sevenz_rust::Error {
    sevenz_rust::Error::Io(
        std::io::Error::new(std::io::ErrorKind::Interrupted, "cancelled"),
        "cancelled".into(),
    )
}

#[cfg(test)]
#[path = "dir_scan_tests.rs"]
mod tests;
