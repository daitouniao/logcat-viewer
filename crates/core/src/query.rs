//! 查询句柄：在已装载文件源上按过滤表达式开启，持有开启时刻的装载快照与结果集。
//!
//! 查询与源句柄解耦：源关闭后查询继续读开启时的装载内容（`Arc` 零复制共享索引）。
//! 对外坐标一律为真实文档行号，结果集序号不越出本模块。

use std::fs::File;
use std::sync::{Arc, Mutex, Weak};

use serde_json::Value;

use crate::encoding::Encoding;
use crate::error::{CoreError, CoreResult};
use crate::filter::{self, FilterExpr};
use crate::marks::Marks;
use crate::page::{self, encode_page, MAX_PAGE_ROWS};
use crate::result::ResultSet;
use crate::segment::LiveSnapshot;
use crate::sidecar::Payload;
use crate::source::{Shared, SourceHandle};
use crate::state::{self, Op, State};

pub struct QueryHandle {
    payload: Arc<Payload>,
    file: Arc<File>,
    display: String,
    marks: Arc<Marks>,
    encoding: Encoding,
    result: Arc<ResultSet>,
    live: Option<LiveBinding>,
}

/// 采集查询与源的绑定：释放时注销登记；读取按源状态映射错误。
struct LiveBinding {
    shared: Weak<Shared>,
    token: u64,
    query: Arc<LiveQuery>,
}

/// 采集查询数据面：开启快照 + 分块只追加的命中行号。
pub(crate) struct LiveQuery {
    #[allow(dead_code)]
    filter: filter::CompiledFilter,
    file: Arc<File>,
    display: String,
    encoding: Encoding,
    data: Mutex<LiveData>,
}

struct LiveData {
    snapshot: Arc<LiveSnapshot>,
    chunks: Vec<Arc<[u32]>>,
    total: usize,
    /// 已判定到的文档行（携带崩溃条件的查询用；其他查询恒为 0，不参与增量起点）。
    judged_upto: u64,
}

impl LiveQuery {
    pub(crate) fn new(
        filter: filter::CompiledFilter,
        snapshot: Arc<LiveSnapshot>,
        file: Arc<File>,
        display: String,
        encoding: Encoding,
        backfill: Vec<u32>,
        judged_upto: u64,
    ) -> Self {
        let total = backfill.len();
        let chunks = if backfill.is_empty() {
            Vec::new()
        } else {
            vec![Arc::from(backfill.into_boxed_slice())]
        };
        Self {
            filter,
            file,
            display,
            encoding,
            data: Mutex::new(LiveData {
                snapshot,
                chunks,
                total,
                judged_upto,
            }),
        }
    }

    fn total_rows(&self) -> u64 {
        let data = self.data.lock().unwrap_or_else(|e| e.into_inner());
        data.total as u64
    }

    #[cfg(any(test, feature = "test-support"))]
    fn rows_snapshot(&self) -> Vec<u32> {
        let data = self.data.lock().unwrap_or_else(|e| e.into_inner());
        data.chunks.iter().flat_map(|chunk| chunk.iter().copied()).collect()
    }

    /// 取 `[ord_start, ord_start + count)` 的文档行号与同一时刻的快照引用。
    fn page_docs(&self, ord_start: usize, count: usize) -> (Arc<LiveSnapshot>, Vec<u32>) {
        let data = self.data.lock().unwrap_or_else(|e| e.into_inner());
        let end = ord_start.saturating_add(count).min(data.total);
        let docs = if ord_start >= end {
            Vec::new()
        } else {
            docs_in_range(&data.chunks, ord_start, end)
        };
        (Arc::clone(&data.snapshot), docs)
    }

    /// 第一条文档行号不小于 `start_doc_row` 的结果序号；没有则 `None`。
    fn forward_ord(&self, start_doc_row: u32) -> Option<usize> {
        let data = self.data.lock().unwrap_or_else(|e| e.into_inner());
        let at = ord_ge(&data.chunks, start_doc_row);
        (at < data.total).then_some(at)
    }

    /// 文档行号严格小于 `end_doc_row` 的结果条数。
    fn count_before(&self, end_doc_row: u32) -> usize {
        let data = self.data.lock().unwrap_or_else(|e| e.into_inner());
        ord_ge(&data.chunks, end_doc_row)
    }

    /// 真实行 → 结果行号：命中返回该行；不命中取最近，平局取前；越界取首/末。
    fn resolve(&self, doc_row: u32) -> Option<u32> {
        let data = self.data.lock().unwrap_or_else(|e| e.into_inner());
        if data.total == 0 {
            return None;
        }
        let at = ord_ge(&data.chunks, doc_row);
        if at == data.total {
            return row_at(&data.chunks, data.total - 1);
        }
        let next = row_at(&data.chunks, at)?;
        if next == doc_row {
            return Some(next);
        }
        if at == 0 {
            return Some(next);
        }
        let prev = row_at(&data.chunks, at - 1)?;
        if next - doc_row < doc_row - prev {
            Some(next)
        } else {
            Some(prev)
        }
    }

