//! 查询结果集导出：受理即返、异步写盘、进度/警示/取消与原子替换。

use std::collections::VecDeque;
use std::fs::{self, File, OpenOptions};
use std::io::{self, BufWriter, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

use serde_json::{json, Value};

use crate::encoding::Encoding;
use crate::error::{io_error, CoreError, CoreResult, INTERNAL};
use crate::identity::read_exact_at;
use crate::query::QueryHandle;
use crate::result::ResultSet;
use crate::sidecar::Payload;

const CHUNK_BYTES: u64 = 8 * 1024 * 1024;
const PROGRESS_INTERVAL: Duration = Duration::from_millis(200);
const WARNING_THRESHOLD: u64 = 1 << 30;
const WRITE_BUFFER_BYTES: usize = 1 << 20;

#[derive(Debug)]
enum ExportEvent {
    Progress {
        written_rows: u64,
        total_rows: u64,
    },
    Warning {
        bytes: u64,
        threshold_bytes: u64,
    },
    Done {
        rows: u64,
        bytes: u64,
    },
    Cancelled {
        written_rows: u64,
    },
    Error(CoreError),
}

impl ExportEvent {
    fn to_json(&self) -> Value {
        match self {
            ExportEvent::Progress {
                written_rows,
                total_rows,
            } => json!({
                "type": "progress",
                "writtenRows": written_rows,
                "totalRows": total_rows,
            }),
            ExportEvent::Warning {
                bytes,
                threshold_bytes,
            } => json!({
                "type": "warning",
                "kind": "sizeThreshold",
                "params": { "bytes": bytes, "thresholdBytes": threshold_bytes },
            }),
            ExportEvent::Done { rows, bytes } => json!({
                "type": "done",
                "rows": rows,
                "bytes": bytes,
            }),
            ExportEvent::Cancelled { written_rows } => json!({
                "type": "cancelled",
                "writtenRows": written_rows,
            }),
            ExportEvent::Error(e) => json!({
                "type": "error",
                "code": e.code,
                "params": e.params,
            }),
        }
    }

    fn is_terminal(&self) -> bool {
        matches!(
            self,
            ExportEvent::Done { .. } | ExportEvent::Cancelled { .. } | ExportEvent::Error(_)
        )
    }
}

#[derive(Debug, Default)]
struct ExportEventQueue {
    inner: Mutex<VecDeque<ExportEvent>>,
    terminal: AtomicBool,
}

impl ExportEventQueue {
    fn lock(&self) -> MutexGuard<'_, VecDeque<ExportEvent>> {
        self.inner
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
    }

    /// 终态之后的事件一律丢弃，保证终态恰为最后一条。
    fn push(&self, event: ExportEvent) {
        let mut queue = self.lock();
        if self.terminal.load(Ordering::SeqCst) {
            return;
        }
        if event.is_terminal() {
            self.terminal.store(true, Ordering::SeqCst);
        }
        queue.push_back(event);
    }

    fn drain_json(&self) -> Value {
        let drained: Vec<ExportEvent> = {
            let mut queue = self.lock();
            queue.drain(..).collect()
        };
        Value::Array(drained.iter().map(ExportEvent::to_json).collect())
    }
}

/// 导出作业句柄：释放即取消并等待工作线程结束（`Drop`）。
pub struct ExportJob {
    events: Arc<ExportEventQueue>,
    cancel: Arc<AtomicBool>,
    worker: Option<JoinHandle<()>>,
}

impl ExportJob {
    /// 取走全部待处理事件（JSON 数组）；无事件返回空数组。
    pub fn poll_events(&self) -> Value {
        self.events.drain_json()
    }

    /// 取消为异步：置位即返回，工作线程在下一个检查点停止。
    pub fn cancel(&self) {
        self.cancel.store(true, Ordering::SeqCst);
    }
}

impl Drop for ExportJob {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::SeqCst);
        if let Some(worker) = self.worker.take() {
            let _ = worker.join();
        }
    }
}

/// 在查询句柄上发起导出；校验与线程启动均在调用线程同步完成。
pub fn begin(query: &QueryHandle, path: &str, overwrite: bool) -> CoreResult<ExportJob> {
    let (payload, file, display, result, encoding) = query.export_snapshot();
    begin_with_snapshot(
        payload,
        file,
        display,
        result,
        path,
        overwrite,
        WARNING_THRESHOLD,
        encoding,
    )
}

