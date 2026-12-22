//! C ABI 面（design D2 / D8）：JSON 字符串封送、数值错误码、不透明句柄。
//!
//! 所有导出体包 `catch_unwind`，panic 转 `INTERNAL`；跨 FFI 的内存「谁分配谁释放」——
//! core 返回的字符串以 `logcore_free_string` 释放，句柄以 `logcore_free_handle` 释放
//! （且仅在已关闭时合法）。同步失败的错误码与 `params` 经 `logcore_take_last_error`
//! 取走（线程本地，取后清空）。

use std::cell::RefCell;
use std::ffi::{c_char, CStr, CString};
use std::panic::{catch_unwind, AssertUnwindSafe};

use serde_json::{json, Value};

use logcore_core::error::{CoreError, CoreResult, INTERNAL, INVALID_STATE, OK};
use logcore_core::dir_scan::{self, DirScanJob};
use logcore_core::events::events_json;
use logcore_core::export::{ExportFormat, ExportJob, ExportOptions};
use logcore_core::maintain;
use logcore_core::proxy;
use logcore_core::query::{self, QueryHandle};
use logcore_core::source::SourceHandle;
use logcore_core::state::{self, Op, State};

thread_local! {
    static LAST_ERROR: RefCell<Option<CoreError>> = const { RefCell::new(None) };
}

/// ABI 兼容版本：首版为 1；仅在不兼容变更时递增。
const ABI_VERSION: u32 = 1;

/// 本构建支持的增量能力标识（字典序、无重复）。
const ABI_CAPABILITIES: &[&str] = &[
    "compressedOpen",
    "contextWindow",
    "crashKinds",
    "directoryScan",
    "encodingOverride",
    "exportFormats",
    "queryAggregate",
    "queryCrashes",
    "rawSearch",
    "regexDiagnostics",
    "startupMaintain",
    "timeRange",
];

fn record(err: CoreError) -> i32 {
    let code = err.code;
    LAST_ERROR.with(|slot| *slot.borrow_mut() = Some(err));
    code
}

fn finish(result: CoreResult<()>) -> i32 {
    match result {
        Ok(()) => OK,
        Err(e) => record(e),
    }
}

fn guard<F: FnOnce() -> i32>(f: F) -> i32 {
    catch_unwind(AssertUnwindSafe(f)).unwrap_or_else(|_| record(CoreError::new(INTERNAL)))
}

unsafe fn text_arg<'a>(ptr: *const c_char, field: &'static str) -> CoreResult<&'a str> {
    if ptr.is_null() {
        return Err(CoreError::invalid_arg(field));
    }
    CStr::from_ptr(ptr)
        .to_str()
        .map_err(|_| CoreError::invalid_arg(field))
}

unsafe fn request_text<'a>(ptr: *const c_char) -> CoreResult<&'a str> {
    text_arg(ptr, "request")
}

fn into_c_string(value: &Value) -> *mut c_char {
    CString::new(value.to_string())
        .expect("JSON 不含 NUL")
        .into_raw()
}

fn write_json_out(out: *mut *mut c_char, value: &Value) -> CoreResult<()> {
    if out.is_null() {
        return Err(CoreError::invalid_arg("out"));
    }
    unsafe { *out = into_c_string(value) };
    Ok(())
}

/// 一行输入：`data` 指向 UTF-8 字节（不含行尾符），`len` 为字节数。
#[repr(C)]
pub struct LogcoreLine {
    pub data: *const u8,
    pub len: usize,
}

/// plan：返回句柄与计划 JSON（`route` / `estimatedSize`）。失败时不产出句柄。
#[no_mangle]
pub extern "C" fn logcore_plan(
    request: *const c_char,
    out_handle: *mut *mut SourceHandle,
    out_plan: *mut *mut c_char,
) -> i32 {
    guard(|| {
        if out_handle.is_null() || out_plan.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        unsafe {
            *out_handle = std::ptr::null_mut();
            *out_plan = std::ptr::null_mut();
        }
        let result = (|| -> CoreResult<(*mut SourceHandle, *mut c_char)> {
            let text = unsafe { request_text(request)? };
            let handle = SourceHandle::plan(text)?;
            let plan = into_c_string(&handle.plan_json());
            Ok((Box::into_raw(handle), plan))
        })();
        match result {
            Ok((handle, plan)) => {
                unsafe {
                    *out_handle = handle;
                    *out_plan = plan;
                }
                OK
            }
            Err(e) => record(e),
        }
    })
}

/// commit：复用 plan 句柄；受理即返，装载结果经事件上报（D24）。
#[no_mangle]
pub extern "C" fn logcore_commit(handle: *mut SourceHandle) -> i32 {
    guard(|| match unsafe { handle.as_ref() } {
        Some(h) => finish(h.commit()),
        None => record(CoreError::invalid_arg("handle")),
    })
}

/// beginScan：容器源发起列举扫描任务（压缩 change D4）；重复发起取消旧任务。
#[no_mangle]
pub extern "C" fn logcore_begin_entry_scan(handle: *mut SourceHandle) -> i32 {
    guard(|| match unsafe { handle.as_ref() } {
        Some(h) => finish(h.begin_scan()),
        None => record(CoreError::invalid_arg("handle")),
    })
}

/// pollScanEvents：取走扫描事件（JSON 数组）；无任务返回空数组。
#[no_mangle]
pub extern "C" fn logcore_poll_scan_events(
    handle: *mut SourceHandle,
    out_json: *mut *mut c_char,
) -> i32 {
    guard(|| {
        let h = match unsafe { handle.as_ref() } {
            Some(h) => h,
            None => return record(CoreError::invalid_arg("handle")),
        };
        let events = match h.poll_scan_events() {
            Ok(v) => v,
            Err(e) => return record(e),
        };
        finish(write_json_out(out_json, &events))
    })
}

/// beginDirScan：目录时间覆盖扫描发起（dir-timeline）；入参目录路径，出参作业句柄。
/// 不建立源句柄、不装载文件、不写盘；重复发起即两个独立任务。
#[no_mangle]
pub extern "C" fn logcore_begin_dir_scan(
    root: *const c_char,
    out_job: *mut *mut DirScanJob,
) -> i32 {
    guard(|| {
        if out_job.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        unsafe { *out_job = std::ptr::null_mut() };
        let result = (|| -> CoreResult<*mut DirScanJob> {
            let text = unsafe { text_arg(root, "path")? };
            Ok(Box::into_raw(Box::new(dir_scan::begin(std::path::PathBuf::from(text)))))
        })();
        match result {
            Ok(job) => {
                unsafe { *out_job = job };
                OK
            }
            Err(e) => record(e),
        }
    })
}

/// pollDirScanEvents：取走目录扫描事件（JSON 数组）；无事件返回空数组。
#[no_mangle]
pub extern "C" fn logcore_poll_dir_scan_events(
    job: *mut DirScanJob,
    out_json: *mut *mut c_char,
) -> i32 {
    guard(|| {
        let Some(j) = (unsafe { job.as_ref() }) else {
            return record(CoreError::invalid_arg("job"));
        };
        finish(write_json_out(out_json, &j.poll_events()))
    })
}

/// cancelDirScan：置位即返回（异步取消），终态事件由工作线程上报。
#[no_mangle]
pub extern "C" fn logcore_cancel_dir_scan(job: *mut DirScanJob) -> i32 {
    guard(|| {
        let Some(j) = (unsafe { job.as_ref() }) else {
            return record(CoreError::invalid_arg("job"));
        };
        j.cancel();
        OK
    })
}

/// freeDirScan：释放作业句柄；null 安全。释放即取消并等待扫描线程结束。
#[no_mangle]
pub extern "C" fn logcore_free_dir_scan(job: *mut DirScanJob) -> i32 {
    guard(|| {
        if job.is_null() {
            return OK;
        }
        drop(unsafe { Box::from_raw(job) });
        OK
    })
}

/// commitEntry：携带 entry 选择提交（压缩 change D3）；语义同 commit。#[no_mangle]
pub extern "C" fn logcore_commit_entry(handle: *mut SourceHandle, entry: *const c_char) -> i32 {
    guard(|| {
        let h = match unsafe { handle.as_ref() } {
            Some(h) => h,
            None => return record(CoreError::invalid_arg("handle")),
        };
        let entry = match unsafe { text_arg(entry, "entry") } {
            Ok(v) => v,
            Err(e) => return record(e),
        };
        finish(h.commit_entry(entry))
    })
}

/// feed：行数组深拷贝后入队即返；超限整批拒绝（`field = "lines"`）。
#[no_mangle]
pub extern "C" fn logcore_feed(
    handle: *mut SourceHandle,
    lines: *const LogcoreLine,
    count: usize,
) -> i32 {
    guard(|| {
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        if count > 0 && lines.is_null() {
            return record(CoreError::invalid_arg("lines"));
        }
        let mut owned: Vec<Vec<u8>> = Vec::with_capacity(count);
        for i in 0..count {
            let line = unsafe { &*lines.add(i) };
            if line.len == 0 {
                owned.push(Vec::new());
                continue;
            }
            if line.data.is_null() {
                return record(CoreError::invalid_arg("lines"));
            }
            owned.push(unsafe { std::slice::from_raw_parts(line.data, line.len) }.to_vec());
        }
        finish(h.feed(owned))
    })
}

#[no_mangle]
pub extern "C" fn logcore_stop(handle: *mut SourceHandle) -> i32 {
    guard(|| match unsafe { handle.as_ref() } {
        Some(h) => finish(h.stop()),
        None => record(CoreError::invalid_arg("handle")),
    })
}

/// 提升：采集停止后排空完成，把同一句柄转成文件源；失败 / 重复提升按状态矩阵回码。
#[no_mangle]
pub extern "C" fn logcore_promote(handle: *mut SourceHandle) -> i32 {
    guard(|| match unsafe { handle.as_ref() } {
        Some(h) => finish(h.promote()),
        None => record(CoreError::invalid_arg("handle")),
    })
}

#[no_mangle]
pub extern "C" fn logcore_close(handle: *mut SourceHandle) -> i32 {
    guard(|| match unsafe { handle.as_ref() } {
        Some(h) => finish(h.close()),
        None => record(CoreError::invalid_arg("handle")),
    })
}

#[no_mangle]
pub extern "C" fn logcore_cancel(handle: *mut SourceHandle) -> i32 {
    guard(|| match unsafe { handle.as_ref() } {
        Some(h) => finish(h.cancel()),
        None => record(CoreError::invalid_arg("handle")),
    })
}

/// 一次取走全部待处理事件（JSON 数组字符串；空数组合法）。
#[no_mangle]
pub extern "C" fn logcore_poll_events(handle: *mut SourceHandle, out_json: *mut *mut c_char) -> i32 {
    guard(|| {
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        match h.poll_events() {
            Ok(events) => match write_json_out(out_json, &events_json(&events)) {
                Ok(()) => OK,
                Err(e) => record(e),
            },
            Err(e) => record(e),
        }
    })
}

#[no_mangle]
pub extern "C" fn logcore_get_progress(handle: *mut SourceHandle, out_json: *mut *mut c_char) -> i32 {
    guard(|| {
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        match h.progress_json() {
            Ok(value) => match write_json_out(out_json, &value) {
                Ok(()) => OK,
                Err(e) => record(e),
            },
            Err(e) => record(e),
        }
    })
}

#[no_mangle]
pub extern "C" fn logcore_get_descriptor(
    handle: *mut SourceHandle,
    out_json: *mut *mut c_char,
) -> i32 {
    guard(|| {
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        match h.descriptor_json() {
            Ok(value) => match write_json_out(out_json, &value) {
                Ok(()) => OK,
                Err(e) => record(e),
            },
            Err(e) => record(e),
        }
    })
}

/// 行数：仅 `Loaded` 合法；状态门禁先于 out 指针校验。
#[no_mangle]
pub extern "C" fn logcore_row_count(handle: *mut SourceHandle, out_rows: *mut u64) -> i32 {
    guard(|| {
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        if let Err(e) = state::check(h.state(), Op::RowCount) {
            return record(e);
        }
        if out_rows.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        match h.row_count() {
            Ok(rows) => {
                unsafe { *out_rows = rows };
                OK
            }
            Err(e) => record(e),
        }
    })
}

