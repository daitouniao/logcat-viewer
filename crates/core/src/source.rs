//! 源获取：plan / commit / feed / stop / close 与事件、进度。
//!
//! commit 受理即返（D24）：句柄先进入 `Committing` 并产出描述骨架，装载在内部线程
//! 继续，完成/失败经事件上报；采集源受理即进入 `Running`。关闭丢弃未消化队列并
//! 释放源资源，句柄保留至 `free_handle`（D12 / D13）。

use std::fs::{self, File};
use std::panic::{self, AssertUnwindSafe};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, AtomicU8, Ordering};
#[cfg(any(test, feature = "test-support"))]
use std::sync::atomic::AtomicUsize;
use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Arc, Condvar, Mutex, MutexGuard};
use std::thread::JoinHandle;
use std::time::{Duration, Instant, SystemTime};

use serde_json::{json, Value};

use crate::descriptor::{Descriptor, Format, LineNumbering, LoadMode, Route, WarningEntry};
use crate::encoding::{self, Encoding};
use crate::error::{
    io_error, CoreError, CoreResult, CLOSED, DIRECT_OPEN_FAILED, DLT_DECODE_FAILED,
    ENTRY_NOT_FOUND, ENTRY_NOT_SELECTED, FAILED, HANDLE_INVALID, INTERNAL, INVALID_STATE,
    IO_ERROR, NOT_FOUND, PANIC, PROXY_DISCONNECT, STOPPED, UNSUPPORTED_FORMAT,
};
use crate::events::{Event, EventQueue, Progress, Stage};
use crate::compress;
use crate::compress::Kind as CKind;
use crate::format;
use crate::format::dlt::decode::{
    DecodeStats, DiagRecorder, DltDecoder, FailReason, WIRE_DLT_RECORD_SKIPPED, WIRE_DLT_TRUNCATED,
};
use crate::identity::Identity;
use crate::locks;
use crate::marks::Marks;
use crate::marks_persist;
use crate::parse::Indexer;
use crate::page;
use crate::probe;
use crate::proxy::{self, ProxyLease};
use crate::request::{self, Kind, Mode, Request};
use crate::result::ResultSet;
use crate::route;
use crate::scan;
use crate::segment::{LineFeeder, LiveIndex, LiveMeta, LiveSnapshot, Segment, Store};
use crate::sidecar::{CacheStore, Header, Payload};
use crate::state::{self, Op, State};

pub const MAX_FEED_LINES: usize = 65536;

/// 本代文档行数上限：与 sidecar 行号、崩溃表行号的 i32 承载范围一致。
const MAX_ROWS: usize = i32::MAX as usize;

type Batch = Vec<Vec<u8>>;

/// 采集查询登记：空 / 初始化中（回填） / 活动三态；同一源至多一个活动查询。
#[derive(Default)]
pub(crate) struct LiveQueryRegistry {
    slot: Mutex<LiveQuerySlot>,
    next_token: AtomicU64,
}

#[derive(Default)]
enum LiveQuerySlot {
    #[default]
    Empty,
    Initializing(u64),
    Active(u64, Arc<crate::query::LiveQuery>),
}

impl LiveQueryRegistry {
    /// 占用空位并持有登记锁直到回填完成；初始化中或活动时返回 `BUSY`。
    fn begin(&self) -> CoreResult<(MutexGuard<'_, LiveQuerySlot>, u64)> {
        let mut slot = tolerant_lock(&self.slot);
        match &*slot {
            LiveQuerySlot::Empty => {
                let token = self.next_token.fetch_add(1, Ordering::SeqCst) + 1;
                *slot = LiveQuerySlot::Initializing(token);
                Ok((slot, token))
            }
            _ => Err(CoreError::new(crate::error::BUSY)),
        }
    }

    /// 消费者在冻结/发布下一批前取登记锁：回填期间阻塞等待。
    fn lock_publish(&self) -> MutexGuard<'_, LiveQuerySlot> {
        tolerant_lock(&self.slot)
    }

    /// 查询释放：清掉与 token 匹配的活动位。
    fn release(&self, token: u64) {
        let mut slot = tolerant_lock(&self.slot);
        if matches!(&*slot, LiveQuerySlot::Active(current, _) if *current == token) {
            *slot = LiveQuerySlot::Empty;
        }
    }

    #[cfg(any(test, feature = "test-support"))]
    fn is_empty(&self) -> bool {
        matches!(&*tolerant_lock(&self.slot), LiveQuerySlot::Empty)
    }
}

pub(crate) struct Shared {
    state: AtomicU8,
    progress: Progress,
    events: EventQueue,
    cancelled: AtomicBool,
    /// 仅由 `cancel()` 置位：区分「取消」与「close / drop 的正常收尾」。
    cancel_requested: AtomicBool,
    discard: AtomicBool,
    rows: AtomicU64,
    doc_size: AtomicU64,
    queued_rows: AtomicU64,
    consumer_done: Mutex<bool>,
    consumer_cv: Condvar,
    stop_done: Mutex<bool>,
    stop_outcome: Mutex<i32>,
    stop_cv: Condvar,
    /// 「入排空快照」与「消化批次计数」互斥，保证排空进度结束时 value == total。
    drain_sync: Mutex<()>,
    /// 终态汇口门锁：终态「事件发布 → 状态存储」与作废胜者判定互斥。
    terminal_gate: Mutex<()>,
    /// 段化列存的当前发布版本：装载按块追加，读侧取快照。
    live: LiveIndex,
    /// 正常排空后保留的已定稿索引器：仅 `promote` 取走结算为 `Payload`。
    settle: Mutex<Option<Indexer>>,
    live_query: LiveQueryRegistry,
    #[cfg(any(test, feature = "test-support"))]
    fail_writes: AtomicBool,
    #[cfg(any(test, feature = "test-support"))]
    slow_consume: AtomicBool,
    #[cfg(any(test, feature = "test-support"))]
    slow_parse: AtomicBool,
    #[cfg(any(test, feature = "test-support"))]
    loader_gate: Mutex<bool>,
    #[cfg(any(test, feature = "test-support"))]
    loader_cv: Condvar,
    /// 测试闸门：拦住装载线程在「装载成功」与「发布 Loaded」之间，用于复现取消竞态。
    #[cfg(any(test, feature = "test-support"))]
    finalize_gate: Mutex<bool>,
    #[cfg(any(test, feature = "test-support"))]
    finalize_cv: Condvar,
    #[cfg(any(test, feature = "test-support"))]
    finalize_waiting: AtomicBool,
    /// 测试闸门：拦在终态事件发布之后、终态状态存储之前。
    #[cfg(any(test, feature = "test-support"))]
    terminal_store_gate: Mutex<bool>,
    #[cfg(any(test, feature = "test-support"))]
    terminal_store_cv: Condvar,
    #[cfg(any(test, feature = "test-support"))]
    terminal_store_waiting: AtomicBool,
    #[cfg(any(test, feature = "test-support"))]
    chunk_first: AtomicUsize,
    #[cfg(any(test, feature = "test-support"))]
    chunk_steady: AtomicUsize,
    #[cfg(any(test, feature = "test-support"))]
    panic_in_loader: AtomicBool,
    #[cfg(any(test, feature = "test-support"))]
    panic_in_consume: AtomicBool,
    #[cfg(any(test, feature = "test-support"))]
    panic_in_pending_save: AtomicBool,
    #[cfg(any(test, feature = "test-support"))]
    panic_in_marks_writer: AtomicBool,
    #[cfg(any(test, feature = "test-support"))]
    backfill_gate: Mutex<bool>,
    #[cfg(any(test, feature = "test-support"))]
    backfill_cv: Condvar,
    #[cfg(any(test, feature = "test-support"))]
    consume_gate: Mutex<bool>,
    #[cfg(any(test, feature = "test-support"))]
    consume_cv: Condvar,
    #[cfg(any(test, feature = "test-support"))]
    publish_attempts: AtomicU64,
    #[cfg(any(test, feature = "test-support"))]
    backfill_started: AtomicU64,
    #[cfg(any(test, feature = "test-support"))]
    read_gate: Mutex<bool>,
    #[cfg(any(test, feature = "test-support"))]
    read_cv: Condvar,
    #[cfg(any(test, feature = "test-support"))]
    read_started: AtomicU64,
    /// 每句柄行数上限覆盖：仅测试用于以小值触发守卫（默认 `MAX_ROWS`）。
    #[cfg(any(test, feature = "test-support"))]
    row_limit: AtomicUsize,
}

impl Shared {
    fn new() -> Self {
        Self {
            state: AtomicU8::new(State::PlanReady as u8),
            progress: Progress::default(),
            events: EventQueue::default(),
            cancelled: AtomicBool::new(false),
            cancel_requested: AtomicBool::new(false),
            discard: AtomicBool::new(false),
            rows: AtomicU64::new(0),
            doc_size: AtomicU64::new(0),
            queued_rows: AtomicU64::new(0),
            consumer_done: Mutex::new(false),
            consumer_cv: Condvar::new(),
            stop_done: Mutex::new(false),
            stop_outcome: Mutex::new(crate::error::OK),
            stop_cv: Condvar::new(),
            drain_sync: Mutex::new(()),
            terminal_gate: Mutex::new(()),
            live: LiveIndex::new(),
            settle: Mutex::new(None),
            live_query: LiveQueryRegistry::default(),
            #[cfg(any(test, feature = "test-support"))]
            fail_writes: AtomicBool::new(false),
            #[cfg(any(test, feature = "test-support"))]
            slow_consume: AtomicBool::new(false),
            #[cfg(any(test, feature = "test-support"))]
            slow_parse: AtomicBool::new(false),
            #[cfg(any(test, feature = "test-support"))]
            loader_gate: Mutex::new(true),
            #[cfg(any(test, feature = "test-support"))]
            loader_cv: Condvar::new(),
            #[cfg(any(test, feature = "test-support"))]
            finalize_gate: Mutex::new(true),
            #[cfg(any(test, feature = "test-support"))]
            finalize_cv: Condvar::new(),
            #[cfg(any(test, feature = "test-support"))]
            finalize_waiting: AtomicBool::new(false),
            #[cfg(any(test, feature = "test-support"))]
            terminal_store_gate: Mutex::new(true),
            #[cfg(any(test, feature = "test-support"))]
            terminal_store_cv: Condvar::new(),
            #[cfg(any(test, feature = "test-support"))]
            terminal_store_waiting: AtomicBool::new(false),
            #[cfg(any(test, feature = "test-support"))]
            chunk_first: AtomicUsize::new(0),
            #[cfg(any(test, feature = "test-support"))]
            chunk_steady: AtomicUsize::new(0),
            #[cfg(any(test, feature = "test-support"))]
            panic_in_loader: AtomicBool::new(false),
            #[cfg(any(test, feature = "test-support"))]
            panic_in_consume: AtomicBool::new(false),
            #[cfg(any(test, feature = "test-support"))]
            panic_in_pending_save: AtomicBool::new(false),
            #[cfg(any(test, feature = "test-support"))]
            panic_in_marks_writer: AtomicBool::new(false),
            #[cfg(any(test, feature = "test-support"))]
            backfill_gate: Mutex::new(true),
            #[cfg(any(test, feature = "test-support"))]
            backfill_cv: Condvar::new(),
            #[cfg(any(test, feature = "test-support"))]
            consume_gate: Mutex::new(true),
            #[cfg(any(test, feature = "test-support"))]
            consume_cv: Condvar::new(),
            #[cfg(any(test, feature = "test-support"))]
            publish_attempts: AtomicU64::new(0),
            #[cfg(any(test, feature = "test-support"))]
            backfill_started: AtomicU64::new(0),
            #[cfg(any(test, feature = "test-support"))]
            read_gate: Mutex::new(true),
            #[cfg(any(test, feature = "test-support"))]
            read_cv: Condvar::new(),
            #[cfg(any(test, feature = "test-support"))]
            read_started: AtomicU64::new(0),
            #[cfg(any(test, feature = "test-support"))]
            row_limit: AtomicUsize::new(MAX_ROWS),
        }
    }

    pub(crate) fn state(&self) -> State {
        state_from(self.state.load(Ordering::SeqCst))
    }

    fn consumer_finished(&self) {
        let mut done = tolerant_lock(&self.consumer_done);
        *done = true;
        drop(done);
        self.consumer_cv.notify_all();
    }

    fn wait_consumer(&self) {
        let mut done = tolerant_lock(&self.consumer_done);
        while !*done {
            done = self
                .consumer_cv
                .wait(done)
                .unwrap_or_else(|e| e.into_inner());
        }
    }

    /// 首次 stop 的结果广播给排空期间的其他 stop 调用（D23 幂等等待同一结果）。
    fn publish_stop(&self, code: i32) {
        *tolerant_lock(&self.stop_outcome) = code;
        *tolerant_lock(&self.stop_done) = true;
        self.stop_cv.notify_all();
    }

    fn wait_stop(&self) -> CoreResult<()> {
        let mut done = tolerant_lock(&self.stop_done);
        while !*done {
            done = self.stop_cv.wait(done).unwrap_or_else(|e| e.into_inner());
        }
        drop(done);
        // 只认 OK：作废码等非成功结果原样传给等待者，不得吞成成功（D7）。
        match *tolerant_lock(&self.stop_outcome) {
            crate::error::OK => Ok(()),
            code => Err(CoreError::new(code)),
        }
    }

    /// 测试闸门：拦住装载线程进入首阶段，便于断言「commit 受理本身不发事件」。
    #[cfg(any(test, feature = "test-support"))]
    fn hold_loader(&self) {
        *self.loader_gate.lock().unwrap() = false;
    }

    #[cfg(any(test, feature = "test-support"))]
    fn release_loader(&self) {
        *self.loader_gate.lock().unwrap() = true;
        self.loader_cv.notify_all();
    }

    fn wait_loader_gate(&self) {
        #[cfg(any(test, feature = "test-support"))]
        {
            let mut open = self.loader_gate.lock().unwrap();
            while !*open && !self.cancelled.load(Ordering::SeqCst) {
                open = self.loader_cv.wait(open).unwrap();
            }
        }
    }

    /// 测试闸门：拦住装载线程在「装载成功」之后、发布 `Loaded` 之前。
    #[cfg(any(test, feature = "test-support"))]
    fn hold_finalize(&self) {
        *self.finalize_gate.lock().unwrap() = false;
    }

    fn wait_finalize_gate(&self) {
        #[cfg(any(test, feature = "test-support"))]
        {
            let mut open = self.finalize_gate.lock().unwrap();
            if !*open {
                self.finalize_waiting.store(true, Ordering::SeqCst);
                // 取消同样放行：定时唤醒轮询取消位，避免与 cancel 的 join 互等。
                while !*open && !self.cancel_requested.load(Ordering::SeqCst) {
                    let (guard, _) = self
                        .finalize_cv
                        .wait_timeout(open, std::time::Duration::from_millis(10))
                        .unwrap();
                    open = guard;
                }
                self.finalize_waiting.store(false, Ordering::SeqCst);
            }
        }
    }

    /// 测试闸门：拦住终态汇口在「终态事件发布」之后、「终态状态存储」之前。
    #[cfg(any(test, feature = "test-support"))]
    fn hold_terminal_store(&self) {
        *self.terminal_store_gate.lock().unwrap() = false;
    }

    #[cfg(any(test, feature = "test-support"))]
    fn release_terminal_store(&self) {
        *self.terminal_store_gate.lock().unwrap() = true;
        self.terminal_store_cv.notify_all();
    }

    fn wait_terminal_store_gate(&self) {
        #[cfg(any(test, feature = "test-support"))]
        {
            let mut open = self.terminal_store_gate.lock().unwrap();
            if !*open {
                self.terminal_store_waiting.store(true, Ordering::SeqCst);
                while !*open {
                    open = self.terminal_store_cv.wait(open).unwrap();
                }
                self.terminal_store_waiting.store(false, Ordering::SeqCst);
            }
        }
    }

    /// 终态汇口（D1/D2）：调用方须持 `terminal_gate`；先发布终态事件，再存终态状态。
    fn write_terminal_locked(&self, terminal: State, event: Event) {
        self.events.push(event);
        self.wait_terminal_store_gate();
        self.state.store(terminal as u8, Ordering::SeqCst);
    }

    #[cfg(any(test, feature = "test-support"))]
    fn set_fail_writes(&self, on: bool) {
        self.fail_writes.store(on, Ordering::SeqCst);
    }

    #[cfg(any(test, feature = "test-support"))]
    fn set_slow_consume(&self, on: bool) {
        self.slow_consume.store(on, Ordering::SeqCst);
    }

    #[cfg(any(test, feature = "test-support"))]
    fn set_slow_parse(&self, on: bool) {
        self.slow_parse.store(on, Ordering::SeqCst);
    }

    /// 测试钩子：强制首块 / 稳态块字节数；未设置时用默认值。
    #[cfg(any(test, feature = "test-support"))]
    fn set_chunk_sizes(&self, first: usize, steady: usize) {
        self.chunk_first.store(first, Ordering::SeqCst);
        self.chunk_steady.store(steady, Ordering::SeqCst);
    }

    #[cfg(any(test, feature = "test-support"))]
    fn chunk_override(&self) -> Option<(usize, usize)> {
        let first = self.chunk_first.load(Ordering::SeqCst);
        let steady = self.chunk_steady.load(Ordering::SeqCst);
        (first > 0 && steady > 0).then_some((first, steady))
    }

    /// 实际分块参数：测试可覆盖，否则用设计默认（首块 4 MiB、稳态 32 MiB）。
    fn chunk_sizes(&self) -> (usize, usize) {
        #[cfg(any(test, feature = "test-support"))]
        if let Some(sizes) = self.chunk_override() {
            return sizes;
        }
        (
            crate::segment::FIRST_CHUNK_BYTES,
            crate::segment::STEADY_CHUNK_BYTES,
        )
    }

    /// 本句柄的行数上限：测试可覆盖为小值以触发守卫，生产恒为本代上限。
    fn max_rows(&self) -> usize {
        #[cfg(any(test, feature = "test-support"))]
        {
            self.row_limit.load(Ordering::SeqCst)
        }
        #[cfg(not(any(test, feature = "test-support")))]
        {
            MAX_ROWS
        }
    }

