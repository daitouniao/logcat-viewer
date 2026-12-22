//! 容器 entry 列举与时间范围扫描任务（压缩 change D4）：轮询事件通道与句柄取消
//! 沿导出先例。目录列举型容器只报时间范围；流式列举型容器的清单与范围由同一
//! 任务渐进上报。扫描不写盘、不影响装载结果与缓存状态。
//!
//! 成本口径：deflate / lzma 均不可中途起流，entry 时间范围 = 该 entry 前向解压
//! 一遍（首块取首条时间戳，末条随流推进）。tar.gz / solid 7z 为一遍全包。

use std::collections::VecDeque;
use std::fs::File;
use std::io::Read;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::thread::JoinHandle;

use serde_json::{json, Value};

use crate::compress::{self, Kind};
use crate::error::{CoreError, CoreResult, CLOSED};
use crate::format::dlt::decode::DltDecoder;
use crate::parse;

/// 扫描事件：清单项（流式列举型）与时间范围（两类容器）。
#[derive(Clone, Debug)]
pub enum ScanEvent {
    /// 流式列举型：entry 清单项与其时间范围同时到达。
    Entry {
        name: String,
        size: u64,
        first: Option<String>,
        last: Option<String>,
    },
    /// 目录列举型：entry 已在 plan 清单中，仅补报时间范围。
    Range {
        name: String,
        first: Option<String>,
        last: Option<String>,
    },
    Done,
    Cancelled,
    Error(CoreError),
}

impl ScanEvent {
    pub fn to_json(&self) -> Value {
        match self {
            ScanEvent::Entry {
                name,
                size,
                first,
                last,
            } => json!({
                "type": "entry",
                "name": name,
                "size": size,
                "first": first.clone().map(Value::from).unwrap_or(Value::Null),
                "last": last.clone().map(Value::from).unwrap_or(Value::Null),
            }),
            ScanEvent::Range { name, first, last } => json!({
                "type": "range",
                "name": name,
                "first": first.clone().map(Value::from).unwrap_or(Value::Null),
                "last": last.clone().map(Value::from).unwrap_or(Value::Null),
            }),
            ScanEvent::Done => json!({ "type": "done" }),
            ScanEvent::Cancelled => json!({ "type": "cancelled" }),
            ScanEvent::Error(e) => json!({ "type": "error", "code": e.code, "params": e.params }),
        }
    }

    fn is_terminal(&self) -> bool {
        matches!(
            self,
            ScanEvent::Done | ScanEvent::Cancelled | ScanEvent::Error(_)
        )
    }
}

impl QueuedEvent for ScanEvent {
    fn to_json(&self) -> Value {
        ScanEvent::to_json(self)
    }

    fn is_terminal(&self) -> bool {
        ScanEvent::is_terminal(self)
    }
}

/// 轮询事件队列的元素契约（容器扫描与目录扫描共用）。
pub(crate) trait QueuedEvent {
    fn to_json(&self) -> Value;
    fn is_terminal(&self) -> bool;
}

/// 轮询事件队列：终态之后的事件一律丢弃，保证终态恰为最后一条。
pub(crate) struct EventQueue<E> {
    inner: Mutex<VecDeque<E>>,
    terminal: AtomicBool,
}

impl<E> Default for EventQueue<E> {
    fn default() -> Self {
        Self {
            inner: Mutex::new(VecDeque::new()),
            terminal: AtomicBool::new(false),
        }
    }
}

impl<E: QueuedEvent> EventQueue<E> {
    fn lock(&self) -> MutexGuard<'_, VecDeque<E>> {
        self.inner.lock().unwrap_or_else(PoisonError::into_inner)
    }

    pub(crate) fn push(&self, event: E) {
        let mut queue = self.lock();
        if self.terminal.load(Ordering::SeqCst) {
            return;
        }
        if event.is_terminal() {
            self.terminal.store(true, Ordering::SeqCst);
        }
        queue.push_back(event);
    }

    pub(crate) fn drain_json(&self) -> Value {
        let drained: Vec<E> = self.lock().drain(..).collect();
        Value::Array(drained.iter().map(QueuedEvent::to_json).collect())
    }
}