    /// 把一次新发布快照并入查询：只判定尚未判定的文档行，命中追加为一块。
    ///
    /// 携带崩溃条件时按「已发布行数 − 前瞻窗口」保守截断，尾部未定稿行留待下一次或定稿快照补判；
    /// 定稿快照（`finalized`）不截断，补判剩余尾部行。未携带崩溃条件时沿用上次快照行数作起点。
    pub(crate) fn append_snapshot(
        &self,
        snapshot: Arc<LiveSnapshot>,
    ) -> CoreResult<AppendOutcome> {
        let has_crash = self.filter.has_crash_kinds();
        let (from, prev_rows) = {
            let data = self.data.lock().unwrap_or_else(|e| e.into_inner());
            let prev_rows = doc_rows(&data.snapshot);
            let from = if has_crash { data.judged_upto } else { prev_rows };
            (from, prev_rows)
        };
        let doc_total = doc_rows(&snapshot);
        let end = if has_crash && !snapshot.finalized {
            doc_total.saturating_sub(crate::segment::LOOKAHEAD as u64)
        } else {
            doc_total
        };
        let end = if end < from { from } else { end }.min(doc_total);
        let hits = filter::scan_live_between(
            &snapshot,
            from,
            end,
            &self.file,
            &self.display,
            &self.filter,
            self.encoding,
        )?;
        let mut data = self.data.lock().unwrap_or_else(|e| e.into_inner());
        if doc_total >= prev_rows {
            data.snapshot = snapshot;
        }
        if has_crash {
            data.judged_upto = end;
        }
        let matched = hits.len();
        if matched > 0 {
            data.chunks.push(Arc::from(hits.into_boxed_slice()));
            data.total += matched;
        }
        Ok(AppendOutcome {
            matched,
            matched_total: data.total as u64,
            doc_total,
        })
    }
}

pub(crate) struct AppendOutcome {
    pub matched: usize,
    pub matched_total: u64,
    pub doc_total: u64,
}

/// 结果序号 `[start, end)` 的文档行号（跨块拼接）。
fn docs_in_range(chunks: &[Arc<[u32]>], start: usize, end: usize) -> Vec<u32> {
    let mut out = Vec::with_capacity(end - start);
    let mut base = 0;
    for chunk in chunks {
        let len = chunk.len();
        if base >= end {
            break;
        }
        if base + len > start {
            let from = start.saturating_sub(base);
            let to = (end - base).min(len);
            out.extend_from_slice(&chunk[from..to]);
        }
        base += len;
    }
    out
}

/// 第一条不小于 `row` 的结果序号（可能等于总条数）。
fn ord_ge(chunks: &[Arc<[u32]>], row: u32) -> usize {
    let mut base = 0;
    for chunk in chunks {
        if chunk.last().is_some_and(|&last| last < row) {
            base += chunk.len();
            continue;
        }
        return base + chunk.partition_point(|&value| value < row);
    }
    base
}

fn row_at(chunks: &[Arc<[u32]>], ord: usize) -> Option<u32> {
    let mut base = 0;
    for chunk in chunks {
        if ord < base + chunk.len() {
            return Some(chunk[ord - base]);
        }
        base += chunk.len();
    }
    None
}

pub(crate) fn doc_rows(snapshot: &LiveSnapshot) -> u64 {
    snapshot
        .segments
        .iter()
        .map(|seg| seg.row_count() as u64)
        .sum()
}

impl QueryHandle {
    pub(crate) fn live(shared: Weak<Shared>, token: u64, query: Arc<LiveQuery>) -> Self {
        Self {
            payload: Arc::new(Payload::default()),
            file: Arc::clone(&query.file),
            display: query.display.clone(),
            marks: Arc::new(Marks::new()),
            encoding: query.encoding,
            result: Arc::new(ResultSet::identity(0)),
            live: Some(LiveBinding {
                shared,
                token,
                query,
            }),
        }
    }
}

impl Drop for QueryHandle {
    fn drop(&mut self) {
        if let Some(binding) = self.live.take() {
            if let Some(shared) = binding.shared.upgrade() {
                shared.release_live_query(binding.token);
            }
        }
    }
}

/// 开启查询：状态门禁先于过滤条件校验；扫描在调用线程同步完成。
pub fn open(source: &SourceHandle, filter_json: &str) -> CoreResult<QueryHandle> {
    state::check(source.state(), Op::OpenQuery)?;
    if matches!(
        source.state(),
        State::Running | State::Stopping | State::Stopped
    ) {
        return source.open_live_query(filter_json);
    }
    let (payload, file, display, marks, encoding) = source.query_snapshot()?;
    let compiled = FilterExpr::from_json(filter_json)?.compile()?;
    let result = filter::scan(&payload, &file, &display, &compiled, Some(&marks), encoding)?;
    Ok(QueryHandle {
        payload,
        file,
        display,
        marks,
        encoding,
        result: Arc::new(result),
        live: None,
    })
}