/// 取页：返回 core 分配的布局 v1 缓冲，宿主以 `logcore_free_page(ptr, len)` 释放。
#[no_mangle]
pub extern "C" fn logcore_page(
    handle: *mut SourceHandle,
    start: i64,
    count: i64,
    out_ptr: *mut *mut u8,
    out_len: *mut usize,
) -> i32 {
    guard(|| {
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        if let Err(e) = state::check(h.state(), Op::Page) {
            return record(e);
        }
        clear_page_out(out_ptr, out_len);
        if out_ptr.is_null() || out_len.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        match h.page(start, count) {
            Ok(bytes) => write_page_out(bytes, out_ptr, out_len),
            Err(e) => record(e),
        }
    })
}

/// 上下文窗口：返回 core 分配的布局 v2 缓冲，宿主以 `logcore_free_page(ptr, len)` 释放。
#[no_mangle]
pub extern "C" fn logcore_context(
    handle: *mut SourceHandle,
    anchor: i64,
    before: i64,
    after: i64,
    out_ptr: *mut *mut u8,
    out_len: *mut usize,
) -> i32 {
    guard(|| {
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        if let Err(e) = state::check(h.state(), Op::Page) {
            return record(e);
        }
        clear_page_out(out_ptr, out_len);
        if out_ptr.is_null() || out_len.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        match h.context_window(anchor, before, after) {
            Ok(bytes) => write_page_out(bytes, out_ptr, out_len),
            Err(e) => record(e),
        }
    })
}

/// 失败路径不留可释放的 out 值；null 指针跳过。
fn clear_page_out(out_ptr: *mut *mut u8, out_len: *mut usize) {
    if !out_ptr.is_null() {
        unsafe { *out_ptr = std::ptr::null_mut() };
    }
    if !out_len.is_null() {
        unsafe { *out_len = 0 };
    }
}

/// 页缓冲交接：core 分配，宿主以 `logcore_free_page(ptr, len)` 释放。
fn write_page_out(bytes: Vec<u8>, out_ptr: *mut *mut u8, out_len: *mut usize) -> i32 {
    let boxed = bytes.into_boxed_slice();
    let len = boxed.len();
    unsafe {
        *out_ptr = Box::into_raw(boxed) as *mut u8;
        *out_len = len;
    }
    OK
}

/// 释放页缓冲：按 `len` 重建 `Box<[u8]>`（分配时长度即容量）；null 安全。
#[no_mangle]
pub extern "C" fn logcore_free_page(ptr: *mut u8, len: usize) {
    let _ = guard(|| {
        if ptr.is_null() {
            return OK;
        }
        let slice = std::ptr::slice_from_raw_parts_mut(ptr, len);
        drop(unsafe { Box::from_raw(slice) });
        OK
    });
}

/// 标记一行：仅 `Loaded` 合法；状态门禁先于行号校验，越界返回 `INVALID_ARG("row")`。
#[no_mangle]
pub extern "C" fn logcore_mark(handle: *mut SourceHandle, row: u32) -> i32 {
    guard(|| match unsafe { handle.as_ref() } {
        Some(h) => finish(h.mark(row)),
        None => record(CoreError::invalid_arg("handle")),
    })
}

/// 取消一行标记：口径同 `logcore_mark`。
#[no_mangle]
pub extern "C" fn logcore_unmark(handle: *mut SourceHandle, row: u32) -> i32 {
    guard(|| match unsafe { handle.as_ref() } {
        Some(h) => finish(h.unmark(row)),
        None => record(CoreError::invalid_arg("handle")),
    })
}

/// 清空全部标记：空集同样成功。
#[no_mangle]
pub extern "C" fn logcore_clear_marks(handle: *mut SourceHandle) -> i32 {
    guard(|| match unsafe { handle.as_ref() } {
        Some(h) => finish(h.clear_marks()),
        None => record(CoreError::invalid_arg("handle")),
    })
}

/// 标记总数：状态门禁先于 out 指针校验。
#[no_mangle]
pub extern "C" fn logcore_mark_count(handle: *mut SourceHandle, out_count: *mut u64) -> i32 {
    guard(|| {
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        if let Err(e) = state::check(h.state(), Op::MarkCount) {
            return record(e);
        }
        if out_count.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        match h.mark_count() {
            Ok(count) => {
                unsafe { *out_count = count };
                OK
            }
            Err(e) => record(e),
        }
    })
}

/// 下一个标记：无结果写 -1；状态门禁先于 out 指针校验。
#[no_mangle]
pub extern "C" fn logcore_next_mark(
    handle: *mut SourceHandle,
    anchor: i64,
    out_row: *mut i64,
) -> i32 {
    guard(|| {
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        if let Err(e) = state::check(h.state(), Op::NextMark) {
            return record(e);
        }
        if out_row.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        match h.next_mark(anchor) {
            Ok(row) => {
                unsafe { *out_row = row.map(i64::from).unwrap_or(-1) };
                OK
            }
            Err(e) => record(e),
        }
    })
}

/// 上一个标记：无结果写 -1；口径同 `logcore_next_mark`。
#[no_mangle]
pub extern "C" fn logcore_prev_mark(
    handle: *mut SourceHandle,
    anchor: i64,
    out_row: *mut i64,
) -> i32 {
    guard(|| {
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        if let Err(e) = state::check(h.state(), Op::PrevMark) {
            return record(e);
        }
        if out_row.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        match h.prev_mark(anchor) {
            Ok(row) => {
                unsafe { *out_row = row.map(i64::from).unwrap_or(-1) };
                OK
            }
            Err(e) => record(e),
        }
    })
}

/// 批量标记状态：写入调用方缓冲，一字节一行；失败路径 `written` 一律清 0（D6）。
#[no_mangle]
pub extern "C" fn logcore_mark_bits(
    handle: *mut SourceHandle,
    start: i64,
    count: i64,
    out: *mut u8,
    cap: usize,
    written: *mut usize,
) -> i32 {
    guard(|| {
        if !written.is_null() {
            unsafe { *written = 0 };
        }
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        if let Err(e) = state::check(h.state(), Op::MarkBits) {
            return record(e);
        }
        if out.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        if written.is_null() {
            return record(CoreError::invalid_arg("written"));
        }
        let buffer = unsafe { std::slice::from_raw_parts_mut(out, cap) };
        match h.mark_bits(start, count, buffer) {
            Ok(len) => {
                unsafe { *written = len };
                OK
            }
            Err(e) => record(e),
        }
    })
}

/// 开启查询：源须 `Loaded`；扫描同步完成后返回查询句柄。
#[no_mangle]
pub extern "C" fn logcore_open_query(
    handle: *mut SourceHandle,
    filter_json: *const c_char,
    out_query: *mut *mut QueryHandle,
) -> i32 {
    guard(|| {
        if !out_query.is_null() {
            unsafe { *out_query = std::ptr::null_mut() };
        }
        let Some(h) = (unsafe { handle.as_ref() }) else {
            return record(CoreError::invalid_arg("handle"));
        };
        if out_query.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        let result = (|| -> CoreResult<*mut QueryHandle> {
            let filter = unsafe { text_arg(filter_json, "filter")? };
            Ok(Box::into_raw(Box::new(query::open(h, filter)?)))
        })();
        match result {
            Ok(query) => {
                unsafe { *out_query = query };
                OK
            }
            Err(e) => record(e),
        }
    })
}

#[no_mangle]
pub extern "C" fn logcore_query_row_count(query: *mut QueryHandle, out_rows: *mut u64) -> i32 {
    guard(|| {
        let Some(q) = (unsafe { query.as_ref() }) else {
            return record(CoreError::invalid_arg("query"));
        };
        if out_rows.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        match q.row_count() {
            Ok(rows) => {
                unsafe { *out_rows = rows };
                OK
            }
            Err(e) => record(e),
        }
    })
}

/// 定位：返回最近结果行的文档行号；无结果时成功且写 `-1`。
#[no_mangle]
pub extern "C" fn logcore_query_resolve(
    query: *mut QueryHandle,
    doc_row: i64,
    out_doc_row: *mut i64,
) -> i32 {
    guard(|| {
        if !out_doc_row.is_null() {
            unsafe { *out_doc_row = -1 };
        }
        let Some(q) = (unsafe { query.as_ref() }) else {
            return record(CoreError::invalid_arg("query"));
        };
        if out_doc_row.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        unsafe { *out_doc_row = q.resolve(doc_row).map_or(-1, |row| row as i64) };
        OK
    })
}

/// 向后取页：起点为真实文档行号；页缓冲复用 `logcore_free_page`。
#[no_mangle]
pub extern "C" fn logcore_query_page(
    query: *mut QueryHandle,
    start: i64,
    count: i64,
    out_ptr: *mut *mut u8,
    out_len: *mut usize,
) -> i32 {
    guard(|| {
        clear_page_out(out_ptr, out_len);
        let Some(q) = (unsafe { query.as_ref() }) else {
            return record(CoreError::invalid_arg("query"));
        };
        if out_ptr.is_null() || out_len.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        match q.page(start, count) {
            Ok(bytes) => write_page_out(bytes, out_ptr, out_len),
            Err(e) => record(e),
        }
    })
}

/// 向上取页：终点为排他文档行号，页内升序。
#[no_mangle]
pub extern "C" fn logcore_query_page_backward(
    query: *mut QueryHandle,
    end: i64,
    count: i64,
    out_ptr: *mut *mut u8,
    out_len: *mut usize,
) -> i32 {
    guard(|| {
        clear_page_out(out_ptr, out_len);
        let Some(q) = (unsafe { query.as_ref() }) else {
            return record(CoreError::invalid_arg("query"));
        };
        if out_ptr.is_null() || out_len.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        match q.page_backward(end, count) {
            Ok(bytes) => write_page_out(bytes, out_ptr, out_len),
            Err(e) => record(e),
        }
    })
}

/// 分布聚合：请求 `{"dimension":"level|tag|pid|minute","topN":N}`，
/// 响应 `{"items":[...],"totalDistinct":N,"truncated":bool}`。
///
/// 仅文件源查询可用（采集查询返回 `INVALID_ARG("query")`）；调用前清空 `out_json`，
/// 成功时由 `logcore_free_string` 释放。同一查询上的调用由宿主串行发起。
#[no_mangle]
pub extern "C" fn logcore_query_aggregate(
    query: *mut QueryHandle,
    request_json: *const c_char,
    out_json: *mut *mut c_char,
) -> i32 {
    guard(|| {
        if !out_json.is_null() {
            unsafe { *out_json = std::ptr::null_mut() };
        }
        let Some(q) = (unsafe { query.as_ref() }) else {
            return record(CoreError::invalid_arg("query"));
        };
        if out_json.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        let result = (|| -> CoreResult<Value> {
            let request = unsafe { request_text(request_json)? };
            q.aggregate(request)
        })();
        match result {
            Ok(value) => match write_json_out(out_json, &value) {
                Ok(()) => OK,
                Err(e) => record(e),
            },
            Err(e) => record(e),
        }
    })
}

/// 结果集内崩溃事件清单：请求 `{"crashKinds":[...],"limit":N}`，
/// 响应 `{"items":[...],"total":N,"truncated":bool}`；项字段
/// `row` / `kind` / `exceptionType` / `packageName` / `pid` / `tid`，缺失值 `null`。
///
/// 仅文件源查询可用（采集查询返回 `INVALID_ARG("query")`）；调用前清空 `out_json`，
/// 成功时由 `logcore_free_string` 释放。同一查询上的调用由宿主串行发起。
#[no_mangle]
pub extern "C" fn logcore_query_crashes(
    query: *mut QueryHandle,
    request_json: *const c_char,
    out_json: *mut *mut c_char,
) -> i32 {
    guard(|| {
        if !out_json.is_null() {
            unsafe { *out_json = std::ptr::null_mut() };
        }
        let Some(q) = (unsafe { query.as_ref() }) else {
            return record(CoreError::invalid_arg("query"));
        };
        if out_json.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        let result = (|| -> CoreResult<Value> {
            let request = unsafe { request_text(request_json)? };
            q.crashes(request)
        })();
        match result {
            Ok(value) => match write_json_out(out_json, &value) {
                Ok(()) => OK,
                Err(e) => record(e),
            },
            Err(e) => record(e),
        }
    })
}

/// 释放查询句柄：null 安全；查询不持有源句柄，无需先关源。
#[no_mangle]
pub extern "C" fn logcore_free_query(query: *mut QueryHandle) -> i32 {
    guard(|| {
        if query.is_null() {
            return OK;
        }
        drop(unsafe { Box::from_raw(query) });
        OK
    })
}