/// 扫描任务共享状态：commit 受理 / 句柄关闭由此置位取消，装载面不持有线程。
pub struct ScanJobState {
    events: EventQueue<ScanEvent>,
    cancel: AtomicBool,
}

impl ScanJobState {
    /// 取消为异步：置位即返回，扫描线程在下一个检查点停止。
    pub fn cancel(&self) {
        self.cancel.store(true, Ordering::SeqCst);
    }

    fn cancelled(&self) -> bool {
        self.cancel.load(Ordering::SeqCst)
    }
}

/// 扫描作业句柄（cabi 层持有）：释放即取消并等待扫描线程结束（`Drop`）。
pub struct ScanJob {
    state: Arc<ScanJobState>,
    worker: Option<JoinHandle<()>>,
}

impl ScanJobState {
    /// 取走全部待处理事件（JSON 数组）；无事件返回空数组。
    pub fn poll_events(&self) -> Value {
        self.events.drain_json()
    }
}

impl ScanJob {
    /// 共享状态句柄：装载面登记用于 commit 受理 / 句柄收尾时的自动取消。
    pub fn state_handle(&self) -> Arc<ScanJobState> {
        Arc::clone(&self.state)
    }

    /// 取走全部待处理事件（JSON 数组）；无事件返回空数组。
    pub fn poll_events(&self) -> Value {
        self.state.poll_events()
    }

    pub fn cancel(&self) {
        self.state.cancel();
    }
}

impl Drop for ScanJob {
    fn drop(&mut self) {
        self.state.cancel();
        if let Some(worker) = self.worker.take() {
            let _ = worker.join();
        }
    }
}

/// 在扫描线程内跑列举与时间范围提取；终态事件恰好一条。
fn run_scan(state: Arc<ScanJobState>, kind: Kind, path: PathBuf) {
    let outcome = scan_entries(&state, kind, &path);
    match outcome {
        Ok(()) => {
            if state.cancelled() {
                state.events.push(ScanEvent::Cancelled);
            } else {
                state.events.push(ScanEvent::Done);
            }
        }
        Err(e) if e.code == CLOSED => state.events.push(ScanEvent::Cancelled),
        Err(e) => state.events.push(ScanEvent::Error(e)),
    }
}

fn scan_entries(state: &Arc<ScanJobState>, kind: Kind, path: &Path) -> CoreResult<()> {
    match kind {
        Kind::Zip => scan_zip(state, path),
        Kind::SevenZ => scan_7z(state, path),
        Kind::TarGz => scan_targz(state, path),
        Kind::Gzip => {
            // 流式压缩源无 entry，扫描不适用（宿主不会发起）
            Err(CoreError::new(crate::error::INVALID_STATE))
        }
    }
}

fn scan_zip(state: &Arc<ScanJobState>, path: &Path) -> CoreResult<()> {
    let entries = compress::list_zip(path)?;
    for entry in entries {
        if state.cancelled() {
            return Ok(());
        }
        let (first, last) = scan_zip_entry(path, &entry.name, &|| state.cancelled());
        state.events.push(ScanEvent::Range {
            name: entry.name,
            first,
            last,
        });
    }
    Ok(())
}

/// 单个 zip entry 的时间范围：解压失败（加密 / 不支持方法 / 损坏）如实报不可用。
pub(crate) fn scan_zip_entry(
    path: &Path,
    name: &str,
    cancelled: &dyn Fn() -> bool,
) -> (Option<String>, Option<String>) {
    let mut scan = TimeScan::new();
    let result = zip_read_entry(path, name, &mut |chunk| {
        if cancelled() {
            return Err(CoreError::new(CLOSED));
        }
        scan.feed(chunk);
        Ok(())
    });
    match result {
        Ok(()) => {
            scan.finish();
            (scan.first_text(), scan.last_text())
        }
        Err(_) => (None, None),
    }
}