impl QueryHandle {
    #[cfg(any(test, feature = "test-support"))]
    pub(crate) fn live_rows_for_test(&self) -> Vec<u32> {
        self.live
            .as_ref()
            .map(|binding| binding.query.rows_snapshot())
            .unwrap_or_default()
    }

    /// 采集查询按源状态映射读取错误；文件查询恒可读。
    fn check_live(&self) -> CoreResult<Option<&LiveBinding>> {
        let Some(binding) = self.live.as_ref() else {
            return Ok(None);
        };
        let Some(shared) = binding.shared.upgrade() else {
            return Err(CoreError::new(crate::error::CLOSED));
        };
        match shared.state() {
            State::Closed => Err(CoreError::new(crate::error::CLOSED)),
            State::Failed => Err(CoreError::new(crate::error::FAILED)),
            State::Poisoned => Err(CoreError::new(crate::error::HANDLE_INVALID)),
            _ => Ok(Some(binding)),
        }
    }

    fn wait_live_read_gate(&self) {
        if let Some(shared) = self
            .live
            .as_ref()
            .and_then(|binding| binding.shared.upgrade())
        {
            shared.wait_read_gate();
        }
    }

    pub fn row_count(&self) -> CoreResult<u64> {
        match self.check_live()? {
            Some(binding) => Ok(binding.query.total_rows()),
            None => Ok(self.result.len() as u64),
        }
    }

    /// 分布聚合（`logcore/aggregation`）：一次一维，只读。
    ///
    /// 仅文件源查询可用；采集态查询句柄一律参数错误（`field = "query"`）。
    pub fn aggregate(&self, request_json: &str) -> CoreResult<Value> {
        let (payload, result) = self.aggregation_snapshot()?;
        crate::aggregate::aggregate(payload, result, request_json)
    }

    /// 结果集内崩溃事件清单（`logcore/aggregation`）：只读。
    ///
    /// 仅文件源查询可用；采集态查询句柄一律参数错误（`field = "query"`）。
    pub fn crashes(&self, request_json: &str) -> CoreResult<Value> {
        let (payload, result) = self.aggregation_snapshot()?;
        crate::aggregate::crashes(payload, result, request_json)
    }

    /// 聚合读取的开启时刻快照：采集态查询没有可聚合的列式数据。
    fn aggregation_snapshot(&self) -> CoreResult<(&Payload, &ResultSet)> {
        if self.live.is_some() {
            return Err(CoreError::invalid_arg("query"));
        }
        Ok((&self.payload, &self.result))
    }

    /// 定位最近结果行并返回其**文档行号**；空结果集返回 `None`，负锚点取首条。
    pub fn resolve(&self, doc_row: i64) -> Option<u32> {
        if let Some(binding) = &self.live {
            let anchor = if doc_row < 0 { 0 } else { doc_row as u32 };
            return binding.query.resolve(anchor);
        }
        if self.result.is_empty() {
            return None;
        }
        let ord = if doc_row < 0 {
            0
        } else {
            self.result.resolve(doc_row as u32)?
        };
        Some(self.result.doc_row(ord as usize))
    }

    /// 向后取页：`start` 为真实文档行号，页首取文档行号不小于 `start` 的第一条结果。
    /// 负起点先于条数归因；条数为零或起点越界返回空页。
    pub fn page(&self, start: i64, count: i64) -> CoreResult<Vec<u8>> {
        if let Some(binding) = self.check_live()? {
            if start < 0 {
                return Err(CoreError::invalid_arg("start"));
            }
            if count < 0 || count as usize > MAX_PAGE_ROWS {
                return Err(CoreError::invalid_arg("count"));
            }
            if count == 0 {
                return Ok(encode_page(&[], 0));
            }
            let Ok(start) = u32::try_from(start) else {
                return Ok(encode_page(&[], 0));
            };
            let Some(ord) = binding.query.forward_ord(start) else {
                return Ok(encode_page(&[], 0));
            };
            let (snapshot, docs) = binding.query.page_docs(ord, count as usize);
            let bytes = page::read_page_bytes_live_doc_rows(
                &docs,
                &snapshot.segments,
                &snapshot.meta,
                &binding.query.file,
                &binding.query.display,
                binding.query.encoding,
                ord,
            )?;
            self.wait_live_read_gate();
            // 读取期间源被关闭：按竞态复查返回已关闭，不返回部分页。
            self.check_live()?;
            return Ok(bytes);
        }
        if start < 0 {
            return Err(CoreError::invalid_arg("start"));
        }
        if count < 0 || count as usize > MAX_PAGE_ROWS {
            return Err(CoreError::invalid_arg("count"));
        }
        if count == 0 {
            return Ok(encode_page(&[], 0));
        }
        let Ok(start) = u32::try_from(start) else {
            return Ok(encode_page(&[], 0));
        };
        let Some(ord) = self.result.forward_ord(start) else {
            return Ok(encode_page(&[], 0));
        };
        page::read_page_bytes(
            &self.result,
            &self.payload,
            &self.file,
            &self.display,
            &self.marks,
            self.encoding,
            ord,
            count as usize,
        )
    }