    #[cfg(any(test, feature = "test-support"))]
    fn set_row_limit(&self, limit: usize) {
        self.row_limit.store(limit, Ordering::SeqCst);
    }

    pub(crate) fn release_live_query(&self, token: u64) {
        self.live_query.release(token);
    }

    #[cfg(any(test, feature = "test-support"))]
    fn hold_backfill(&self) {
        *self.backfill_gate.lock().unwrap() = false;
    }

    #[cfg(any(test, feature = "test-support"))]
    fn release_backfill(&self) {
        *self.backfill_gate.lock().unwrap() = true;
        self.backfill_cv.notify_all();
    }

    fn wait_backfill_gate(&self) {
        #[cfg(any(test, feature = "test-support"))]
        {
            let mut open = self.backfill_gate.lock().unwrap();
            while !*open {
                open = self.backfill_cv.wait(open).unwrap();
            }
        }
    }

    #[cfg(any(test, feature = "test-support"))]
    fn hold_consume(&self) {
        *self.consume_gate.lock().unwrap() = false;
    }

    #[cfg(any(test, feature = "test-support"))]
    fn release_consume(&self) {
        *self.consume_gate.lock().unwrap() = true;
        self.consume_cv.notify_all();
    }

    #[cfg(any(test, feature = "test-support"))]
    fn hold_read(&self) {
        *self.read_gate.lock().unwrap() = false;
    }

    #[cfg(any(test, feature = "test-support"))]
    fn release_read(&self) {
        *self.read_gate.lock().unwrap() = true;
        self.read_cv.notify_all();
    }

    pub(crate) fn wait_read_gate(&self) {
        #[cfg(any(test, feature = "test-support"))]
        {
            self.read_started.fetch_add(1, Ordering::SeqCst);
            let mut open = self.read_gate.lock().unwrap();
            while !*open {
                open = self.read_cv.wait(open).unwrap();
            }
        }
    }

    fn wait_consume_gate(&self) {
        #[cfg(any(test, feature = "test-support"))]
        {
            let mut open = self.consume_gate.lock().unwrap();
            while !*open {
                open = self.consume_cv.wait(open).unwrap();
            }
        }
    }

    #[cfg(any(test, feature = "test-support"))]
    fn publish_attempts(&self) -> u64 {
        self.publish_attempts.load(Ordering::SeqCst)
    }

    #[cfg(any(test, feature = "test-support"))]
    fn mark_backfill_started(&self) {
        self.backfill_started.fetch_add(1, Ordering::SeqCst);
    }

    #[cfg(any(test, feature = "test-support"))]
    fn backfill_started_count(&self) -> u64 {
        self.backfill_started.load(Ordering::SeqCst)
    }
}

/// 压缩源信息（压缩 change D2/D3）：plan 判定的形态、容器清单与 entry 选择。
#[derive(Clone)]
struct CompressedInfo {
    kind: CKind,
    /// 目录列举型容器的 plan 清单；流式列举型（tar.gz）为 `None`，随扫描任务上报。
    entries: Option<Vec<compress::EntryInfo>>,
    /// 选中 entry；gzip 流恒为 `None`。
    entry: Option<String>,
}

struct Inner {
    request: Request,
    route: Route,
    /// 格式轴（design D14）：plan 阶段定值；暂存副本判出 DLT 在装载开始时更新。
    format: Format,
    plan: Value,
    plan_identity: Option<Identity>,
    /// plan 阶段的编码判定；`None` 表示嗅探窗口不可读，装载开始时补定。
    plan_encoding: Option<Encoding>,
    /// 装载时定值的源编码（页/过滤/导出共用）；采集源恒 `Utf8`。
    encoding: Encoding,
    direct_error: Option<CoreError>,
    lease: Option<ProxyLease>,
    cache: Option<Arc<CacheStore>>,
    cache_hit: Option<Header>,
    /// 已登记在用的缓存条目所用编码（注销时须用同一键）。
    cache_marked: Option<Encoding>,
    descriptor: Option<Descriptor>,
    payload: Option<Arc<Payload>>,
    /// 装载时的只读源句柄：身份采集、整份读取与后续页读取共用，绑定原文件对象。
    source_file: Option<Arc<File>>,
    pending_save: Option<PendingSave>,
    spool_dir: Option<PathBuf>,
    spool_marker: Option<File>,
    capture_path: Option<PathBuf>,
    capture_marker: Option<File>,
    /// 本地解码产物（design D3/D5）：路径与锁标记，生命周期 = 源句柄。
    decode_artifact: Option<PathBuf>,
    decode_marker: Option<File>,
    /// 解压产物（压缩 change D2）：路径与锁标记，生命周期 = 源句柄。
    zsrc_artifact: Option<PathBuf>,
    zsrc_marker: Option<File>,
    /// 解码期收集的 DLT 相对时间戳旁路（design D3）：键 = 规范文本产物路径，
    /// gzip+DLT 直解跨函数传给通用文本装载；装载消费即取走，其余路径不触碰。
    pending_dlt_tms: Option<(String, Vec<Option<u32>>)>,
    /// 压缩源信息：`Route::Compressed` 与代理暂存判出压缩时 Some。
    compressed: Option<CompressedInfo>,
    /// 进行中的列举扫描任务：commit 受理 / 句柄收尾时取消（压缩 D4）。
    scan_job: Option<Arc<scan::ScanJobState>>,
    /// 扫描作业本体：`ScanJob` 释放即取消并 join，须存活至句柄收尾（压缩 D4）。
    scan_worker: Option<scan::ScanJob>,
    /// 采集文件写句柄：消费者写入与句柄定位读共用同一文件对象（D5）。
    capture_file: Option<Arc<File>>,
    sender: Option<Sender<Batch>>,
    consumer: Option<JoinHandle<()>>,
    loader: Option<JoinHandle<()>>,
    marks_writer: Option<Arc<MarksWriter>>,
    plan_valid: bool,
}

#[derive(Default)]
struct WriterSignal {
    lock: Mutex<()>,
    cv: Condvar,
    stop: AtomicBool,
    flush: AtomicBool,
}

struct MarksWriter {
    signal: Arc<WriterSignal>,
    #[cfg_attr(not(test), allow(dead_code))]
    warned: Arc<AtomicBool>,
    handle: Mutex<Option<JoinHandle<()>>>,
}

impl MarksWriter {
    fn notify(&self) {
        let _guard = tolerant_lock(&self.signal.lock);
        self.signal.cv.notify_all();
    }

    fn request_stop(&self, flush: bool) {
        self.signal.flush.store(flush, Ordering::SeqCst);
        let _guard = tolerant_lock(&self.signal.lock);
        self.signal.stop.store(true, Ordering::SeqCst);
        self.signal.cv.notify_all();
    }

    /// 取消 / 失败 / 释放：只阻止新写，已开始的原子写允许完成，不 join。
    fn stop_detached(&self) {
        self.request_stop(false);
        tolerant_lock(&self.handle).take();
    }

    /// 关闭：脏集合同步写一次后退出；此次失败不告警。
    fn stop_and_flush(&self) {
        self.request_stop(true);
        let handle = tolerant_lock(&self.handle).take();
        if let Some(join) = handle {
            let _ = join.join();
        }
    }
}

/// 装载完成后交后台线程的 sidecar 落盘任务（Done 事件先发，失败静默）。
struct PendingSave {
    store: Arc<CacheStore>,
    display: String,
    before: Identity,
    after: Identity,
    payload: Arc<Payload>,
    encoding: Encoding,
}

/// 一个活动源句柄。`shared` 供装载/消化线程与轮询路径共享；
/// `inner` 保护资源；`lifecycle` 串行化 commit / cancel / stop / close。
pub struct SourceHandle {
    shared: Arc<Shared>,
    inner: Arc<Mutex<Inner>>,
    lifecycle: Mutex<()>,
    /// 会话内标记集合：独立锁，与 `inner` 不嵌套；关闭后由查询继续持有冻结状态。
    marks: Arc<Marks>,
}

/// 压缩源 plan 判定（压缩 change D1）：形态分类 + 容器目录列举 / 内层判定。
/// plan 不写盘：判定样本全部来自内存中的解压首块。
fn plan_compressed(
    mut inner: Inner,
    req: &Request,
    open_path: &str,
    display: &str,
    sample: &[u8],
) -> CoreResult<Box<SourceHandle>> {
    let family = match compress::detect_family(sample) {
        Some(f) => f,
        None => return Err(reject_unsupported("Binary")),
    };
    let kind = match family {
        compress::Family::Zip => CKind::Zip,
        compress::Family::SevenZ => CKind::SevenZ,
        compress::Family::Gzip => {
            compress::classify_gzip(sample).ok_or_else(|| compress_unsupported("Gzip"))?
        }
    };
    let identity = Identity::capture(Path::new(open_path))
        .map_err(|e| direct_error(display, &e))?;
    let mut info = CompressedInfo {
        kind,
        entries: None,
        entry: req.entry.clone(),
    };
    let mut estimated = Value::Null;

    match kind {
        CKind::Gzip => {
            let inner_sample = gzip_inner_prefix(sample, req.options.probe_window_bytes)
                .ok_or_else(|| compress_unsupported("Gzip"))?;
            // 内层命中 DLT 魔数走本地解码（压缩 D1）
            if format::detect_format(&inner_sample) == Some(format::FormatDetect::Dlt) {
                inner.format = Format::Dlt;
            } else if !probe::sample_is_text(&inner_sample, req.options.probe_threshold) {
                return Err(reject_unsupported("Binary"));
            } else if format::looks_like_dlt_export(&inner_sample) {
                inner.format = Format::Dlt;
            }
            if inner.format == Format::Logcat {
                inner.plan_encoding = Some(match req.options.encoding {
                    Some(enc) => enc,
                    None => encoding::detect(&inner_sample, req.options.probe_threshold),
                });
                estimated = compress::estimate_gzip_size(Path::new(open_path))
                    .map(|v| Value::from(v))
                    .unwrap_or(Value::Null);
            }
        }
        CKind::Zip => {
            let entries = compress::list_zip(Path::new(open_path))?;
            if entries.len() == 1 && info.entry.is_none() {
                // 单 entry 容器免选择（压缩 D3）；显式传入的 entry 不覆盖（含错名，commit 校验拒收）
                info.entry = Some(entries[0].name.clone());
            }
            info.entries = Some(entries);
        }
        CKind::SevenZ => {
            let entries = compress::list_7z(Path::new(open_path))?;
            if entries.len() == 1 && info.entry.is_none() {
                info.entry = Some(entries[0].name.clone());
            }
            info.entries = Some(entries);
        }
        CKind::TarGz => {
            // 流式列举型：plan 不等待全量列举（压缩 D4）
        }
    }

    let entries_json = match &info.entries {
        Some(entries) => Value::Array(
            entries
                .iter()
                .map(|e| {
                    json!({
                        "name": e.name,
                        "size": e.size,
                        "encrypted": e.encrypted,
                        "supported": e.supported,
                    })
                })
                .collect(),
        ),
        None => Value::Null,
    };
    inner.compressed = Some(info);
    inner.route = Route::Compressed;
    inner.plan_identity = Some(identity);
    inner.plan = json!({
        "route": "Compressed",
        "format": inner.format.wire(),
        "estimatedSize": estimated,
        "compressed": {
            "kind": kind.wire(),
            "listing": match kind.listing() {
                compress::Listing::Directory => "Directory",
                compress::Listing::Stream => "Stream",
            },
            "entries": entries_json,
        },
    });
    Ok(Box::new(SourceHandle::new(inner)))
}

fn compress_unsupported(kind: &'static str) -> CoreError {
    CoreError::new(UNSUPPORTED_FORMAT).with("format", Value::from(kind))
}

/// 解压样本首块（上限 `cap` 字节）；中途损坏返回已解出部分（空内层返回空向量）。
fn gzip_inner_prefix(sample: &[u8], cap: usize) -> Option<Vec<u8>> {
    use std::io::Read as _;
    let mut decoder = flate2::read::MultiGzDecoder::new(sample);
    let mut out = Vec::new();
    let mut buf = vec![0u8; 8192];
    loop {
        if out.len() >= cap {
            break;
        }
        match decoder.read(&mut buf) {
            Ok(0) | Err(_) => break,
            Ok(n) => out.extend_from_slice(&buf[..n]),
        }
    }
    Some(out)
}

fn state_from(v: u8) -> State {
    match v {
        0 => State::PlanReady,
        1 => State::Committing,
        2 => State::Loaded,
        3 => State::Running,
        4 => State::Stopping,
        5 => State::Stopped,
        6 => State::Failed,
        8 => State::Poisoned,
        _ => State::Closed,
    }
}

fn enter_stage(shared: &Shared, stage: Stage, total: Option<u64>) {
    shared.progress.set_stage(stage, total);
    shared.events.push(Event::Stage {
        stage,
        value: 0,
        total,
    });
}

fn check_cancel(shared: &Shared) -> CoreResult<()> {
    if shared.cancelled.load(Ordering::SeqCst) {
        Err(CoreError::new(CLOSED))
    } else {
        Ok(())
    }
}

/// 中毒容忍取锁：作废与收尾路径不得因子线程持锁 panic 而二次 panic（D6）。
fn tolerant_lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(|e| e.into_inner())
}

fn lock_inner(inner: &Mutex<Inner>) -> MutexGuard<'_, Inner> {
    tolerant_lock(inner)
}

/// 终态汇口（D1/D2）：所有终态迁移统一先发布终态事件、再存终态状态，观察者一看到终态
/// 即可在紧接的轮询取走该事件。
fn emit_terminal(shared: &Shared, terminal: State, event: Event) {
    let _gate = tolerant_lock(&shared.terminal_gate);
    shared.write_terminal_locked(terminal, event);
}

/// 关键线程 panic 后转入「已作废」（D3 / D4）：仅从关键运行态判定（门锁内，胜者唯一），
/// 发布唯一 panic 终态事件；其余状态只吞掉，不作废、不发事件。
fn poison_if_active(shared: &Shared) -> bool {
    let _gate = tolerant_lock(&shared.terminal_gate);
    if !matches!(
        state_from(shared.state.load(Ordering::SeqCst)),
        State::Committing | State::Running | State::Stopping
    ) {
        return false;
    }
    shared.write_terminal_locked(State::Poisoned, Event::Error(CoreError::new(PANIC)));
    true
}

/// 线程 join 返回 `Err` 时的兜底（D5）：补一次幂等作废判定。
fn on_join_failure(shared: &Shared, joined: std::thread::Result<()>) {
    if joined.is_err() {
        poison_if_active(shared);
    }
}

impl SourceHandle {
    pub fn state(&self) -> State {
        state_from(self.shared.state.load(Ordering::SeqCst))
    }

    fn set_state(&self, state: State) {
        self.shared.state.store(state as u8, Ordering::SeqCst);
    }

    pub fn plan_json(&self) -> Value {
        self.inner.lock().unwrap().plan.clone()
    }

    /// 两段式第一段：只判定不装载。返回句柄，commit 复用本句柄。
    pub fn plan(request_json: &str) -> CoreResult<Box<SourceHandle>> {
        let req = request::parse(request_json)?;
        let mut inner = new_inner(req.clone());
        if req.kind == Kind::Device {
            inner.route = Route::DeviceStream;
            inner.plan_encoding = Some(Encoding::Utf8);
            inner.plan = json!({ "route": "DeviceStream", "estimatedSize": Value::Null });
            return Ok(Box::new(SourceHandle::new(inner)));
        }

        let display = req.path.clone().unwrap();
        let open_path = open_path_for(&display);

        match fs::metadata(&open_path) {
            Ok(_) => {}
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
                return Err(CoreError::new(NOT_FOUND).with("path", Value::from(display)))
            }
            Err(e) => inner.direct_error = Some(direct_error(&display, &e)),
        }

        let mut direct_ok = false;
        let mut looks_text = false;

        if req.mode != Mode::On {
            match File::open(&open_path) {
                Ok(mut f) => {
                    direct_ok = true;
                    match probe::read_window(&mut f, req.options.probe_window_bytes) {
                        Ok(sample) => {
                            // 压缩魔数先于 DLT 判定与嗅探（压缩 change D1 / 规范「不支持的格式拒绝」）
                            if compress::detect_family(&sample).is_some() {
                                return plan_compressed(inner, &req, &open_path, &display, &sample);
                            }
                            // 魔数先于嗅探与代理决策（design D14 / 规范「魔数判定与格式路由」）
                            if format::detect_format(&sample) == Some(format::FormatDetect::Dlt) {
                                let identity = Identity::capture(Path::new(&open_path))
                                    .map_err(|e| direct_error(&display, &e))?;
                                let size = identity.size;
                                inner.route = Route::LocalDecode;
                                inner.format = Format::Dlt;
                                inner.plan_identity = Some(identity);
                                inner.plan = json!({
                                    "route": "LocalDecode",
                                    "format": "Dlt",
                                    "estimatedSize": size,
                                });
                                return Ok(Box::new(SourceHandle::new(inner)));
                            }
                            if !probe::sample_is_text(&sample, req.options.probe_threshold) {
                                return Err(reject_unsupported("Binary"));
                            }
                            // DLT 导出行首形态匹配（design D15）：判文本后判出 Dlt，
                            // 路由仍为本地直读，受理骨架期列声明即为 DLT 列集
                            if format::looks_like_dlt_export(&sample) {
                                inner.format = Format::Dlt;
                            }
                            inner.plan_encoding = Some(match req.options.encoding {
                                Some(enc) => enc,
                                None => encoding_from_window(
                                    &sample,
                                    req.options.probe_window_bytes,
                                    req.options.probe_threshold,
                                    &open_path,
                                ),
                            });
                            looks_text = true;
                        }
                        // 读窗口失败不作为非文本证据：Auto 回退代理、Off 继续直读
                        Err(_) => {}
                    }
                }
                Err(e) => inner.direct_error = Some(direct_error(&display, &e)),
            }
        }