fn zip_read_entry(
    path: &Path,
    name: &str,
    sink: &mut dyn FnMut(&[u8]) -> CoreResult<()>,
) -> CoreResult<()> {
    let file = File::open(path).map_err(|_| format_unsupported("Zip"))?;
    let mut archive = zip::ZipArchive::new(file).map_err(|_| format_unsupported("Zip"))?;
    let mut entry = archive
        .by_name(name)
        .map_err(|_| CoreError::new(crate::error::ENTRY_NOT_FOUND).with("name", name_value(name)))?;
    let mut buf = vec![0u8; 128 * 1024];
    loop {
        let n = entry.read(&mut buf).map_err(|_| format_unsupported("Zip"))?;
        if n == 0 {
            break;
        }
        sink(&buf[..n])?;
    }
    Ok(())
}

fn format_unsupported(kind: &'static str) -> CoreError {
    CoreError::new(crate::error::UNSUPPORTED_FORMAT).with("format", Value::from(kind))
}

fn name_value(name: &str) -> Value {
    Value::from(name)
}

fn scan_7z(state: &Arc<ScanJobState>, path: &Path) -> CoreResult<()> {
    let mut sz = sevenz_rust::SevenZReader::open(path, sevenz_rust::Password::empty())
        .map_err(|_| format_unsupported("SevenZ"))?;
    let result = sz.for_each_entries(|entry, data| {
        if state.cancelled() {
            return Err(cancelled_through());
        }
        if entry.is_directory || !entry.has_stream {
            return Ok(true);
        }
        let (first, last) = scan_stream_judging(data, state);
        state.events.push(ScanEvent::Entry {
            name: entry.name.clone(),
            size: entry.size,
            first,
            last,
        });
        Ok(true)
    });
    result.map_err(|e| match e {
        sevenz_rust::Error::Io(io, _) if io.kind() == std::io::ErrorKind::Interrupted => {
            CoreError::new(CLOSED)
        }
        _ => format_unsupported("SevenZ"),
    })
}

fn scan_targz(state: &Arc<ScanJobState>, path: &Path) -> CoreResult<()> {
    let mut tar = compress::TarEntries::open(path)?;
    tar.for_each(|name, size, data| {
        if state.cancelled() {
            return false;
        }
        let (first, last) = scan_stream_judging(data, state);
        state.events.push(ScanEvent::Entry {
            name: name.to_string(),
            size,
            first,
            last,
        });
        true
    })
}

/// 解压流的逐块判定扫描：头部命中 DLT 魔数走解码行，否则按文本行取时间戳。
fn scan_stream_judging(
    data: &mut dyn Read,
    state: &Arc<ScanJobState>,
) -> (Option<String>, Option<String>) {
    probe_stream(data, &|| state.cancelled())
}

/// 流式时间探针（目录扫描复用）：头部命中 DLT 魔数走解码行，否则按文本行取
/// 首条与末条行首时间；取消检查点逐块执行，取消以 `CLOSED` 穿透。
pub(crate) fn probe_stream(
    data: &mut dyn Read,
    cancelled: &dyn Fn() -> bool,
) -> (Option<String>, Option<String>) {
    let mut head = [0u8; 4];
    let filled = read_prefix(data, &mut head);
    if filled == 0 {
        return (None, None);
    }
    let mut decoder = (filled == 4 && head == crate::format::DLT_MAGIC).then(DltDecoder::new);
    // 探针扫描不落诊断文件：一次性丢弃记录器（分桶不外泄）
    let mut throwaway = crate::format::dlt::decode::DiagRecorder::new(0);
    let mut scan = TimeScan::new();
    {
        let mut feed = |chunk: &[u8]| {
            if cancelled() {
                return Err(CoreError::new(CLOSED));
            }
            match &mut decoder {
                Some(d) => {
                    let mut lines = Vec::new();
                    d.feed(chunk, &mut lines, &mut throwaway);
                    let _ = d.take_tms(); // 探针只需行首时间，tm 旁路即取即弃
                    for line in lines.drain(..) {
                        scan.feed_line(line.as_bytes());
                    }
                }
                None => scan.feed(chunk),
            }
            Ok(())
        };
        feed(&head[..filled]).ok();
        let mut buf = vec![0u8; 128 * 1024];
        loop {
            match data.read(&mut buf) {
                Ok(0) | Err(_) => break,
                Ok(n) => {
                    if feed(&buf[..n]).is_err() {
                        break;
                    }
                }
            }
        }
        if let Some(d) = &mut decoder {
            let mut lines = Vec::new();
            d.finish(&mut lines, &mut throwaway);
            let _ = d.take_tms();
            for line in lines.drain(..) {
                scan.feed_line(line.as_bytes());
            }
        }
        scan.finish();
    }
    (scan.first_text(), scan.last_text())
}