/// 发起导出：查询句柄有效即可（源可已关闭）；受理即返，失败时先清空 `out_job`。
#[no_mangle]
pub extern "C" fn logcore_query_export(
    query: *mut QueryHandle,
    path: *const c_char,
    overwrite: i32,
    out_job: *mut *mut ExportJob,
) -> i32 {
    guard(|| {
        if !out_job.is_null() {
            unsafe { *out_job = std::ptr::null_mut() };
        }
        let Some(q) = (unsafe { query.as_ref() }) else {
            return record(CoreError::invalid_arg("query"));
        };
        if out_job.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        let result = (|| -> CoreResult<*mut ExportJob> {
            let path = unsafe { text_arg(path, "path")? };
            Ok(Box::into_raw(Box::new(q.export(path, overwrite != 0)?)))
        })();
        match result {
            Ok(job) => {
                unsafe { *out_job = job };
                OK
            }
            Err(e) => record(e),
        }
    })
}

/// 发起带选项的导出：请求 JSON 支持 path、overwrite、format、columns、gzip。
#[no_mangle]
pub extern "C" fn logcore_query_export_with_options(
    query: *mut QueryHandle,
    request_json: *const c_char,
    out_job: *mut *mut ExportJob,
) -> i32 {
    guard(|| {
        if !out_job.is_null() {
            unsafe { *out_job = std::ptr::null_mut() };
        }
        let Some(q) = (unsafe { query.as_ref() }) else {
            return record(CoreError::invalid_arg("query"));
        };
        if out_job.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        let result = (|| -> CoreResult<*mut ExportJob> {
            let request = unsafe { request_text(request_json)? };
            let (path, overwrite, options) = parse_export_options(request)?;
            Ok(Box::into_raw(Box::new(q.export_with_options(
                &path, overwrite, options,
            )?)))
        })();
        match result {
            Ok(job) => {
                unsafe { *out_job = job };
                OK
            }
            Err(e) => record(e),
        }
    })
}

fn parse_export_options(request: &str) -> CoreResult<(String, bool, ExportOptions)> {
    let value: Value = serde_json::from_str(request).map_err(|_| CoreError::invalid_arg("request"))?;
    let object = value
        .as_object()
        .ok_or_else(|| CoreError::invalid_arg("request"))?;
    for key in object.keys() {
        if !matches!(
            key.as_str(),
            "path" | "overwrite" | "format" | "columns" | "gzip"
        ) {
            return Err(CoreError::invalid_arg(key));
        }
    }
    let path = object
        .get("path")
        .and_then(Value::as_str)
        .ok_or_else(|| CoreError::invalid_arg("path"))?
        .to_string();
    let overwrite = match object.get("overwrite") {
        None | Some(Value::Null) => false,
        Some(Value::Bool(value)) => *value,
        Some(_) => return Err(CoreError::invalid_arg("overwrite")),
    };
    let format = match object.get("format") {
        None | Some(Value::Null) => ExportFormat::Text,
        Some(Value::String(value)) => ExportFormat::parse(value)?,
        Some(_) => return Err(CoreError::invalid_arg("format")),
    };
    let columns = match object.get("columns") {
        None | Some(Value::Null) => None,
        Some(Value::Array(items)) => {
            let mut columns = Vec::with_capacity(items.len());
            for item in items {
                columns.push(
                    item.as_str()
                        .ok_or_else(|| CoreError::invalid_arg("columns"))?
                        .to_string(),
                );
            }
            Some(columns)
        }
        Some(_) => return Err(CoreError::invalid_arg("columns")),
    };
    let gzip = match object.get("gzip") {
        None | Some(Value::Null) => false,
        Some(Value::Bool(value)) => *value,
        Some(_) => return Err(CoreError::invalid_arg("gzip")),
    };
    Ok((path, overwrite, ExportOptions { format, columns, gzip }))
}

/// 一次取走全部待处理导出事件（JSON 数组字符串；空数组合法）。
#[no_mangle]
pub extern "C" fn logcore_export_poll_events(
    job: *mut ExportJob,
    out_json: *mut *mut c_char,
) -> i32 {
    guard(|| {
        let Some(j) = (unsafe { job.as_ref() }) else {
            return record(CoreError::invalid_arg("job"));
        };
        match write_json_out(out_json, &j.poll_events()) {
            Ok(()) => OK,
            Err(e) => record(e),
        }
    })
}

/// 取消导出：置位即返回，终态事件由工作线程上报。
#[no_mangle]
pub extern "C" fn logcore_export_cancel(job: *mut ExportJob) -> i32 {
    guard(|| {
        let Some(j) = (unsafe { job.as_ref() }) else {
            return record(CoreError::invalid_arg("job"));
        };
        j.cancel();
        OK
    })
}

/// 释放作业句柄：null 安全；先取消并等待工作线程结束再销毁。
#[no_mangle]
pub extern "C" fn logcore_export_free(job: *mut ExportJob) -> i32 {
    guard(|| {
        if job.is_null() {
            return OK;
        }
        drop(unsafe { Box::from_raw(job) });
        OK
    })
}

/// 启动维护：无句柄、不依赖活动源（D19）。
#[no_mangle]
pub extern "C" fn logcore_startup_maintain(
    request: *const c_char,
    out_json: *mut *mut c_char,
) -> i32 {
    guard(|| {
        let result = (|| -> CoreResult<Value> {
            let text = unsafe { request_text(request)? };
            maintain::maintain(text)
        })();
        match result {
            Ok(value) => match write_json_out(out_json, &value) {
                Ok(()) => OK,
                Err(e) => record(e),
            },
            Err(e) => record(e),
        }
    })
}

/// ABI 自省：返回 ABI 兼容版本、引擎版本与能力标识集合（JSON）。
///
/// 无入参、无句柄，任意引擎状态下可调用；返回值只由构建期常量决定，
/// 不改变引擎状态、事件队列或任何源的行为。
#[no_mangle]
pub extern "C" fn logcore_abi_info(out_json: *mut *mut c_char) -> i32 {
    guard(|| {
        let value = json!({
            "abiVersion": ABI_VERSION,
            "engineVersion": env!("CARGO_PKG_VERSION"),
            "capabilities": ABI_CAPABILITIES,
        });
        match write_json_out(out_json, &value) {
            Ok(()) => OK,
            Err(e) => record(e),
        }
    })
}

/// 结束全部 core 拉起的代理并清空登记（不关闭源、不释放句柄，幂等）。
#[no_mangle]
pub extern "C" fn logcore_shutdown() -> i32 {
    guard(|| {
        proxy::shutdown();
        OK
    })
}

/// 句柄释放：仅已关闭时合法；未关闭返回 `INVALID_STATE` 且不释放。
#[no_mangle]
pub extern "C" fn logcore_free_handle(handle: *mut SourceHandle) -> i32 {
    guard(|| {
        let state = match unsafe { handle.as_ref() } {
            Some(h) => h.state(),
            None => return record(CoreError::invalid_arg("handle")),
        };
        if state != State::Closed {
            return record(CoreError::new(INVALID_STATE));
        }
        drop(unsafe { Box::from_raw(handle) });
        OK
    })
}

#[no_mangle]
pub extern "C" fn logcore_free_string(ptr: *mut c_char) {
    if ptr.is_null() {
        return;
    }
    drop(unsafe { CString::from_raw(ptr) });
}

/// 取走线程本地最近一次失败（`{code, params}`），无失败返回 `null`。
#[no_mangle]
pub extern "C" fn logcore_take_last_error(out_json: *mut *mut c_char) -> i32 {
    guard(|| {
        if out_json.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        let err = LAST_ERROR.with(|slot| slot.borrow_mut().take());
        let value = match err {
            Some(e) => e.to_json(),
            None => Value::Null,
        };
        unsafe { *out_json = into_c_string(&value) };
        OK
    })
}

/// 通用行级搜索：请求/响应均为 JSON（camelCase），不绑定任何句柄（design D3）。
/// 请求 `{"path":"...","pattern":"...",...}`（参数面见 spec mcp/file-search）；
/// 响应按形态三态：content → `hits`（path/line/text/context，探测转码文件另带
/// `encoding` 标注），count → `count` + `filesMatched`，files → `files`
/// （path/count，按遍历序），另带 `truncated`、`timedOut`（超时部分结果）与
/// `elapsedMs`；请求可携带 `timeoutMs`（正整数，缺省不限时）。取值域硬帽由引擎
/// 权威判定（INVALID_ARG），路径错误 NOT_FOUND、正则错误 REGEX_INVALID 原样上报。
/// 成功时由 `logcore_free_string` 释放，失败不产出 JSON；同一进程上的调用由
/// 宿主串行发起。
#[no_mangle]
pub extern "C" fn logcore_raw_search(
    request_json: *const c_char,
    out_json: *mut *mut c_char,
) -> i32 {
    guard(|| {
        if !out_json.is_null() {
            unsafe { *out_json = std::ptr::null_mut() };
        }
        if out_json.is_null() {
            return record(CoreError::invalid_arg("out"));
        }
        let result = (|| -> CoreResult<Value> {
            let text = unsafe { request_text(request_json)? };
            let params: logcore_core::raw_search::RawSearchParams =
                serde_json::from_str(&text).map_err(|_| CoreError::invalid_arg("request"))?;
            serde_json::to_value(logcore_core::raw_search::raw_search(&params)?)
                .map_err(|_| CoreError::new(INTERNAL))
        })();
        match result {
            Ok(value) => match write_json_out(out_json, &value) {
                Ok(()) => OK,
                Err(e) => record(e),
            },
            Err(e) => record(e),
        }
    })
}

#[cfg(test)]
#[no_mangle]
pub extern "C" fn logcore_test_panic() -> i32 {
    guard(|| panic!("测试 panic：应被 catch_unwind 转成 INTERNAL"))
}

#[cfg(test)]
mod tests {
    use super::*;
    use logcore_core::error::{CLOSED, DLT_DECODE_FAILED, INVALID_ARG, NOT_FOUND, REGEX_INVALID};
    use logcore_core::testutil::{file_request, temp_dir, text_file, wait_until};
    use std::ffi::CString;

    fn take(out: *mut c_char) -> Value {
        let text = unsafe { CStr::from_ptr(out) }.to_str().unwrap().to_string();
        logcore_free_string(out);
        serde_json::from_str(&text).unwrap()
    }