        if route::should_use_proxy(req.mode, direct_ok, looks_text) {
            let cfg = req.proxy.as_ref().expect("文件源请求必带代理配置");
            let mut lease = proxy::acquire(
                &cfg.pipe_name,
                &cfg.launch_file,
                &cfg.launch_args,
                cfg.launch_timeout_ms,
                inner.direct_error.as_ref(),
            )?;
            if let Err(e) = proxy::open_file(&mut lease, &display, inner.direct_error.as_ref()) {
                lease.release();
                return Err(e);
            }
            let size = lease.size;
            inner.lease = Some(lease);
            inner.route = Route::ProxySpool;
            inner.plan = json!({ "route": "ProxySpool", "estimatedSize": size });
        } else {
            if !direct_ok {
                return Err(inner
                    .direct_error
                    .take()
                    .unwrap_or_else(|| CoreError::new(DIRECT_OPEN_FAILED).with("path", Value::from(display))));
            }
            inner.route = Route::LocalDirect;
            let identity = Identity::capture(Path::new(&open_path))
                .map_err(|e| direct_error(&display, &e))?;
            let size = identity.size;
            inner.plan_identity = Some(identity.clone());
            // 本地解码源不产生缓存查找与条目（规范「本地解码源不入缓存」）；
            // 导出文本源为本地直读文本源，缓存照常可用
            if inner.format == Format::Logcat {
                if let Some(cfg) = &req.options.sidecar {
                    let store = Arc::new(CacheStore::new(
                        cfg.dir.clone(),
                        cfg.entry_limit_bytes,
                        cfg.dir_limit_bytes,
                    ));
                    // 编码不可知（嗅探窗口读失败）时不探测：装载开始重判编码后再落盘，
                    // 避免按 Utf8 键登记、注销时键不一致。
                    if let Some(enc) = inner.plan_encoding {
                        inner.cache_hit = store.probe_header(&display, &identity, enc);
                        if inner.cache_hit.is_some() {
                            inner.cache_marked = Some(enc);
                        }
                    }
                    inner.cache = Some(store);
                }
            }
            inner.plan = json!({
                "route": "LocalDirect",
                "format": inner.format.wire(),
                "estimatedSize": size,
            });
        }

        Ok(Box::new(SourceHandle::new(inner)))
    }

    /// 发起列举扫描任务（压缩 change D4）：容器源专用；重复发起取消旧任务。
    /// 任务状态挂在句柄上，事件经 `poll_scan_events` 渐进上报。
    pub fn begin_scan(&self) -> CoreResult<()> {
        if self.state() != State::PlanReady {
            return Err(CoreError::new(INVALID_STATE));
        }
        let (kind, path) = {
            let inner = self.inner.lock().unwrap();
            match &inner.compressed {
                Some(info) if info.kind != CKind::Gzip => (
                    info.kind,
                    PathBuf::from(open_path_for(
                        inner.request.path.as_deref().unwrap_or_default(),
                    )),
                ),
                _ => return Err(CoreError::new(INVALID_STATE)),
            }
        };
        let job = scan::begin(kind, path);
        let mut inner = self.inner.lock().unwrap();
        if let Some(old) = inner.scan_job.replace(Arc::clone(&job.state_handle())) {
            old.cancel();
        }
        // 旧作业本体释放即取消并 join；新作业存活至句柄收尾（ScanJob Drop 语义）。
        let old_worker = inner.scan_worker.replace(job);
        drop(old_worker);
        Ok(())
    }

    /// 取走扫描事件（压缩 D4）：JSON 数组；无进行中任务返回空数组。
    pub fn poll_scan_events(&self) -> CoreResult<Value> {
        let inner = self.inner.lock().unwrap();
        Ok(inner
            .scan_job
            .as_ref()
            .map(|job| job.poll_events())
            .unwrap_or(Value::Array(Vec::new())))
    }

    /// commit 携带 entry 选择（压缩 D3）：对话框流程在 plan 之后下发选择。
    pub fn commit_entry(&self, entry: &str) -> CoreResult<()> {
        if entry.is_empty() {
            return Err(CoreError::invalid_arg("entry"));
        }
        {
            let mut inner = self.inner.lock().unwrap();
            if !inner.plan_valid {
                return Err(CoreError::new(INVALID_STATE));
            }
            match &mut inner.compressed {
                Some(info) if info.kind != CKind::Gzip => info.entry = Some(entry.to_string()),
                _ => return Err(CoreError::new(INVALID_STATE)),
            }
        }
        self.commit()
    }

    fn new(inner: Inner) -> Self {
        Self {
            shared: Arc::new(Shared::new()),
            inner: Arc::new(Mutex::new(inner)),
            lifecycle: Mutex::new(()),
            marks: Arc::new(Marks::new()),
        }
    }

    /// 两段式第二段：受理后立即返回，装载在内部线程继续（D24）。
    pub fn commit(&self) -> CoreResult<()> {
        let _life = self.lifecycle.lock().unwrap();
        state::check(self.state(), Op::Commit)?;
        let mut inner = self.inner.lock().unwrap();
        if !inner.plan_valid {
            return Err(CoreError::new(INVALID_STATE));
        }

        // 容器 entry 选择同步校验（压缩 D3 / D5）：受理前按专属码拒绝，不进装载线程
        if inner.route == Route::Compressed {
            if let Some(info) = &inner.compressed {
                if info.kind != CKind::Gzip {
                    let list = info.entries.as_ref();
                    match (info.entry.as_deref(), list) {
                        (None, Some(l)) if l.len() > 1 => {
                            return Err(CoreError::new(ENTRY_NOT_SELECTED)
                                .with("kind", Value::from(info.kind.wire())));
                        }
                        (Some(e), Some(l)) => {
                            if !l.iter().any(|it| it.name == e) {
                                return Err(CoreError::new(ENTRY_NOT_FOUND)
                                    .with("entry", Value::from(e)));
                            }
                        }
                        _ => {}
                    }
                }
            }
        }

        if inner.route == Route::ProxySpool {
            let alive = match inner.lease.as_mut() {
                Some(lease) if lease.handle != 0 => {
                    let handle = lease.handle;
                    lease.client().probe_alive(handle).is_ok()
                }
                _ => false,
            };
            if !alive {
                if let Some(mut lease) = inner.lease.take() {
                    lease.release();
                }
                inner.plan_valid = false;
                return Err(CoreError::new(PROXY_DISCONNECT)
                    .with("reason", Value::from("planConnectionLost")));
            }
        }
        inner.plan_valid = false;

        match inner.route {
            Route::DeviceStream => self.accept_device(&mut inner),
            _ => self.accept_file(&mut inner),
        }
        Ok(())
    }

    fn accept_file(&self, inner: &mut Inner) {
        let req = inner.request.clone();
        let display = req.path.clone().unwrap();
        let open_path = open_path_for(&display);
        if inner.route == Route::ProxySpool {
            match reserve_spool(&req.options.temp_dir, &display) {
                Ok((dir, marker, dest)) => {
                    let lease_id = dir.file_name().map(|s| s.to_string_lossy().to_string());
                    inner.descriptor = Some(Descriptor::skeleton(
                        Route::ProxySpool,
                        None,
                        LoadMode::Progressive,
                        Some(display),
                        dest.to_string_lossy().to_string(),
                        lease_id,
                    ));
                    inner.spool_dir = Some(dir);
                    inner.spool_marker = Some(marker);
                }
                Err(e) => {
                    let planned = planned_spool_path(&req.options.temp_dir, &display);
                    let lease_id = planned
                        .parent()
                        .and_then(|p| p.file_name())
                        .map(|s| s.to_string_lossy().to_string());
                    inner.descriptor = Some(Descriptor::skeleton(
                        Route::ProxySpool,
                        None,
                        LoadMode::Progressive,
                        Some(display),
                        planned.to_string_lossy().to_string(),
                        lease_id,
                    ));
                    emit_terminal(
                        &self.shared,
                        State::Failed,
                        Event::Error(io_error(
                            req.options.temp_dir.to_string_lossy().to_string(),
                            &e,
                        )),
                    );
                    return;
                }
            }
        } else if inner.route == Route::LocalDecode {
            // DLT 解码源骨架（design D6/D14）：身份取源 .dlt 文件，显示路径取源路径，
            // 源路径先给计划产物路径（解码开始时创建实际产物并更新）
            let planned = planned_dlt_path(&req.options.temp_dir);
            let lease_id = planned.file_stem().map(|s| s.to_string_lossy().to_string());
            inner.descriptor = Some(Descriptor::skeleton_dlt(
                inner.plan_identity.clone(),
                display,
                planned.to_string_lossy().to_string(),
                lease_id,
            ));
        } else {
            let encoding = inner.plan_encoding.unwrap_or(Encoding::Utf8);
            let mut desc = Descriptor::skeleton(
                Route::LocalDirect,
                inner.plan_identity.clone(),
                if inner.cache_hit.is_some() {
                    LoadMode::OneShot
                } else {
                    LoadMode::Progressive
                },
                Some(display),
                open_path,
                None,
            );
            desc.format = inner.format;
            desc.encoding = encoding;
            inner.encoding = encoding;
            inner.descriptor = Some(desc);
        }
        self.shared.progress.set_stage(Stage::Opening, None);
        self.set_state(State::Committing);
        let shared = self.shared.clone();
        let recovery_shared = self.shared.clone();
        let handle = self.inner.clone();
        let recovery_inner = self.inner.clone();
        let marks = Arc::clone(&self.marks);
        inner.loader = Some(std::thread::spawn(move || {
            let outcome = panic::catch_unwind(AssertUnwindSafe(|| {
                run_loader(handle, shared, marks)
            }));
            if outcome.is_err() && poison_if_active(&recovery_shared) {
                // panic 恢复中的资源清理 best-effort：主资源先释放，收尾失败不扩散（D6）。
                let _ = panic::catch_unwind(AssertUnwindSafe(|| {
                    cleanup_resources(&mut lock_inner(&recovery_inner));
                }));
            }
        }));
    }

    fn accept_device(&self, inner: &mut Inner) {
        let temp = inner.request.options.temp_dir.clone();
        let planned = planned_capture_path(&temp);
        let planned_lease = planned.file_stem().map(|s| s.to_string_lossy().to_string());
        inner.descriptor = Some(Descriptor::skeleton(
            Route::DeviceStream,
            None,
            LoadMode::Progressive,
            None,
            planned.to_string_lossy().to_string(),
            planned_lease,
        ));
        // 受理本身不发事件（D22 / D24）：只落进度快照。
        self.shared.progress.set_stage(Stage::Capturing, None);

        match create_capture(&temp) {
            Ok((path, marker, file)) => {
                if let Some(desc) = inner.descriptor.as_mut() {
                    desc.source_path = path.to_string_lossy().to_string();
                    desc.lease_id = path.file_stem().map(|s| s.to_string_lossy().to_string());
                }
                let (tx, rx) = mpsc::channel::<Batch>();
                let file = Arc::new(file);
                let consumer = spawn_consumer(rx, Arc::clone(&file), path.clone(), self.shared.clone());
                inner.capture_path = Some(path);
                inner.capture_marker = Some(marker);
                inner.capture_file = Some(file);
                inner.sender = Some(tx);
                inner.consumer = Some(consumer);
                self.set_state(State::Running);
            }
            Err(e) => {
                emit_terminal(
                    &self.shared,
                    State::Failed,
                    Event::Error(io_error(temp.to_string_lossy().to_string(), &e)),
                );
            }
        }
    }

    /// 采集推入：入队即返；排空期间返回已停止；单批超过上限整批被拒。
    pub fn feed(&self, lines: Vec<Vec<u8>>) -> CoreResult<()> {
        // 参数形状错误与句柄状态无关（D15）：先判整批上限。
        if lines.len() > MAX_FEED_LINES {
            return Err(CoreError::invalid_arg("lines"));
        }
        state::check(self.state(), Op::Feed)?;
        if lines.is_empty() {
            return Ok(());
        }
        let n = lines.len() as u64;
        let inner = self.inner.lock().unwrap();
        let Some(sender) = inner.sender.as_ref() else {
            // stop / close 抢在状态检查之后取走发送端：按当前状态如实回码。
            drop(inner);
            return Err(self.current_state_error());
        };
        self.shared.queued_rows.fetch_add(n, Ordering::SeqCst);
        if sender.send(lines).is_err() {
            self.shared.queued_rows.fetch_sub(n, Ordering::SeqCst);
            return Err(self.current_state_error());
        }
        Ok(())
    }

    fn current_state_error(&self) -> CoreError {
        match self.state() {
            State::Stopping | State::Stopped => CoreError::new(STOPPED),
            State::Failed => CoreError::new(FAILED),
            State::Closed => CoreError::new(CLOSED),
            State::Poisoned => CoreError::new(HANDLE_INVALID),
            _ => CoreError::new(INVALID_STATE),
        }
    }

    /// 停止：排空队列、刷盘、发 stopped；句柄与采集文件保留。
    pub fn stop(&self) -> CoreResult<()> {
        let life = self.lifecycle.lock().unwrap();
        state::check(self.state(), Op::Stop)?;
        match self.state() {
            State::Stopped => return Ok(()),
            State::Failed => return Err(CoreError::new(FAILED)),
            State::Poisoned => return Err(CoreError::new(HANDLE_INVALID)),
            State::Stopping => {
                drop(life);
                return self.shared.wait_stop();
            }
            State::Running => {
                self.set_state(State::Stopping);
                let guard = self.shared.drain_sync.lock().unwrap();
                let pending = self.shared.queued_rows.load(Ordering::SeqCst);
                enter_stage(&self.shared, Stage::Draining, Some(pending));
                drop(guard);
                self.inner.lock().unwrap().sender.take();
            }
            _ => unreachable!("stop 状态已由矩阵过滤"),
        }
        drop(life);

        self.shared.wait_consumer();

        let _life = self.lifecycle.lock().unwrap();
        let outcome = if self.shared.cancelled.load(Ordering::SeqCst) {
            // 排空期间被 close 中止：终态归 close，阻塞中的 stop 返回 CLOSED（D12）。
            Err(CoreError::new(CLOSED))
        } else {
            match self.state() {
                State::Closed => Err(CoreError::new(CLOSED)),
                State::Failed => Err(CoreError::new(FAILED)),
                // 排空/停止期间作废：终态归 panic 事件，本调用返回作废码且不发 stopped。
                State::Poisoned => Err(CoreError::new(HANDLE_INVALID)),
                State::Stopped => Ok(()),
                State::Stopping => {
                    emit_terminal(&self.shared, State::Stopped, Event::Stopped);
                    Ok(())
                }
                _ => Ok(()),
            }
        };
        let code = match &outcome {
            Ok(()) => crate::error::OK,
            Err(e) => e.code,
        };
        self.shared.publish_stop(code);
        outcome
    }

    /// 提升：采集停止且排空完成后，同一句柄转为文件源（复用已结算段与采集写句柄）。
    /// 不重开路径、不重解析；失败/丢弃路径没有结算结果，按非法状态拒绝。
    pub fn promote(&self) -> CoreResult<()> {
        let _life = self.lifecycle.lock().unwrap();
        // 关闭在第一临界区已置位 cancelled，但状态尚未转 Closed：与 stop 同口径返回已关闭。
        if self.shared.cancelled.load(Ordering::SeqCst) {
            return Err(CoreError::new(CLOSED));
        }
        state::check(self.state(), Op::Promote)?;
        let (file, path) = {
            let g = lock_inner(&self.inner);
            match (g.capture_file.clone(), g.capture_path.clone()) {
                (Some(file), Some(path)) => (file, path),
                _ => return Err(CoreError::new(INVALID_STATE)),
            }
        };
        let indexer = tolerant_lock(&self.shared.settle)
            .take()
            .ok_or_else(|| CoreError::new(INVALID_STATE))?;
        // 提升即物化为文件源：在 `into_payload` 前校核行数，超限与装载失败同口径收尾。
        if let Err(e) = check_row_limit(
            usize::try_from(indexer.row_count()).unwrap_or(usize::MAX),
            self.shared.max_rows(),
        ) {
            drop(indexer);
            {
                let mut inner = lock_inner(&self.inner);
                cleanup_resources(&mut inner);
            }
            emit_terminal(
                &self.shared,
                State::Failed,
                Event::Error(CoreError::new(e.code)),
            );
            return Err(e);
        }
        let payload = indexer.into_payload();
        {
            let mut g = lock_inner(&self.inner);
            if let Some(desc) = g.descriptor.as_mut() {
                // 提升后成为文件源：对外行号改按采集文件的物理行计号（design §2.7）
                desc.line_numbering = LineNumbering::physical();
                desc.line_numbering.skipped = payload.skipped.clone();
            }
            g.payload = Some(Arc::new(payload));
            g.source_file = Some(file);
            // 查询 / 装载态取页的显示与错误路径都取 request.path；采集请求该字段为空。
            g.request.path = Some(path.to_string_lossy().to_string());
        }
        self.set_state(State::Loaded);
        // 装载态读面只走 Payload；释放实时段，避免同一份列数据双份持有。
        self.shared
            .live
            .publish(Vec::new(), Arc::new(LiveMeta::default()));
        Ok(())
    }

    /// 关闭：丢弃未消化队列、释放源资源；不发终态事件，句柄保留至 `free_handle`。
    pub fn close(&self) -> CoreResult<()> {
        let (has_consumer, consumer, loader);
        {
            let _life = self.lifecycle.lock().unwrap();
            if self.state() == State::Closed {
                return Ok(());
            }
            self.shared.cancelled.store(true, Ordering::SeqCst);
            self.shared.discard.store(true, Ordering::SeqCst);
            let mut inner = lock_inner(&self.inner);
            inner.sender.take();
            has_consumer = inner.consumer.is_some();
            consumer = inner.consumer.take();
            loader = inner.loader.take();
        }
        if has_consumer {
            self.shared.wait_consumer();
        }
        if let Some(join) = consumer {
            on_join_failure(&self.shared, join.join());
        }
        if let Some(join) = loader {
            on_join_failure(&self.shared, join.join());
        }
        let writer = lock_inner(&self.inner).marks_writer.take();
        if let Some(writer) = writer {
            writer.stop_and_flush();
        }

        let _life = self.lifecycle.lock().unwrap();
        let mut inner = lock_inner(&self.inner);
        cleanup_resources(&mut inner);
        drop(inner);
        self.set_state(State::Closed);
        self.shared.events.clear();
        Ok(())
    }

    /// 取消：plan 阶段释放计划资源；commit 阶段中止装载并转已关闭。
    pub fn cancel(&self) -> CoreResult<()> {
        let loader;
        {
            let _life = self.lifecycle.lock().unwrap();
            state::check(self.state(), Op::Cancel)?;
            self.shared.cancel_requested.store(true, Ordering::SeqCst);
            self.shared.cancelled.store(true, Ordering::SeqCst);
            loader = lock_inner(&self.inner).loader.take();
        }
        if let Some(join) = loader {
            on_join_failure(&self.shared, join.join());
        }
        let _life = self.lifecycle.lock().unwrap();
        let mut inner = lock_inner(&self.inner);
        cleanup_resources(&mut inner);
        drop(inner);
        self.set_state(State::Closed);
        self.shared.events.clear();
        Ok(())
    }

    pub fn descriptor_json(&self) -> CoreResult<Value> {
        state::check(self.state(), Op::GetDescriptor)?;
        let inner = self.inner.lock().unwrap();
        let mut desc = inner
            .descriptor
            .clone()
            .ok_or_else(|| CoreError::new(INVALID_STATE))?;
        desc.row_count = self.shared.rows.load(Ordering::SeqCst);
        desc.doc_size = self.shared.doc_size.load(Ordering::SeqCst);
        Ok(desc.to_json())
    }

    pub fn poll_events(&self) -> CoreResult<Vec<Event>> {
        state::check(self.state(), Op::PollEvents)?;
        Ok(self.shared.events.drain_all())
    }

    pub fn progress_json(&self) -> CoreResult<Value> {
        state::check(self.state(), Op::GetProgress)?;
        Ok(self.shared.progress.to_json())
    }

    /// 行数：装载完成取整份；采集三态取已发布实时值（门禁走状态矩阵）。
    pub fn row_count(&self) -> CoreResult<u64> {
        state::check(self.state(), Op::RowCount)?;
        if matches!(
            self.state(),
            State::Running | State::Stopping | State::Stopped
        ) {
            return Ok(self.shared.rows.load(Ordering::SeqCst));
        }
        let g = self.inner.lock().unwrap();
        let payload = g
            .payload
            .as_ref()
            .ok_or_else(|| CoreError::new(INVALID_STATE))?;
        Ok(payload.row_count() as u64)
    }

    /// 文件源查询开启取装载快照：状态门禁走 `Op::OpenQuery`，返回共享索引、只读源句柄与实时标记集合。
    /// 采集三态的查询开启由实时路径承接，不取整份 `Payload`。
    pub(crate) fn query_snapshot(
        &self,
    ) -> CoreResult<(Arc<Payload>, Arc<File>, String, Arc<Marks>, Encoding)> {
        state::check(self.state(), Op::OpenQuery)?;
        let g = self.inner.lock().unwrap();
        let payload = g
            .payload
            .clone()
            .ok_or_else(|| CoreError::new(INVALID_STATE))?;
        let file = g
            .source_file
            .clone()
            .ok_or_else(|| CoreError::new(INVALID_STATE))?;
        let display = g.request.path.clone().unwrap_or_default();
        Ok((payload, file, display, Arc::clone(&self.marks), g.encoding))
    }

    /// 采集态查询开启：登记占位后固定当次发布快照；回填与增量由 `LiveQuery` 承接。
    pub(crate) fn open_live_query(
        &self,
        filter_json: &str,
    ) -> CoreResult<crate::query::QueryHandle> {
        state::check(self.state(), Op::OpenQuery)?;
        let expr = crate::filter::FilterExpr::from_json(filter_json)?;
        if expr.marked_only == Some(true) {
            return Err(CoreError::invalid_arg("markedOnly"));
        }
        let compiled = expr.compile()?;
        let (mut slot, token) = self.shared.live_query.begin()?;
        let opened = (|| {
            let (file, display, encoding) = {
                let g = self.inner.lock().unwrap();
                match (g.capture_file.clone(), g.capture_path.clone()) {
                    (Some(file), Some(path)) => {
                        (file, path.to_string_lossy().to_string(), g.encoding)
                    }
                    _ => return Err(self.current_state_error()),
                }
            };
            let snapshot = self.shared.live.snapshot();
            #[cfg(any(test, feature = "test-support"))]
            self.shared.mark_backfill_started();
            self.shared.wait_backfill_gate();
            let rows = crate::query::doc_rows(&snapshot);
            // 携带崩溃条件且尚未定稿时只判定已定稿前缀；定稿快照或无条件查询判定全部已发布行。
            let judged_upto = if compiled.has_crash_kinds() && !snapshot.finalized {
                rows.saturating_sub(crate::segment::LOOKAHEAD as u64)
            } else {
                rows
            };
            let hits = crate::filter::scan_live_between(
                &snapshot,
                0,
                judged_upto,
                &file,
                &display,
                &compiled,
                encoding,
            )?;
            if self.shared.cancelled.load(Ordering::SeqCst) {
                return Err(CoreError::new(CLOSED));
            }
            match self.state() {
                State::Running | State::Stopping | State::Stopped => {}
                State::Closed => return Err(CoreError::new(CLOSED)),
                State::Failed => return Err(CoreError::new(FAILED)),
                State::Poisoned => return Err(CoreError::new(HANDLE_INVALID)),
                _ => return Err(CoreError::new(INVALID_STATE)),
            }
            let live = Arc::new(crate::query::LiveQuery::new(
                compiled,
                snapshot,
                file,
                display,
                encoding,
                hits,
                judged_upto,
            ));
            *slot = LiveQuerySlot::Active(token, Arc::clone(&live));
            let handle = crate::query::QueryHandle::live(
                Arc::downgrade(&self.shared),
                token,
                live,
            );
            Ok(handle)
        })();
        if opened.is_err() {
            if matches!(&*slot, LiveQuerySlot::Initializing(current) if *current == token) {
                *slot = LiveQuerySlot::Empty;
            }
        }
        drop(slot);
        opened
    }

    /// 取页（布局 v1 字节）：状态门禁先于参数校验；条数上限 `MAX_PAGE_ROWS`。
    pub fn page(&self, start: i64, count: i64) -> CoreResult<Vec<u8>> {
        state::check(self.state(), Op::Page)?;
        if start < 0 {
            return Err(CoreError::invalid_arg("start"));
        }
        if count < 0 || count as usize > page::MAX_PAGE_ROWS {
            return Err(CoreError::invalid_arg("count"));
        }
        self.read_page(start as usize, count as usize)
    }

    /// 取页并按布局 v1 编码；`start` / `count` 由入口完成校验。
    /// 采集三态走段快照与采集写句柄；装载完成走整份 `Payload` 与源句柄。
    /// 取用对象（`Arc` / 快照）在锁内完成，读文本在锁外进行（D10）。
    fn read_page(&self, start: usize, count: usize) -> CoreResult<Vec<u8>> {
        if matches!(
            self.state(),
            State::Running | State::Stopping | State::Stopped
        ) {
            let (file, display, encoding) = {
                let g = self.inner.lock().unwrap();
                match (g.capture_file.clone(), g.capture_path.clone()) {
                    (Some(file), Some(path)) => {
                        (file, path.to_string_lossy().to_string(), g.encoding)
                    }
                    // 资源已随并发关闭消失：按当前状态如实回码（D9）。
                    _ => return Err(self.current_state_error()),
                }
            };
            let snap = self.shared.live.snapshot();
            return page::read_page_bytes_live(
                &snap.segments,
                &snap.meta,
                &file,
                &display,
                encoding,
                start,
                count,
            );
        }
        let (payload, file, display, encoding) = {
            let g = self.inner.lock().unwrap();
            let payload = g
                .payload
                .clone()
                .ok_or_else(|| CoreError::new(INVALID_STATE))?;
            let file = g
                .source_file
                .clone()
                .ok_or_else(|| CoreError::new(INVALID_STATE))?;
            (
                payload,
                file,
                g.request.path.clone().unwrap_or_default(),
                g.encoding,
            )
        };
        let result = ResultSet::identity(payload.row_count() as u32);
        page::read_page_bytes(
            &result,
            &payload,
            &file,
            &display,
            &self.marks,
            encoding,
            start,
            count,
        )
    }

    /// 上下文窗口读取（布局 v2 字节）：仅 `Loaded` 可读；采集三态按非法状态拒绝。
    /// 参数与窗口边界校验见 `page::context_window_bounds`；空窗口返回空页。
    pub fn context_window(&self, anchor: i64, before: i64, after: i64) -> CoreResult<Vec<u8>> {
        state::check(self.state(), Op::Page)?;
        if self.state() != State::Loaded {
            return Err(CoreError::new(INVALID_STATE));
        }
        let row_count = self.row_count()? as usize;
        match page::context_window_bounds(anchor, before, after, row_count)? {
            Some((start, end)) => self.read_page(start, end - start + 1),
            None => Ok(page::encode_page(&[], 0)),
        }
    }

    /// 标记一行：状态门禁先于参数校验；越界行不改集合。
    pub fn mark(&self, row: u32) -> CoreResult<()> {
        state::check(self.state(), Op::Mark)?;
        let (row_count, writer) = self.marks_context()?;
        if row as usize >= row_count {
            return Err(CoreError::invalid_arg("row"));
        }
        if self.marks.mark(row) {
            if let Some(writer) = writer {
                writer.notify();
            }
        }
        Ok(())
    }

    /// 取消一行标记：状态门禁先于参数校验；越界行不改集合。
    pub fn unmark(&self, row: u32) -> CoreResult<()> {
        state::check(self.state(), Op::Unmark)?;
        let (row_count, writer) = self.marks_context()?;
        if row as usize >= row_count {
            return Err(CoreError::invalid_arg("row"));
        }
        if self.marks.unmark(row) {
            if let Some(writer) = writer {
                writer.notify();
            }
        }
        Ok(())
    }

    pub fn clear_marks(&self) -> CoreResult<()> {
        state::check(self.state(), Op::ClearMarks)?;
        let writer = self.inner.lock().unwrap().marks_writer.clone();
        if self.marks.clear() {
            if let Some(writer) = writer {
                writer.notify();
            }
        }
        Ok(())
    }

    pub fn mark_count(&self) -> CoreResult<u64> {
        state::check(self.state(), Op::MarkCount)?;
        Ok(self.marks.count())
    }

    /// 下一个标记：严格排他、锚点宽松；无结果返回 `None`（cabi 层写 -1）。
    pub fn next_mark(&self, anchor: i64) -> CoreResult<Option<u32>> {
        state::check(self.state(), Op::NextMark)?;
        Ok(self.marks.next(anchor))
    }

    pub fn prev_mark(&self, anchor: i64) -> CoreResult<Option<u32>> {
        state::check(self.state(), Op::PrevMark)?;
        Ok(self.marks.prev(anchor))
    }

    /// 批量标记状态：一字节一行；`count` 上限同分页，`out` 不足时按 `cap` 归因。
    pub fn mark_bits(&self, start: i64, count: i64, out: &mut [u8]) -> CoreResult<usize> {
        state::check(self.state(), Op::MarkBits)?;
        if start < 0 {
            return Err(CoreError::invalid_arg("start"));
        }
        if count < 0 || count as usize > page::MAX_PAGE_ROWS {
            return Err(CoreError::invalid_arg("count"));
        }
        if count == 0 {
            return Ok(0);
        }
        let row_count = self.mark_row_count()?;
        let Ok(start) = usize::try_from(start) else {
            return Ok(0);
        };
        if start >= row_count {
            return Ok(0);
        }
        let write = (count as usize).min(row_count - start);
        if write > out.len() {
            return Err(CoreError::invalid_arg("cap"));
        }
        Ok(self.marks.bits(start as u32, &mut out[..write]))
    }

    /// 标记路径只短暂取 `inner` 读行数与写线程句柄，释放后才进 `marks` 锁（D9 锁顺序）。
    /// 采集三态的行数取已发布实时值，且不装标记写入器；文件源取整份载荷。
    fn marks_context(&self) -> CoreResult<(usize, Option<Arc<MarksWriter>>)> {
        if matches!(
            self.state(),
            State::Running | State::Stopping | State::Stopped
        ) {
            return Ok((self.capture_row_count(), None));
        }
        let g = self.inner.lock().unwrap();
        let payload = g
            .payload
            .as_ref()
            .ok_or_else(|| CoreError::new(INVALID_STATE))?;
        Ok((payload.row_count(), g.marks_writer.clone()))
    }

    /// 标记读面的行数：采集三态取已发布实时值，其余取整份载荷。
    fn mark_row_count(&self) -> CoreResult<usize> {
        if matches!(
            self.state(),
            State::Running | State::Stopping | State::Stopped
        ) {
            return Ok(self.capture_row_count());
        }
        self.loaded_row_count()
    }

    fn capture_row_count(&self) -> usize {
        usize::try_from(self.shared.rows.load(Ordering::SeqCst)).unwrap_or(usize::MAX)
    }

    fn loaded_row_count(&self) -> CoreResult<usize> {
        let g = self.inner.lock().unwrap();
        let payload = g
            .payload
            .as_ref()
            .ok_or_else(|| CoreError::new(INVALID_STATE))?;
        Ok(payload.row_count())
    }
}