    /// 导出：在查询结果集上发起异步写盘作业（见 `export` 模块）。
    pub fn export(&self, path: &str, overwrite: bool) -> CoreResult<crate::export::ExportJob> {
        if self.live.is_some() {
            return Err(CoreError::new(crate::error::INVALID_STATE));
        }
        crate::export::begin(self, path, overwrite)
    }

    /// 带选项导出：格式、列选择与 gzip 由导出模块在受理线程校验。
    pub fn export_with_options(
        &self,
        path: &str,
        overwrite: bool,
        options: crate::export::ExportOptions,
    ) -> CoreResult<crate::export::ExportJob> {
        if self.live.is_some() {
            return Err(CoreError::new(crate::error::INVALID_STATE));
        }
        crate::export::begin_with_options(self, path, overwrite, options)
    }

    /// 导出所需的开启时刻快照：装载索引、源文件、显示路径、结果集。
    pub(crate) fn export_snapshot(
        &self,
    ) -> (Arc<Payload>, Arc<File>, String, Arc<ResultSet>, Encoding) {
        (
            Arc::clone(&self.payload),
            Arc::clone(&self.file),
            self.display.clone(),
            Arc::clone(&self.result),
            self.encoding,
        )
    }

    /// 向上取页：`end` 为排他终点（真实文档行号），取终点前最近 `count` 条，页内升序。
    /// 不足 `count` 时返回全部；终点之前无结果返回空页。
    pub fn page_backward(&self, end: i64, count: i64) -> CoreResult<Vec<u8>> {
        if let Some(binding) = self.check_live()? {
            if end < 0 {
                return Err(CoreError::invalid_arg("end"));
            }
            if count < 0 || count as usize > MAX_PAGE_ROWS {
                return Err(CoreError::invalid_arg("count"));
            }
            if count == 0 {
                return Ok(encode_page(&[], 0));
            }
            let before = if end > u32::MAX as i64 {
                binding.query.total_rows() as usize
            } else {
                binding.query.count_before(end as u32)
            };
            if before == 0 {
                return Ok(encode_page(&[], 0));
            }
            let start = before.saturating_sub(count as usize);
            let (snapshot, docs) = binding.query.page_docs(start, before - start);
            let bytes = page::read_page_bytes_live_doc_rows(
                &docs,
                &snapshot.segments,
                &snapshot.meta,
                &binding.query.file,
                &binding.query.display,
                binding.query.encoding,
                start,
            )?;
            self.wait_live_read_gate();
            self.check_live()?;
            return Ok(bytes);
        }
        if end < 0 {
            return Err(CoreError::invalid_arg("end"));
        }
        if count < 0 || count as usize > MAX_PAGE_ROWS {
            return Err(CoreError::invalid_arg("count"));
        }
        if count == 0 {
            return Ok(encode_page(&[], 0));
        }
        let before = if end > u32::MAX as i64 {
            self.result.len()
        } else {
            self.result.count_before(end as u32)
        };
        if before == 0 {
            return Ok(encode_page(&[], 0));
        }
        let start = before.saturating_sub(count as usize);
        page::read_page_bytes(
            &self.result,
            &self.payload,
            &self.file,
            &self.display,
            &self.marks,
            self.encoding,
            start,
            (count as usize).min(before),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::error::{
        CLOSED, INVALID_ARG, INVALID_STATE, REGEX_INVALID, SUBSTR_INVALID,
    };
    use crate::state::State;
    use crate::testutil::{file_request, temp_dir, text_file, unique_pipe, wait_until};
    use std::path::PathBuf;

    struct Fixture {
        dir: PathBuf,
        source: Box<SourceHandle>,
    }

    impl Fixture {
        fn new(tag: &str, lines: &[&str]) -> Self {
            let dir = temp_dir(tag);
            let file = text_file(&dir, "q.log", lines);
            let req = file_request(&file, &dir, &dir, &unique_pipe(tag), "", &[], 500, "Auto");
            let source = SourceHandle::plan(&req).unwrap();
            source.commit().unwrap();
            assert!(wait_until(|| source.state() == State::Loaded));
            Self { dir, source }
        }
    }

    impl Drop for Fixture {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.dir);
        }
    }

    fn lines() -> [&'static str; 3] {
        [
            "11-14 12:00:01.123  100  200 I Tag: one",
            "11-14 12:00:02.123  100  200 I Tag: two",
            "11-14 12:00:03.123  200  300 D Tag: three",
        ]
    }

    fn ten_lines() -> [&'static str; 10] {
        [
            "11-14 12:00:00.000  100  200 I Tag: line 0",
            "11-14 12:00:01.000  100  200 I Tag: line 1",
            "11-14 12:00:02.000  100  200 I Tag: line 2",
            "11-14 12:00:03.000  100  200 I Tag: line 3",
            "11-14 12:00:04.000  100  200 I Tag: line 4",
            "11-14 12:00:05.000  100  200 I Tag: line 5",
            "11-14 12:00:06.000  100  200 I Tag: line 6",
            "11-14 12:00:07.000  100  200 I Tag: line 7",
            "11-14 12:00:08.000  100  200 I Tag: line 8",
            "11-14 12:00:09.000  100  200 I Tag: line 9",
        ]
    }