#[allow(clippy::too_many_arguments)]
pub(crate) fn begin_with_snapshot(
    payload: Arc<Payload>,
    file: Arc<File>,
    display: String,
    result: Arc<ResultSet>,
    path: &str,
    overwrite: bool,
    warning_threshold: u64,
    encoding: Encoding,
) -> CoreResult<ExportJob> {
    let target = validate_target(path, overwrite, &file, &display)?;
    let events = Arc::new(ExportEventQueue::default());
    let cancel = Arc::new(AtomicBool::new(false));
    let worker_events = Arc::clone(&events);
    let worker_cancel = Arc::clone(&cancel);
    let target_display = target.to_string_lossy().into_owned();
    let worker = thread::Builder::new()
        .name("logcore-export".into())
        .spawn(move || {
            let outcome = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                run_export(
                    &payload,
                    &file,
                    &display,
                    &result,
                    &target,
                    overwrite,
                    &worker_events,
                    &worker_cancel,
                    warning_threshold,
                    encoding,
                )
            }));
            let terminal = match outcome {
                Ok(terminal) => terminal,
                Err(_) => Terminal::Failed(CoreError::new(INTERNAL)),
            };
            let _ = target_display;
            worker_events.push(terminal.into_event());
        })
        .map_err(|e| io_error(path.to_string(), &e))?;
    Ok(ExportJob {
        events,
        cancel,
        worker: Some(worker),
    })
}

enum Terminal {
    Done { rows: u64, bytes: u64 },
    Cancelled { written_rows: u64 },
    Failed(CoreError),
}

impl Terminal {
    fn into_event(self) -> ExportEvent {
        match self {
            Terminal::Done { rows, bytes } => ExportEvent::Done { rows, bytes },
            Terminal::Cancelled { written_rows } => ExportEvent::Cancelled { written_rows },
            Terminal::Failed(error) => ExportEvent::Error(error),
        }
    }
}

#[allow(clippy::too_many_arguments)]
fn run_export(
    payload: &Payload,
    file: &File,
    display: &str,
    result: &ResultSet,
    target: &Path,
    overwrite: bool,
    events: &ExportEventQueue,
    cancel: &AtomicBool,
    warning_threshold: u64,
    encoding: Encoding,
) -> Terminal {
    #[cfg(any(test, feature = "test-support"))]
    test_hook_start();
    #[cfg(any(test, feature = "test-support"))]
    test_hook_panic();

    let target_display = target.to_string_lossy().into_owned();
    let total_rows = result.len() as u64;
    events.push(ExportEvent::Progress {
        written_rows: 0,
        total_rows,
    });
    if cancel.load(Ordering::SeqCst) {
        return Terminal::Cancelled { written_rows: 0 };
    }

    let (temp_path, temp_file) = match create_temp(target) {
        Ok(created) => created,
        Err(e) => return Terminal::Failed(io_error(target_display, &e)),
    };
    let mut guard = TempGuard {
        path: temp_path.clone(),
        committed: false,
    };
    let mut writer = BufWriter::with_capacity(WRITE_BUFFER_BYTES, temp_file);

    let mut written_rows = 0u64;
    let mut written_bytes = 0u64;
    let mut warned = false;
    let mut last_progress = Instant::now();
    let mut buffer: Vec<u8> = Vec::new();
    let mut ord = 0usize;

    while ord < result.len() {
        if cancel.load(Ordering::SeqCst) {
            return Terminal::Cancelled { written_rows };
        }

        let first = result.doc_row(ord) as usize;
        let first_off = payload.offs[first].max(0) as u64;
        let mut end = ord + 1;
        while end < result.len() {
            let doc = result.doc_row(end) as usize;
            let record_end = payload.offs[doc].max(0) as u64 + payload.lens[doc].max(0) as u64;
            if record_end.saturating_sub(first_off) > CHUNK_BYTES {
                break;
            }
            end += 1;
        }
        let last = result.doc_row(end - 1) as usize;
        let span_end = payload.offs[last].max(0) as u64 + payload.lens[last].max(0) as u64;
        let span_len = span_end.saturating_sub(first_off) as usize;
        buffer.resize(span_len, 0);
        if span_len > 0 {
            if let Err(e) = read_exact_at(file, &mut buffer, first_off) {
                return Terminal::Failed(io_error(display.to_string(), &e));
            }
        }

        for k in ord..end {
            let doc = result.doc_row(k) as usize;
            let start = (payload.offs[doc].max(0) as u64).saturating_sub(first_off) as usize;
            let len = payload.lens[doc].max(0) as usize;
            // 记录原文按源编码归一：`Utf8` 写源字节区间，`Gbk` 写归一 UTF-8。
            let text = encoding.normalize(&buffer[start..start + len]);
            if let Err(e) = writer.write_all(&text) {
                return Terminal::Failed(io_error(target_display.clone(), &e));
            }
            if let Err(e) = writer.write_all(b"\n") {
                return Terminal::Failed(io_error(target_display.clone(), &e));
            }
            written_rows += 1;
            written_bytes += text.len() as u64 + 1;
            if !warned && written_bytes > warning_threshold {
                events.push(ExportEvent::Warning {
                    bytes: written_bytes,
                    threshold_bytes: warning_threshold,
                });
                warned = true;
            }
        }

        ord = end;
        if last_progress.elapsed() >= PROGRESS_INTERVAL {
            events.push(ExportEvent::Progress {
                written_rows,
                total_rows,
            });
            last_progress = Instant::now();
        }
        #[cfg(any(test, feature = "test-support"))]
        test_hook_chunk_delay();
    }

    events.push(ExportEvent::Progress {
        written_rows,
        total_rows,
    });
    if let Err(e) = writer.flush() {
        return Terminal::Failed(io_error(target_display.clone(), &e));
    }
    if let Err(e) = writer.get_ref().sync_all() {
        return Terminal::Failed(io_error(target_display.clone(), &e));
    }
    drop(writer);

    if cancel.load(Ordering::SeqCst) {
        return Terminal::Cancelled { written_rows };
    }

    if !overwrite {
        match fs::symlink_metadata(target) {
            Ok(_) => {
                let exists = io::Error::new(io::ErrorKind::AlreadyExists, "target exists");
                return Terminal::Failed(io_error(target_display, &exists));
            }
            Err(e) if e.kind() == io::ErrorKind::NotFound => {}
            Err(e) => return Terminal::Failed(io_error(target_display, &e)),
        }
    }

    if let Err(e) = fs::rename(&guard.path, target) {
        return Terminal::Failed(io_error(target_display, &e));
    }
    guard.committed = true;
    Terminal::Done {
        rows: written_rows,
        bytes: written_bytes,
    }
}