#[cfg(any(test, feature = "test-support"))]
impl SourceHandle {
    pub fn hold_loader(&self) {
        self.shared.hold_loader();
    }

    pub fn release_loader(&self) {
        self.shared.release_loader();
    }

    /// 拦住装载线程在「装载成功」与发布 `Loaded` 之间；取消会放行。
    pub fn hold_finalize(&self) {
        self.shared.hold_finalize();
    }

    pub fn finalize_waiting(&self) -> bool {
        self.shared.finalize_waiting.load(Ordering::SeqCst)
    }

    /// 拦住终态汇口在「终态事件发布」与「终态状态存储」之间；测试放行后继续。
    pub fn hold_terminal_store(&self) {
        self.shared.hold_terminal_store();
    }

    pub fn release_terminal_store(&self) {
        self.shared.release_terminal_store();
    }

    pub fn terminal_store_waiting(&self) -> bool {
        self.shared.terminal_store_waiting.load(Ordering::SeqCst)
    }

    pub fn set_slow_parse(&self, on: bool) {
        self.shared.set_slow_parse(on);
    }

    /// 测试钩子：覆盖本句柄的行数上限（默认本代上限）。
    pub fn set_row_limit(&self, limit: usize) {
        self.shared.set_row_limit(limit);
    }

    pub fn set_slow_consume(&self, on: bool) {
        self.shared.set_slow_consume(on);
    }

    pub fn set_fail_writes(&self, on: bool) {
        self.shared.set_fail_writes(on);
    }

    pub fn set_panic_in_loader(&self, on: bool) {
        self.shared.panic_in_loader.store(on, Ordering::SeqCst);
    }

    pub fn set_panic_in_consume(&self, on: bool) {
        self.shared.panic_in_consume.store(on, Ordering::SeqCst);
    }

    pub fn set_panic_in_pending_save(&self, on: bool) {
        self.shared.panic_in_pending_save.store(on, Ordering::SeqCst);
    }

    pub fn set_panic_in_marks_writer(&self, on: bool) {
        self.shared
            .panic_in_marks_writer
            .store(on, Ordering::SeqCst);
    }

    pub fn events_len(&self) -> usize {
        self.shared.events.len()
    }

    pub fn set_chunk_sizes(&self, first: usize, steady: usize) {
        self.shared.set_chunk_sizes(first, steady);
    }

    pub fn segment_count(&self) -> usize {
        self.shared.live.segment_count()
    }

    pub fn hold_consume(&self) {
        self.shared.hold_consume();
    }

    pub fn release_consume(&self) {
        self.shared.release_consume();
    }

    pub fn hold_backfill(&self) {
        self.shared.hold_backfill();
    }

    pub fn release_backfill(&self) {
        self.shared.release_backfill();
    }

    pub fn publish_attempts(&self) -> u64 {
        self.shared.publish_attempts()
    }

    pub fn hold_read(&self) {
        self.shared.hold_read();
    }

    pub fn release_read(&self) {
        self.shared.release_read();
    }

    pub fn read_started_count(&self) -> u64 {
        self.shared.read_started.load(Ordering::SeqCst)
    }

    pub fn live_query_registered(&self) -> bool {
        !self.shared.live_query.is_empty()
    }

    pub fn backfill_started_count(&self) -> u64 {
        self.shared.backfill_started_count()
    }

    pub fn has_source_handle(&self) -> bool {
        self.inner.lock().unwrap().source_file.is_some()
    }

    pub fn marks_writer_installed(&self) -> bool {
        self.inner.lock().unwrap().marks_writer.is_some()
    }
}

impl Drop for SourceHandle {
    fn drop(&mut self) {
        self.shared.cancelled.store(true, Ordering::SeqCst);
        self.shared.discard.store(true, Ordering::SeqCst);
        let (has_consumer, consumer, loader);
        {
            let mut inner = lock_inner(&self.inner);
            inner.sender.take();
            has_consumer = inner.consumer.is_some();
            consumer = inner.consumer.take();
            loader = inner.loader.take();
        }
        if has_consumer {
            self.shared.wait_consumer();
        }
        if let Some(join) = consumer {
            on_join_failure(&self.shared, join.join());
        }
        if let Some(join) = loader {
            on_join_failure(&self.shared, join.join());
        }
        cleanup_resources(&mut lock_inner(&self.inner));
    }
}

fn new_inner(req: Request) -> Inner {
    Inner {
        request: req,
        route: Route::LocalDirect,
        format: Format::Logcat,
        plan: Value::Null,
        plan_identity: None,
        plan_encoding: None,
        encoding: Encoding::Utf8,
        direct_error: None,
        lease: None,
        cache: None,
        cache_hit: None,
        cache_marked: None,
        descriptor: None,
        payload: None,
        source_file: None,
        pending_save: None,
        spool_dir: None,
        spool_marker: None,
        capture_path: None,
        capture_marker: None,
        decode_artifact: None,
        decode_marker: None,
        zsrc_artifact: None,
        zsrc_marker: None,
        pending_dlt_tms: None,
        compressed: None,
        scan_job: None,
        scan_worker: None,
        capture_file: None,
        sender: None,
        consumer: None,
        loader: None,
        marks_writer: None,
        plan_valid: true,
    }
}