    fn take_error() -> Value {
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_take_last_error(&mut out), OK);
        take(out)
    }

    fn plan(request: &str) -> (i32, *mut SourceHandle, Value) {
        let text = CString::new(request).unwrap();
        let mut handle: *mut SourceHandle = std::ptr::null_mut();
        let mut plan: *mut c_char = std::ptr::null_mut();
        let code = logcore_plan(text.as_ptr(), &mut handle, &mut plan);
        let value = if plan.is_null() { Value::Null } else { take(plan) };
        (code, handle, value)
    }

    fn read_json(code: i32, ptr: *mut c_char) -> Value {
        assert_eq!(code, OK);
        take(ptr)
    }

    fn descriptor(handle: *mut SourceHandle) -> Value {
        let mut out: *mut c_char = std::ptr::null_mut();
        let code = logcore_get_descriptor(handle, &mut out);
        read_json(code, out)
    }

    fn progress(handle: *mut SourceHandle) -> Value {
        let mut out: *mut c_char = std::ptr::null_mut();
        let code = logcore_get_progress(handle, &mut out);
        read_json(code, out)
    }

    fn poll(handle: *mut SourceHandle) -> Value {
        let mut out: *mut c_char = std::ptr::null_mut();
        let code = logcore_poll_events(handle, &mut out);
        read_json(code, out)
    }

    fn handle_ref(handle: *mut SourceHandle) -> &'static SourceHandle {
        unsafe { &*handle }
    }

    #[test]
    fn ffi_string_roundtrip() {
        let dir = temp_dir("ffi-roundtrip");
        let file = text_file(&dir, "a.log", &["11-14 12:00:01.123  1  2 I Tag: hello"]);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-a", "", &[], 500, "Auto");
        let (code, handle, plan) = plan(&req);
        assert_eq!(code, OK);
        assert_eq!(plan["route"], "LocalDirect");
        assert_eq!(plan["estimatedSize"].as_u64(), Some(std::fs::metadata(&file).unwrap().len()));
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded), "state={:?}", handle_ref(handle).state());
        let desc = descriptor(handle);
        assert_eq!(desc["rowCount"], 1);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn plan_with_encoding_override_reports_descriptor_encoding() {
        let dir = temp_dir("ffi-enc-override");
        let file = text_file(&dir, "a.log", &["11-14 12:00:01.123  1  2 I Tag: ascii"]);
        let base = file_request(&file, &dir, &dir, "logcore-ffi-enc", "", &[], 500, "Auto");
        let mut req: Value = serde_json::from_str(&base).unwrap();
        req["options"]["encoding"] = Value::from("Gbk");
        let (code, handle, _plan) = plan(&req.to_string());
        assert_eq!(code, OK);
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded), "state={:?}", handle_ref(handle).state());
        assert_eq!(descriptor(handle)["encoding"], "Gbk", "描述符编码轴取显式指定值");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn ffi_panic_maps_to_error_code() {
        assert_eq!(logcore_test_panic(), INTERNAL);
        assert_eq!(take_error()["code"], INTERNAL);
    }

    #[test]
    fn abi_info_reports_version_and_capabilities() {
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_abi_info(&mut out), OK);
        let value = take(out);
        assert_eq!(value["abiVersion"].as_u64(), Some(u64::from(ABI_VERSION)));
        assert_eq!(
            value["engineVersion"].as_str(),
            Some(env!("CARGO_PKG_VERSION"))
        );
        assert!(!value["capabilities"].as_array().unwrap().is_empty());
    }

    #[test]
    fn abi_info_rejects_null_out() {
        assert_eq!(logcore_abi_info(std::ptr::null_mut()), INVALID_ARG);
        let err = take_error();
        assert_eq!(err["code"], INVALID_ARG);
        assert_eq!(err["params"]["field"], "out");
    }

    #[test]
    fn abi_info_capabilities_match_expected() {
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_abi_info(&mut out), OK);
        let value = take(out);
        let caps: Vec<&str> = value["capabilities"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_str().unwrap())
            .collect();
        assert_eq!(
            caps,
            vec![
                "compressedOpen",
                "contextWindow",
                "crashKinds",
                "directoryScan",
                "encodingOverride",
                "exportFormats",
                "queryAggregate",
                "queryCrashes",
                "rawSearch",
                "regexDiagnostics",
                "startupMaintain",
                "timeRange"
            ]
        );
        let mut sorted = caps.clone();
        sorted.sort_unstable();
        sorted.dedup();
        assert_eq!(caps, sorted, "能力标识必须按字典序且无重复");
    }

    #[test]
    fn abi_info_reports_export_formats_capability() {
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_abi_info(&mut out), OK);
        let value = take(out);
        assert_eq!(value["abiVersion"].as_u64(), Some(u64::from(ABI_VERSION)));
        let caps: Vec<&str> = value["capabilities"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_str().unwrap())
            .collect();
        assert!(
            caps.contains(&"exportFormats"),
            "能力集须报告结构化导出支持"
        );
    }

    #[test]
    fn abi_info_reports_encoding_override_capability() {
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_abi_info(&mut out), OK);
        let value = take(out);
        assert_eq!(value["abiVersion"].as_u64(), Some(u64::from(ABI_VERSION)));
        let caps: Vec<&str> = value["capabilities"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_str().unwrap())
            .collect();
        assert!(
            caps.contains(&"encodingOverride"),
            "能力集须报告显式编码覆盖支持"
        );
    }

    #[test]
    fn abi_info_reports_compressed_open_capability() {
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_abi_info(&mut out), OK);
        let value = take(out);
        let caps: Vec<&str> = value["capabilities"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_str().unwrap())
            .collect();
        assert!(
            caps.contains(&"compressedOpen"),
            "能力集须报告压缩打开支持"
        );
    }

    #[test]
    fn abi_info_reports_context_window_capability() {
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_abi_info(&mut out), OK);
        let value = take(out);
        assert_eq!(value["abiVersion"].as_u64(), Some(u64::from(ABI_VERSION)));
        let caps: Vec<&str> = value["capabilities"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_str().unwrap())
            .collect();
        assert!(
            caps.contains(&"contextWindow"),
            "能力集须报告上下文窗口支持"
        );
    }

    #[test]
    fn abi_info_does_not_change_state_or_events() {
        let dir = temp_dir("ffi-abi-info");
        let file = text_file(&dir, "a.log", &["11-14 12:00:01.123  1  2 I Tag: x"]);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-abi", "", &[], 500, "Auto");
        let (code, handle, _) = plan(&req);
        assert_eq!(code, OK);
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        assert!(
            wait_until(|| poll(handle).as_array().unwrap().is_empty()),
            "装载事件未排空"
        );
        let state_before = handle_ref(handle).state();
        let rows_before = descriptor(handle)["rowCount"].clone();

        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_abi_info(&mut out), OK);
        logcore_free_string(out);

        assert_eq!(handle_ref(handle).state(), state_before);
        assert_eq!(descriptor(handle)["rowCount"], rows_before);
        assert!(
            poll(handle).as_array().unwrap().is_empty(),
            "自省调用不得产生事件"
        );
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn abi_capabilities_include_compressed_open() {
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_abi_info(&mut out), OK);
        let value = take(out);
        let caps: Vec<&str> = value["capabilities"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_str().unwrap())
            .collect();
        assert!(caps.contains(&"compressedOpen"), "能力表须含压缩打开");
    }

    /// zip 夹具：两 entry 的多 entry 容器（entry 字段受理与扫描轮询共用）。
    fn zip_two_entries(dir: &std::path::Path, name: &str) -> std::path::PathBuf {
        use std::io::Write as _;
        let path = dir.join(name);
        let _ = std::fs::remove_file(&path);
        let file = std::fs::File::create(&path).unwrap();
        let mut zw = zip::ZipWriter::new(file);
        let opts: zip::write::SimpleFileOptions = Default::default();
        zw.start_file("a.log", opts).unwrap();
        zw.write_all(b"11-14 12:00:01.123  1  2 I T: one\n").unwrap();
        zw.start_file("b.log", opts).unwrap();
        zw.write_all(b"11-14 12:00:02.123  1  2 I T: two\n").unwrap();
        zw.finish().unwrap();
        path
    }

    fn zip_request(path: &std::path::Path, dir: &std::path::Path, entry: Option<&str>) -> String {
        let mut v: Value = serde_json::from_str(&file_request(
            path,
            dir,
            &dir,
            "logcore-ffi-zip",
            "",
            &[],
            500,
            "Auto",
        ))
        .unwrap();
        if let Some(e) = entry {
            v["entry"] = Value::from(e);
        }
        v.to_string()
    }

    #[test]
    fn open_entry_field_accepted() {
        let dir = temp_dir("ffi-cz-entry");
        let file = zip_two_entries(&dir, "logs.zip");
        let (code, handle, plan) = plan(&zip_request(&file, &dir, Some("b.log")));
        assert_eq!(code, OK);
        assert_eq!(plan["route"], "Compressed");
        assert_eq!(plan["compressed"]["kind"], "Zip");
        assert_eq!(plan["compressed"]["entries"].as_array().unwrap().len(), 2);
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        let desc = descriptor(handle);
        assert_eq!(desc["rowCount"], 1, "按所选 entry 装载");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn open_unknown_field_still_ignored() {
        let dir = temp_dir("ffi-cz-unknown");
        let file = text_file(&dir, "a.log", &["11-14 12:00:01.123  1  2 I T: hello"]);
        let mut v: Value =
            serde_json::from_str(&file_request(&file, &dir, &dir, "logcore-ffi-unk", "", &[], 500, "Auto"))
                .unwrap();
        v["unknownTop"] = Value::from(1);
        let (code, handle, _) = plan(&v.to_string());
        assert_eq!(code, OK, "未知字段沿用既有忽略口径");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn scan_poll_accepted_on_container() {
        let dir = temp_dir("ffi-cz-scan");
        let file = zip_two_entries(&dir, "logs.zip");
        let (code, handle, _) = plan(&zip_request(&file, &dir, None));
        assert_eq!(code, OK);
        assert_eq!(logcore_begin_entry_scan(handle), OK);
        // poll 为排空语义（与宿主逐批累积一致）：跨轮累积事件，终态恰为最后一条
        let acc: std::sync::Mutex<Vec<Value>> = std::sync::Mutex::new(Vec::new());
        let done = wait_until(|| {
            let mut out: *mut c_char = std::ptr::null_mut();
            if logcore_poll_scan_events(handle, &mut out) != OK {
                return false;
            }
            let events = take(out);
            let arr = events.as_array().unwrap().to_vec();
            let saw = arr.iter().any(|e| e["type"] == "done");
            acc.lock().unwrap().extend(arr);
            saw
        });
        assert!(done, "扫描应上报 done 终态");
        let events = Value::Array(acc.into_inner().unwrap());
        let ranges: Vec<&Value> = events
            .as_array()
            .unwrap()
            .iter()
            .filter(|e| e["type"] == "range")
            .collect();
        assert_eq!(ranges.len(), 2, "目录列举型逐 entry 补报时间范围");
        assert_eq!(ranges[0]["first"], "11-14 12:00:01");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn commit_entry_requires_selection() {
        let dir = temp_dir("ffi-cz-nosel");
        let file = zip_two_entries(&dir, "logs.zip");
        let (code, handle, _) = plan(&zip_request(&file, &dir, None));
        assert_eq!(code, OK);
        let code = logcore_commit(handle);
        assert_ne!(code, OK, "多 entry 未选择受理拒绝");
        let err = take_error();
        assert_eq!(err["code"], logcore_core::error::ENTRY_NOT_SELECTED);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn plan_handle_reused_by_commit() {
        let dir = temp_dir("ffi-reuse");
        let file = text_file(&dir, "b.log", &["11-14 12:00:01.123  1  2 I Tag: x"]);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-b", "", &[], 500, "Auto");
        let (code, handle, _) = plan(&req);
        assert_eq!(code, OK);
        assert!(!handle.is_null());
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn plan_failure_returns_error_without_event() {
        let dir = temp_dir("ffi-plan-fail");
        let missing = dir.join("missing.log");
        let req = file_request(&missing, &dir, &dir, "logcore-ffi-c", "", &[], 500, "Auto");
        let (code, handle, plan) = plan(&req);
        assert_eq!(code, 13);
        assert!(handle.is_null(), "plan 失败不建立句柄");
        assert!(plan.is_null());
        let err = take_error();
        assert_eq!(err["code"], 13);
        assert_eq!(err["params"]["path"], missing.to_string_lossy().as_ref());
    }

    #[test]
    fn commit_returns_before_load_completes() {
        let dir = temp_dir("ffi-async");
        let file = text_file(&dir, "big.log", &["11-14 12:00:01.123  1  2 I Tag: x"; 2000]);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-d", "", &[], 500, "Auto");
        let (code, handle, _) = plan(&req);
        assert_eq!(code, OK);
        handle_ref(handle).hold_loader();
        assert_eq!(logcore_commit(handle), OK);
        assert_eq!(handle_ref(handle).state(), State::Committing, "commit 受理即返");
        assert_eq!(descriptor(handle)["rowCount"], 0);
        handle_ref(handle).release_loader();
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn get_descriptor_reads_current_values() {
        let dir = temp_dir("ffi-desc-current");
        let file = text_file(&dir, "c.log", &["11-14 12:00:01.123  1  2 I Tag: x"; 3]);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-e", "", &[], 500, "Auto");
        let (_, handle, _) = plan(&req);
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        let desc = descriptor(handle);
        assert_eq!(desc["rowCount"], 3);
        assert_eq!(desc["docSize"].as_u64(), Some(std::fs::metadata(&file).unwrap().len()));
        assert_eq!(desc["channel"], "Local");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn descriptor_skeleton_on_commit_accept() {
        let dir = temp_dir("ffi-desc-skeleton");
        let file = text_file(&dir, "d.log", &["11-14 12:00:01.123  1  2 I Tag: x"; 100]);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-f", "", &[], 500, "Auto");
        let (_, handle, _) = plan(&req);
        handle_ref(handle).hold_loader();
        assert_eq!(logcore_commit(handle), OK);
        let desc = descriptor(handle);
        assert_eq!(desc["rowCount"], 0);
        assert_eq!(desc["channel"], "Local");
        assert_eq!(desc["loadMode"], "Progressive");
        assert!(desc["identity"].is_object(), "身份取 plan 阶段确定值");
        handle_ref(handle).release_loader();
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn descriptor_readable_after_failure() {
        let dir = temp_dir("ffi-desc-failed");
        let file = text_file(&dir, "e.log", &["11-14 12:00:01.123  1  2 I Tag: x"]);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-g", "", &[], 500, "Auto");
        let (_, handle, _) = plan(&req);
        std::fs::remove_file(&file).unwrap();
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Failed));
        let desc = descriptor(handle);
        assert_eq!(desc["channel"], "Local");
        assert_eq!(desc["rowCount"], 0);
        let events = poll(handle);
        let err = events
            .as_array()
            .unwrap()
            .iter()
            .find(|e| e["type"] == "error")
            .expect("失败经错误事件上报");
        assert_eq!(err["code"], 12);
        assert_eq!(err["params"]["path"], file.to_string_lossy().as_ref());
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn dlt_decode_failure_surfaces_as_error_event() {
        let dir = temp_dir("ffi-dlt-fail");
        // 魔数命中但内容全为损坏记录（len=0）→ 解码装载首条即失败
        let mut bytes = vec![0x44u8, 0x4C, 0x54, 0x01];
        bytes.extend_from_slice(&[0x00u8; 32]);
        let file = dir.join("bad.dlt");
        std::fs::write(&file, &bytes).unwrap();
        let req = file_request(&file, &dir, &dir, "logcore-ffi-dlt-f", "", &[], 500, "Auto");
        let (_, handle, plan_value) = plan(&req);
        assert_eq!(plan_value["route"], "LocalDecode");
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Failed));
        let events = poll(handle);
        let err = events
            .as_array()
            .unwrap()
            .iter()
            .find(|e| e["type"] == "error")
            .expect("失败经错误事件上报");
        assert_eq!(err["code"], DLT_DECODE_FAILED);
        assert_eq!(err["params"]["offset"], 0);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn close_keeps_handle_until_free() {
        let dir = temp_dir("ffi-close-free");
        let file = text_file(&dir, "f.log", &["11-14 12:00:01.123  1  2 I Tag: x"]);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-h", "", &[], 500, "Auto");
        let (_, handle, _) = plan(&req);
        assert_eq!(logcore_free_handle(handle), INVALID_STATE, "未关闭不得释放");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(handle_ref(handle).state(), State::Closed);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn state_free_before_close_invalid() {
        let dir = temp_dir("ffi-free-before-close");
        let file = text_file(&dir, "h.log", &["11-14 12:00:01.123  1  2 I Tag: x"]);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-j", "", &[], 500, "Auto");
        let (_, handle, _) = plan(&req);
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        let p = progress(handle);
        assert_eq!(
            p["value"].as_u64(),
            Some(std::fs::metadata(&file).unwrap().len()),
            "装载完成后进度值等于已索引字节数"
        );
        assert_eq!(logcore_free_handle(handle), INVALID_STATE, "Loaded 不得释放");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn poll_after_close_returns_closed() {
        let dir = temp_dir("ffi-poll-closed");
        let file = text_file(&dir, "g.log", &["11-14 12:00:01.123  1  2 I Tag: x"]);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-i", "", &[], 500, "Auto");
        let (_, handle, _) = plan(&req);
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        assert_eq!(logcore_close(handle), OK);
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_poll_events(handle, &mut out), CLOSED);
        assert!(out.is_null());
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_get_progress(handle, &mut out), CLOSED);
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_get_descriptor(handle, &mut out), CLOSED);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn feed_copies_lines_before_return() {
        let dir = temp_dir("ffi-feed-copy");
        let req = logcore_core::testutil::device_request(&dir);
        let (code, handle, _) = plan(&req);
        assert_eq!(code, OK);
        assert_eq!(logcore_commit(handle), OK);
        let path = std::path::PathBuf::from(descriptor(handle)["sourcePath"].as_str().unwrap());

        let mut first = b"11-14 12:00:01.123  1  2 I Tag: one".to_vec();
        let line = LogcoreLine {
            data: first.as_ptr(),
            len: first.len(),
        };
        assert_eq!(logcore_feed(handle, &line, 1), OK);
        // 返回后立刻覆盖宿主缓冲：落盘内容不受影响
        for b in first.iter_mut() {
            *b = b'Z';
        }
        assert!(wait_until(|| {
            std::fs::read(&path)
                .map(|b| b.windows(3).any(|w| w == b"one"))
                .unwrap_or(false)
        }));
        assert_eq!(logcore_stop(handle), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_promote_capture_to_file_source() {
        let dir = temp_dir("ffi-promote");
        let req = logcore_core::testutil::device_request(&dir);
        let (code, handle, _) = plan(&req);
        assert_eq!(code, OK);
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Running));
        let lines: Vec<Vec<u8>> = vec![
            b"11-14 12:00:01.123  1  2 I Tag: one".to_vec(),
            b"11-14 12:00:01.124  1  2 I Tag: two".to_vec(),
        ];
        let raw: Vec<LogcoreLine> = lines
            .iter()
            .map(|l| LogcoreLine {
                data: l.as_ptr(),
                len: l.len(),
            })
            .collect();
        assert_eq!(logcore_feed(handle, raw.as_ptr(), raw.len()), OK);
        assert!(wait_until(|| {
            let mut r = 0u64;
            logcore_row_count(handle, &mut r) == OK && r == 2
        }));
        assert_eq!(logcore_promote(handle), INVALID_STATE, "采集运行中拒");
        assert_eq!(logcore_stop(handle), OK);
        assert_eq!(logcore_promote(handle), OK);
        assert_eq!(handle_ref(handle).state(), State::Loaded);
        let mut rows = 0u64;
        assert_eq!(logcore_row_count(handle, &mut rows), OK);
        assert_eq!(rows, 2);
        assert_eq!(logcore_promote(handle), INVALID_STATE, "重复提升拒");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_promote(handle), CLOSED, "关闭后拒");
        assert_eq!(logcore_free_handle(handle), OK);
        assert_eq!(
            logcore_promote(std::ptr::null_mut()),
            logcore_core::error::INVALID_ARG
        );
    }

    fn loaded_handle(req: &str) -> *mut SourceHandle {
        let (code, handle, _) = plan(req);
        assert_eq!(code, OK);
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        handle
    }

    fn header_rows(ptr: *const u8) -> u32 {
        let bytes = unsafe { std::slice::from_raw_parts(ptr, 56) };
        assert_eq!(&bytes[..4], b"LPAG");
        u32::from_le_bytes(bytes[8..12].try_into().unwrap())
    }

    fn page_call(handle: *mut SourceHandle, start: i64, count: i64) -> (i32, *mut u8, usize) {
        let mut ptr: *mut u8 = std::ptr::null_mut();
        let mut len = 0usize;
        let code = logcore_page(handle, start, count, &mut ptr, &mut len);
        (code, ptr, len)
    }

    fn context_call(
        handle: *mut SourceHandle,
        anchor: i64,
        before: i64,
        after: i64,
    ) -> (i32, *mut u8, usize) {
        let mut ptr: *mut u8 = std::ptr::null_mut();
        let mut len = 0usize;
        let code = logcore_context(handle, anchor, before, after, &mut ptr, &mut len);
        (code, ptr, len)
    }

    fn open_query(handle: *mut SourceHandle, filter: &str) -> (i32, *mut QueryHandle) {
        let text = CString::new(filter).unwrap();
        let mut query: *mut QueryHandle = std::ptr::null_mut();
        let code = logcore_open_query(handle, text.as_ptr(), &mut query);
        (code, query)
    }

    fn query_page_call(query: *mut QueryHandle, start: i64, count: i64) -> (i32, *mut u8, usize) {
        let mut ptr: *mut u8 = std::ptr::null_mut();
        let mut len = 0usize;
        let code = logcore_query_page(query, start, count, &mut ptr, &mut len);
        (code, ptr, len)
    }

    fn query_page_backward_call(
        query: *mut QueryHandle,
        end: i64,
        count: i64,
    ) -> (i32, *mut u8, usize) {
        let mut ptr: *mut u8 = std::ptr::null_mut();
        let mut len = 0usize;
        let code = logcore_query_page_backward(query, end, count, &mut ptr, &mut len);
        (code, ptr, len)
    }

    fn doc_row_at(ptr: *const u8, len: usize, record: usize) -> u32 {
        let bytes = unsafe { std::slice::from_raw_parts(ptr, len) };
        let at = 56 + record * 96;
        u32::from_le_bytes(bytes[at..at + 4].try_into().unwrap())
    }

    fn paging_fixture(tag: &str) -> (std::path::PathBuf, std::path::PathBuf) {
        let dir = temp_dir(tag);
        let file = text_file(
            &dir,
            "p.log",
            &[
                "11-14 12:00:01.123  1  2 I Tag: a",
                "11-14 12:00:02.123  3  4 D Tag: b",
                "11-14 12:00:03.123  5  6 E Tag: c",
            ],
        );
        (dir, file)
    }

    #[test]
    fn cabi_row_count_matches_descriptor() {
        let (dir, file) = paging_fixture("ffi-rowcount");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-rc", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let mut rows = 0u64;
        assert_eq!(logcore_row_count(handle, &mut rows), OK);
        assert_eq!(rows, 3);
        assert_eq!(descriptor(handle)["rowCount"].as_u64(), Some(3));
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_row_count_before_loaded_invalid() {
        let (dir, file) = paging_fixture("ffi-rowcount-gate");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-rcg", "", &[], 500, "Auto");
        let (code, handle, _) = plan(&req);
        assert_eq!(code, OK);
        handle_ref(handle).hold_loader();
        assert_eq!(logcore_commit(handle), OK);
        let mut rows = 0u64;
        assert_eq!(logcore_row_count(handle, &mut rows), INVALID_STATE);
        handle_ref(handle).release_loader();
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_row_count_null_out_invalid() {
        let (dir, file) = paging_fixture("ffi-rowcount-null");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-rcn", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        assert_eq!(
            logcore_row_count(handle, std::ptr::null_mut()),
            logcore_core::error::INVALID_ARG
        );
        assert_eq!(take_error()["params"]["field"], "out");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_page_beyond_rows_returns_empty() {
        let (dir, file) = paging_fixture("ffi-page-beyond");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-pb", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, ptr, len) = page_call(handle, 3, 5);
        assert_eq!(code, OK);
        assert_eq!(len, 56);
        assert_eq!(header_rows(ptr), 0);
        logcore_free_page(ptr, len);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_page_zero_count_returns_header_only() {
        let (dir, file) = paging_fixture("ffi-page-zero");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-pz", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, ptr, len) = page_call(handle, 0, 0);
        assert_eq!(code, OK);
        assert_eq!(len, 56);
        assert_eq!(header_rows(ptr), 0);
        logcore_free_page(ptr, len);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn logcore_context_returns_page_layout() {
        let (dir, file) = paging_fixture("ffi-context");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-ctx", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, ptr, len) = context_call(handle, 1, 1, 0);
        assert_eq!(code, OK);
        let bytes = unsafe { std::slice::from_raw_parts(ptr, len) };
        assert_eq!(&bytes[..4], b"LPAG", "复用页布局");
        assert_eq!(header_rows(ptr), 2);
        assert_eq!(doc_row_at(ptr, len, 0), 0);
        assert_eq!(doc_row_at(ptr, len, 1), 1);
        assert_eq!(u32::from_le_bytes(bytes[12..16].try_into().unwrap()), 0);
        logcore_free_page(ptr, len);

        let (code, ptr, len) = context_call(handle, 3, 1, 1);
        assert_eq!(code, OK, "锚点越界合法");
        assert_eq!(len, 56);
        assert_eq!(header_rows(ptr), 0);
        logcore_free_page(ptr, len);

        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_page_count_over_max_field() {
        let (dir, file) = paging_fixture("ffi-page-max");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-pm", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, ptr, len) = page_call(handle, 0, 4097);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "count");
        assert!(ptr.is_null() && len == 0);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_page_negative_start_field() {
        let (dir, file) = paging_fixture("ffi-page-negstart");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-pns", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, _, _) = page_call(handle, -1, 1);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "start");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_page_negative_count_field() {
        let (dir, file) = paging_fixture("ffi-page-negcount");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-pnc", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, _, _) = page_call(handle, 0, -1);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "count");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_page_invalid_state_beats_param_error() {
        let (dir, file) = paging_fixture("ffi-page-state");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-pst", "", &[], 500, "Auto");
        let (code, handle, _) = plan(&req);
        assert_eq!(code, OK);
        handle_ref(handle).hold_loader();
        assert_eq!(logcore_commit(handle), OK);
        let (code, _, _) = page_call(handle, -1, -1);
        assert_eq!(code, INVALID_STATE, "非法状态先于参数校验");
        handle_ref(handle).release_loader();
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_page_null_out_invalid() {
        let (dir, file) = paging_fixture("ffi-page-nullout");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-pno", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let mut len = 99usize;
        let code = logcore_page(handle, 0, 1, std::ptr::null_mut(), &mut len);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "out");
        assert_eq!(len, 0, "失败路径清空长度");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_page_error_clears_out() {
        let (dir, file) = paging_fixture("ffi-page-clear");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-pcl", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let mut ptr: *mut u8 = 1 as *mut u8;
        let mut len = 7usize;
        let code = logcore_page(handle, 0, 5000, &mut ptr, &mut len);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert!(ptr.is_null());
        assert_eq!(len, 0);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_page_start_near_i64_max_returns_empty() {
        let (dir, file) = paging_fixture("ffi-page-imax");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-pim", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, ptr, len) = page_call(handle, i64::MAX, 5);
        assert_eq!(code, OK, "起点饱和后为空页而非溢出");
        assert_eq!(len, 56);
        assert_eq!(header_rows(ptr), 0);
        logcore_free_page(ptr, len);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_free_page_null_safe() {
        logcore_free_page(std::ptr::null_mut(), 0);
        logcore_free_page(std::ptr::null_mut(), 56);
    }

    #[test]
    fn cabi_open_query_rejects_null_out() {
        let (dir, file) = paging_fixture("ffi-q-nullout");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-qn", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let filter = CString::new("{}").unwrap();
        let code = logcore_open_query(handle, filter.as_ptr(), std::ptr::null_mut());
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "out");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_open_query_invalid_filter_field() {
        let (dir, file) = paging_fixture("ffi-q-badfilter");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-qb", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, r#"{"levels":[0]}"#);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert!(query.is_null(), "失败不产出查询句柄");
        assert_eq!(take_error()["params"]["field"], "levels");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_query_page_roundtrip() {
        let (dir, file) = paging_fixture("ffi-q-page");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-qp", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, r#"{"pids":{"values":[3]}}"#);
        assert_eq!(code, OK);
        let mut rows = 0u64;
        assert_eq!(logcore_query_row_count(query, &mut rows), OK);
        assert_eq!(rows, 1);
        let (code, ptr, len) = query_page_call(query, 0, 10);
        assert_eq!(code, OK);
        assert_eq!(header_rows(ptr), 1);
        assert_eq!(doc_row_at(ptr, len, 0), 1, "行记录写真实文档行号");
        logcore_free_page(ptr, len);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_query_page_backward_roundtrip() {
        let (dir, file) = paging_fixture("ffi-q-back");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-qbk", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        let (code, ptr, len) = query_page_backward_call(query, 3, 2);
        assert_eq!(code, OK);
        assert_eq!(header_rows(ptr), 2);
        assert_eq!(
            (doc_row_at(ptr, len, 0), doc_row_at(ptr, len, 1)),
            (1, 2),
            "取终点前最近两行且页内升序"
        );
        logcore_free_page(ptr, len);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_query_resolve_no_result_is_minus_one() {
        let (dir, file) = paging_fixture("ffi-q-resolve");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-qr", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, r#"{"pids":{"values":[999]}}"#);
        assert_eq!(code, OK);
        let mut out_row = 7i64;
        assert_eq!(logcore_query_resolve(query, 1, &mut out_row), OK);
        assert_eq!(out_row, -1, "无定位不是错误，写 -1");
        let mut out_row = 7i64;
        assert_eq!(logcore_query_resolve(query, -5, &mut out_row), OK);
        assert_eq!(out_row, -1, "空结果集负锚点同样写 -1");
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_query_page_clears_out_on_error() {
        let (dir, file) = paging_fixture("ffi-q-clear");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-qc", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        let mut ptr: *mut u8 = 1 as *mut u8;
        let mut len = 7usize;
        let code = logcore_query_page(query, 0, 5000, &mut ptr, &mut len);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "count");
        assert!(ptr.is_null(), "失败路径清空页指针");
        assert_eq!(len, 0);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_free_query_null_safe() {
        assert_eq!(logcore_free_query(std::ptr::null_mut()), OK);
        let (dir, file) = paging_fixture("ffi-q-free");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-qf", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    // ── 标记导出 ──

    fn mark_bits_call(
        handle: *mut SourceHandle,
        start: i64,
        count: i64,
        out: &mut [u8],
    ) -> (i32, usize) {
        let mut written = usize::MAX;
        let code = logcore_mark_bits(
            handle,
            start,
            count,
            out.as_mut_ptr(),
            out.len(),
            &mut written,
        );
        (code, written)
    }

    #[test]
    fn cabi_mark_roundtrip() {
        let (dir, file) = paging_fixture("ffi-mark-roundtrip");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-mk", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        assert_eq!(logcore_mark(handle, 1), OK);
        assert_eq!(logcore_mark(handle, 1), OK, "重复标记幂等");
        let mut count = 0u64;
        assert_eq!(logcore_mark_count(handle, &mut count), OK);
        assert_eq!(count, 1);
        let mut row = 99i64;
        assert_eq!(logcore_next_mark(handle, -1, &mut row), OK);
        assert_eq!(row, 1);
        assert_eq!(logcore_next_mark(handle, 1, &mut row), OK);
        assert_eq!(row, -1, "无下一个返回 -1");
        assert_eq!(logcore_prev_mark(handle, i64::MAX, &mut row), OK);
        assert_eq!(row, 1);
        assert_eq!(logcore_prev_mark(handle, 1, &mut row), OK);
        assert_eq!(row, -1, "无上一个返回 -1");
        assert_eq!(logcore_unmark(handle, 1), OK);
        assert_eq!(logcore_mark_count(handle, &mut count), OK);
        assert_eq!(count, 0);
        assert_eq!(logcore_clear_marks(handle), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_mark_bits_writes_and_short_tail() {
        let (dir, file) = paging_fixture("ffi-mark-bits");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-mb", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        assert_eq!(logcore_mark(handle, 1), OK);
        assert_eq!(logcore_mark(handle, 2), OK);
        let mut out = [7u8; 3];
        let (code, written) = mark_bits_call(handle, 0, 3, &mut out);
        assert_eq!(code, OK);
        assert_eq!(written, 3);
        assert_eq!(out, [0, 1, 1]);
        let (code, written) = mark_bits_call(handle, 2, 10, &mut out[..1]);
        assert_eq!(code, OK);
        assert_eq!(written, 1, "尾段短读");
        assert_eq!(out[0], 1);
        let (code, written) = mark_bits_call(handle, 0, 0, &mut []);
        assert_eq!((code, written), (OK, 0), "count == 0 返回 0 行");
        let (code, written) = mark_bits_call(handle, 3, 5, &mut []);
        assert_eq!((code, written), (OK, 0), "起点越界返回 0 行");
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_mark_bits_errors() {
        let (dir, file) = paging_fixture("ffi-mark-bits-err");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-mbe", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let mut out = [0u8; 3];

        let mut written = 99usize;
        let code = logcore_mark_bits(handle, 0, 3, std::ptr::null_mut(), 3, &mut written);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "out");
        assert_eq!(written, 0, "失败路径清空 written");

        let code = logcore_mark_bits(handle, 0, 3, out.as_mut_ptr(), 3, std::ptr::null_mut());
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "written");

        let (code, written) = mark_bits_call(handle, 0, 3, &mut out[..2]);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "cap");
        assert_eq!(written, 0, "容量不足清空 written");

        let (code, _) = mark_bits_call(handle, -1, 1, &mut [0u8; 1]);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "start");

        let (code, _) = mark_bits_call(handle, 0, -1, &mut [0u8; 1]);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "count");

        let over = logcore_core::page::MAX_PAGE_ROWS as i64 + 1;
        let (code, _) = mark_bits_call(handle, 0, over, &mut [0u8; 1]);
        assert_eq!(code, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "count");

        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_mark_state_and_range() {
        let (dir, file) = paging_fixture("ffi-mark-gate");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-mg", "", &[], 500, "Auto");
        let (code, handle, _) = plan(&req);
        assert_eq!(code, OK);
        handle_ref(handle).hold_loader();
        assert_eq!(logcore_commit(handle), OK);
        assert_eq!(logcore_mark(handle, 0), INVALID_STATE);
        assert_eq!(
            logcore_mark_count(handle, std::ptr::null_mut()),
            INVALID_STATE,
            "状态门禁先于 out 校验"
        );
        let mut written = 5usize;
        assert_eq!(
            logcore_mark_bits(handle, 0, 1, std::ptr::null_mut(), 0, &mut written),
            INVALID_STATE
        );
        assert_eq!(written, 0);
        handle_ref(handle).release_loader();
        assert!(wait_until(|| handle_ref(handle).state() == State::Loaded));
        let out_of_range = logcore_mark(handle, 3);
        assert_eq!(out_of_range, logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "row");
        assert_eq!(logcore_mark(handle, 2), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_mark_closed() {
        let (dir, file) = paging_fixture("ffi-mark-closed");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-mc", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        assert_eq!(logcore_mark(handle, 0), OK);
        assert_eq!(logcore_close(handle), OK);
        let mut count = 0u64;
        let mut row = 0i64;
        let mut written = 3usize;
        assert_eq!(logcore_mark(handle, 1), CLOSED);
        assert_eq!(logcore_unmark(handle, 0), CLOSED);
        assert_eq!(logcore_clear_marks(handle), CLOSED);
        assert_eq!(logcore_mark_count(handle, &mut count), CLOSED);
        assert_eq!(logcore_next_mark(handle, -1, &mut row), CLOSED);
        assert_eq!(logcore_prev_mark(handle, -1, &mut row), CLOSED);
        let mut buf = [0u8; 1];
        assert_eq!(
            logcore_mark_bits(handle, 0, 1, buf.as_mut_ptr(), 1, &mut written),
            CLOSED
        );
        assert_eq!(written, 0);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    // ── 导出 ──

    fn export_begin(
        query: *mut QueryHandle,
        target: &std::path::Path,
        overwrite: bool,
    ) -> (i32, *mut ExportJob) {
        let text = CString::new(target.to_string_lossy().as_bytes()).unwrap();
        let mut job: *mut ExportJob = std::ptr::null_mut();
        let code = logcore_query_export(query, text.as_ptr(), i32::from(overwrite), &mut job);
        (code, job)
    }

    fn export_begin_options(
        query: *mut QueryHandle,
        request: &str,
    ) -> (i32, *mut ExportJob) {
        let text = CString::new(request).unwrap();
        let mut job: *mut ExportJob = std::ptr::null_mut();
        let code = logcore_query_export_with_options(query, text.as_ptr(), &mut job);
        (code, job)
    }

    fn poll_export(job: *mut ExportJob) -> Value {
        let mut out: *mut c_char = std::ptr::null_mut();
        let code = logcore_export_poll_events(job, &mut out);
        read_json(code, out)
    }

    fn wait_export(job: *mut ExportJob) -> Vec<Value> {
        let deadline = std::time::Instant::now() + std::time::Duration::from_secs(10);
        let mut all: Vec<Value> = Vec::new();
        loop {
            for event in poll_export(job).as_array().cloned().unwrap_or_default() {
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
            assert!(
                std::time::Instant::now() < deadline,
                "等待导出终态超时：{all:?}"
            );
            std::thread::sleep(std::time::Duration::from_millis(2));
        }
    }

    fn no_temp_files(dir: &std::path::Path) -> bool {
        std::fs::read_dir(dir)
            .unwrap()
            .filter_map(|entry| entry.ok())
            .all(|entry| !entry.file_name().to_string_lossy().starts_with(".logcore-export-"))
    }

    fn large_fixture(tag: &str, rows: usize) -> (std::path::PathBuf, std::path::PathBuf) {
        let dir = temp_dir(tag);
        let lines: Vec<String> = (0..rows)
            .map(|i| {
                format!(
                    "11-14 12:00:{:02}.{:03}  1  2 I Tag: line {i}",
                    i / 1000 % 60,
                    i % 1000
                )
            })
            .collect();
        let refs: Vec<&str> = lines.iter().map(String::as_str).collect();
        let file = text_file(&dir, "big.log", &refs);
        (dir, file)
    }

    struct ExportHooks;

    impl Drop for ExportHooks {
        fn drop(&mut self) {
            logcore_core::export::test_hooks::reset();
        }
    }

    #[test]
    fn cabi_query_export_roundtrip() {
        let (dir, file) = paging_fixture("ffi-export-roundtrip");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-ex", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        let target = dir.join("out.log");
        let (code, job) = export_begin(query, &target, false);
        assert_eq!(code, OK);
        let events = wait_export(job);
        let done = events.last().unwrap();
        assert_eq!(done["type"], "done");
        assert_eq!(done["rows"], 3);
        assert_eq!(
            done["bytes"].as_u64(),
            Some(std::fs::metadata(&target).unwrap().len())
        );
        assert_eq!(
            std::fs::read(&target).unwrap(),
            std::fs::read(&file).unwrap(),
            "无过滤导出与源内容一致"
        );
        assert_eq!(logcore_export_free(job), OK);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn query_export_with_options_defaults_to_text() {
        let (dir, file) = paging_fixture("ffi-export-options-default");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-eo", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        let target = dir.join("out.log");
        let request = json!({ "path": target.to_string_lossy() }).to_string();
        let (code, job) = export_begin_options(query, &request);
        assert_eq!(code, OK);
        let events = wait_export(job);
        assert_eq!(events.last().unwrap()["type"], "done");
        assert_eq!(
            std::fs::read(&target).unwrap(),
            std::fs::read(&file).unwrap(),
            "缺省选项等价旧入口"
        );
        assert_eq!(logcore_export_free(job), OK);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn export_invalid_gzip_type_rejected() {
        let (dir, file) = paging_fixture("ffi-export-bad-gzip");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-eg", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        let target = dir.join("out.log");
        let request =
            json!({ "path": target.to_string_lossy(), "gzip": "true" }).to_string();
        let (code, job) = export_begin_options(query, &request);
        assert_eq!(code, INVALID_ARG);
        assert!(job.is_null());
        let err = take_error();
        assert_eq!(err["params"]["field"], "gzip");
        assert!(!target.exists());
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn export_invalid_request_rejected() {
        let (dir, file) = paging_fixture("ffi-export-bad-request");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-er", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        let (code, job) = export_begin_options(query, "not json");
        assert_eq!(code, INVALID_ARG);
        assert!(job.is_null());
        let err = take_error();
        assert_eq!(err["params"]["field"], "request");

        let target = dir.join("out.log");
        let request =
            json!({ "path": target.to_string_lossy(), "bogus": 1 }).to_string();
        let (code, job) = export_begin_options(query, &request);
        assert_eq!(code, INVALID_ARG);
        assert!(job.is_null());
        let err = take_error();
        assert_eq!(err["params"]["field"], "bogus");
        assert!(!target.exists());
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_export_poll_events_schema() {
        let (dir, file) = paging_fixture("ffi-export-schema");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-es", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        let target = dir.join("out.log");
        let (code, job) = export_begin(query, &target, false);
        assert_eq!(code, OK);
        let events = wait_export(job);
        assert_eq!(events[0]["type"], "progress", "首条为进度");
        assert_eq!(events[0]["writtenRows"], 0);
        assert_eq!(events[0]["totalRows"], 3);
        let done = events.last().unwrap();
        assert_eq!(done["type"], "done");
        assert!(done["rows"].is_u64() && done["bytes"].is_u64());
        assert_eq!(poll_export(job), Value::Array(Vec::new()));
        assert_eq!(logcore_export_free(job), OK);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_export_cancel_roundtrip() {
        let _hooks = ExportHooks;
        logcore_core::export::test_hooks::set_chunk_delay(50);
        let (dir, file) = paging_fixture("ffi-export-cancel");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-ec", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        let target = dir.join("out.log");
        let (code, job) = export_begin(query, &target, false);
        assert_eq!(code, OK);
        assert_eq!(logcore_export_cancel(job), OK);
        let events = wait_export(job);
        assert_eq!(events.last().unwrap()["type"], "cancelled");
        assert!(!target.exists(), "取消不产出目标文件");
        assert!(no_temp_files(&dir));
        assert_eq!(logcore_export_free(job), OK);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_export_begin_clears_out_on_error() {
        let (dir, file) = paging_fixture("ffi-export-clear");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-ecl", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);

        let relative = CString::new("out.log").unwrap();
        let mut job: *mut ExportJob = 1 as *mut ExportJob;
        assert_eq!(
            logcore_query_export(query, relative.as_ptr(), 0, &mut job),
            logcore_core::error::INVALID_ARG
        );
        assert!(job.is_null(), "失败路径清空作业指针");
        assert_eq!(take_error()["params"]["field"], "path");

        let target = dir.join("out.log");
        let abs = CString::new(target.to_string_lossy().as_bytes()).unwrap();
        let mut job: *mut ExportJob = 1 as *mut ExportJob;
        assert_eq!(
            logcore_query_export(std::ptr::null_mut(), abs.as_ptr(), 0, &mut job),
            logcore_core::error::INVALID_ARG
        );
        assert!(job.is_null());
        assert_eq!(take_error()["params"]["field"], "query");

        let mut job: *mut ExportJob = 1 as *mut ExportJob;
        assert_eq!(
            logcore_query_export(query, std::ptr::null(), 0, &mut job),
            logcore_core::error::INVALID_ARG
        );
        assert!(job.is_null());
        assert_eq!(take_error()["params"]["field"], "path");

        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_export_free_null_safe() {
        assert_eq!(logcore_export_free(std::ptr::null_mut()), OK);
        assert_eq!(logcore_export_cancel(std::ptr::null_mut()), logcore_core::error::INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "job");
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(
            logcore_export_poll_events(std::ptr::null_mut(), &mut out),
            logcore_core::error::INVALID_ARG
        );
        assert_eq!(take_error()["params"]["field"], "job");
    }

    #[test]
    fn cabi_export_free_waits_cancel() {
        let _hooks = ExportHooks;
        logcore_core::export::test_hooks::set_chunk_delay(20);
        let (dir, file) = large_fixture("ffi-export-free", 300_000);
        let req = file_request(&file, &dir, &dir, "logcore-ffi-ef", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        let target = dir.join("out.log");
        let (code, job) = export_begin(query, &target, false);
        assert_eq!(code, OK);
        assert_eq!(logcore_export_free(job), OK, "释放阻塞至工作线程结束");
        assert!(!target.exists(), "释放后目标不存在");
        assert!(no_temp_files(&dir), "释放后无临时文件");
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    // ── 聚合与崩溃清单 ──

    fn aggregate_call(query: *mut QueryHandle, request: &str) -> (i32, Value) {
        let text = CString::new(request).unwrap();
        let mut out: *mut c_char = std::ptr::null_mut();
        let code = logcore_query_aggregate(query, text.as_ptr(), &mut out);
        let value = if out.is_null() { Value::Null } else { take(out) };
        (code, value)
    }

    fn crashes_call(query: *mut QueryHandle, request: &str) -> (i32, Value) {
        let text = CString::new(request).unwrap();
        let mut out: *mut c_char = std::ptr::null_mut();
        let code = logcore_query_crashes(query, text.as_ptr(), &mut out);
        let value = if out.is_null() { Value::Null } else { take(out) };
        (code, value)
    }

    #[test]
    fn cabi_query_aggregate_roundtrip() {
        let (dir, file) = paging_fixture("ffi-agg-roundtrip");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-ag", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, r#"{"pids":{"values":[1,3]}}"#);
        assert_eq!(code, OK);
        let (code, value) = aggregate_call(query, r#"{"dimension":"level"}"#);
        assert_eq!(code, OK);
        let items = value["items"].as_array().unwrap();
        assert_eq!(items.len(), 2);
        assert_eq!(items[0]["value"], 2);
        assert_eq!(items[0]["count"], 1);
        assert_eq!(items[1]["value"], 3);
        assert_eq!(items[1]["count"], 1);
        assert_eq!(value["totalDistinct"], 2);
        assert_eq!(value["truncated"], false);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_query_aggregate_empty_result() {
        let (dir, file) = paging_fixture("ffi-agg-empty");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-ae", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, r#"{"pids":{"values":[999]}}"#);
        assert_eq!(code, OK);
        let (code, value) = aggregate_call(query, r#"{"dimension":"pid"}"#);
        assert_eq!(code, OK);
        assert!(value["items"].as_array().unwrap().is_empty());
        assert_eq!(value["totalDistinct"], 0);
        assert_eq!(value["truncated"], false);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_query_aggregate_param_errors() {
        let (dir, file) = paging_fixture("ffi-agg-param");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-ap", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);

        let (code, value) = aggregate_call(query, r#"{"dimension":"hour"}"#);
        assert_eq!(code, INVALID_ARG);
        assert!(value.is_null(), "失败不产出 JSON");
        assert_eq!(take_error()["params"]["field"], "dimension");

        let (code, value) = aggregate_call(query, r#"{"dimension":"level","topN":-1}"#);
        assert_eq!(code, INVALID_ARG);
        assert!(value.is_null());
        assert_eq!(take_error()["params"]["field"], "topN");

        let (code, value) = aggregate_call(std::ptr::null_mut(), r#"{"dimension":"level"}"#);
        assert_eq!(code, INVALID_ARG);
        assert!(value.is_null());
        assert_eq!(take_error()["params"]["field"], "query");

        let text = CString::new("{}").unwrap();
        assert_eq!(
            logcore_query_aggregate(query, text.as_ptr(), std::ptr::null_mut()),
            INVALID_ARG
        );
        assert_eq!(take_error()["params"]["field"], "out");

        let (code, value) = crashes_call(query, r#"{"crashKinds":[4]}"#);
        assert_eq!(code, INVALID_ARG);
        assert!(value.is_null());
        assert_eq!(take_error()["params"]["field"], "crashKinds");

        let (code, value) = crashes_call(query, r#"{"limit":-1}"#);
        assert_eq!(code, INVALID_ARG);
        assert!(value.is_null());
        assert_eq!(take_error()["params"]["field"], "limit");

        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_query_aggregate_live_rejected() {
        let dir = temp_dir("ffi-agg-live");
        let req = logcore_core::testutil::device_request(&dir);
        let (code, handle, _) = plan(&req);
        assert_eq!(code, OK);
        assert_eq!(logcore_commit(handle), OK);
        assert!(wait_until(|| handle_ref(handle).state() == State::Running));
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);

        let (code, value) = aggregate_call(query, r#"{"dimension":"level"}"#);
        assert_eq!(code, INVALID_ARG);
        assert!(value.is_null(), "采集查询不产出空结果或部分结果");
        assert_eq!(take_error()["params"]["field"], "query");

        let (code, value) = crashes_call(query, "{}");
        assert_eq!(code, INVALID_ARG);
        assert!(value.is_null());
        assert_eq!(take_error()["params"]["field"], "query");

        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_stop(handle), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    fn crash_fixture(tag: &str) -> (std::path::PathBuf, std::path::PathBuf) {
        let dir = temp_dir(tag);
        let file = text_file(
            &dir,
            "c.log",
            &[
                "11-14 12:00:00.000  100  200 E AndroidRuntime: FATAL EXCEPTION: main",
                "11-14 12:00:00.001  100  200 E AndroidRuntime: Process: com.example.app, PID: 100",
                "11-14 12:00:00.002  100  200 E AndroidRuntime: java.lang.RuntimeException: boom",
                "11-14 12:00:00.003  100  200 I T: normal 1",
                "11-14 12:00:00.004  100  200 E AndroidRuntime: FATAL EXCEPTION: second",
                "11-14 12:00:00.005  100  200 E AndroidRuntime: Process: com.example.other, PID: 100",
                "11-14 12:00:00.006  100  200 E AndroidRuntime: not an exception",
                "11-14 12:00:00.007  100  200 I T: normal 2",
                "ANR in com.example.anr",
            ],
        );
        (dir, file)
    }

    #[test]
    fn cabi_query_crashes_roundtrip() {
        let (dir, file) = crash_fixture("ffi-crash-roundtrip");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-cr", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);

        let (code, value) = crashes_call(query, r#"{"crashKinds":[0],"limit":1}"#);
        assert_eq!(code, OK);
        let items = value["items"].as_array().unwrap();
        assert_eq!(items.len(), 1);
        assert_eq!(items[0]["row"], 0);
        assert_eq!(items[0]["kind"], 0);
        assert_eq!(items[0]["exceptionType"], "java.lang.RuntimeException");
        assert_eq!(items[0]["packageName"], "com.example.app");
        assert_eq!(items[0]["pid"], 100);
        assert_eq!(items[0]["tid"], 200);
        assert_eq!(value["total"], 2);
        assert_eq!(value["truncated"], true);

        let (code, value) = crashes_call(query, "{}");
        assert_eq!(code, OK);
        let items = value["items"].as_array().unwrap();
        assert_eq!(items.len(), 3, "Java 两条 + ANR 一条");
        assert_eq!(items[1]["row"], 4);
        assert!(items[1]["exceptionType"].is_null(), "缺失异常类型返回 null");
        assert_eq!(items[1]["packageName"], "com.example.other");
        let anr = &items[2];
        assert_eq!(anr["row"], 8);
        assert_eq!(anr["kind"], 2);
        assert!(anr["pid"].is_null(), "缺失进程号返回 null");
        assert!(anr["tid"].is_null(), "缺失线程号返回 null");
        assert_eq!(anr["packageName"], "com.example.anr");
        assert_eq!(value["total"], 3);
        assert_eq!(value["truncated"], false);

        let (code, value) = crashes_call(query, r#"{"crashKinds":[1]}"#);
        assert_eq!(code, OK);
        assert!(value["items"].as_array().unwrap().is_empty());
        assert_eq!(value["total"], 0);
        assert_eq!(value["truncated"], false);

        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    #[test]
    fn cabi_query_crashes_empty() {
        let (dir, file) = paging_fixture("ffi-crash-empty");
        let req = file_request(&file, &dir, &dir, "logcore-ffi-ce", "", &[], 500, "Auto");
        let handle = loaded_handle(&req);
        let (code, query) = open_query(handle, "{}");
        assert_eq!(code, OK);
        let (code, value) = crashes_call(query, "{}");
        assert_eq!(code, OK);
        assert!(value["items"].as_array().unwrap().is_empty());
        assert_eq!(value["total"], 0);
        assert_eq!(value["truncated"], false);
        assert_eq!(logcore_free_query(query), OK);
        assert_eq!(logcore_close(handle), OK);
        assert_eq!(logcore_free_handle(handle), OK);
    }

    // ---------- raw_search（change rg-kernel-search） ----------

    fn raw_search_call(request: &str) -> (i32, Value) {
        let text = CString::new(request).unwrap();
        let mut out: *mut c_char = std::ptr::null_mut();
        let code = logcore_raw_search(text.as_ptr(), &mut out);
        let value = if out.is_null() { Value::Null } else { take(out) };
        (code, value)
    }

    /// raw_search 夹具目录：建空 `.git` 隔离宿主仓库根的 `.gitignore`
    /// （ignore crate 遇 `.git` 边界即停止继承父目录 ignore 规则）。
    fn raw_search_dir(tag: &str) -> std::path::PathBuf {
        let dir = temp_dir(tag);
        std::fs::create_dir_all(dir.join(".git")).unwrap();
        dir
    }

    #[test]
    fn cabi_raw_search_roundtrip() {
        let dir = raw_search_dir("ffi-rawsearch-rt");
        text_file(&dir, "a.log", &["plain", "needle one", "plain"]);
        let req = serde_json::json!({
            "path": dir.to_string_lossy(),
            "pattern": "needle",
        })
        .to_string();
        let (code, value) = raw_search_call(&req);
        assert_eq!(code, OK);
        let hits = value["hits"].as_array().unwrap();
        assert_eq!(hits.len(), 1);
        assert!(hits[0]["path"].as_str().unwrap().ends_with("a.log"));
        assert_eq!(hits[0]["line"], 2);
        assert_eq!(hits[0]["text"], "needle one");
        assert_eq!(value["truncated"], false);
        assert!(value["elapsedMs"].is_u64());
        assert_eq!(logcore_free_string(std::ptr::null_mut()), ());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn cabi_raw_search_modes() {
        let dir = raw_search_dir("ffi-rawsearch-modes");
        text_file(&dir, "a.log", &["needle", "needle"]);
        // count 形态。
        let req = serde_json::json!({
            "path": dir.to_string_lossy(),
            "pattern": "needle",
            "mode": "count",
        })
        .to_string();
        let (code, value) = raw_search_call(&req);
        assert_eq!(code, OK);
        assert_eq!(value["count"], 2);
        assert_eq!(value["filesMatched"], 1);
        assert!(value["hits"].is_null());
        // files 形态。
        let req = serde_json::json!({
            "path": dir.to_string_lossy(),
            "pattern": "needle",
            "mode": "files",
        })
        .to_string();
        let (code, value) = raw_search_call(&req);
        assert_eq!(code, OK);
        let files = value["files"].as_array().unwrap();
        assert_eq!(files.len(), 1);
        assert_eq!(files[0]["count"], 2);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn cabi_raw_search_invalid_json() {
        let (code, value) = raw_search_call("{not json");
        assert_eq!(code, INVALID_ARG);
        assert!(value.is_null(), "失败不产出 JSON");
        assert_eq!(take_error()["params"]["field"], "request");
    }

    #[test]
    fn cabi_raw_search_error_codes() {
        let dir = raw_search_dir("ffi-rawsearch-err");
        text_file(&dir, "a.log", &["plain"]);
        // 取值域硬帽：引擎权威拒绝（INVALID_ARG）。
        let req = serde_json::json!({
            "path": dir.to_string_lossy(),
            "pattern": "x",
            "maxHits": 0,
        })
        .to_string();
        let (code, _) = raw_search_call(&req);
        assert_eq!(code, INVALID_ARG);
        assert_eq!(take_error()["params"]["field"], "maxHits");
        // 非法正则。
        let req = serde_json::json!({
            "path": dir.to_string_lossy(),
            "pattern": "[unclosed",
        })
        .to_string();
        let (code, _) = raw_search_call(&req);
        assert_eq!(code, REGEX_INVALID);
        assert!(take_error()["params"]["reason"].is_string());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn cabi_raw_search_path_error() {
        let req = serde_json::json!({
            "path": "Z:/definitely/not/exists",
            "pattern": "x",
        })
        .to_string();
        let (code, value) = raw_search_call(&req);
        assert_eq!(code, NOT_FOUND);
        assert!(value.is_null());
        assert_eq!(
            take_error()["params"]["path"].as_str(),
            Some("Z:/definitely/not/exists")
        );
    }

    #[test]
    fn cabi_raw_search_timeout_invalid_rejected() {
        // timeoutMs 取值域由引擎权威判定：非法值 INVALID_ARG 且字段归属透传。
        let dir = raw_search_dir("ffi-rawsearch-timeout");
        text_file(&dir, "a.log", &["needle\n"]);
        let req = serde_json::json!({
            "path": dir.to_string_lossy(),
            "pattern": "needle",
            "timeoutMs": 0,
        })
        .to_string();
        let (code, value) = raw_search_call(&req);
        assert_eq!(code, INVALID_ARG);
        assert!(value.is_null());
        assert_eq!(take_error()["params"]["field"], "timeoutMs");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn cabi_raw_search_timedout_and_encoding_in_shape() {
        // 正常结果携带 timedOut 字段；UTF-8 命中不带 encoding 标注。
        let dir = raw_search_dir("ffi-rawsearch-shape");
        text_file(&dir, "a.log", &["needle here\n"]);
        let req = serde_json::json!({
            "path": dir.to_string_lossy(),
            "pattern": "needle",
            "timeoutMs": 60_000,
        })
        .to_string();
        let (code, value) = raw_search_call(&req);
        assert_eq!(code, OK);
        assert_eq!(value["timedOut"], false);
        assert!(value["hits"][0]["encoding"].is_null());
        assert_eq!(value["hits"][0]["text"], "needle here");
        let _ = std::fs::remove_dir_all(&dir);
    }

    // ── 目录时间覆盖扫描（dir-timeline）──

    fn begin_dir(root: &std::path::Path) -> (i32, *mut DirScanJob) {
        let text = CString::new(root.to_string_lossy().to_string()).unwrap();
        let mut job: *mut DirScanJob = std::ptr::null_mut();
        let code = logcore_begin_dir_scan(text.as_ptr(), &mut job);
        (code, job)
    }

    fn poll_dir(job: *mut DirScanJob) -> Value {
        let mut out: *mut c_char = std::ptr::null_mut();
        let code = logcore_poll_dir_scan_events(job, &mut out);
        assert_eq!(code, OK);
        take(out)
    }

    /// 轮询到终态，返回累积事件与终态类型。
    fn drain_dir(job: *mut DirScanJob) -> (Vec<Value>, String) {
        let acc: std::sync::Mutex<Vec<Value>> = std::sync::Mutex::new(Vec::new());
        let terminal: std::sync::Mutex<String> = std::sync::Mutex::new(String::new());
        let ok = wait_until(|| {
            for event in poll_dir(job).as_array().cloned().unwrap_or_default() {
                if let Some(kind) = event["type"].as_str() {
                    if matches!(kind, "done" | "cancelled" | "error") {
                        *terminal.lock().unwrap() = kind.to_string();
                    }
                }
                acc.lock().unwrap().push(event);
            }
            !terminal.lock().unwrap().is_empty()
        });
        let acc = acc.into_inner().unwrap();
        assert!(ok, "目录扫描应在期限内终结：{acc:?}");
        (acc, terminal.into_inner().unwrap())
    }

    #[test]
    fn begin_poll_cancel_roundtrip() {
        let dir = temp_dir("ffi-dirscan");
        text_file(&dir, "a.log", &["11-14 12:00:01.123  1  2 I Tag: hello"]);
        std::fs::create_dir_all(dir.join("sub")).unwrap();
        text_file(&dir.join("sub"), "b.log", &["11-14 12:00:05.000  1  2 I Tag: deep"]);

        let (code, job) = begin_dir(&dir);
        assert_eq!(code, OK);
        let (events, terminal) = drain_dir(job);
        assert_eq!(terminal, "done");
        let files: Vec<&Value> = events.iter().filter(|e| e["type"] == "file").collect();
        assert_eq!(files.len(), 2, "递归枚举应上报两个文件：{events:?}");
        let paths: Vec<&str> = files.iter().filter_map(|e| e["path"].as_str()).collect();
        assert!(paths.contains(&"sub/b.log"), "路径应含子目录段");
        let range = events
            .iter()
            .find(|e| e["type"] == "range" && e["path"] == "a.log")
            .expect("应有范围事件");
        assert_eq!(range["first"], "11-14 12:00:01");
        assert_eq!(logcore_free_dir_scan(job), OK);

        // 取消路径：大文件扫描中途取消，终态恰为一条且为取消或完成（不重复上报）。
        let big = temp_dir("ffi-dirscan-cancel");
        let path = big.join("big.log");
        let mut content = String::new();
        for i in 0..120_000 {
            content.push_str(&format!("11-14 12:00:{:02}.000  1  2 I Tag: {i}\n", i % 60));
        }
        std::fs::write(&path, content).unwrap();
        let (code, job) = begin_dir(&big);
        assert_eq!(code, OK);
        assert_eq!(logcore_cancel_dir_scan(job), OK);
        let (events, terminal) = drain_dir(job);
        assert!(terminal == "cancelled" || terminal == "done", "终态={terminal}");
        assert_eq!(events.last().unwrap()["type"].as_str(), Some(terminal.as_str()));
        assert_eq!(logcore_free_dir_scan(job), OK);

        // 空 / 非法句柄：null 释放幂等，轮询与取消按参数错误拒绝。
        assert_eq!(logcore_free_dir_scan(std::ptr::null_mut()), OK);
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(
            logcore_poll_dir_scan_events(std::ptr::null_mut(), &mut out),
            INVALID_ARG
        );
        assert_eq!(
            logcore_cancel_dir_scan(std::ptr::null_mut()),
            INVALID_ARG
        );
        let _ = std::fs::remove_dir_all(&dir);
        let _ = std::fs::remove_dir_all(&big);
    }

    #[test]
    fn abi_info_reports_directory_scan_capability() {
        let mut out: *mut c_char = std::ptr::null_mut();
        assert_eq!(logcore_abi_info(&mut out), OK);
        let value = take(out);
        let caps: Vec<&str> = value["capabilities"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_str().unwrap())
            .collect();
        assert!(caps.contains(&"directoryScan"), "能力集须报告目录扫描支持");
    }
}