struct TempGuard {
    path: PathBuf,
    committed: bool,
}

impl Drop for TempGuard {
    fn drop(&mut self) {
        if !self.committed {
            let _ = fs::remove_file(&self.path);
        }
    }
}

static TEMP_COUNTER: AtomicU64 = AtomicU64::new(0);

fn create_temp(target: &Path) -> io::Result<(PathBuf, File)> {
    let parent = target.parent().unwrap_or_else(|| Path::new("."));
    for _ in 0..100 {
        let serial = TEMP_COUNTER.fetch_add(1, Ordering::Relaxed);
        let name = format!(
            ".logcore-export-{}-{}-{}.tmp",
            std::process::id(),
            serial,
            target
                .file_name()
                .map(|n| n.to_string_lossy().into_owned())
                .unwrap_or_default()
        );
        let candidate = parent.join(name);
        match OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&candidate)
        {
            Ok(file) => return Ok((candidate, file)),
            Err(e) if e.kind() == io::ErrorKind::AlreadyExists => continue,
            Err(e) => return Err(e),
        }
    }
    Err(io::Error::new(
        io::ErrorKind::AlreadyExists,
        "temp name exhausted",
    ))
}

fn validate_target(
    path: &str,
    overwrite: bool,
    source: &File,
    source_display: &str,
) -> CoreResult<PathBuf> {
    let target = Path::new(path);
    if path.is_empty()
        || !target.is_absolute()
        || target.file_name().is_none()
    {
        return Err(CoreError::invalid_arg("path"));
    }
    let parent = target.parent().ok_or_else(|| CoreError::invalid_arg("path"))?;
    if !parent.is_dir() {
        return Err(CoreError::invalid_arg("path"));
    }

    match fs::symlink_metadata(target) {
        Ok(metadata) => {
            if !metadata.file_type().is_file() {
                return Err(CoreError::invalid_arg("path"));
            }
            if !overwrite {
                return Err(CoreError::invalid_arg("path"));
            }
            if same_file(source, source_display, target) {
                return Err(CoreError::invalid_arg("path"));
            }
        }
        Err(e) if e.kind() == io::ErrorKind::NotFound => {}
        Err(e) => return Err(io_error(path.to_string(), &e)),
    }
    Ok(target.to_path_buf())
}

fn canonical_eq(source_display: &str, target: &Path) -> bool {
    matches!(
        (fs::canonicalize(target), fs::canonicalize(source_display)),
        (Ok(a), Ok(b)) if a == b
    )
}

#[cfg(windows)]
fn same_file(source: &File, source_display: &str, target: &Path) -> bool {
    use std::os::windows::io::AsRawHandle;
    use windows_sys::Win32::Storage::FileSystem::{
        GetFileInformationByHandle, BY_HANDLE_FILE_INFORMATION,
    };

    let Ok(target_file) = File::open(target) else {
        return canonical_eq(source_display, target);
    };
    let mut a: BY_HANDLE_FILE_INFORMATION = unsafe { std::mem::zeroed() };
    let mut b: BY_HANDLE_FILE_INFORMATION = unsafe { std::mem::zeroed() };
    let ok_a =
        unsafe { GetFileInformationByHandle(source.as_raw_handle() as _, &mut a) } != 0;
    let ok_b =
        unsafe { GetFileInformationByHandle(target_file.as_raw_handle() as _, &mut b) } != 0;
    if ok_a && ok_b {
        return a.dwVolumeSerialNumber == b.dwVolumeSerialNumber
            && a.nFileIndexHigh == b.nFileIndexHigh
            && a.nFileIndexLow == b.nFileIndexLow;
    }
    canonical_eq(source_display, target)
}