fn cleanup_resources(inner: &mut Inner) {
    if let Some(writer) = inner.marks_writer.take() {
        writer.stop_detached();
    }
    // 先释放源/采集写句柄，再删由句柄占用的临时产物（Windows 上占用会阻止删除）。
    inner.source_file.take();
    inner.capture_file.take();
    if let Some(mut lease) = inner.lease.take() {
        lease.release();
    }
    if let Some(dir) = inner.spool_dir.take() {
        inner.spool_marker.take();
        let _ = fs::remove_dir_all(&dir);
        let _ = fs::remove_file(locks::marker_path(&dir));
    }
    if let Some(path) = inner.capture_path.take() {
        inner.capture_marker.take();
        let _ = fs::remove_file(&path);
        let _ = fs::remove_file(locks::marker_path(&path));
    }
    // 解码产物与锁标记：关闭 / 取消 / 失败收尾一律删除（租约 Ephemeral，design D5）
    if let Some(path) = inner.decode_artifact.take() {
        inner.decode_marker.take();
        let _ = fs::remove_file(&path);
        let _ = fs::remove_file(locks::marker_path(&path));
    }
    // 解压产物与锁标记同规（压缩 change D2）
    if let Some(path) = inner.zsrc_artifact.take() {
        inner.zsrc_marker.take();
        let _ = fs::remove_file(&path);
        let _ = fs::remove_file(locks::marker_path(&path));
    }
    if let Some(job) = inner.scan_job.take() {
        job.cancel();
    }
    drop(inner.scan_worker.take());
    if let Some(enc) = inner.cache_marked {
        if let (Some(store), Some(path)) = (inner.cache.clone(), inner.request.path.clone()) {
            store.unmark_in_use(&path, enc);
        }
        inner.cache_marked = None;
    }
}

fn direct_error(display: &str, e: &std::io::Error) -> CoreError {
    CoreError::new(DIRECT_OPEN_FAILED)
        .with("path", Value::from(display))
        .with("osError", Value::from(e.raw_os_error().unwrap_or(0)))
}

fn reject_unsupported(format: &'static str) -> CoreError {
    CoreError::new(UNSUPPORTED_FORMAT).with("format", Value::from(format))
}

/// 仅超长绝对路径补长路径前缀（D14）：常规长度下一律按显示路径原样打开。
fn open_path_for(display: &str) -> String {
    if display.chars().count() >= 260 {
        request::long_path_for(display)
    } else {
        display.to_string()
    }
}

#[cfg(any(test, feature = "test-support"))]
static OPEN_COUNT: AtomicU64 = AtomicU64::new(0);

/// 装载期的唯一打开入口：句柄供身份采集、流式读取与页读取复用。
fn open_source(path: &str) -> std::io::Result<File> {
    let file = File::open(path)?;
    #[cfg(any(test, feature = "test-support"))]
    OPEN_COUNT.fetch_add(1, Ordering::SeqCst);
    Ok(file)
}

#[cfg(test)]
fn open_count() -> u64 {
    OPEN_COUNT.load(Ordering::SeqCst)
}

/// 边读边解析：按块定位读 `[0, limit)`，切行后即时喂段装配器，逐块发布。
/// 定位读不改文件游标（D1）；块边界可落在行内任意位置（含 `\r\n`、BOM 中间）。
#[allow(clippy::too_many_arguments)]
fn stream_load(
    file: &File,
    display: &str,
    limit: u64,
    encoding: Encoding,
    chunk_sizes: (usize, usize),
    progress: &Progress,
    cancelled: &dyn Fn() -> bool,
    pause: &dyn Fn(),
    publish: &dyn Fn(Vec<Arc<Segment>>),
) -> CoreResult<(Payload, Vec<Arc<Segment>>)> {
    let mut store = Store::with_encoding(encoding);
    let mut feeder = LineFeeder::new(encoding);
    // 首块至少 3 字节，保证首行 BOM 判定不跨空转
    let mut block = chunk_sizes.0.max(3);
    let mut off: u64 = 0;
    let mut processed: u64 = 0;
    while off < limit {
        if cancelled() {
            return Err(CoreError::new(CLOSED));
        }
        let want = block.min((limit - off) as usize);
        crate::identity::read_exact_at(file, feeder.reserve(want), off)
            .map_err(|e| io_error(display.to_string(), &e))?;
        feeder.commit(&mut store, want);
        store.freeze();
        publish(store.frozen().to_vec());
        off += want as u64;
        if off - processed >= (1 << 20) {
            processed = off;
            pause();
            progress.advance(off);
        }
        block = chunk_sizes.1.max(1);
    }
    if cancelled() {
        return Err(CoreError::new(CLOSED));
    }
    feeder.finish(&mut store);
    progress.advance(limit);
    Ok(store.into_parts())
}

// ── 装载线程 ──

fn run_loader(inner: Arc<Mutex<Inner>>, shared: Arc<Shared>, marks: Arc<Marks>) {
    #[cfg(test)]
    if shared.panic_in_loader.load(Ordering::SeqCst) {
        panic!("injected loader panic");
    }
    shared.wait_loader_gate();
    enter_stage(&shared, Stage::Opening, None);
    let route = inner.lock().unwrap().route;
    let result = match route {
        Route::LocalDirect => load_local(&inner, &shared, &marks),
        Route::ProxySpool => load_proxy(&inner, &shared, &marks),
        Route::DeviceStream => Ok(()),
        Route::LocalDecode => load_decode_local(&inner, &shared, &marks),
        Route::Compressed => load_compressed(&inner, &shared, &marks),
    };
    match result {
        Ok(()) => {
            shared.wait_finalize_gate();
            // 装载已成功但取消已先到：按中止收尾，不发布 Loaded、不触发侧车落盘。
            if shared.cancel_requested.load(Ordering::SeqCst) {
                cleanup_resources(&mut inner.lock().unwrap());
                shared.state.store(State::Closed as u8, Ordering::SeqCst);
                shared.events.clear();
                return;
            }
            emit_terminal(&shared, State::Loaded, Event::Done);
            spawn_pending_save(&inner, &shared);
        }
        Err(e) if e.code == CLOSED => {
            cleanup_resources(&mut inner.lock().unwrap());
            shared.state.store(State::Closed as u8, Ordering::SeqCst);
            shared.events.clear();
        }
        Err(e) => {
            cleanup_resources(&mut inner.lock().unwrap());
            emit_terminal(&shared, State::Failed, Event::Error(e));
        }
    }
}

fn pause_hook(_shared: &Shared) -> impl Fn() + '_ {
    move || {
        #[cfg(test)]
        if _shared.slow_parse.load(Ordering::SeqCst) {
            std::thread::sleep(std::time::Duration::from_millis(5));
        }
    }
}

fn check_cancel_hook(shared: &Shared) -> impl Fn() -> bool + '_ {
    move || shared.cancelled.load(Ordering::SeqCst)
}

/// 由 plan 嗅探样本判定编码（design D1）：样本已到 EOF 时整份即一个窗口直接判定；
/// 否则按固定窗口重新读取头/中/尾三窗口聚合判定；窗口读取失败按 `Utf8`。
fn encoding_from_window(
    sample: &[u8],
    probe_window: usize,
    probe_threshold: f64,
    open_path: &str,
) -> Encoding {
    // 样本长度不足嗅探窗口说明已读到 EOF（整份文件在样本内）。
    if sample.len() < probe_window {
        return encoding::detect(sample, probe_threshold);
    }
    match File::open(open_path) {
        Ok(f) => match f.metadata() {
            Ok(m) => detect_file_encoding(&f, m.len(), probe_threshold),
            Err(_) => Encoding::Utf8,
        },
        Err(_) => Encoding::Utf8,
    }
}

/// 多窗口自动判定；窗口读取失败不使获取失败，按 `Utf8` 继续。
fn detect_file_encoding(file: &File, size: u64, probe_threshold: f64) -> Encoding {
    encoding::read_windows(file, size)
        .map(|windows| encoding::detect_windows(&windows, probe_threshold))
        .unwrap_or(Encoding::Utf8)
}

fn load_local(
    inner: &Arc<Mutex<Inner>>,
    shared: &Arc<Shared>,
    marks: &Arc<Marks>,
) -> CoreResult<()> {
    let (display, open_path, plan_identity, plan_encoding, cache, cache_hit, override_encoding, probe_threshold) = {
        let mut g = inner.lock().unwrap();
        let display = g.request.path.clone().unwrap();
        let open_path = open_path_for(&display);
        (
            display,
            open_path,
            g.plan_identity.clone(),
            g.plan_encoding,
            g.cache.clone(),
            g.cache_hit.take(),
            g.request.options.encoding,
            g.request.options.probe_threshold,
        )
    };

    let file = Arc::new(open_source(&open_path).map_err(|e| direct_error(&display, &e))?);
    let identity = Identity::capture_file(&file).map_err(|e| direct_error(&display, &e))?;
    check_cancel(shared)?;

    let changed = plan_identity.as_ref() != Some(&identity);
    // 显式指定编码时直接采用并跳过自动判定；身份变化后也保持指定值。
    // 未指定时：身份不变沿用 plan 判定，文件已变或 plan 窗口不可读则装载开始重判一次。
    let encoding = match override_encoding {
        Some(enc) => enc,
        None => match plan_encoding {
            Some(enc) if !changed => enc,
            _ => detect_file_encoding(&file, identity.size, probe_threshold),
        },
    };
    {
        let mut g = inner.lock().unwrap();
        g.encoding = encoding;
        if let Some(desc) = g.descriptor.as_mut() {
            desc.encoding = encoding;
            if changed {
                desc.identity = Some(identity.clone());
                desc.load_mode = LoadMode::Progressive;
            }
        }
    }
    let hit = if changed { None } else { cache_hit };

    let decoded = match hit {
        Some(_header) => {
            let loaded = cache
                .as_ref()
                .and_then(|store| store.load(&display, &identity, encoding));
            if loaded.is_none() {
                // 头部完好但列数据损坏：静默降级完整解析，并把装载模式更新为分块渐进（仅此一次）
                let mut g = inner.lock().unwrap();
                if let Some(desc) = g.descriptor.as_mut() {
                    desc.load_mode = LoadMode::Progressive;
                }
            }
            loaded
        }
        None => None,
    };
    let (payload, doc_size, pending) = match decoded {
        Some(payload) => (Arc::new(payload), identity.size, None),
        None => parse_source(inner, shared, &display, &file, &identity, encoding, &cache)?,
    };

    check_cancel(shared)?;
    let for_restore = Arc::clone(&payload);
    store_result(inner, shared, payload, doc_size, file)?;
    if let Some(cache) = cache.as_ref() {
        let path = cache.marks_path(&display);
        marks_persist::load_into(&path, &identity, &for_restore, marks);
        check_cancel(shared)?;
        install_marks_writer(inner, shared, marks, path, &identity, &for_restore);
    }
    inner.lock().unwrap().pending_save = pending;
    Ok(())
}

/// 完整解析并为本进程后续装载准备后台落盘任务。
fn parse_source(
    inner: &Arc<Mutex<Inner>>,
    shared: &Arc<Shared>,
    display: &str,
    file: &File,
    identity: &Identity,
    encoding: Encoding,
    cache: &Option<Arc<CacheStore>>,
) -> CoreResult<(Arc<Payload>, u64, Option<PendingSave>)> {
    enter_stage(shared, Stage::Indexing, Some(identity.size));
    let (payload, segments) = stream_load(
        file,
        display,
        identity.size,
        encoding,
        shared.chunk_sizes(),
        &shared.progress,
        &check_cancel_hook(shared),
        &pause_hook(shared),
        &|segs| shared.live.publish(segs, Arc::new(LiveMeta::default())),
    )?;
    shared.live.publish(segments, Arc::new(LiveMeta::default()));
    let payload = Arc::new(payload);
    let mut pending = None;
    if let (Some(store), Ok(after)) = (cache, Identity::capture_file(file)) {
        {
            let mut g = inner.lock().unwrap();
            if g.cache_marked.is_none() {
                store.mark_in_use(display, encoding);
                g.cache_marked = Some(encoding);
            }
        }
        pending = Some(PendingSave {
            store: store.clone(),
            display: display.to_string(),
            before: identity.clone(),
            after,
            payload: Arc::clone(&payload),
            encoding,
        });
    }
    Ok((payload, identity.size, pending))
}

fn load_proxy(inner: &Arc<Mutex<Inner>>, shared: &Arc<Shared>, marks: &Arc<Marks>) -> CoreResult<()> {
    let (dest, total) = {
        let g = inner.lock().unwrap();
        if g.spool_dir.is_none() || g.spool_marker.is_none() {
            return Err(CoreError::new(INTERNAL));
        }
        let dest = PathBuf::from(g.descriptor.as_ref().unwrap().source_path.clone());
        let total = g.lease.as_ref().map(|l| l.size).unwrap_or(0);
        (dest, total)
    };

    enter_stage(shared, Stage::Spooling, Some(total));
    let mut lease = inner
        .lock()
        .unwrap()
        .lease
        .take()
        .ok_or_else(|| CoreError::new(INTERNAL))?;
    let result = proxy::spool(
        &mut lease,
        &dest,
        |n| shared.progress.advance(n),
        check_cancel_hook(shared),
    );
    lease.release();
    result?;
    check_cancel(shared)?;

    let (probe_window, probe_threshold, override_encoding) = {
        let g = inner.lock().unwrap();
        (
            g.request.options.probe_window_bytes,
            g.request.options.probe_threshold,
            g.request.options.encoding,
        )
    };
    let dest_display = dest.to_string_lossy().to_string();
    let mut file = open_source(&dest_display).map_err(|e| io_error(dest_display.clone(), &e))?;
    if let Ok(sample) = probe::read_window(&mut file, probe_window) {
        // 暂存副本判出 DLT：按本地解码执行（解码对象 = 暂存副本，design D2），
        // 不按非文本拒收（规范「代理路由三态判定」暂存副本场景）
        if format::detect_format(&sample) == Some(format::FormatDetect::Dlt) {
            drop(file);
            return load_decode(inner, shared, marks, &dest_display, true);
        }
        // 暂存副本判出压缩源（压缩 change D8）：按压缩装载执行，解压对象 = 暂存副本，
        // 行为与直读一致；多 entry 容器未带 entry 时按专属码拒收（MCP 重试携带 entry）
        if compress::detect_family(&sample).is_some() {
            drop(file);
            return load_compressed_from_spool(inner, shared, marks, &dest_display, probe_threshold);
        }
        if !probe::sample_is_text(&sample, probe_threshold) {
            return Err(reject_unsupported("Binary"));
        }
    }
    let size = file
        .metadata()
        .map_err(|e| io_error(dest_display.clone(), &e))?
        .len();
    // 代理源在暂存完成后、建文档前判定编码；显式指定时直接采用、跳过自动判定。
    let encoding = match override_encoding {
        Some(enc) => enc,
        None => detect_file_encoding(&file, size, probe_threshold),
    };
    {
        let mut g = inner.lock().unwrap();
        g.encoding = encoding;
        if let Some(desc) = g.descriptor.as_mut() {
            desc.encoding = encoding;
        }
    }
    let file = Arc::new(file);

    enter_stage(shared, Stage::Indexing, Some(size));
    let (payload, segments) = stream_load(
        &file,
        &dest_display,
        size,
        encoding,
        shared.chunk_sizes(),
        &shared.progress,
        &check_cancel_hook(shared),
        &pause_hook(shared),
        &|segs| shared.live.publish(segs, Arc::new(LiveMeta::default())),
    )?;
    shared.live.publish(segments, Arc::new(LiveMeta::default()));
    check_cancel(shared)?;
    store_result(inner, shared, Arc::new(payload), size, file)?;
    Ok(())
}

// ── 压缩源装载（压缩 change D2 / D3 / D8）──

/// 压缩装载入口（直读压缩源）：信息来自 plan 判定，解压对象 = 用户所选源文件本体。
fn load_compressed(
    inner: &Arc<Mutex<Inner>>,
    shared: &Arc<Shared>,
    marks: &Arc<Marks>,
) -> CoreResult<()> {
    // commit 受理即自动终止扫描任务（压缩 D4）：选择已完成，扫描不再上报。
    {
        let mut g = inner.lock().unwrap();
        if let Some(job) = g.scan_job.take() {
            job.cancel();
        }
    }
    let (display, open_path, info) = {
        let g = inner.lock().unwrap();
        (
            g.request.path.clone().unwrap(),
            open_path_for(&g.request.path.clone().unwrap()),
            g.compressed
                .clone()
                .ok_or_else(|| CoreError::new(INTERNAL))?,
        )
    };
    compressed_load_core(inner, shared, marks, &display, &open_path, info, None)
}