    fn handle_with_result(f: &Fixture, doc_rows: Vec<u32>) -> QueryHandle {
        let (payload, file, display, marks, encoding) = f.source.query_snapshot().unwrap();
        let doc_count = payload.row_count() as u32;
        QueryHandle {
            payload,
            file,
            display,
            marks,
            encoding,
            result: Arc::new(ResultSet::from_rows(doc_rows, doc_count)),
            live: None,
        }
    }

    fn assert_err(result: CoreResult<QueryHandle>, code: i32, field: &str) {
        let err = result.err().expect("期望失败");
        assert_eq!(err.code, code);
        assert_eq!(
            err.params.get("field").and_then(|value| value.as_str()),
            Some(field)
        );
    }

    fn assert_page_err(result: CoreResult<Vec<u8>>, field: &str) {
        let err = result.err().expect("期望失败");
        assert_eq!(err.code, INVALID_ARG);
        assert_eq!(
            err.params.get("field").and_then(|value| value.as_str()),
            Some(field)
        );
    }

    fn page_rows_of(buf: &[u8]) -> Vec<u32> {
        let rows = u32::from_le_bytes(buf[8..12].try_into().unwrap()) as usize;
        (0..rows)
            .map(|k| {
                let at = crate::page::HEADER_BYTES + k * crate::page::ROW_RECORD_BYTES;
                u32::from_le_bytes(buf[at..at + 4].try_into().unwrap())
            })
            .collect()
    }

    fn page_text_of(buf: &[u8]) -> Vec<u8> {
        let text_bytes = u64::from_le_bytes(buf[28..36].try_into().unwrap()) as usize;
        buf[buf.len() - text_bytes..].to_vec()
    }

    #[test]
    fn query_open_empty_filter_is_identity() {
        let f = Fixture::new("q-identity", &lines());
        let query = open(&f.source, "{}").unwrap();
        assert_eq!(*query.result, ResultSet::identity(3));
        assert_eq!(query.row_count().unwrap(), 3);
    }