#[cfg(not(windows))]
fn same_file(source: &File, source_display: &str, target: &Path) -> bool {
    use std::os::unix::fs::MetadataExt;
    if let (Ok(a), Ok(b)) = (source.metadata(), fs::metadata(target)) {
        return a.dev() == b.dev() && a.ino() == b.ino();
    }
    canonical_eq(source_display, target)
}

#[cfg(any(test, feature = "test-support"))]
static TEST_CHUNK_DELAY_MS: AtomicU64 = AtomicU64::new(0);
#[cfg(any(test, feature = "test-support"))]
static TEST_PANIC: AtomicBool = AtomicBool::new(false);
#[cfg(any(test, feature = "test-support"))]
static TEST_START_GATED: AtomicBool = AtomicBool::new(false);

/// 测试注入点：仅供 core 单测与 `test-support` 依赖的跨 crate 用例使用。
#[cfg(any(test, feature = "test-support"))]
pub mod test_hooks {
    use super::{TEST_CHUNK_DELAY_MS, TEST_PANIC, TEST_START_GATED};
    use std::sync::atomic::Ordering;

    /// 每个数据块写完后停顿的毫秒数（0 = 不停顿）。
    pub fn set_chunk_delay(millis: u64) {
        TEST_CHUNK_DELAY_MS.store(millis, Ordering::SeqCst);
    }

    /// 工作线程启动后是否停在入口等待放行。
    pub fn set_start_gated(gated: bool) {
        TEST_START_GATED.store(gated, Ordering::SeqCst);
    }

    /// 下一次导出在工作线程入口 panic 一次。
    pub fn set_panic_once() {
        TEST_PANIC.store(true, Ordering::SeqCst);
    }

    /// 复位全部注入点。
    pub fn reset() {
        TEST_CHUNK_DELAY_MS.store(0, Ordering::SeqCst);
        TEST_PANIC.store(false, Ordering::SeqCst);
        TEST_START_GATED.store(false, Ordering::SeqCst);
    }
}

#[cfg(any(test, feature = "test-support"))]
fn test_hook_start() {
    while TEST_START_GATED.load(Ordering::SeqCst) {
        thread::sleep(Duration::from_millis(1));
    }
}

#[cfg(any(test, feature = "test-support"))]
fn test_hook_chunk_delay() {
    let millis = TEST_CHUNK_DELAY_MS.load(Ordering::SeqCst);
    if millis > 0 {
        thread::sleep(Duration::from_millis(millis));
    }
}