/// 压缩装载入口（代理暂存副本判出压缩源，压缩 D8）：信息按副本头部合成。
fn load_compressed_from_spool(
    inner: &Arc<Mutex<Inner>>,
    shared: &Arc<Shared>,
    marks: &Arc<Marks>,
    spool_path: &str,
    probe_threshold: f64,
) -> CoreResult<()> {
    let (req_entry, probe_window) = {
        let g = inner.lock().unwrap();
        (
            g.request.entry.clone(),
            g.request.options.probe_window_bytes,
        )
    };
    let mut file = open_source(spool_path).map_err(|e| direct_error(spool_path, &e))?;
    let sample =
        probe::read_window(&mut file, probe_window).map_err(|e| direct_error(spool_path, &e))?;
    drop(file);
    let family = compress::detect_family(&sample).ok_or_else(|| reject_unsupported("Binary"))?;
    let (kind, entries) = match family {
        compress::Family::Zip => (CKind::Zip, Some(compress::list_zip(Path::new(spool_path))?)),
        compress::Family::SevenZ => {
            (CKind::SevenZ, Some(compress::list_7z(Path::new(spool_path))?))
        }
        compress::Family::Gzip => (
            compress::classify_gzip(&sample).ok_or_else(|| compress_unsupported("Gzip"))?,
            None,
        ),
    };
    let mut info = CompressedInfo {
        kind,
        entries,
        entry: req_entry,
    };
    let mut plan_encoding = None;
    if kind == CKind::Gzip {
        // 内层判定（压缩 D1）：DLT / 文本 / 二进制；编码按解压样本判定
        let inner_sample = gzip_inner_prefix(&sample, probe_window)
            .ok_or_else(|| compress_unsupported("Gzip"))?;
        if format::detect_format(&inner_sample) == Some(format::FormatDetect::Dlt)
            || format::looks_like_dlt_export(&inner_sample)
        {
            {
                let mut g = inner.lock().unwrap();
                g.format = Format::Dlt;
                if let Some(desc) = g.descriptor.as_mut() {
                    desc.format = Format::Dlt;
                }
            }
            return compressed_load_core(inner, shared, marks, spool_path, spool_path, info, None);
        }
        if !probe::sample_is_text(&inner_sample, probe_threshold) {
            return Err(reject_unsupported("Binary"));
        }
        let mut g = inner.lock().unwrap();
        plan_encoding = Some(encoding::detect(&inner_sample, probe_threshold));
        g.plan_encoding = plan_encoding;
    } else {
        if let Some(list) = &info.entries {
            if list.len() == 1 {
                info.entry = Some(list[0].name.clone());
            }
        }
        if info.entry.is_none() {
            return Err(CoreError::new(ENTRY_NOT_SELECTED)
                .with("kind", Value::from(kind.wire())));
        }
    }
    compressed_load_core(inner, shared, marks, spool_path, spool_path, info, plan_encoding)
}

/// 压缩装载主体：解压落临时产物，再走既有索引路径（压缩 D2）。
/// gzip+DLT 组合单遍直解（解码器对解压流，不落中间 DLT 文件）；容器 entry 判 DLT 走两段
/// （zsrc 产物 → 解码产物）。缓存键带 entry 维度（压缩 D3）：命中免索引、不免解压。
fn compressed_load_core(
    inner: &Arc<Mutex<Inner>>,
    shared: &Arc<Shared>,
    marks: &Arc<Marks>,
    display: &str,
    open_path: &str,
    info: CompressedInfo,
    plan_encoding: Option<Encoding>,
) -> CoreResult<()> {
    let (plan_identity, cache, cache_hit, override_encoding, probe_threshold, probe_window, temp_dir) = {
        let mut g = inner.lock().unwrap();
        (
            g.plan_identity.clone(),
            g.cache.clone(),
            g.cache_hit.take(),
            g.request.options.encoding,
            g.request.options.probe_threshold,
            g.request.options.probe_window_bytes,
            g.request.options.temp_dir.clone(),
        )
    };

    // entry 选择校验（压缩 D3）：多 entry 未选择按专属码拒收；已知清单校验存在性
    let entry = match info.kind {
        CKind::Gzip => None,
        _ => {
            let e = info.entry.clone().ok_or_else(|| {
                CoreError::new(ENTRY_NOT_SELECTED).with("kind", Value::from(info.kind.wire()))
            })?;
            if let Some(list) = &info.entries {
                if !list.iter().any(|it| it.name == e) {
                    return Err(CoreError::new(ENTRY_NOT_FOUND).with("entry", Value::from(e)));
                }
            }
            Some(e)
        }
    };

    let identity =
        Identity::capture(Path::new(open_path)).map_err(|e| direct_error(display, &e))?;
    check_cancel(shared)?;
    let changed = plan_identity.as_ref() != Some(&identity);
    let key = cache_key(display, entry.as_deref());

    // 磁盘预检（压缩 D2）：估算需求 = 解压后大小（元数据可得时），不足报错不开始
    let estimate = match info.kind {
        CKind::Gzip => compress::estimate_gzip_size(Path::new(open_path)),
        _ => info
            .entries
            .as_ref()
            .and_then(|list| {
                entry
                    .as_ref()
                    .and_then(|e| list.iter().find(|it| it.name == *e))
                    .map(|it| it.size)
            }),
    };
    if let Some(total) = estimate {
        if let Some(avail) = available_space(&temp_dir) {
            if avail < total + total / 2 {
                return Err(CoreError::new(IO_ERROR)
                    .with("path", Value::from(temp_dir.to_string_lossy().to_string()))
                    .with("osError", Value::from(DISK_FULL_OS_ERROR)));
            }
        }
    }

    // 解压产物：锁标记先于创建，独占创建冲突递增重试（压缩 D2，与解码产物同形）
    let (zsrc, zsrc_marker, zsrc_out) = create_zsrc_artifact(&temp_dir)
        .map_err(|e| io_error(temp_dir.to_string_lossy().to_string(), &e))?;
    {
        let mut g = inner.lock().unwrap();
        g.zsrc_artifact = Some(zsrc.clone());
        g.zsrc_marker = Some(zsrc_marker);
    }

    // 解压阶段（Stage::Decoding）：进度按解压输出字节，块粒度取消
    enter_stage(shared, Stage::Decoding, estimate);
    let plan_format = inner.lock().unwrap().format;
    let direct_decode = info.kind == CKind::Gzip && plan_format == Format::Dlt;
    if direct_decode {
        // 解压流直解为规范文本：与解码产物同口径，对外行号回退文档行号
        let mut g = inner.lock().unwrap();
        if let Some(desc) = g.descriptor.as_mut() {
            desc.line_numbering = LineNumbering::document();
        }
    }
    let snap_len = inner.lock().unwrap().request.options.dlt_payload_snapshot;
    let mut recorder = DiagRecorder::new(snap_len);
    // gzip+DLT 直解的诊断文件：解码对象 = 解压流（元数据头如实标识，design D4）
    let mut diag = if direct_decode {
        create_diag_file(&temp_dir, &format!("{} (decompressed stream)", open_path))
    } else {
        None
    };
    let mut decoder = DltDecoder::new();
    if let Some(dir) = inner
        .lock()
        .unwrap()
        .request
        .options
        .sidecar
        .as_ref()
        .map(|c| c.dir.clone())
    {
        // 持久长短名缓存（dlt-ctxt-longname-cache design D4）：gzip+DLT 直解同口径
        decoder.set_cache_dir(&dir);
    }
    let mut decode_lines: Vec<String> = Vec::new();
    let mut decode_rows: u64 = 0;
    let mut progress_out: u64 = 0;
    // 相对时间戳旁路（design D3）：跨函数传给通用文本装载（Inner 槽）
    let mut dlt_tms: Vec<Option<u32>> = Vec::new();
    let zsrc_str = zsrc.to_string_lossy().to_string();
    let mut zsrc_writer = std::io::BufWriter::new(zsrc_out);
    let mut sink = |chunk: &[u8]| -> CoreResult<()> {
        progress_out += chunk.len() as u64;
        shared.progress.advance(progress_out);
        if direct_decode {
            decoder.feed(chunk, &mut decode_lines, &mut recorder);
            dlt_tms.extend(decoder.take_tms());
            for line in decode_lines.drain(..) {
                decode_rows += 1;
                std::io::Write::write_all(&mut zsrc_writer, line.as_bytes())
                    .and_then(|_| std::io::Write::write_all(&mut zsrc_writer, b"\n"))
                    .map_err(|e| io_error(zsrc_str.clone(), &e))?;
            }
            Ok(())
        } else {
            std::io::Write::write_all(&mut zsrc_writer, chunk)
                .map_err(|e| io_error(zsrc_str.clone(), &e))
        }
    };
    let noop_progress = &mut |_: u64| {};
    let cancelled = check_cancel_hook(shared);
    let extract_result = match info.kind {
        CKind::Gzip => {
            let src = open_source(open_path).map_err(|e| direct_error(display, &e))?;
            compress::stream_gzip(src, &mut sink, noop_progress, &cancelled)
        }
        CKind::Zip => compress::stream_zip_entry(
            Path::new(open_path),
            entry.as_deref().unwrap_or_default(),
            &mut sink,
            noop_progress,
            &cancelled,
        ),
        CKind::SevenZ => compress::stream_7z_entry(
            Path::new(open_path),
            entry.as_deref().unwrap_or_default(),
            &mut sink,
            noop_progress,
            &cancelled,
        ),
        CKind::TarGz => compress::stream_tar_entry(
            Path::new(open_path),
            entry.as_deref().unwrap_or_default(),
            &mut sink,
            noop_progress,
            &cancelled,
        ),
    };
    drop(sink);
    match extract_result {
        Err(e) => {
            // 提取中断（取消/IO 错误）：诊断收尾照写已记录事件（design D6 取消出口）
            flush_diag(
                &mut diag,
                &recorder,
                decode_rows,
                decoder.stats(),
                shared.cancelled.load(Ordering::SeqCst),
            );
            return Err(e);
        }
        Ok(()) => {}
    }

    // gzip+DLT 单遍直解收尾：finish 余行、首条失败判据（与解码装载同口径）
    if direct_decode {
        decoder.finish(&mut decode_lines, &mut recorder);
        dlt_tms.extend(decoder.take_tms());
        let mut werr = None;
        for line in decode_lines.drain(..) {
            decode_rows += 1;
            if werr.is_none() {
                if let Err(e) = std::io::Write::write_all(&mut zsrc_writer, line.as_bytes())
                    .and_then(|_| std::io::Write::write_all(&mut zsrc_writer, b"\n"))
                {
                    werr = Some(io_error(zsrc_str.clone(), &e));
                }
            }
        }
        let flush_err = std::io::Write::flush(&mut zsrc_writer)
            .err()
            .map(|e| io_error(zsrc_str.clone(), &e));
        drop(zsrc_writer);
        let stats = decoder.stats();
        // 诊断收尾（design D6 三出口同口径，best-effort）
        flush_diag(
            &mut diag,
            &recorder,
            decode_rows,
            stats,
            shared.cancelled.load(Ordering::SeqCst),
        );
        if let Some(e) = werr.or(flush_err) {
            return Err(e);
        }
        if decode_rows == 0 && stats.corrupt_skips + stats.truncated_skips > 0 {
            return Err(with_diag_path(
                CoreError::new(DLT_DECODE_FAILED).with("offset", Value::from(0u64)),
                &diag,
            ));
        }
        {
            let mut g = inner.lock().unwrap();
            if let Some(desc) = g.descriptor.as_mut() {
                desc.warnings = build_warnings(&stats, &recorder);
            }
        }
        // 解码阶段成功完成：合并写回持久长短名映射（design D5；取消 / 失败不写回）
        decoder.persist_ctxt_cache();
        // 直解产物即规范文本产物：装载 src = zsrc
        // 相对时间戳旁路挂槽（design D3）：键 = 产物路径，load_compressed_text 装载后消费
        inner.lock().unwrap().pending_dlt_tms =
            Some((zsrc.to_string_lossy().to_string(), dlt_tms));
        return load_compressed_text(
            inner,
            shared,
            marks,
            &zsrc,
            &identity,
            changed,
            cache,
            cache_hit,
            key,
            plan_encoding,
            override_encoding,
            probe_threshold,
            open_path,
        );
    }
    let flush_err = std::io::Write::flush(&mut zsrc_writer)
        .err()
        .map(|e| io_error(zsrc_str.clone(), &e));
    drop(zsrc_writer);
    if let Some(e) = flush_err {
        return Err(e);
    }
    check_cancel(shared)?;

    // entry 内容判定（压缩 D5）：解压产物头部走既有判定链——DLT 走解码装载，二进制拒收
    {
        let mut pf = open_source(&zsrc_str).map_err(|e| direct_error(&zsrc_str, &e))?;
        let head = probe::read_window(&mut pf, probe_window)
            .map_err(|e| direct_error(&zsrc_str, &e))?;
        drop(pf);
        // 嵌套压缩 entry（压缩 D5 / proposal 非目标）：v1 明确拒收，不递归
        if let Some(family) = compress::detect_family(&head) {
            let name = match family {
                compress::Family::Zip => "Zip",
                compress::Family::SevenZ => "SevenZ",
                compress::Family::Gzip => "Gzip",
            };
            return Err(CoreError::new(UNSUPPORTED_FORMAT).with("format", Value::from(name)));
        }
        if format::detect_format(&head) == Some(format::FormatDetect::Dlt)
            || format::looks_like_dlt_export(&head)
        {
            let r = load_decode(inner, shared, marks, &zsrc_str, false);
            if r.is_ok() {
                // 描述符身份按压缩源字节（压缩 D3）；解码装载会覆写为产物身份，此处纠正
                let mut g = inner.lock().unwrap();
                if let Some(desc) = g.descriptor.as_mut() {
                    desc.identity = Some(identity.clone());
                }
            }
            return r;
        }
        if !probe::sample_is_text(&head, probe_threshold) {
            return Err(reject_unsupported("Binary"));
        }
    }

    load_compressed_text(
        inner,
        shared,
        marks,
        &zsrc,
        &identity,
        changed,
        cache,
        cache_hit,
        key,
        plan_encoding,
        override_encoding,
        probe_threshold,
        open_path,
    )
}

#[allow(clippy::too_many_arguments)]
fn load_compressed_text(
    inner: &Arc<Mutex<Inner>>,
    shared: &Arc<Shared>,
    marks: &Arc<Marks>,
    zsrc: &Path,
    identity: &Identity,
    changed: bool,
    cache: Option<Arc<CacheStore>>,
    cache_hit: Option<Header>,
    key: String,
    plan_encoding: Option<Encoding>,
    override_encoding: Option<Encoding>,
    probe_threshold: f64,
    open_path: &str,
) -> CoreResult<()> {
    let zsrc_str = zsrc.to_string_lossy().to_string();
    let file = Arc::new(open_source(&zsrc_str).map_err(|e| io_error(zsrc_str.clone(), &e))?);
    let size = file
        .metadata()
        .map_err(|e| io_error(zsrc_str.clone(), &e))?
        .len();
    // 编码（压缩 D2）：产物 = 解压后字节，按其判定；显式指定优先，身份未变沿用 plan 判定
    let encoding = match override_encoding {
        Some(enc) => enc,
        None => match plan_encoding {
            Some(enc) if !changed => enc,
            _ => detect_file_encoding(&file, size, probe_threshold),
        },
    };
    {
        let mut g = inner.lock().unwrap();
        g.encoding = encoding;
        if let Some(desc) = g.descriptor.as_mut() {
            desc.encoding = encoding;
            if changed {
                desc.identity = Some(identity.clone());
                desc.load_mode = LoadMode::Progressive;
            }
        }
    }
    let hit = if changed { None } else { cache_hit };
    // 相对时间戳旁路消费（design D3）：槽只由 gzip+DLT 直解挂入，此处无条件取走
    let pending_dlt_tms = inner.lock().unwrap().pending_dlt_tms.take().map(|(_, tms)| tms);
    let decoded = match hit {
        Some(_header) => cache
            .as_ref()
            .and_then(|store| store.load(&key, identity, encoding)),
        None => None,
    };
    let (payload, doc_size, pending) = match decoded {
        Some(p) => (Arc::new(p), size, None),
        // 压缩源专用解析：读取上限 = 解压产物大小（identity.size 是压缩文件大小，
        // 不能作产物读取上限）；缓存身份 = 压缩文件字节（压缩 D3），键带 entry 维度
        None => parse_compressed_source(
            inner, shared, &key, &file, identity, encoding, &cache, size, open_path,
            pending_dlt_tms,
        )?,
    };
    check_cancel(shared)?;
    let for_restore = Arc::clone(&payload);
    store_result(inner, shared, payload, doc_size, file)?;
    if let Some(cache) = cache.as_ref() {
        let path = cache.marks_path(&key);
        marks_persist::load_into(&path, identity, &for_restore, marks);
        check_cancel(shared)?;
        install_marks_writer(inner, shared, marks, path, identity, &for_restore);
    }
    inner.lock().unwrap().pending_save = pending;
    Ok(())
}

/// 压缩源专用解析（压缩 change D2/D3）：与 `parse_source` 同构，差异两点——
/// 读取上限取调用方给出的产物大小；sidecar 身份用压缩文件字节（before/after 一致），
/// 使缓存键口径与 plan 探测 / 装载命中一致。
#[allow(clippy::too_many_arguments)]
fn parse_compressed_source(
    inner: &Arc<Mutex<Inner>>,
    shared: &Arc<Shared>,
    display: &str,
    file: &File,
    identity: &Identity,
    encoding: Encoding,
    cache: &Option<Arc<CacheStore>>,
    size: u64,
    open_path: &str,
    dlt_tms: Option<Vec<Option<u32>>>,
) -> CoreResult<(Arc<Payload>, u64, Option<PendingSave>)> {
    enter_stage(shared, Stage::Indexing, Some(size));
    let (payload, segments) = stream_load(
        file,
        display,
        size,
        encoding,
        shared.chunk_sizes(),
        &shared.progress,
        &check_cancel_hook(shared),
        &pause_hook(shared),
        &|segs| shared.live.publish(segs, Arc::new(LiveMeta::default())),
    )?;
    shared.live.publish(segments, Arc::new(LiveMeta::default()));
    // 相对时间戳注入（design D3）：行数与产物行一一对应才注入，否则整体跳过；
    // 二进制源清零数值时间戳两字段（时间戳列由 tm 承载，MUST NOT 折算补值）
    let mut payload = payload;
    if let (Some(tms), Some(dlt)) = (dlt_tms.as_ref(), payload.dlt.as_mut()) {
        if dlt.ts_secs.len() == tms.len() {
            dlt.tms = tms.iter().map(|tm| tm.unwrap_or(0)).collect();
            dlt.has_tm = tms.iter().map(|tm| tm.is_some()).collect();
            dlt.ts_secs = vec![0; dlt.ts_secs.len()];
            dlt.ts_micros = vec![0; dlt.ts_micros.len()];
        }
    }
    let payload = Arc::new(payload);
    let mut pending = None;
    if let Some(store) = cache {
        {
            let mut g = inner.lock().unwrap();
            if g.cache_marked.is_none() {
                store.mark_in_use(display, encoding);
                g.cache_marked = Some(encoding);
            }
        }
        // after = 再取一次压缩源身份：装载期间源文件未变才落盘（与直读同语义）
        let after = Identity::capture(Path::new(open_path)).ok();
        if after.as_ref() == Some(identity) {
            pending = Some(PendingSave {
                store: store.clone(),
                display: display.to_string(),
                before: identity.clone(),
                after: identity.clone(),
                payload: Arc::clone(&payload),
                encoding,
            });
        }
    }
    Ok((payload, size, pending))
}