fn read_prefix(data: &mut dyn Read, buf: &mut [u8]) -> usize {
    let mut filled = 0;
    while filled < buf.len() {
        match data.read(&mut buf[filled..]) {
            Ok(0) | Err(_) => break,
            Ok(n) => filled += n,
        }
    }
    filled
}

fn cancelled_through() -> sevenz_rust::Error {
    sevenz_rust::Error::Io(
        std::io::Error::new(std::io::ErrorKind::Interrupted, "cancelled"),
        "cancelled".into(),
    )
}

/// 逐行时间戳提取：首条与末条可解析行。行首时间戳复用 [`parse::time_fields`]。
struct TimeScan {
    carry: Vec<u8>,
    first: Option<(u8, u8, u8, u8, u8)>,
    last: Option<(u8, u8, u8, u8, u8)>,
}

impl TimeScan {
    fn new() -> Self {
        Self {
            carry: Vec::new(),
            first: None,
            last: None,
        }
    }

    fn feed(&mut self, chunk: &[u8]) {
        self.carry.extend_from_slice(chunk);
        self.consume_lines();
    }

    fn feed_line(&mut self, line: &[u8]) {
        if let Some(fields) = parse::time_fields(line) {
            if self.first.is_none() {
                self.first = Some(fields);
            }
            self.last = Some(fields);
        }
    }

    fn consume_lines(&mut self) {
        let mut search_from = 0;
        while let Some(pos) = self.carry[search_from..]
            .iter()
            .position(|&b| b == b'\n')
            .map(|p| search_from + p)
        {
            let end = {
                let mut end = pos;
                while end > 0 && self.carry[end - 1] == b'\r' {
                    end -= 1;
                }
                end
            };
            let line: Vec<u8> = self.carry[search_from..end].to_vec();
            self.feed_line(&line);
            search_from = pos + 1;
        }
        self.carry.drain(..search_from);
    }

    /// EOF 收尾：残余不带换行的末行参与判定。
    fn finish(&mut self) {
        if !self.carry.is_empty() {
            let mut line = std::mem::take(&mut self.carry);
            while line.last() == Some(&b'\r') {
                line.pop();
            }
            self.feed_line(&line);
        }
    }

    fn text(fields: &Option<(u8, u8, u8, u8, u8)>) -> Option<String> {
        let (m, d, h, mi, s) = match fields {
            Some(t) => *t,
            None => return None,
        };
        Some(format!("{m:02}-{d:02} {h:02}:{mi:02}:{s:02}"))
    }

    fn first_text(&self) -> Option<String> {
        Self::text(&self.first)
    }

    fn last_text(&self) -> Option<String> {
        Self::text(&self.last)
    }
}

/// 发起扫描任务：worker 线程同步启动，事件与取消经共享状态。
pub fn begin(kind: Kind, path: PathBuf) -> ScanJob {
    let state = Arc::new(ScanJobState {
        events: EventQueue::default(),
        cancel: AtomicBool::new(false),
    });
    let worker_state = Arc::clone(&state);
    let worker = std::thread::spawn(move || run_scan(worker_state, kind, path));
    ScanJob {
        state,
        worker: Some(worker),
    }
}