#[cfg(any(test, feature = "test-support"))]
fn test_hook_panic() {
    if TEST_PANIC.swap(false, Ordering::SeqCst) {
        panic!("test-injected export panic");
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::error::{INVALID_ARG, IO_ERROR};
    use crate::parse::parse_bytes;
    use crate::testutil::{temp_dir, wait_until};
    use serde_json::Value;

    struct Fixture {
        dir: PathBuf,
        source: PathBuf,
        payload: Arc<Payload>,
        file: Arc<File>,
        display: String,
        encoding: Encoding,
        result: Arc<ResultSet>,
    }

    impl Fixture {
        fn new(tag: &str, lines: &[&str]) -> Self {
            let dir = temp_dir(tag);
            let source = dir.join("source.log");
            let mut data = String::new();
            for line in lines {
                data.push_str(line);
                data.push('\n');
            }
            fs::write(&source, data).unwrap();
            let bytes = fs::read(&source).unwrap();
            let payload = Arc::new(parse_bytes(&bytes));
            let file = Arc::new(File::open(&source).unwrap());
            let display = source.to_string_lossy().into_owned();
            let result = Arc::new(ResultSet::identity(payload.row_count() as u32));
            Self {
                dir,
                source,
                payload,
                file,
                display,
                encoding: Encoding::Utf8,
                result,
            }
        }

        fn from_gbk(tag: &str, lines: &[&[u8]]) -> Self {
            let dir = temp_dir(tag);
            let source = dir.join("source.log");
            let mut data = Vec::new();
            let mut store = crate::segment::Store::with_encoding(Encoding::Gbk);
            let mut off = 0u64;
            for line in lines {
                data.extend_from_slice(line);
                data.push(b'\n');
                store.push_line(line, off);
                off += line.len() as u64 + 1;
            }
            fs::write(&source, &data).unwrap();
            let payload = Arc::new(store.into_payload());
            let file = Arc::new(File::open(&source).unwrap());
            let display = source.to_string_lossy().into_owned();
            let result = Arc::new(ResultSet::identity(payload.row_count() as u32));
            Self {
                dir,
                source,
                payload,
                file,
                display,
                encoding: Encoding::Gbk,
                result,
            }
        }

        fn with_rows(mut self, rows: Vec<u32>) -> Self {
            self.result = Arc::new(ResultSet::from_rows(
                rows,
                self.payload.row_count() as u32,
            ));
            self
        }

        fn target(&self, name: &str) -> PathBuf {
            self.dir.join(name)
        }

        fn begin(&self, target: &Path, overwrite: bool) -> CoreResult<ExportJob> {
            begin_with_snapshot(
                Arc::clone(&self.payload),
                Arc::clone(&self.file),
                self.display.clone(),
                Arc::clone(&self.result),
                &target.to_string_lossy(),
                overwrite,
                1 << 30,
                self.encoding,
            )
        }
    }

    impl Drop for Fixture {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.dir);
        }
    }

    struct Hooks;

    impl Drop for Hooks {
        fn drop(&mut self) {
            TEST_CHUNK_DELAY_MS.store(0, Ordering::SeqCst);
            TEST_PANIC.store(false, Ordering::SeqCst);
            TEST_START_GATED.store(false, Ordering::SeqCst);
        }
    }

    fn ten_lines() -> Vec<String> {
        (0..10)
            .map(|i| format!("11-14 12:00:{:02}.000  100  200 I Tag: line {i}", i))
            .collect()
    }

    fn as_refs(lines: &[String]) -> Vec<&str> {
        lines.iter().map(String::as_str).collect()
    }

    fn joined(lines: &[String]) -> String {
        lines.iter().map(|line| format!("{line}\n")).collect()
    }

    fn wait_events(job: &ExportJob) -> Vec<Value> {
        let deadline = Instant::now() + Duration::from_secs(10);
        let mut all: Vec<Value> = Vec::new();
        loop {
            for event in job
                .poll_events()
                .as_array()
                .cloned()
                .unwrap_or_default()
            {
                all.push(event);
            }
            if all.iter().any(|event| {
                matches!(
                    event["type"].as_str(),
                    Some("done") | Some("cancelled") | Some("error")
                )
            }) {
                return all;
            }
            assert!(Instant::now() < deadline, "等待终态超时：{all:?}");
            thread::sleep(Duration::from_millis(2));
        }
    }

    fn terminal(events: &[Value]) -> &Value {
        events.last().expect("缺少事件")
    }

    fn no_temp_files(dir: &Path) -> bool {
        fs::read_dir(dir)
            .unwrap()
            .filter_map(|entry| entry.ok())
            .all(|entry| !entry.file_name().to_string_lossy().starts_with(".logcore-export-"))
    }

    #[test]
    fn export_empty_result_creates_empty_file() {
        let f = Fixture::new("export-empty", &[]);
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        let events = wait_events(&job);
        let done = terminal(&events);
        assert_eq!(done["type"], "done");
        assert_eq!(done["rows"], 0);
        assert_eq!(done["bytes"], 0);
        assert_eq!(fs::read(&target).unwrap(), Vec::<u8>::new());
    }

    #[test]
    fn export_writes_rows_in_order() {
        let lines = ten_lines();
        let f = Fixture::new("export-order", &as_refs(&lines)).with_rows(vec![2, 5, 9]);
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "done");
        let expected = format!("{}\n{}\n{}\n", lines[2], lines[5], lines[9]);
        assert_eq!(fs::read_to_string(&target).unwrap(), expected);
    }

    #[test]
    fn export_content_matches_page_text() {
        let lines = ten_lines();
        let f = Fixture::new("export-page-text", &as_refs(&lines)).with_rows(vec![1, 4]);
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        wait_events(&job);
        let expected = format!("{}\n{}\n", lines[1], lines[4]);
        assert_eq!(fs::read_to_string(&target).unwrap(), expected);
    }

    // GBK 字面量：「标签」= B1 EA C7 A9，「日志」= C8 D5 D6 BE，「中文」= D6 D0 CE C4。
    fn gbk_lines() -> Vec<&'static [u8]> {
        vec![
            b"11-14 12:00:01.000  100  200 I \xb1\xea\xc7\xa9: \xc8\xd5\xd6\xbe",
            b"11-14 12:00:02.000  100  200 I \xb1\xea\xc7\xa9: \xd6\xd0\xce\xc4",
        ]
    }

    #[test]
    fn export_gbk_rows_written_as_utf8() {
        let lines = gbk_lines();
        let f = Fixture::from_gbk("export-gbk", &lines);
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "done");
        assert_eq!(
            fs::read_to_string(&target).unwrap(),
            "11-14 12:00:01.000  100  200 I 标签: 日志\n\
11-14 12:00:02.000  100  200 I 标签: 中文\n"
        );
    }

    #[test]
    fn export_matches_page_text_bytes() {
        let lines = gbk_lines();
        let f = Fixture::from_gbk("export-page-bytes", &lines);
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "done");
        let rows = f.result.len();
        let page = crate::page::read_page_bytes(
            &f.result,
            &f.payload,
            &f.file,
            &f.display,
            &crate::marks::Marks::new(),
            Encoding::Gbk,
            0,
            rows,
        )
        .unwrap();
        let text_bytes = u64::from_le_bytes(page[28..36].try_into().unwrap()) as usize;
        let blob = &page[page.len() - text_bytes..];
        let mut expected = Vec::new();
        for k in 0..rows {
            let at = crate::page::HEADER_BYTES + k * crate::page::ROW_RECORD_BYTES;
            let off = u64::from_le_bytes(page[at + 28..at + 36].try_into().unwrap()) as usize;
            let len = u32::from_le_bytes(page[at + 36..at + 40].try_into().unwrap()) as usize;
            expected.extend_from_slice(&blob[off..off + len]);
            expected.push(b'\n');
        }
        assert_eq!(fs::read(&target).unwrap(), expected, "导出与分页原文逐字节一致");
    }

    #[test]
    fn export_keeps_continuation_newlines() {
        let f = Fixture::new(
            "export-continuation",
            &[
                "11-14 12:00:01.000  100  200 I Tag: head",
                "  continued line",
                "11-14 12:00:02.000  100  200 I Tag: next",
            ],
        );
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        wait_events(&job);
        let content = fs::read(&target).unwrap();
        assert_eq!(content, fs::read(&f.source).unwrap(), "续行内部换行原样保留");
    }

    #[test]
    fn export_repeated_identical_bytes() {
        let lines = ten_lines();
        let f = Fixture::new("export-repeat", &as_refs(&lines)).with_rows(vec![0, 3, 7]);
        let one = f.target("one.log");
        let two = f.target("two.log");
        let job = f.begin(&one, false).unwrap();
        wait_events(&job);
        let job = f.begin(&two, false).unwrap();
        wait_events(&job);
        assert_eq!(fs::read(&one).unwrap(), fs::read(&two).unwrap());
    }

    #[test]
    fn export_rejects_relative_path() {
        let f = Fixture::new("export-relative", &[]);
        let err = f.begin(Path::new("out.log"), false).err().unwrap();
        assert_eq!(err.code, INVALID_ARG);
        assert_eq!(err.params["field"], "path");
    }

    #[test]
    fn export_rejects_missing_parent_dir() {
        let f = Fixture::new("export-missing-parent", &[]);
        let target = f.dir.join("missing").join("out.log");
        let err = f.begin(&target, false).err().unwrap();
        assert_eq!(err.code, INVALID_ARG);
        assert_eq!(err.params["field"], "path");
    }

    #[test]
    fn export_rejects_non_regular_target() {
        let f = Fixture::new("export-dir-target", &[]);
        let target = f.target("outdir");
        fs::create_dir(&target).unwrap();
        let err = f.begin(&target, true).err().unwrap();
        assert_eq!(err.code, INVALID_ARG);
        assert_eq!(err.params["field"], "path");
    }

    #[test]
    fn export_rejects_existing_without_overwrite() {
        let f = Fixture::new("export-no-overwrite", &[]);
        let target = f.target("out.log");
        fs::write(&target, b"old").unwrap();
        let err = f.begin(&target, false).err().unwrap();
        assert_eq!(err.code, INVALID_ARG);
        assert_eq!(fs::read(&target).unwrap(), b"old".to_vec());
    }

    #[test]
    fn export_overwrites_when_allowed() {
        let lines = ten_lines();
        let f = Fixture::new("export-overwrite", &as_refs(&lines)).with_rows(vec![0]);
        let target = f.target("out.log");
        fs::write(&target, b"old").unwrap();
        let job = f.begin(&target, true).unwrap();
        wait_events(&job);
        assert_eq!(fs::read_to_string(&target).unwrap(), format!("{}\n", lines[0]));
    }

    #[test]
    fn export_rejects_target_same_as_source() {
        let lines = ten_lines();
        let f = Fixture::new("export-same-source", &as_refs(&lines));
        let err = f.begin(&f.source, true).err().unwrap();
        assert_eq!(err.code, INVALID_ARG);
        assert_eq!(err.params["field"], "path");

        let link = f.target("hardlink.log");
        fs::hard_link(&f.source, &link).unwrap();
        let err = f.begin(&link, true).err().unwrap();
        assert_eq!(err.code, INVALID_ARG, "硬链接同文件");
        assert_eq!(err.params["field"], "path");
    }

    #[test]
    fn export_write_failure_no_partial_target() {
        let _hooks = Hooks;
        let lines = ten_lines();
        let f = Fixture::new("export-write-fail", &as_refs(&lines));
        let sub = f.target("sub");
        fs::create_dir(&sub).unwrap();
        let target = sub.join("out.log");
        TEST_START_GATED.store(true, Ordering::SeqCst);
        let job = f.begin(&target, false).unwrap();
        fs::remove_dir(&sub).unwrap();
        TEST_START_GATED.store(false, Ordering::SeqCst);
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "error");
        assert_eq!(terminal(&events)["code"], IO_ERROR);
        assert!(!target.exists());
        assert!(no_temp_files(&f.dir));
    }

    #[test]
    fn export_cancel_no_target_and_no_temp() {
        let _hooks = Hooks;
        TEST_CHUNK_DELAY_MS.store(50, Ordering::SeqCst);
        let lines = ten_lines();
        let f = Fixture::new("export-cancel-now", &as_refs(&lines));
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        job.cancel();
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "cancelled");
        assert!(!target.exists());
        assert!(no_temp_files(&f.dir));
    }

    #[test]
    fn export_overwrite_failure_keeps_original() {
        let lines = ten_lines();
        let f = Fixture::new("export-overwrite-fail", &as_refs(&lines));
        let target = f.target("out.log");
        fs::write(&target, b"old").unwrap();
        fs::OpenOptions::new()
            .write(true)
            .open(&f.source)
            .unwrap()
            .set_len(0)
            .unwrap();
        let job = f.begin(&target, true).unwrap();
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "error");
        assert_eq!(fs::read(&target).unwrap(), b"old".to_vec());
        assert!(no_temp_files(&f.dir));
    }

    #[test]
    fn export_progress_and_done_events() {
        let lines = ten_lines();
        let f = Fixture::new("export-progress", &as_refs(&lines)).with_rows(vec![0, 1]);
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        let events = wait_events(&job);
        assert!(events
            .iter()
            .any(|e| e["type"] == "progress" && e["writtenRows"] == 0 && e["totalRows"] == 2));
        let done = terminal(&events);
        assert_eq!(done["type"], "done");
        assert_eq!(done["rows"], 2);
        assert_eq!(done["bytes"], fs::metadata(&target).unwrap().len());
    }

    #[test]
    fn export_warning_emitted_once() {
        let lines = ten_lines();
        let f = Fixture::new("export-warning", &as_refs(&lines)).with_rows(vec![0, 1]);
        let target = f.target("out.log");
        let job = begin_with_snapshot(
            Arc::clone(&f.payload),
            Arc::clone(&f.file),
            f.display.clone(),
            Arc::clone(&f.result),
            &target.to_string_lossy(),
            false,
            1,
            Encoding::Utf8,
        )
        .unwrap();
        let events = wait_events(&job);
        let warnings: Vec<_> = events.iter().filter(|e| e["type"] == "warning").collect();
        assert_eq!(warnings.len(), 1);
        assert_eq!(warnings[0]["kind"], "sizeThreshold");
        assert_eq!(warnings[0]["params"]["thresholdBytes"], 1);
        assert_eq!(terminal(&events)["type"], "done");
    }

    #[test]
    fn export_terminal_is_last_event() {
        let lines = ten_lines();
        let f = Fixture::new("export-terminal-last", &as_refs(&lines)).with_rows(vec![0]);
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        let events = wait_events(&job);
        assert!(
            matches!(
                terminal(&events)["type"].as_str(),
                Some("done") | Some("cancelled") | Some("error")
            ),
            "终态必须是最后一条"
        );
        assert_eq!(job.poll_events(), json!([]));
    }

    #[test]
    fn export_read_failure_reports_io_error() {
        let lines = ten_lines();
        let f = Fixture::new("export-read-fail", &as_refs(&lines));
        fs::OpenOptions::new()
            .write(true)
            .open(&f.source)
            .unwrap()
            .set_len(0)
            .unwrap();
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        let events = wait_events(&job);
        let error = terminal(&events);
        assert_eq!(error["type"], "error");
        assert_eq!(error["code"], IO_ERROR);
        assert_eq!(error["params"]["path"], f.display.clone());
        assert!(!target.exists());
    }

    #[test]
    fn export_worker_panic_reports_internal() {
        let _hooks = Hooks;
        TEST_PANIC.store(true, Ordering::SeqCst);
        let lines = ten_lines();
        let f = Fixture::new("export-panic", &as_refs(&lines));
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "error");
        assert_eq!(terminal(&events)["code"], INTERNAL);
        assert!(!target.exists());
        assert!(no_temp_files(&f.dir));
    }

    #[test]
    fn export_cancel_midway_reports_cancelled() {
        let _hooks = Hooks;
        TEST_CHUNK_DELAY_MS.store(50, Ordering::SeqCst);
        let lines: Vec<String> = (0..40_000)
            .map(|i| format!("11-14 12:00:00.000  100  200 I Tag: line {i}"))
            .collect();
        let f = Fixture::new("export-cancel-mid", &as_refs(&lines));
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        thread::sleep(Duration::from_millis(10));
        job.cancel();
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "cancelled");
        assert!(!target.exists());
        assert!(no_temp_files(&f.dir));
    }

    #[test]
    fn export_two_concurrent_independent() {
        let lines = ten_lines();
        let f = Fixture::new("export-two", &as_refs(&lines)).with_rows(vec![0, 1]);
        let a = f.target("a.log");
        let b = f.target("b.log");
        let job_a = f.begin(&a, false).unwrap();
        let job_b = f.begin(&b, false).unwrap();
        wait_events(&job_a);
        wait_events(&job_b);
        assert_eq!(fs::read(&a).unwrap(), fs::read(&b).unwrap());
    }

    #[test]
    fn export_cancel_after_done_is_noop() {
        let lines = ten_lines();
        let f = Fixture::new("export-cancel-done", &as_refs(&lines)).with_rows(vec![0]);
        let target = f.target("out.log");
        let job = f.begin(&target, false).unwrap();
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "done");
        job.cancel();
        assert_eq!(job.poll_events(), json!([]));
        assert_eq!(
            fs::read_to_string(&target).unwrap(),
            format!("{}\n", lines[0])
        );
    }

    #[test]
    fn export_does_not_block_paging_or_marks() {
        use crate::query;
        use crate::state::State;
        use crate::testutil::{file_request, unique_pipe};

        let dir = temp_dir("export-nonblock");
        let lines = ten_lines();
        let path = crate::testutil::text_file(&dir, "s.log", &as_refs(&lines));
        let req = file_request(
            &path,
            &dir,
            &dir,
            &unique_pipe("export-nonblock"),
            "",
            &[],
            500,
            "Auto",
        );
        let source = crate::source::SourceHandle::plan(&req).unwrap();
        source.commit().unwrap();
        assert!(wait_until(|| source.state() == State::Loaded));
        let query = query::open(&source, "{}").unwrap();
        let target = dir.join("out.log");
        let job = query.export(&target.to_string_lossy(), false).unwrap();
        assert!(query.page(0, 2).is_ok(), "导出期间分页可用");
        source.mark(0).unwrap();
        wait_events(&job);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn export_allows_begin_after_source_close() {
        use crate::query;
        use crate::state::State;
        use crate::testutil::{file_request, unique_pipe};

        let dir = temp_dir("export-after-close");
        let lines = ten_lines();
        let path = crate::testutil::text_file(&dir, "s.log", &as_refs(&lines));
        let req = file_request(
            &path,
            &dir,
            &dir,
            &unique_pipe("export-after-close"),
            "",
            &[],
            500,
            "Auto",
        );
        let source = crate::source::SourceHandle::plan(&req).unwrap();
        source.commit().unwrap();
        assert!(wait_until(|| source.state() == State::Loaded));
        let query = query::open(&source, "{}").unwrap();
        source.close().unwrap();
        let target = dir.join("out.log");
        let job = query.export(&target.to_string_lossy(), false).unwrap();
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "done");
        assert_eq!(fs::read_to_string(&target).unwrap(), joined(&lines));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn export_survives_source_close() {
        use crate::query;
        use crate::state::State;
        use crate::testutil::{file_request, unique_pipe};

        let dir = temp_dir("export-survive-close");
        let lines = ten_lines();
        let path = crate::testutil::text_file(&dir, "s.log", &as_refs(&lines));
        let req = file_request(
            &path,
            &dir,
            &dir,
            &unique_pipe("export-survive-close"),
            "",
            &[],
            500,
            "Auto",
        );
        let source = crate::source::SourceHandle::plan(&req).unwrap();
        source.commit().unwrap();
        assert!(wait_until(|| source.state() == State::Loaded));
        let query = query::open(&source, "{}").unwrap();
        let target = dir.join("out.log");
        let job = query.export(&target.to_string_lossy(), false).unwrap();
        source.close().unwrap();
        drop(query);
        let events = wait_events(&job);
        assert_eq!(terminal(&events)["type"], "done");
        assert_eq!(fs::read_to_string(&target).unwrap(), joined(&lines));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn export_snapshot_ignores_later_marks() {
        use crate::query;
        use crate::state::State;
        use crate::testutil::{file_request, unique_pipe};

        let dir = temp_dir("export-marks");
        let lines = ten_lines();
        let path = crate::testutil::text_file(&dir, "s.log", &as_refs(&lines));
        let req = file_request(
            &path,
            &dir,
            &dir,
            &unique_pipe("export-marks"),
            "",
            &[],
            500,
            "Auto",
        );
        let source = crate::source::SourceHandle::plan(&req).unwrap();
        source.commit().unwrap();
        assert!(wait_until(|| source.state() == State::Loaded));
        let query = query::open(&source, "{}").unwrap();
        let target = dir.join("out.log");
        let job = query.export(&target.to_string_lossy(), false).unwrap();
        source.mark(0).unwrap();
        wait_events(&job);
        assert_eq!(
            fs::read_to_string(&target).unwrap(),
            joined(&lines),
            "标记变更不改变导出内容"
        );
        let _ = std::fs::remove_dir_all(&dir);
    }
}