/// 行数守卫：超过本代上限一律走既有失败通道，不新增公开错误码。
fn check_row_limit(rows: usize, limit: usize) -> CoreResult<()> {
    if rows > limit {
        Err(CoreError::new(FAILED))
    } else {
        Ok(())
    }
}

fn store_result(
    inner: &Arc<Mutex<Inner>>,
    shared: &Shared,
    payload: Arc<Payload>,
    doc_size: u64,
    source_file: Arc<File>,
) -> CoreResult<()> {
    check_row_limit(payload.row_count(), shared.max_rows())?;
    let rows = payload.row_count() as u64;
    shared.rows.store(rows, Ordering::SeqCst);
    shared.doc_size.store(doc_size, Ordering::SeqCst);
    let mut g = inner.lock().unwrap();
    if let Some(desc) = g.descriptor.as_mut() {
        desc.row_count = rows;
        desc.doc_size = doc_size;
        // 物理行源的跳过行区间随索引结果下发（回退文档行号的源不携带）
        if desc.line_numbering.physical {
            desc.line_numbering.skipped = payload.skipped.clone();
        }
    }
    g.payload = Some(payload);
    g.source_file = Some(source_file);
    Ok(())
}

// ── 本地解码装载（design D5 / D12 / D14）──

/// 解码装载入口（直读 `.dlt` 源）：解码源 = 用户所选源文件本体。
fn load_decode_local(
    inner: &Arc<Mutex<Inner>>,
    shared: &Arc<Shared>,
    marks: &Arc<Marks>,
) -> CoreResult<()> {
    let open_path = {
        let g = inner.lock().unwrap();
        open_path_for(&g.request.path.clone().unwrap())
    };
    load_decode(inner, shared, marks, &open_path, false)
}

/// 解码装载主体：流式解码产出规范文本临时产物，再走既有索引路径（两遍 I/O，D12）。
/// `decode_src` 为解码对象（直读 `.dlt` 本体或暂存副本）；`from_spool` 表示暂存副本判出。
#[allow(clippy::too_many_arguments)]
fn load_decode(
    inner: &Arc<Mutex<Inner>>,
    shared: &Arc<Shared>,
    _marks: &Arc<Marks>,
    decode_src: &str,
    from_spool: bool,
) -> CoreResult<()> {
    let temp_dir = inner.lock().unwrap().request.options.temp_dir.clone();
    let total = fs::metadata(decode_src)
        .map(|m| m.len())
        .map_err(|e| io_error(decode_src.to_string(), &e))?;

    // commit 受理前口径的磁盘预检（规范「解码产物生命周期」）：估算需求 = 源大小 × 1.5，
    // 不足报错不开始解码，MUST NOT 自动清理腾挪
    if let Some(avail) = available_space(&temp_dir) {
        if avail < total + total / 2 {
            return Err(CoreError::new(IO_ERROR)
                .with("path", Value::from(temp_dir.to_string_lossy().to_string()))
                .with("osError", Value::from(DISK_FULL_OS_ERROR)));
        }
    }

    // 锁标记先于产物创建；产物独占创建（冲突递增重试，与采集同形，design D5）
    let (artifact, marker, out) = create_decode_artifact(&temp_dir)
        .map_err(|e| io_error(temp_dir.to_string_lossy().to_string(), &e))?;
    {
        let mut g = inner.lock().unwrap();
        g.decode_artifact = Some(artifact.clone());
        g.decode_marker = Some(marker);
        g.encoding = Encoding::Utf8;
        if let Some(desc) = g.descriptor.as_mut() {
            desc.format = Format::Dlt;
            desc.encoding = Encoding::Utf8;
            desc.load_mode = LoadMode::Progressive;
            // 解码产物是宿主不可寻址的中间文本：对外行号回退文档行号
            desc.line_numbering = LineNumbering::document();
            if !from_spool {
                // 装载开始复核身份（规范「三轴源描述」：本地解码源复核后更新）
                if let Ok(identity) = Identity::capture(Path::new(decode_src)) {
                    desc.identity = Some(identity);
                }
            }
            desc.source_path = artifact.to_string_lossy().to_string();
            desc.lease_id = artifact
                .file_stem()
                .map(|s| s.to_string_lossy().to_string());
        }
    }

    // 解码阶段：字节进度、记录粒度取消（规范「解码进度与取消」）
    enter_stage(shared, Stage::Decoding, Some(total));
    let mut src = open_source(decode_src).map_err(|e| io_error(decode_src.to_string(), &e))?;
    let snap_len = inner.lock().unwrap().request.options.dlt_payload_snapshot;
    let mut recorder = DiagRecorder::new(snap_len);
    // 诊断文件 best-effort（design D1/D2）：创建失败不影响解码，事件仅入分桶
    let mut diag = create_diag_file(&temp_dir, decode_src);
    // 持久长短名缓存（dlt-ctxt-longname-cache design D4）：宿主打开配置的缓存目录
    // 由内核托管固定名映射文件，宿主零接线；未提供目录时纯会话内映射。
    let cache_dir = inner
        .lock()
        .unwrap()
        .request
        .options
        .sidecar
        .as_ref()
        .map(|c| c.dir.clone());
    let mut decoder = DltDecoder::new();
    if let Some(dir) = &cache_dir {
        decoder.set_cache_dir(dir);
    }
    let mut writer = std::io::BufWriter::new(out);
    let mut lines: Vec<String> = Vec::new();
    let mut buf = vec![0u8; DECODE_BLOCK_BYTES];
    let mut off: u64 = 0;
    let mut rows: u64 = 0;
    // 相对时间戳旁路（design D3）：与产物行序一一对应，装载收尾注入 DltMeta
    let mut dlt_tms: Vec<Option<u32>> = Vec::new();
    let decode_result = 'decode: loop {
        if shared.cancelled.load(Ordering::SeqCst) {
            break 'decode Err(CoreError::new(CLOSED));
        }
        let want = DECODE_BLOCK_BYTES.min((total - off).max(0) as usize);
        if want == 0 {
            break 'decode Ok(());
        }
        let read = match std::io::Read::read(&mut src, &mut buf[..want]) {
            Ok(n) => n,
            Err(e) => break 'decode Err(io_error(decode_src.to_string(), &e)),
        };
        if read == 0 {
            break 'decode Ok(());
        }
        decoder.feed(&buf[..read], &mut lines, &mut recorder);
        off += read as u64;
        dlt_tms.extend(decoder.take_tms());
        for line in lines.drain(..) {
            rows += 1;
            if let Err(e) = std::io::Write::write_all(&mut writer, line.as_bytes())
                .and_then(|_| std::io::Write::write_all(&mut writer, b"\n"))
            {
                break 'decode Err(io_error(artifact.to_string_lossy().to_string(), &e));
            }
        }
        shared.progress.advance(off);
    };
    let result = match decode_result {
        Err(e) => Err(e),
        Ok(()) => {
            decoder.finish(&mut lines, &mut recorder);
            dlt_tms.extend(decoder.take_tms());
            let mut write_err = None;
            for line in lines.drain(..) {
                rows += 1;
                if write_err.is_none() {
                    if let Err(e) = std::io::Write::write_all(&mut writer, line.as_bytes())
                        .and_then(|_| std::io::Write::write_all(&mut writer, b"\n"))
                    {
                        write_err = Some(io_error(artifact.to_string_lossy().to_string(), &e));
                    }
                }
            }
            if let Some(e) = write_err {
                Err(e)
            } else if let Err(e) = std::io::Write::flush(&mut writer) {
                Err(io_error(artifact.to_string_lossy().to_string(), &e))
            } else {
                let stats = decoder.stats();
                // 首条失败不打开（规范「重同步与损坏计数」）：零行 + 存在跳过 = 首条失败
                if rows == 0 && stats.corrupt_skips + stats.truncated_skips > 0 {
                    Err(with_diag_path(
                        CoreError::new(DLT_DECODE_FAILED).with("offset", Value::from(0u64)),
                        &diag,
                    ))
                } else {
                    Ok(stats)
                }
            }
        }
    };
    // 诊断收尾（design D6 三出口同口径，best-effort）
    flush_diag(
        &mut diag,
        &recorder,
        rows,
        decoder.stats(),
        shared.cancelled.load(Ordering::SeqCst),
    );
    drop(writer);
    let stats = match result {
        Ok(stats) => {
            // 解码阶段成功完成：合并写回持久长短名映射（design D5；取消 / 失败不写回）
            decoder.persist_ctxt_cache();
            stats
        }
        Err(e) => return Err(e),
    };

    // 警告计数随描述快照更新（design D7）
    {
        let mut g = inner.lock().unwrap();
        if let Some(desc) = g.descriptor.as_mut() {
            desc.warnings = build_warnings(&stats, &recorder);
        }
    }

    // 索引阶段：复用既有流式装载路径（同一条索引路径，零 DLT 分支）
    let artifact_display = artifact.to_string_lossy().to_string();
    let file = Arc::new(open_source(&artifact_display).map_err(|e| io_error(artifact_display.clone(), &e))?);
    let size = file
        .metadata()
        .map_err(|e| io_error(artifact_display.clone(), &e))?
        .len();
    enter_stage(shared, Stage::Indexing, Some(size));
    let (payload, segments) = stream_load(
        &file,
        &artifact_display,
        size,
        Encoding::Utf8,
        shared.chunk_sizes(),
        &shared.progress,
        &check_cancel_hook(shared),
        &pause_hook(shared),
        &|segs| shared.live.publish(segs, Arc::new(LiveMeta::default())),
    )?;
    shared.live.publish(segments, Arc::new(LiveMeta::default()));
    // 相对时间戳注入（design D3）：行数与产物行一一对应才注入，否则整体跳过；
    // 二进制源清零数值时间戳两字段（时间戳列由 tm 承载，MUST NOT 折算补值）
    let mut payload = payload;
    if let Some(dlt) = payload.dlt.as_mut() {
        if dlt.ts_secs.len() == dlt_tms.len() {
            dlt.tms = dlt_tms.iter().map(|tm| tm.unwrap_or(0)).collect();
            dlt.has_tm = dlt_tms.iter().map(|tm| tm.is_some()).collect();
            dlt.ts_secs = vec![0; dlt.ts_secs.len()];
            dlt.ts_micros = vec![0; dlt.ts_micros.len()];
        }
    }
    check_cancel(shared)?;
    store_result(inner, shared, Arc::new(payload), size, file)?;
    Ok(())
}

/// 警告计数组装：有跳过才产码，无警告为空集合。聚合口径两码在前，
/// 细分原因码（只追加族）随后（spec「细分原因码随描述可读」）。
fn build_warnings(stats: &DecodeStats, recorder: &DiagRecorder) -> Vec<WarningEntry> {
    let mut warnings = Vec::new();
    if stats.corrupt_skips > 0 {
        warnings.push(WarningEntry {
            code: WIRE_DLT_RECORD_SKIPPED,
            count: stats.corrupt_skips,
        });
    }
    if stats.truncated_skips > 0 {
        warnings.push(WarningEntry {
            code: WIRE_DLT_TRUNCATED,
            count: stats.truncated_skips,
        });
    }
    for reason in FailReason::ALL {
        let (count, _) = recorder.bucket(reason);
        if count > 0 {
            warnings.push(WarningEntry {
                code: reason.wire(),
                count,
            });
        }
    }
    warnings
}

/// 先取得同名锁标记、再独占创建解码产物（design D5）；已存在则递增序号重试。
fn create_decode_artifact(temp: &Path) -> std::io::Result<(PathBuf, File, File)> {
    fs::create_dir_all(temp)?;
    loop {
        let path = planned_dlt_path(temp);
        let marker_path = locks::marker_path(&path);
        let marker = match locks::claim(&path) {
            Ok(m) => m,
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(e) => return Err(e),
        };
        let mut opts = File::options();
        opts.write(true).create_new(true);
        match opts.open(&path) {
            Ok(file) => return Ok((path, marker, file)),
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => {
                drop(marker);
                let _ = fs::remove_file(&marker_path);
            }
            Err(e) => {
                drop(marker);
                let _ = fs::remove_file(&marker_path);
                return Err(e);
            }
        }
    }
}

fn planned_dlt_path(temp: &Path) -> PathBuf {
    temp.join(format!("logcat_dlt_{}", next_seq()))
}

/// 解压产物命名（压缩 change D2）：`logcat_zsrc_<序号>`，maintain 按前缀识别回收。
fn planned_zsrc_path(temp: &Path) -> PathBuf {
    temp.join(format!("logcat_zsrc_{}", next_seq()))
}

/// 诊断文件命名（dlt-decode-diagnostics design D1）：`logcat_dtdiag_<纯数字>`，
/// 无扩展名与解码产物同风格；maintain 按前缀识别回收。
fn planned_dtdiag_path(temp: &Path) -> PathBuf {
    temp.join(format!("logcat_dtdiag_{}", next_seq()))
}

/// 诊断文件独占创建（best-effort，design D2/D6）：不创建锁标记（不领租约，源关闭/
/// 取消/失败收尾均不删除）；冲突递增重试，创建失败返回 None 静默放弃。
/// 文件以元数据头起始：格式版本、解码对象标识、生成时间。
type DiagFile = (PathBuf, std::io::BufWriter<std::fs::File>);

fn create_diag_file(temp: &Path, decode_src: &str) -> Option<DiagFile> {
    for _ in 0..8 {
        let path = planned_dtdiag_path(temp);
        match std::fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&path)
        {
            Ok(file) => {
                let mut w = std::io::BufWriter::new(file);
                let ts = std::time::SystemTime::now()
                    .duration_since(std::time::UNIX_EPOCH)
                    .map(|d| d.as_secs())
                    .unwrap_or(0);
                let _ = std::io::Write::write_all(&mut w, b"# dlt-diag v1\n");
                let _ = std::io::Write::write_all(
                    &mut w,
                    format!("# object {}\n", decode_src).as_bytes(),
                );
                let _ = std::io::Write::write_all(&mut w, format!("# time {}\n", ts).as_bytes());
                return Some((path, w));
            }
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(_) => return None,
        }
    }
    None
}

/// 诊断收尾（design D6 三出口同口径：正常完成 / 终态失败 / 取消）：
/// 细节行 + 汇总段，best-effort 静默吞写错误。取消时汇总段标注未完整解码。
fn flush_diag(
    diag: &mut Option<DiagFile>,
    recorder: &DiagRecorder,
    rows: u64,
    stats: DecodeStats,
    cancelled: bool,
) {
    use std::io::Write;
    let Some((_, w)) = diag.as_mut() else {
        return;
    };
    for line in recorder.details() {
        let _ = w.write_all(line.as_bytes()).and_then(|_| w.write_all(b"\n"));
    }
    let _ = w.write_all(b"# summary\n");
    let _ = w.write_all(format!("# rows {}\n", rows).as_bytes());
    if cancelled {
        let _ = w.write_all(b"# cancelled true\n");
    }
    for reason in FailReason::ALL {
        let (count, first) = recorder.bucket(reason);
        if count > 0 {
            let _ = w.write_all(
                format!("# {} count={} first={}\n", reason.wire(), count, first).as_bytes(),
            );
        }
    }
    let _ = w.write_all(
        format!("# {} total={}\n", WIRE_DLT_RECORD_SKIPPED, stats.corrupt_skips).as_bytes(),
    );
    let _ = w.write_all(
        format!("# {} total={}\n", WIRE_DLT_TRUNCATED, stats.truncated_skips).as_bytes(),
    );
    let _ = w.flush();
}

/// DLT 终态错误附诊断文件路径字段（design D7）：仅当诊断文件创建成功；
/// 不改源描述显示路径口径。
fn with_diag_path(mut err: CoreError, diag: &Option<DiagFile>) -> CoreError {
    if let Some((p, _)) = diag {
        err = err.with("diagPath", Value::from(p.to_string_lossy().to_string()));
    }
    err
}

/// 先取得同名锁标记、再独占创建解压产物（与解码产物同形）。
fn create_zsrc_artifact(temp: &Path) -> std::io::Result<(PathBuf, File, File)> {
    fs::create_dir_all(temp)?;
    loop {
        let path = planned_zsrc_path(temp);
        let marker_path = locks::marker_path(&path);
        let marker = match locks::claim(&path) {
            Ok(m) => m,
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(e) => return Err(e),
        };
        let mut opts = File::options();
        opts.write(true).read(true).create_new(true);
        match opts.open(&path) {
            Ok(file) => return Ok((path, marker, file)),
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => {
                drop(marker);
                let _ = fs::remove_file(&marker_path);
            }
            Err(e) => {
                drop(marker);
                let _ = fs::remove_file(&marker_path);
                return Err(e);
            }
        }
    }
}

/// 压缩源缓存键：显示路径 + entry 维度（压缩 D3）——不同 entry 天然隔离。
fn cache_key(display: &str, entry: Option<&str>) -> String {
    match entry {
        Some(e) => format!("{}\u{1f}{}", display, e),
        None => display.to_string(),
    }
}

/// Windows ERROR_DISK_FULL（磁盘预检不足时的 osError 参数值）。
const DISK_FULL_OS_ERROR: i64 = 28;
/// 解码流式块大小：256 KiB（取消粒度受其影响的记录级上限近似）。
const DECODE_BLOCK_BYTES: usize = 256 * 1024;