    #[test]
    fn query_open_filtered_row_count() {
        let f = Fixture::new("q-filtered", &lines());
        let query = open(&f.source, r#"{"pids":{"values":[100]}}"#).unwrap();
        assert_eq!(query.row_count().unwrap(), 2);
    }

    #[test]
    fn query_open_invalid_filter_reports_field() {
        let f = Fixture::new("q-invalid", &lines());
        assert_err(open(&f.source, r#"{"levels":[0]}"#), INVALID_ARG, "levels");
        assert_err(open(&f.source, "not json"), INVALID_ARG, "filter");
    }

    #[test]
    fn query_open_invalid_regex_reports_regex_invalid() {
        let f = Fixture::new("q-regex-invalid", &lines());
        let err = open(&f.source, r#"{"msg":{"mode":"regex","values":["(abc"]}}"#)
            .err()
            .expect("期望正则无效");
        assert_eq!(err.code, REGEX_INVALID);
        assert_eq!(
            err.params.get("reason").and_then(|v| v.as_str()),
            Some("syntax")
        );
        assert!(err.params.get("field").is_none());
        let err = open(&f.source, r#"{"msg":{"mode":"regex","values":["(abc"]}}"#)
            .err()
            .unwrap();
        assert_eq!(err.code, REGEX_INVALID, "句柄状态不因一次拒绝而变");
        let after = open(&f.source, r#"{"msg":{"mode":"regex","values":["o"]}}"#).unwrap();
        assert_eq!(after.row_count().unwrap(), 2);
    }

    #[test]
    fn query_open_over_limit_substr_reports_substr_invalid() {
        let f = Fixture::new("q-substr-over-limit", &lines());
        let values: Vec<String> = (0..17).map(|i| format!("\"p{i}\"")).collect();
        let json = format!(r#"{{"msg":{{"values":[{}]}}}}"#, values.join(","));
        let err = open(&f.source, &json).err().expect("期望子串无效");
        assert_eq!(err.code, SUBSTR_INVALID);
        assert_eq!(
            err.params.get("reason").and_then(|v| v.as_str()),
            Some("too_many")
        );
        assert!(err.params.get("field").is_none(), "规模拒绝不带 field");
        let after = open(&f.source, r#"{"msg":{"values":["one"]}}"#).unwrap();
        assert_eq!(after.row_count().unwrap(), 1, "句柄状态不因一次拒绝而变");
    }

    #[test]
    fn query_open_within_substr_limit_builds_result() {
        let f = Fixture::new("q-substr-within-limit", &lines());
        let query = open(&f.source, r#"{"msg":{"values":["one","two"],"op":"or"}}"#).unwrap();
        assert_eq!(query.row_count().unwrap(), 2);
    }

    #[test]
    fn query_open_valid_regex_builds_result() {
        let f = Fixture::new("q-regex-valid", &lines());
        let query = open(&f.source, r#"{"msg":{"mode":"regex","values":["on|wo"]}}"#).unwrap();
        assert_eq!(query.row_count().unwrap(), 2);
        let query = open(
            &f.source,
            r#"{"msg":{"mode":"regex","values":["three"],"case":true}}"#,
        )
        .unwrap();
        assert_eq!(query.row_count().unwrap(), 1);
    }

    #[test]
    fn query_open_requires_loaded() {
        let dir = temp_dir("q-not-loaded");
        let file = text_file(&dir, "q.log", &lines());
        let req = file_request(
            &file,
            &dir,
            &dir,
            &unique_pipe("q-not-loaded"),
            "",
            &[],
            500,
            "Auto",
        );
        let source = SourceHandle::plan(&req).unwrap();
        let err = open(&source, "{}").err().expect("期望失败");
        assert_eq!(err.code, INVALID_STATE);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn query_open_after_close_returns_closed() {
        let f = Fixture::new("q-closed", &lines());
        f.source.close().unwrap();
        let err = open(&f.source, "{}").err().expect("期望失败");
        assert_eq!(err.code, CLOSED);
    }

    #[test]
    fn query_resolve_exact_hit() {
        let f = Fixture::new("q-resolve-hit", &ten_lines());
        let query = handle_with_result(&f, vec![3, 7, 8]);
        assert_eq!(query.resolve(7), Some(7), "命中返回自身文档行号");
    }

    #[test]
    fn query_resolve_nearest_tie_previous() {
        let f = Fixture::new("q-resolve-tie", &ten_lines());
        let query = handle_with_result(&f, vec![0, 2, 5]);
        assert_eq!(query.resolve(1), Some(0), "距离相等取前一条");
    }

    #[test]
    fn query_resolve_clamps_ends() {
        let f = Fixture::new("q-resolve-ends", &ten_lines());
        let query = handle_with_result(&f, vec![2, 5]);
        assert_eq!(query.resolve(0), Some(2), "小于首条取首条");
        assert_eq!(query.resolve(9), Some(5), "大于末条取末条");
    }

    #[test]
    fn query_resolve_negative_clamps_first() {
        let f = Fixture::new("q-resolve-negative", &ten_lines());
        let query = handle_with_result(&f, vec![2, 5]);
        assert_eq!(query.resolve(-1), Some(2), "负锚点按小于首条处理");
    }

    #[test]
    fn query_resolve_empty_none() {
        let f = Fixture::new("q-resolve-empty", &ten_lines());
        let query = handle_with_result(&f, Vec::new());
        assert_eq!(query.resolve(3), None);
        assert_eq!(query.resolve(-1), None);
    }

    #[test]
    fn query_page_starts_at_real_doc_row() {
        let f = Fixture::new("q-page-start", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        assert_eq!(page_rows_of(&query.page(3, 2).unwrap()), vec![3, 4]);
    }

    #[test]
    fn query_page_forward_skips_non_matching() {
        let f = Fixture::new("q-page-skip", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        assert_eq!(page_rows_of(&query.page(5, 2).unwrap()), vec![7, 8]);
    }

    #[test]
    fn query_page_forward_no_repeat() {
        let f = Fixture::new("q-page-norepeat", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        let first = page_rows_of(&query.page(0, 2).unwrap());
        let next_start = *first.last().unwrap() as i64 + 1;
        let second = page_rows_of(&query.page(next_start, 2).unwrap());
        assert_eq!(first, vec![3, 4]);
        assert_eq!(second, vec![7, 8], "起点取上页末行 +1 时不重复");
    }

    #[test]
    fn query_page_between_results_starts_next() {
        let f = Fixture::new("q-page-between", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        assert_eq!(
            page_rows_of(&query.page(6, 1).unwrap()),
            vec![7],
            "落在两条结果之间时从下一条起"
        );
    }

    #[test]
    fn query_page_past_end_returns_empty() {
        let f = Fixture::new("q-page-past", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        let buf = query.page(10, 2).unwrap();
        assert!(page_rows_of(&buf).is_empty());
        assert_eq!(buf.len(), crate::page::HEADER_BYTES);
    }

    #[test]
    fn query_page_zero_count_returns_empty() {
        let f = Fixture::new("q-page-zero", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        let buf = query.page(3, 0).unwrap();
        assert!(page_rows_of(&buf).is_empty());
        assert_eq!(buf.len(), crate::page::HEADER_BYTES);
    }

    #[test]
    fn query_page_rejects_negative_start() {
        let f = Fixture::new("q-page-neg-start", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4]);
        assert_page_err(query.page(-1, 2), "start");
    }

    #[test]
    fn query_page_rejects_zero_count_with_negative_start() {
        let f = Fixture::new("q-page-neg-start-zero", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4]);
        assert_page_err(query.page(-1, 0), "start");
    }

    #[test]
    fn query_page_rejects_negative_count() {
        let f = Fixture::new("q-page-neg-count", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4]);
        assert_page_err(query.page(3, -1), "count");
    }

    #[test]
    fn query_page_rejects_count_over_max() {
        let f = Fixture::new("q-page-max", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4]);
        assert_page_err(query.page(3, MAX_PAGE_ROWS as i64 + 1), "count");
    }

    #[test]
    fn query_page_text_matches_source() {
        let f = Fixture::new("q-page-text", &ten_lines());
        let query = handle_with_result(&f, vec![3, 7]);
        let buf = query.page(7, 1).unwrap();
        assert_eq!(page_text_of(&buf), ten_lines()[7].as_bytes());
    }

    #[test]
    fn query_page_entries_carry_doc_row() {
        let f = Fixture::new("q-page-docrow", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        assert_eq!(
            page_rows_of(&query.page(0, 4).unwrap()),
            vec![3, 4, 7, 8],
            "行记录写真实文档行号，非结果序号"
        );
    }

    #[test]
    fn query_page_backward_returns_tail() {
        let f = Fixture::new("q-back-tail", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        assert_eq!(page_rows_of(&query.page_backward(10, 2).unwrap()), vec![7, 8]);
    }

    #[test]
    fn query_page_backward_contiguous_no_repeat() {
        let f = Fixture::new("q-back-norepeat", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        let tail = page_rows_of(&query.page_backward(10, 2).unwrap());
        let prev = page_rows_of(&query.page_backward(tail[0] as i64, 2).unwrap());
        assert_eq!(tail, vec![7, 8]);
        assert_eq!(prev, vec![3, 4], "终点取上页首行（排他）时不重复");
    }

    #[test]
    fn query_page_backward_before_first_empty() {
        let f = Fixture::new("q-back-first", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        let buf = query.page_backward(3, 2).unwrap();
        assert!(page_rows_of(&buf).is_empty(), "首条之前无结果");
        assert_eq!(buf.len(), crate::page::HEADER_BYTES);
        assert!(page_rows_of(&query.page_backward(0, 2).unwrap()).is_empty());
    }

    #[test]
    fn query_page_backward_short_returns_all() {
        let f = Fixture::new("q-back-short", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        assert_eq!(
            page_rows_of(&query.page_backward(10, 5).unwrap()),
            vec![3, 4, 7, 8],
            "不足 count 时返回全部"
        );
        assert_eq!(
            page_rows_of(&query.page_backward(7, 5).unwrap()),
            vec![3, 4],
            "不足时只返回终点之前的结果，越不过排他终点"
        );
    }

    #[test]
    fn query_page_backward_zero_count_returns_empty() {
        let f = Fixture::new("q-back-zero", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4, 7, 8]);
        let buf = query.page_backward(10, 0).unwrap();
        assert!(page_rows_of(&buf).is_empty());
        assert_eq!(buf.len(), crate::page::HEADER_BYTES);
    }

    #[test]
    fn query_page_backward_rejects_negative_end() {
        let f = Fixture::new("q-back-neg-end", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4]);
        assert_page_err(query.page_backward(-1, 2), "end");
    }

    #[test]
    fn query_page_backward_rejects_negative_count() {
        let f = Fixture::new("q-back-neg-count", &ten_lines());
        let query = handle_with_result(&f, vec![3, 4]);
        assert_page_err(query.page_backward(10, -1), "count");
    }

    #[test]
    fn query_page_backward_text_matches_source() {
        let f = Fixture::new("q-back-text", &ten_lines());
        let query = handle_with_result(&f, vec![3, 7, 9]);
        let buf = query.page_backward(10, 1).unwrap();
        assert_eq!(page_text_of(&buf), ten_lines()[9].as_bytes());
    }

    #[test]
    fn query_survives_source_close() {
        let f = Fixture::new("q-survive-close", &ten_lines());
        let query = open(&f.source, r#"{"pids":{"values":[100]}}"#).unwrap();
        assert_eq!(query.row_count().unwrap(), 10);
        f.source.close().unwrap();
        assert_eq!(query.row_count().unwrap(), 10, "源关闭后查询仍可读");
        assert_eq!(query.resolve(5), Some(5));
        assert_eq!(page_rows_of(&query.page(0, 2).unwrap()), vec![0, 1]);
    }

    #[test]
    fn query_open_empty_document() {
        let f = Fixture::new("q-empty-doc", &[]);
        let query = open(&f.source, "{}").unwrap();
        assert_eq!(query.row_count().unwrap(), 0);
        assert_eq!(query.resolve(0), None);
        let buf = query.page(0, 10).unwrap();
        assert!(page_rows_of(&buf).is_empty());
        assert!(page_rows_of(&query.page_backward(0, 10).unwrap()).is_empty());
    }

    #[test]
    fn query_page_truncated_returns_io_error() {
        let f = Fixture::new("q-truncated", &ten_lines());
        let query = open(&f.source, "{}").unwrap();
        let path = f.dir.join("q.log");
        std::fs::OpenOptions::new()
            .write(true)
            .open(&path)
            .unwrap()
            .set_len(0)
            .unwrap();
        let err = query.page(0, 2).unwrap_err();
        assert_eq!(err.code, crate::error::IO_ERROR);
        assert_eq!(
            err.params.get("path").and_then(|v| v.as_str()),
            Some(path.to_string_lossy().as_ref())
        );
        assert!(err.params.contains_key("osError"));
        assert_eq!(query.resolve(5), Some(5), "读取失败不改查询定位");
    }

    #[test]
    fn query_page_after_rename_reads_loaded_content() {
        let f = Fixture::new("q-rename", &ten_lines());
        let query = open(&f.source, "{}").unwrap();
        let path = f.dir.join("q.log");
        std::fs::rename(&path, f.dir.join("moved.log")).unwrap();
        let buf = query.page(0, 1).unwrap();
        assert_eq!(page_rows_of(&buf), vec![0]);
        assert_eq!(page_text_of(&buf), ten_lines()[0].as_bytes());
    }

    #[test]
    fn query_page_after_replacement_reads_loaded_content() {
        let f = Fixture::new("q-replaced", &ten_lines());
        let query = open(&f.source, "{}").unwrap();
        let path = f.dir.join("q.log");
        std::fs::rename(&path, f.dir.join("orig.log")).unwrap();
        std::fs::write(
            &path,
            "11-14 12:00:09.000  999  999 W New: replaced\n",
        )
        .unwrap();
        let buf = query.page(0, 1).unwrap();
        assert_eq!(page_rows_of(&buf), vec![0]);
        assert_eq!(
            page_text_of(&buf),
            ten_lines()[0].as_bytes(),
            "同路径替换后仍读开启时的内容"
        );
    }

    #[test]
    fn query_does_not_change_source_paging() {
        let f = Fixture::new("q-source-page", &ten_lines());
        let before = f.source.page(0, 3).unwrap();
        let query = open(&f.source, r#"{"pids":{"values":[100]}}"#).unwrap();
        let _ = query.page(4, 2).unwrap();
        let after = f.source.page(0, 3).unwrap();
        assert_eq!(before, after, "查询取页不改变源分页输出");
        assert_eq!(f.source.row_count().unwrap(), 10);
    }

    #[test]
    fn query_repeat_open_same_rows() {
        let f = Fixture::new("q-repeat", &ten_lines());
        let filter = r#"{"pids":{"values":[100]}}"#;
        let one = open(&f.source, filter).unwrap();
        let two = open(&f.source, filter).unwrap();
        assert_eq!(one.row_count().unwrap(), two.row_count().unwrap());
        assert_eq!(one.page(2, 3).unwrap(), two.page(2, 3).unwrap());
    }

    #[test]
    fn query_two_queries_independent() {
        let f = Fixture::new("q-two", &lines());
        let one = open(&f.source, r#"{"pids":{"values":[100]}}"#).unwrap();
        let two = open(&f.source, r#"{"pids":{"values":[200]}}"#).unwrap();
        assert_eq!(one.row_count().unwrap(), 2);
        assert_eq!(two.row_count().unwrap(), 1);
        assert_eq!(one.row_count().unwrap(), 2, "两个查询互不影响");
    }

    fn flags_of(buf: &[u8], record: usize) -> u8 {
        buf[crate::page::HEADER_BYTES + record * crate::page::ROW_RECORD_BYTES + 5]
    }

    #[test]
    fn query_page_marks_live() {
        let f = Fixture::new("q-marks-live", &ten_lines());
        let query = open(&f.source, "{}").unwrap();
        let before = query.page(0, 2).unwrap();
        assert_eq!(flags_of(&before, 1) & 0b10, 0, "未标记行按未标记返回");
        f.source.mark(1).unwrap();
        let after = query.page(0, 2).unwrap();
        assert_eq!(page_rows_of(&after), vec![0, 1], "标记不改变结果成员");
        assert_eq!(flags_of(&after, 1) & 0b10, 0b10, "标记后下一页立刻反映");
    }

    #[test]
    fn query_page_marks_frozen_after_source_close() {
        let f = Fixture::new("q-marks-frozen", &ten_lines());
        let query = open(&f.source, "{}").unwrap();
        f.source.mark(1).unwrap();
        f.source.close().unwrap();
        let buf = query.page(0, 2).unwrap();
        assert_eq!(flags_of(&buf, 1) & 0b10, 0b10, "关闭后冻结为最后状态");
    }

    #[test]
    fn query_page_content_isomorphic() {
        let f = Fixture::new("q-page-iso", &ten_lines());
        f.source.mark(1).unwrap();
        let query = open(&f.source, "{}").unwrap();
        assert_eq!(
            query.page(0, 3).unwrap(),
            f.source.page(0, 3).unwrap(),
            "恒等查询页与未过滤分页逐字节一致"
        );
    }
}