/// 临时目录所在卷可用空间（Windows）；不可得返回 None（跳过预检，不构成失败）。
#[cfg(windows)]
fn available_space(path: &Path) -> Option<u64> {
    use windows_sys::Win32::Storage::FileSystem::GetDiskFreeSpaceExW;
    let wide: Vec<u16> = path
        .as_os_str()
        .to_string_lossy()
        .encode_utf16()
        .chain(std::iter::once(0))
        .collect();
    let mut free_to_caller: u64 = 0;
    let mut total: u64 = 0;
    let mut total_free: u64 = 0;
    let ok = unsafe {
        GetDiskFreeSpaceExW(
            wide.as_ptr(),
            &mut free_to_caller,
            &mut total,
            &mut total_free,
        )
    };
    (ok != 0).then_some(free_to_caller)
}

#[cfg(not(windows))]
fn available_space(_path: &Path) -> Option<u64> {
    None
}


/// 装载成功后把 sidecar 落盘交后台线程：Done 事件已发，退出不等待，失败静默。
/// 非关键写线程（Q1 甲）：panic 只结束该线程，不作废句柄、不发 panic 事件。
fn spawn_pending_save(inner: &Arc<Mutex<Inner>>, shared: &Arc<Shared>) {
    let job = lock_inner(inner).pending_save.take();
    let Some(job) = job else {
        return;
    };
    #[cfg(test)]
    let inject_panic = shared.panic_in_pending_save.load(Ordering::SeqCst);
    let shared_ref = Arc::clone(shared);
    std::thread::spawn(move || {
        let _ = panic::catch_unwind(AssertUnwindSafe(|| {
            #[cfg(test)]
            if inject_panic {
                panic!("injected pending save panic");
            }
            #[cfg(test)]
            {
                let ms = FLUSH_DELAY_MS.load(Ordering::SeqCst);
                if ms > 0 {
                    std::thread::sleep(std::time::Duration::from_millis(ms));
                }
            }
            let PendingSave {
                store,
                display,
                before,
                after,
                payload,
                encoding,
            } = job;
            // 落盘线程启动前已被取消：直接放弃，不产生侧车。
            if shared_ref.cancel_requested.load(Ordering::SeqCst) {
                return;
            }
            let _ = store.save(&display, Some(&before), &after, &payload, encoding);
            // 落盘期间才到取消：删除本条，避免「取消后仍留下完整侧车」。
            if shared_ref.cancel_requested.load(Ordering::SeqCst) {
                store.discard(&display, encoding);
            }
        }));
    });
}

#[cfg(test)]
static FLUSH_DELAY_MS: std::sync::atomic::AtomicU64 = std::sync::atomic::AtomicU64::new(0);

#[cfg(test)]
pub(crate) fn set_flush_delay_ms(ms: u64) {
    FLUSH_DELAY_MS.store(ms, Ordering::SeqCst);
}

#[cfg(test)]
static MARKS_DEBOUNCE_MS: AtomicU64 = AtomicU64::new(500);

#[cfg(test)]
pub(crate) fn set_marks_debounce_ms(ms: u64) {
    MARKS_DEBOUNCE_MS.store(ms, Ordering::SeqCst);
}

fn marks_debounce_ms() -> u64 {
    #[cfg(test)]
    {
        MARKS_DEBOUNCE_MS.load(Ordering::SeqCst)
    }
    #[cfg(not(test))]
    {
        500
    }
}

/// 发布 `Loaded` 之前安装写线程；安装时再次检查取消，覆盖「装载期间才安装」的竞态。
fn install_marks_writer(
    inner: &Arc<Mutex<Inner>>,
    shared: &Arc<Shared>,
    marks: &Arc<Marks>,
    path: PathBuf,
    identity: &Identity,
    payload: &Arc<Payload>,
) {
    let signal = Arc::new(WriterSignal::default());
    let warned = Arc::new(AtomicBool::new(false));
    let writer = Arc::new(MarksWriter {
        signal: Arc::clone(&signal),
        warned: Arc::clone(&warned),
        handle: Mutex::new(None),
    });
    let mut g = inner.lock().unwrap();
    if g.marks_writer.is_some() || shared.cancelled.load(Ordering::SeqCst) {
        return;
    }
    let loop_marks = Arc::clone(marks);
    let loop_payload = Arc::clone(payload);
    let loop_shared = Arc::clone(shared);
    let size = identity.size;
    let head_hash = identity.head_hash;
    let handle = std::thread::spawn(move || {
        let _ = panic::catch_unwind(AssertUnwindSafe(|| {
            marks_writer_loop(
                loop_marks,
                loop_payload,
                path,
                size,
                head_hash,
                loop_shared,
                signal,
                warned,
            )
        }));
    });
    *tolerant_lock(&writer.handle) = Some(handle);
    g.marks_writer = Some(writer);
}

fn marks_writer_loop(
    marks: Arc<Marks>,
    payload: Arc<Payload>,
    path: PathBuf,
    size: u64,
    head_hash: u64,
    shared: Arc<Shared>,
    signal: Arc<WriterSignal>,
    warned: Arc<AtomicBool>,
) {
    #[cfg(test)]
    if shared.panic_in_marks_writer.load(Ordering::SeqCst) {
        panic!("injected marks writer panic");
    }
    loop {
        {
            let mut guard = signal.lock.lock().unwrap();
            while !signal.stop.load(Ordering::SeqCst) && !marks.is_dirty() {
                guard = signal.cv.wait(guard).unwrap();
            }
        }
        if signal.stop.load(Ordering::SeqCst) {
            break;
        }
        let deadline = Instant::now() + Duration::from_millis(marks_debounce_ms());
        let mut guard = signal.lock.lock().unwrap();
        loop {
            if signal.stop.load(Ordering::SeqCst) {
                break;
            }
            let now = Instant::now();
            if now >= deadline {
                break;
            }
            let (next, _) = signal.cv.wait_timeout(guard, deadline - now).unwrap();
            guard = next;
        }
        drop(guard);
        if signal.stop.load(Ordering::SeqCst) {
            break;
        }
        if let Some(rows) = marks.take_dirty_snapshot() {
            if let Err(e) = write_marks(&path, size, head_hash, &payload, &rows) {
                if !warned.swap(true, Ordering::SeqCst) {
                    shared.events.push(Event::Warning {
                        kind: "marksPersistFailed",
                        params: json!({
                            "path": path.to_string_lossy(),
                            "osError": e.raw_os_error().unwrap_or(0),
                        }),
                    });
                }
            }
        }
    }
    if signal.flush.load(Ordering::SeqCst) {
        if let Some(rows) = marks.take_dirty_snapshot() {
            let _ = write_marks(&path, size, head_hash, &payload, &rows);
        }
    }
}

fn write_marks(
    path: &Path,
    size: u64,
    head_hash: u64,
    payload: &Payload,
    rows: &[u32],
) -> std::io::Result<()> {
    let entries: Vec<marks_persist::Entry> = rows
        .iter()
        .filter(|&&row| (row as usize) < payload.row_count())
        .map(|&row| {
            let i = row as usize;
            marks_persist::Entry {
                row,
                offs: payload.offs[i],
                len: payload.lens[i],
            }
        })
        .collect();
    marks_persist::save(
        path,
        size,
        head_hash,
        payload.row_count() as u32,
        &entries,
    )
}

// ── 消化线程 ──

fn spawn_consumer(
    rx: Receiver<Batch>,
    file: Arc<File>,
    path: PathBuf,
    shared: Arc<Shared>,
) -> JoinHandle<()> {
    let recovery = Arc::clone(&shared);
    std::thread::spawn(move || {
        let outcome = panic::catch_unwind(AssertUnwindSafe(|| consume(rx, file, path, shared)));
        if outcome.is_err() {
            poison_if_active(&recovery);
        }
        // 作废事件先于唤醒（D3）；正常结束路径的重复置位是幂等的。
        recovery.consumer_finished();
    })
}

fn consume(rx: Receiver<Batch>, file: Arc<File>, path: PathBuf, shared: Arc<Shared>) {
    // 与句柄共享同一文件对象：读写都走显式偏移，不依赖共享游标（Windows 定位读会挪游标）。
    let file: &File = &file;
    #[cfg(test)]
    if shared.panic_in_consume.load(Ordering::SeqCst) {
        panic!("injected consume panic");
    }
    let mut indexer = Indexer::new();
    let mut written = 0u64;
    let mut prev_rows = 0u64;
    let mut failed = false;

    while let Ok(batch) = rx.recv() {
        let n = batch.len() as u64;
        if shared.discard.load(Ordering::SeqCst) || failed || batch.is_empty() {
            take_queued(&shared, n);
            continue;
        }
        #[cfg(test)]
        if shared.slow_consume.load(Ordering::SeqCst) {
            std::thread::sleep(std::time::Duration::from_millis(3));
        }
        shared.wait_consume_gate();

        let mut write_failed = None;
        for line in &batch {
            #[cfg(test)]
            if shared.fail_writes.load(Ordering::SeqCst) {
                write_failed = Some(std::io::Error::from_raw_os_error(5));
                break;
            }
            let mut buf = Vec::with_capacity(line.len() + 2);
            buf.extend_from_slice(line);
            buf.extend_from_slice(b"\r\n");
            if let Err(e) = crate::identity::write_exact_at(file, &buf, written) {
                write_failed = Some(e);
                break;
            }
            indexer.add_line(line, written);
            written += (line.len() + 2) as u64;
        }

        if let Some(e) = write_failed {
            failed = true;
            shared.discard.store(true, Ordering::SeqCst);
            shared.queued_rows.store(0, Ordering::SeqCst);
            emit_terminal(
                &shared,
                State::Failed,
                Event::Error(
                    CoreError::new(IO_ERROR)
                        .with("path", Value::from(path.to_string_lossy().to_string()))
                        .with("osError", Value::from(e.raw_os_error().unwrap_or(0))),
                ),
            );
            continue;
        }

        // 每批冻结并发布段与字典：采集在途也可按行快照读取与取页。
        // 登记锁保证开启回填与发布互斥；活动查询在同一临界区内完成增量判定。
        #[cfg(test)]
        shared.publish_attempts.fetch_add(1, Ordering::SeqCst);
        let publish_gate = shared.live_query.lock_publish();
        indexer.freeze();
        let snapshot = Arc::new(LiveSnapshot {
            segments: indexer.frozen().to_vec(),
            meta: indexer.live_meta(),
            finalized: false,
        });
        shared.live.publish_snapshot(Arc::clone(&snapshot));
        let rows = indexer.row_count();
        shared.rows.store(rows, Ordering::SeqCst);
        shared.doc_size.store(written, Ordering::SeqCst);
        let mut filter_outcome = None;
        if let LiveQuerySlot::Active(_, query) = &*publish_gate {
            filter_outcome = query.append_snapshot(snapshot).ok();
        }
        drop(publish_gate);
        {
            // 与 stop 的「入排空快照」互斥：本批要么计入快照，要么计入排空 value。
            let _drain = shared.drain_sync.lock().unwrap();
            let draining = shared.progress.stage() == Stage::Draining;
            take_queued(&shared, n);
            if draining {
                shared.progress.add(n);
            } else {
                shared.progress.advance(rows);
            }
        }
        if rows > prev_rows {
            shared.events.push(Event::Appended {
                rows: rows - prev_rows,
                total_rows: rows,
            });
            prev_rows = rows;
        }
        // 过滤视图变更事件先于本批其他交付跟在增量事件之后，且只含计数。
        if let Some(outcome) = filter_outcome {
            if outcome.matched > 0 {
                shared.events.push(Event::FilterAppended {
                    matched_rows: outcome.matched as u64,
                    matched_total_rows: outcome.matched_total,
                    doc_total_rows: outcome.doc_total,
                });
            }
        }
    }
    // 正常排空（未写失败、未被丢弃）才定稿末尾崩溃头并重发快照（D7）；
    // 失败/关闭路径保留最后一次成功批的快照。
    if !failed && !shared.discard.load(Ordering::SeqCst) {
        let publish_gate = shared.live_query.lock_publish();
        indexer.finish_pending();
        indexer.freeze();
        let snapshot = Arc::new(LiveSnapshot {
            segments: indexer.frozen().to_vec(),
            meta: indexer.live_meta(),
            finalized: true,
        });
        shared.live.publish_snapshot(Arc::clone(&snapshot));
        // 定稿快照同批同步到活动查询（崩溃摘要与采集页一致，D5/D6）：补判尾部并按需产生事件。
        let mut filter_outcome = None;
        if let LiveQuerySlot::Active(_, query) = &*publish_gate {
            filter_outcome = query.append_snapshot(snapshot).ok();
        }
        drop(publish_gate);
        if let Some(outcome) = filter_outcome {
            if outcome.matched > 0 {
                shared.events.push(Event::FilterAppended {
                    matched_rows: outcome.matched as u64,
                    matched_total_rows: outcome.matched_total,
                    doc_total_rows: outcome.doc_total,
                });
            }
        }
        // 停止后排空完成的定稿结果留给 promote 一次性结算；失败/丢弃不写。
        *tolerant_lock(&shared.settle) = Some(indexer);
    }
    shared.consumer_finished();
}

fn take_queued(shared: &Shared, n: u64) {
    let mut current = shared.queued_rows.load(Ordering::SeqCst);
    loop {
        let next = current.saturating_sub(n);
        match shared.queued_rows.compare_exchange(
            current,
            next,
            Ordering::SeqCst,
            Ordering::SeqCst,
        ) {
            Ok(_) => break,
            Err(actual) => current = actual,
        }
    }
}

// ── 命名（D7）──

static SEQ: AtomicU64 = AtomicU64::new(0);

fn next_seq() -> u64 {
    SEQ.fetch_add(1, Ordering::SeqCst) + 1
}

/// 测试用：把全局序号拨到指定值，便于构造命名冲突。
#[cfg(test)]
fn set_seq_for_test(v: u64) {
    SEQ.store(v, Ordering::SeqCst);
}

fn spool_file_name(display: &str) -> String {
    Path::new(display)
        .file_name()
        .map(|s| s.to_string_lossy().to_string())
        .filter(|s| !s.is_empty())
        .unwrap_or_else(|| "spool.log".to_string())
}

fn planned_spool_path(temp: &Path, display: &str) -> PathBuf {
    temp.join(format!("logcat_spool_{}", next_seq()))
        .join(spool_file_name(display))
}

/// 先取得同名锁标记、再独占创建暂存目录（D7）；已存在则递增序号重试。
fn reserve_spool(temp: &Path, display: &str) -> std::io::Result<(PathBuf, File, PathBuf)> {
    fs::create_dir_all(temp)?;
    loop {
        let dir = temp.join(format!("logcat_spool_{}", next_seq()));
        let marker_path = locks::marker_path(&dir);
        let marker = match locks::claim(&dir) {
            Ok(m) => m,
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(e) => return Err(e),
        };
        match fs::create_dir(&dir) {
            Ok(()) => return Ok((dir.clone(), marker, dir.join(spool_file_name(display)))),
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => {
                drop(marker);
                let _ = fs::remove_file(&marker_path);
            }
            Err(e) => {
                drop(marker);
                let _ = fs::remove_file(&marker_path);
                return Err(e);
            }
        }
    }
}

/// 先取得同名锁标记、再独占创建采集文件（D7）；已存在则递增序号重试。
fn create_capture(temp: &Path) -> std::io::Result<(PathBuf, File, File)> {
    fs::create_dir_all(temp)?;
    loop {
        let path = planned_capture_path(temp);
        let marker_path = locks::marker_path(&path);
        let marker = match locks::claim(&path) {
            Ok(m) => m,
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(e) => return Err(e),
        };
        // 读 + 写：写走顺序指针，读走定位读，同一句柄两用（D5）；
        // Windows 上额外共享删除，保证改名/删除不被绑定句柄挡住。
        let mut opts = File::options();
        opts.read(true).write(true).create_new(true);
        #[cfg(windows)]
        {
            use std::os::windows::fs::OpenOptionsExt;
            const SHARE_ALL: u32 = 0x1 | 0x2 | 0x4; // READ | WRITE | DELETE
            opts.share_mode(SHARE_ALL);
        }
        match opts.open(&path) {
            Ok(file) => return Ok((path, marker, file)),
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => {
                drop(marker);
                let _ = fs::remove_file(&marker_path);
            }
            Err(e) => {
                drop(marker);
                let _ = fs::remove_file(&marker_path);
                return Err(e);
            }
        }
    }
}

fn planned_capture_path(temp: &Path) -> PathBuf {
    temp.join(format!(
        "logcat_live_{}_{}.log",
        compact_timestamp(),
        next_seq()
    ))
}

fn compact_timestamp() -> String {
    let secs = SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs();
    let days = (secs / 86_400) as i64;
    let rem = secs % 86_400;
    let (y, m, d) = civil_from_days(days);
    format!(
        "{:04}{:02}{:02}_{:02}{:02}{:02}",
        y,
        m,
        d,
        rem / 3600,
        (rem % 3600) / 60,
        rem % 60
    )
}

/// Howard Hinnant 的 civil_from_days：天数 → (年, 月, 日)。
pub(crate) fn civil_from_days(days: i64) -> (i64, u32, u32) {
    let z = days + 719_468;
    let era = if z >= 0 { z } else { z - 146_096 } / 146_097;
    let doe = z - era * 146_097;
    let yoe = (doe - doe / 1_460 + doe / 36_524 - doe / 146_096) / 365;
    let y = yoe + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = (doy - (153 * mp + 2) / 5 + 1) as u32;
    let m = if mp < 10 { mp + 3 } else { mp - 9 } as u32;
    (if m <= 2 { y + 1 } else { y }, m, d)
}

/// Howard Hinnant 的 days_from_civil：(年, 月, 日) → 自 UTC 纪元起的天数。
pub(crate) fn days_from_civil(y: i64, m: u32, d: u32) -> i64 {
    let y = if m <= 2 { y - 1 } else { y };
    let era = if y >= 0 { y } else { y - 399 } / 400;
    let yoe = y - era * 400;
    let mp = if m > 2 { m - 3 } else { m + 9 } as i64;
    let doy = (153 * mp + 2) / 5 + d as i64 - 1;
    let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    era * 146_097 + doe - 719_468
}

#[cfg(test)]
#[path = "source_tests.rs"]
mod tests;

#[cfg(test)]
#[path = "proxy_probe_tests.rs"]
mod proxy_probe_tests;