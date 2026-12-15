//! 页行装配（D2/D3/D5）：结果集序号（`ord`）映射到文档行号（`doc_row`）后取数。
//!
//! 页读取以装载完成后的整份 `Arc<Payload>` 为唯一读面，不读段列表；
//! 行记录中的行号一律是文档行号，结果集序号只作页内坐标。

use std::collections::HashMap;
use std::fs::File;
use std::sync::Arc;

use crate::encoding::Encoding;
use crate::error::{io_error, CoreError, CoreResult};
use crate::marks::Marks;
use crate::result::ResultSet;
use crate::segment::{LiveMeta, Segment};
use crate::sidecar::{CrashEntry, Payload};

pub const MAGIC: [u8; 4] = *b"LPAG";
/// 布局版本（design D5）：v4 用 v3 的填充槽承载 DLT 相对时间戳（tm u32 于
/// rec[92..96]），存在标志用行标志 bit3；步长与既有偏移均不变。
pub const VERSION: u32 = 4;
pub const HEADER_BYTES: usize = 56;
pub const ROW_RECORD_BYTES: usize = 96;
pub const MAX_PAGE_ROWS: usize = 4096;
const NO_REF: u32 = u32::MAX;
/// 行标志位：bit0 崩溃、bit1 已标记、bit2 会话存在、bit3 DLT 相对时间戳存在。
const FLAG_SESSION: u8 = 0x04;
const FLAG_TM: u8 = 0x08;

/// 页行中间结构：列值 + 展开后的字典字符串（`None` 表示空）。
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct PageRow {
    pub doc_row: u32,
    pub level: u8,
    pub pid: i32,
    pub tid: i32,
    pub moff: u32,
    pub tag: Option<String>,
    pub crash_kind: Option<u8>,
    pub exc: Option<String>,
    pub pkg: Option<String>,
    /// 页装配开始时读取的标记状态（D2）；与崩溃位互不影响。
    pub marked: bool,
    /// DLT 头部字段（非 DLT 行为 None；数值零是有效值）。
    pub ecu: Option<String>,
    pub apid: Option<String>,
    pub ctid: Option<String>,
    pub type_name: Option<String>,
    pub subtype_name: Option<String>,
    pub session: Option<u32>,
    pub message_counter: u8,
    pub noar: u8,
    /// 该行时刻的整数秒（自 UTC 纪元）与微秒；二进制 DLT 源清零（时间戳列由 tm 承载），
    /// 外部导出文本源取 UTC 折算值，非 DLT 行为零（design D5）。
    pub ts_secs: u64,
    pub ts_micros: u32,
    /// DLT 标准头扩展相对时间戳（0.1 毫秒计数）与存在标志；仅二进制解码 DLT 源填充。
    pub tm: u32,
    pub has_tm: bool,
}

impl PageRow {
    fn without_dlt(
        doc_row: u32,
        level: u8,
        pid: i32,
        tid: i32,
        moff: u32,
        tag: Option<String>,
        crash_kind: Option<u8>,
        exc: Option<String>,
        pkg: Option<String>,
        marked: bool,
    ) -> Self {
        Self {
            doc_row,
            level,
            pid,
            tid,
            moff,
            tag,
            crash_kind,
            exc,
            pkg,
            marked,
            ecu: None,
            apid: None,
            ctid: None,
            type_name: None,
            subtype_name: None,
            session: None,
            message_counter: 0,
            noar: 0,
            ts_secs: 0,
            ts_micros: 0,
            tm: 0,
            has_tm: false,
        }
    }
}

/// 低层原语：取结果集 `[ord_start, ord_start + count)` 的连续一段。
/// 越界截短；`ord_start` 越界或 `count == 0` 返回空。
pub fn page_rows_for(
    result: &ResultSet,
    payload: &Payload,
    marks: Option<&Marks>,
    ord_start: usize,
    count: usize,
) -> Vec<PageRow> {
    let len = result.len();
    if ord_start >= len || count == 0 {
        return Vec::new();
    }
    let end = ord_start.saturating_add(count).min(len);
    let doc_rows: Vec<u32> = (ord_start..end).map(|ord| result.doc_row(ord)).collect();
    rows_for_doc_rows(&doc_rows, payload, marks)
}

/// 取结果集 `[ord_start, ord_start + count)` 一页并编码（布局 v1）。
/// 行原文按装载快照回读；任一行失败即整页 `IO_ERROR`，不产出部分页。
/// 标记位在页装配开始时一次快照，文件 IO 与编码期间不持标记锁。
pub fn read_page_bytes(
    result: &ResultSet,
    payload: &Payload,
    file: &File,
    display: &str,
    marks: &Marks,
    encoding: Encoding,
    ord_start: usize,
    count: usize,
) -> CoreResult<Vec<u8>> {
    debug_assert!(payload.row_count() <= i32::MAX as usize, "文档行数超出 i32");
    let rows = page_rows_for(result, payload, Some(marks), ord_start, count);
    let doc_rows: Vec<u32> = rows.iter().map(|row| row.doc_row).collect();
    let texts = read_texts_batched(&doc_rows, file, display, encoding, |doc_row| {
        let i = doc_row as usize;
        Some((payload.offs[i].max(0) as u64, payload.lens[i].max(0) as usize))
    })?;
    let entries: Vec<PageEntry> = rows
        .into_iter()
        .zip(texts)
        .map(|(row, text)| row.with_text(text))
        .collect();
    Ok(encode_page(&entries, ord_start as u32))
}

/// 上下文窗口区间计算：校验参数并返回含端点的 0 基区间 `[start, end]`。
///
/// 空文档或锚点不小于行数返回 `None`（按空窗口处理，不视为错误）。
/// 参数校验顺序与分页一致；窗口总行数上限取 `MAX_PAGE_ROWS`。
pub fn context_window_bounds(
    anchor: i64,
    before: i64,
    after: i64,
    row_count: usize,
) -> CoreResult<Option<(usize, usize)>> {
    if anchor < 0 {
        return Err(CoreError::invalid_arg("anchor"));
    }
    if before < 0 {
        return Err(CoreError::invalid_arg("before"));
    }
    if after < 0 {
        return Err(CoreError::invalid_arg("after"));
    }
    if before > MAX_PAGE_ROWS as i64 {
        return Err(CoreError::invalid_arg("before"));
    }
    if after > MAX_PAGE_ROWS as i64 {
        return Err(CoreError::invalid_arg("after"));
    }
    // 先判锚点越界再做加减，避免 anchor + after 溢出。
    if row_count == 0 || anchor as u64 >= row_count as u64 {
        return Ok(None);
    }
    let start = anchor.saturating_sub(before).max(0) as usize;
    let end = anchor
        .saturating_add(after)
        .min(row_count as i64 - 1) as usize;
    if end - start + 1 > MAX_PAGE_ROWS {
        return Err(CoreError::invalid_arg("count"));
    }
    Ok(Some((start, end)))
}

/// 上下文窗口一次读取并编码：与分页读取共用行装配、文本批量读与页布局。
/// 空窗口产出 0 行页（页起始字段按既有 `encode_page` 口径写 0）。
pub fn read_context_window_bytes(
    result: &ResultSet,
    payload: &Payload,
    file: &File,
    display: &str,
    marks: &Marks,
    encoding: Encoding,
    anchor: i64,
    before: i64,
    after: i64,
) -> CoreResult<Vec<u8>> {
    match context_window_bounds(anchor, before, after, payload.row_count())? {
        Some((start, end)) => read_page_bytes(
            result,
            payload,
            file,
            display,
            marks,
            encoding,
            start,
            end - start + 1,
        ),
        None => Ok(encode_page(&[], 0)),
    }
}

/// 采集态：按段快照装配 `[ord_start, ord_start + count)` 页行。
/// 行号与结果集序号恒等；标记恒未标记；tag / 崩溃摘要取自同一快照。
pub fn live_page_rows(
    segments: &[Arc<Segment>],
    meta: &LiveMeta,
    ord_start: usize,
    count: usize,
) -> Vec<PageRow> {
    let total: usize = segments.iter().map(|s| s.row_count()).sum();
    if ord_start >= total || count == 0 {
        return Vec::new();
    }
    let end = ord_start.saturating_add(count).min(total);
    let crash_by_row: HashMap<i32, &CrashEntry> =
        meta.crashes.iter().map(|c| (c.row, c)).collect();
    let mut seg_idx = segment_index(segments, ord_start);
    let mut out = Vec::with_capacity(end - ord_start);
    for doc_row in ord_start..end {
        while seg_idx + 1 < segments.len()
            && segments[seg_idx].start_row + segments[seg_idx].row_count() <= doc_row
        {
            seg_idx += 1;
        }
        let seg = &segments[seg_idx];
        let i = doc_row - seg.start_row;
        let crash = crash_by_row.get(&(doc_row as i32)).copied();
        out.push(PageRow::without_dlt(
            doc_row as u32,
            seg.lvls[i],
            seg.pids[i],
            seg.tids[i],
            seg.moff[i].max(0) as u32,
            live_dict_get(&meta.tags, seg.tag_ids[i]),
            crash.map(|c| c.kind),
            crash.and_then(|c| live_dict_get(&meta.exc_types, c.exc_id)),
            crash.and_then(|c| live_dict_get(&meta.pkgs, c.pkg_id)),
            false,
        ));
    }
    out
}

/// 采集态取页并编码（布局 v1）：行原文走定位读，任一行失败整页报错。
pub fn read_page_bytes_live(
    segments: &[Arc<Segment>],
    meta: &LiveMeta,
    file: &File,
    display: &str,
    encoding: Encoding,
    ord_start: usize,
    count: usize,
) -> CoreResult<Vec<u8>> {
    let rows = live_page_rows(segments, meta, ord_start, count);
    let doc_rows: Vec<u32> = rows.iter().map(|row| row.doc_row).collect();
    let texts = read_texts_batched(&doc_rows, file, display, encoding, |doc_row| {
        live_row_slice(segments, doc_row as usize)
    })?;
    let entries: Vec<PageEntry> = rows
        .into_iter()
        .zip(texts)
        .map(|(row, text)| row.with_text(text))
        .collect();
    Ok(encode_page(&entries, ord_start as u32))
}

/// 采集态：按给定文档行集合（须严格升序）装配一页并编码。
/// 用于采集查询的结果集取页；标记恒未标记，崩溃摘要取自同一快照。
pub fn read_page_bytes_live_doc_rows(
    doc_rows: &[u32],
    segments: &[Arc<Segment>],
    meta: &LiveMeta,
    file: &File,
    display: &str,
    encoding: Encoding,
    ord_start: usize,
) -> CoreResult<Vec<u8>> {
    let mut rows = Vec::with_capacity(doc_rows.len());
    for &doc_row in doc_rows {
        let mut one = live_page_rows(segments, meta, doc_row as usize, 1);
        let row = one
            .pop()
            .ok_or_else(|| unexpected_eof(display))?;
        if row.doc_row != doc_row {
            return Err(unexpected_eof(display));
        }
        rows.push(row);
    }
    let texts = read_texts_batched(doc_rows, file, display, encoding, |doc_row| {
        live_row_slice(segments, doc_row as usize)
    })?;
    let entries: Vec<PageEntry> = rows
        .into_iter()
        .zip(texts)
        .map(|(row, text)| row.with_text(text))
        .collect();
    Ok(encode_page(&entries, ord_start as u32))
}

fn segment_index(segments: &[Arc<Segment>], row: usize) -> usize {
    segments
        .partition_point(|s| s.start_row <= row)
        .saturating_sub(1)
}

fn live_row_slice(segments: &[Arc<Segment>], row: usize) -> Option<(u64, usize)> {
    let seg = segments.get(segment_index(segments, row))?;
    let i = row.checked_sub(seg.start_row)?;
    if i >= seg.row_count() {
        return None;
    }
    Some((seg.offs[i].max(0) as u64, seg.lens[i].max(0) as usize))
}

/// 批量读取内核：把升序文档行号按连续段合并，每段一次定位读，再按各自相对偏移切片，
/// 并按源编码逐行归一（`Utf8` 保持、`Gbk` 转码）。返回文本与 `doc_rows` 一一对应。
/// 任一行定位失败或任一段读取失败即整体报错，不产出部分页。
fn read_texts_batched<F>(
    doc_rows: &[u32],
    file: &File,
    display: &str,
    encoding: Encoding,
    locate: F,
) -> CoreResult<Vec<Vec<u8>>>
where
    F: Fn(u32) -> Option<(u64, usize)>,
{
    let mut texts = Vec::with_capacity(doc_rows.len());
    let mut i = 0;
    while i < doc_rows.len() {
        let mut j = i + 1;
        while j < doc_rows.len() && doc_rows[j] == doc_rows[j - 1] + 1 {
            j += 1;
        }
        let slices: Vec<(u64, usize)> = doc_rows[i..j]
            .iter()
            .map(|&doc_row| locate(doc_row).ok_or_else(|| unexpected_eof(display)))
            .collect::<CoreResult<_>>()?;
        let start = slices[0].0;
        let end = slices
            .iter()
            .map(|(off, len)| off + *len as u64)
            .max()
            .unwrap_or(start);
        let mut raw = vec![0u8; (end - start) as usize];
        crate::identity::read_exact_at(file, &mut raw, start)
            .map_err(|e| io_error(display.to_string(), &e))?;
        for (off, len) in slices {
            let rel = (off - start) as usize;
            texts.push(encoding.normalize(&raw[rel..rel + len]).into_owned());
        }
        i = j;
    }
    Ok(texts)
}

fn unexpected_eof(display: &str) -> crate::error::CoreError {
    io_error(
        display.to_string(),
        &std::io::Error::from(std::io::ErrorKind::UnexpectedEof),
    )
}

fn live_dict_get(dict: &[Arc<str>], id: i32) -> Option<String> {
    if id < 0 {
        None
    } else {
        dict.get(id as usize).map(|s| s.to_string())
    }
}

/// 内核：按文档行号装配行内容；`doc_rows` 必须升序且小于文档行数。
fn rows_for_doc_rows(doc_rows: &[u32], payload: &Payload, marks: Option<&Marks>) -> Vec<PageRow> {
    debug_assert!(doc_rows.windows(2).all(|w| w[0] < w[1]), "doc_rows 必须升序");
    let crash_by_row = crash_rows_for(doc_rows, payload);
    let marked = marks
        .map(|marks| marks.snapshot_rows(doc_rows))
        .unwrap_or_else(|| vec![false; doc_rows.len()]);
    doc_rows
        .iter()
        .zip(marked)
        .map(|(&doc_row, marked)| {
            let i = doc_row as usize;
            let crash = crash_by_row.get(&(doc_row as i32)).copied();
            let mut row = PageRow::without_dlt(
                doc_row,
                payload.lvls[i],
                payload.pids[i],
                payload.tids[i],
                payload.moff[i].max(0) as u32,
                dict_get(&payload.tags, payload.tag_ids[i]),
                crash.map(|c| c.kind),
                crash.and_then(|c| dict_get(&payload.exc_types, c.exc_id)),
                crash.and_then(|c| dict_get(&payload.pkgs, c.pkg_id)),
                marked,
            );
            if let Some(dlt) = payload.dlt.as_ref() {
                row.ecu = dict_get(&dlt.ecus, dlt.ecu_ids[i]);
                row.apid = dict_get(&dlt.apids, dlt.apid_ids[i]);
                row.ctid = dict_get(&dlt.ctids, dlt.ctid_ids[i]);
                row.type_name = dict_get(&dlt.types, dlt.type_ids[i]);
                row.subtype_name = dict_get(&dlt.subtypes, dlt.subtype_ids[i]);
                row.session = dlt.has_session.get(i).copied().unwrap_or(false).then(|| dlt.sessions[i]);
                row.message_counter = dlt.mcnts.get(i).copied().unwrap_or(0);
                row.noar = dlt.noars.get(i).copied().unwrap_or(0);
                row.ts_secs = dlt.ts_secs.get(i).copied().unwrap_or(0);
                row.ts_micros = dlt.ts_micros.get(i).copied().unwrap_or(0);
                row.tm = dlt.tms.get(i).copied().unwrap_or(0);
                row.has_tm = dlt.has_tm.get(i).copied().unwrap_or(false);
            }
            row
        })
        .collect()
}

fn crash_rows_for<'a>(doc_rows: &[u32], payload: &'a Payload) -> HashMap<i32, &'a CrashEntry> {
    payload
        .crashes
        .iter()
        .filter(|c| c.row >= 0 && doc_rows.binary_search(&(c.row as u32)).is_ok())
        .map(|c| (c.row, c))
        .collect()
}

fn dict_get(dict: &[String], id: i32) -> Option<String> {
    if id < 0 {
        None
    } else {
        dict.get(id as usize).cloned()
    }
}

/// 带原文的页行：布局编码的输入。原文不含行尾换行。
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct PageEntry {
    pub row: PageRow,
    pub text: Vec<u8>,
    pub time_start: u32,
    pub time_len: u32,
}

impl PageRow {
    /// 绑定原文并计算时间戳区间（D3：区间只由行首语法决定）。
    pub fn with_text(self, text: Vec<u8>) -> PageEntry {
        let (time_start, time_len) = crate::parse::time_range(&text);
        PageEntry {
            row: self,
            text,
            time_start,
            time_len,
        }
    }
}

/// 编码布局 v4（小端）；空页只含 56 字节头部。
/// 页头第 4 字段写本页首行 `ord`；空页写 0，维持既有字节行为。
/// 字符串表顺序：tags、exceptions、packages、ecus、apids、ctids、types、subtypes，其后为文本块。
/// 行记录 96 字节：既有字段偏移不变，v3 尾部数值时间戳两字段保留，
/// v4 以填充槽承载相对时间戳 + 标志 bit3 承载存在标志（design D3/D5）。
pub fn encode_page(entries: &[PageEntry], ord_start: u32) -> Vec<u8> {
    let mut tags = StringTable::default();
    let mut excs = StringTable::default();
    let mut pkgs = StringTable::default();
    let mut ecus = StringTable::default();
    let mut apids = StringTable::default();
    let mut ctids = StringTable::default();
    let mut types = StringTable::default();
    let mut subtypes = StringTable::default();
    let refs: Vec<[u32; 8]> = entries
        .iter()
        .map(|e| {
            [
                tags.intern(e.row.tag.as_deref()),
                excs.intern(e.row.exc.as_deref()),
                pkgs.intern(e.row.pkg.as_deref()),
                ecus.intern(e.row.ecu.as_deref()),
                apids.intern(e.row.apid.as_deref()),
                ctids.intern(e.row.ctid.as_deref()),
                types.intern(e.row.type_name.as_deref()),
                subtypes.intern(e.row.subtype_name.as_deref()),
            ]
        })
        .collect();
    let text_bytes: usize = entries.iter().map(|e| e.text.len()).sum();
    let string_bytes: usize = [&tags, &excs, &pkgs, &ecus, &apids, &ctids, &types, &subtypes]
        .iter()
        .flat_map(|t| t.values.iter())
        .map(|v| 4 + v.len())
        .sum();

    let mut out = Vec::with_capacity(
        HEADER_BYTES + entries.len() * ROW_RECORD_BYTES + string_bytes + text_bytes,
    );
    put_u32(&mut out, u32::from_le_bytes(MAGIC));
    put_u32(&mut out, VERSION);
    put_u32(&mut out, entries.len() as u32);
    put_u32(&mut out, if entries.is_empty() { 0 } else { ord_start });
    put_u32(&mut out, tags.count());
    put_u32(&mut out, excs.count());
    put_u32(&mut out, pkgs.count());
    put_u64(&mut out, text_bytes as u64);
    // v2 追加：五张字符串表计数（原字段偏移不变）
    put_u32(&mut out, ecus.count());
    put_u32(&mut out, apids.count());
    put_u32(&mut out, ctids.count());
    put_u32(&mut out, types.count());
    put_u32(&mut out, subtypes.count());

    let mut text_off = 0u64;
    for (entry, refs) in entries.iter().zip(&refs) {
        put_u32(&mut out, entry.row.doc_row);
        out.push(entry.row.level);
        let flags = u8::from(entry.row.crash_kind.is_some())
            | (u8::from(entry.row.marked) << 1)
            | if entry.row.session.is_some() { FLAG_SESSION } else { 0 }
            | if entry.row.has_tm { FLAG_TM } else { 0 };
        out.push(flags);
        out.push(entry.row.crash_kind.unwrap_or(0));
        out.push(0);
        put_i32(&mut out, entry.row.pid);
        put_i32(&mut out, entry.row.tid);
        put_u32(&mut out, entry.row.moff);
        put_u32(&mut out, entry.time_start);
        put_u32(&mut out, entry.time_len);
        put_u64(&mut out, text_off);
        put_u32(&mut out, entry.text.len() as u32);
        for r in refs {
            put_u32(&mut out, *r);
        }
        put_u32(&mut out, entry.row.session.unwrap_or(0));
        out.push(entry.row.message_counter);
        out.push(entry.row.noar);
        out.extend_from_slice(&[0u8; 2]); // 补齐到 80
        // v3 追加：数值时间戳（秒 + 微秒），既有偏移不变
        put_u64(&mut out, entry.row.ts_secs);
        put_u32(&mut out, entry.row.ts_micros);
        // v4：原 4 字节填充槽改承载 DLT 相对时间戳（无值时为零）
        put_u32(&mut out, entry.row.tm);
        text_off += entry.text.len() as u64;
    }
    tags.write(&mut out);
    excs.write(&mut out);
    pkgs.write(&mut out);
    ecus.write(&mut out);
    apids.write(&mut out);
    ctids.write(&mut out);
    types.write(&mut out);
    subtypes.write(&mut out);
    for entry in entries {
        out.extend_from_slice(&entry.text);
    }
    debug_assert_eq!(out.len(), HEADER_BYTES + entries.len() * ROW_RECORD_BYTES + string_bytes + text_bytes);
    out
}

#[derive(Default)]
struct StringTable {
    values: Vec<String>,
    index: HashMap<String, u32>,
}

impl StringTable {
    fn intern(&mut self, value: Option<&str>) -> u32 {
        let Some(v) = value else {
            return NO_REF;
        };
        match self.index.get(v) {
            Some(id) => *id,
            None => {
                let id = self.values.len() as u32;
                self.values.push(v.to_string());
                self.index.insert(v.to_string(), id);
                id
            }
        }
    }

    fn count(&self) -> u32 {
        self.values.len() as u32
    }

    fn write(&self, out: &mut Vec<u8>) {
        for v in &self.values {
            put_u32(out, v.len() as u32);
            out.extend_from_slice(v.as_bytes());
        }
    }
}

fn put_u32(out: &mut Vec<u8>, v: u32) {
    out.extend_from_slice(&v.to_le_bytes());
}

fn put_i32(out: &mut Vec<u8>, v: i32) {
    out.extend_from_slice(&v.to_le_bytes());
}

fn put_u64(out: &mut Vec<u8>, v: u64) {
    out.extend_from_slice(&v.to_le_bytes());
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::parse::parse_bytes;

    fn sample() -> Vec<u8> {
        let mut data = Vec::new();
        for i in 0..10 {
            data.extend_from_slice(
                format!("11-14 12:00:{:02}.123  10  20 I Tag{}: line {i}\n", i, i % 2)
                    .as_bytes(),
            );
        }
        data
    }

    fn crash_sample() -> &'static [u8] {
        b"11-14 12:00:00.000  100  200 E AndroidRuntime: FATAL EXCEPTION: main\n\
11-14 12:00:00.001  100  200 E AndroidRuntime: Process: com.example.app, PID: 100\n\
11-14 12:00:00.002  100  200 E AndroidRuntime: java.lang.RuntimeException: boom\n\
11-14 12:00:00.003  100  200 I T: normal 1\n\
11-14 12:00:00.004  100  200 E AndroidRuntime: FATAL EXCEPTION: second\n\
11-14 12:00:00.005  100  200 E AndroidRuntime: Process: com.example.other, PID: 100\n\
11-14 12:00:00.006  100  200 E AndroidRuntime: not an exception\n\
11-14 12:00:00.007  100  200 I T: normal 2\n"
    }

    fn bind(payload: &Payload, rows: Vec<PageRow>, data: &[u8]) -> Vec<PageEntry> {
        rows.into_iter()
            .map(|row| {
                let i = row.doc_row as usize;
                let off = payload.offs[i].max(0) as usize;
                let len = payload.lens[i].max(0) as usize;
                row.with_text(data[off..off + len].to_vec())
            })
            .collect()
    }

    #[test]
    fn page_rows_for_identity_contiguous() {
        let payload = parse_bytes(&sample());
        let set = ResultSet::identity(payload.row_count() as u32);
        let rows = page_rows_for(&set, &payload, None, 2, 4);
        assert_eq!(rows.len(), 4);
        for (k, row) in rows.iter().enumerate() {
            let i = 2 + k;
            assert_eq!(row.doc_row, i as u32, "文档行号连续");
            assert_eq!(row.level, 3, "I 级别");
            assert_eq!((row.pid, row.tid), (10, 20));
            assert_eq!(row.tag.as_deref(), Some(format!("Tag{}", i % 2).as_str()));
            assert_eq!(row.crash_kind, None);
            assert_eq!((&row.exc, &row.pkg), (&None, &None));
        }
    }

    #[test]
    fn page_rows_for_start_beyond_empty() {
        let payload = parse_bytes(&sample());
        let set = ResultSet::identity(payload.row_count() as u32);
        assert!(page_rows_for(&set, &payload, None, payload.row_count(), 10).is_empty());
        assert!(page_rows_for(&set, &payload, None, payload.row_count() + 5, 10).is_empty());
    }

    #[test]
    fn context_window_clips_head_and_tail() {
        let payload = parse_bytes(&sample());
        let rows = payload.row_count();
        assert_eq!(context_window_bounds(5, 2, 3, rows).unwrap(), Some((3, 8)));
        assert_eq!(context_window_bounds(0, 5, 2, rows).unwrap(), Some((0, 2)), "头部收缩");
        assert_eq!(context_window_bounds(9, 5, 5, rows).unwrap(), Some((4, 9)), "尾部收缩");
    }

    #[test]
    fn context_window_anchor_beyond_rows_empty() {
        let payload = parse_bytes(&sample());
        let rows = payload.row_count();
        assert_eq!(context_window_bounds(rows as i64, 1, 1, rows).unwrap(), None);
        assert_eq!(context_window_bounds(9999, 1, 1, rows).unwrap(), None);
    }

    #[test]
    fn context_window_empty_document() {
        let payload = parse_bytes(b"");
        assert_eq!(payload.row_count(), 0);
        assert_eq!(context_window_bounds(0, 5, 5, 0).unwrap(), None);
    }

    #[test]
    fn context_window_negative_args_rejected_with_field() {
        for (anchor, before, after, field) in [
            (-1, 0, 0, "anchor"),
            (0, -1, 0, "before"),
            (0, 0, -1, "after"),
        ] {
            let err = context_window_bounds(anchor, before, after, 10).unwrap_err();
            assert_eq!(err.code, crate::error::INVALID_ARG);
            assert_eq!(
                err.params.get("field").and_then(|v| v.as_str()),
                Some(field),
                "负参数须指明字段"
            );
        }
    }

    #[test]
    fn context_window_overflow_rejected() {
        let over = MAX_PAGE_ROWS as i64 + 1;
        let err = context_window_bounds(5000, over, 0, 10000).unwrap_err();
        assert_eq!(err.code, crate::error::INVALID_ARG);
        assert_eq!(err.params.get("field").and_then(|v| v.as_str()), Some("before"));

        let err = context_window_bounds(0, 0, over, 10000).unwrap_err();
        assert_eq!(err.params.get("field").and_then(|v| v.as_str()), Some("after"));

        let err = context_window_bounds(5000, 3000, 3000, 10000).unwrap_err();
        assert_eq!(
            err.params.get("field").and_then(|v| v.as_str()),
            Some("count"),
            "总行数超限按 count 归因"
        );
    }

    fn window_fixture(tag: &str, data: &[u8]) -> (std::path::PathBuf, std::path::PathBuf) {
        let dir = crate::testutil::temp_dir(tag);
        let path = dir.join("w.log");
        std::fs::write(&path, data).unwrap();
        (dir, path)
    }

    #[test]
    fn context_window_rows_match_page_rows() {
        let data = sample();
        let payload = parse_bytes(&data);
        let (dir, path) = window_fixture("ctx-window-match", &data);
        let file = File::open(&path).unwrap();
        let set = ResultSet::identity(payload.row_count() as u32);
        let window = read_context_window_bytes(
            &set,
            &payload,
            &file,
            "w",
            &Marks::new(),
            Encoding::Utf8,
            5,
            2,
            3,
        )
        .unwrap();
        let page = read_page_bytes(
            &set,
            &payload,
            &file,
            "w",
            &Marks::new(),
            Encoding::Utf8,
            3,
            6,
        )
        .unwrap();
        assert_eq!(window, page, "窗口行与同区间分页逐字节一致");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn context_window_crash_fields_match_page() {
        let data = crash_sample();
        let payload = parse_bytes(data);
        let (dir, path) = window_fixture("ctx-window-crash", data);
        let file = File::open(&path).unwrap();
        let set = ResultSet::identity(payload.row_count() as u32);
        let window = read_context_window_bytes(
            &set,
            &payload,
            &file,
            "c",
            &Marks::new(),
            Encoding::Utf8,
            3,
            3,
            4,
        )
        .unwrap();
        let page = read_page_bytes(
            &set,
            &payload,
            &file,
            "c",
            &Marks::new(),
            Encoding::Utf8,
            0,
            8,
        )
        .unwrap();
        assert_eq!(window, page, "崩溃摘要与标记字段随窗口与分页一致");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn page_rows_for_tail_short_page() {
        let payload = parse_bytes(&sample());
        let set = ResultSet::identity(payload.row_count() as u32);
        let rows = page_rows_for(&set, &payload, None, payload.row_count() - 1, 16);
        assert_eq!(rows.len(), 1);
        assert_eq!(rows[0].doc_row as usize, payload.row_count() - 1);
    }

    #[test]
    fn page_binary_header_fixed() {
        let buf = encode_page(&[], 0);
        let expected: [u8; HEADER_BYTES] = [
            b'L', b'P', b'A', b'G', // magic
            4, 0, 0, 0, // version
            0, 0, 0, 0, // rows
            0, 0, 0, 0, // startOrd
            0, 0, 0, 0, // tagCount
            0, 0, 0, 0, // excCount
            0, 0, 0, 0, // pkgCount
            0, 0, 0, 0, 0, 0, 0, 0, // textBytes
            0, 0, 0, 0, // ecuCount
            0, 0, 0, 0, // apidCount
            0, 0, 0, 0, // ctidCount
            0, 0, 0, 0, // typeCount
            0, 0, 0, 0, // subtypeCount
        ];
        assert_eq!(buf, expected);
    }

    #[test]
    fn page_binary_row_record_fixed() {
        let entry = PageEntry {
            row: PageRow {
                doc_row: 7,
                level: 5,
                pid: 100,
                tid: 200,
                moff: 21,
                tag: Some("T".into()),
                crash_kind: Some(0),
                exc: None,
                pkg: None,
                marked: false,
                ..Default::default()
            },
            text: b"abc".to_vec(),
            time_start: 2,
            time_len: 14,
        };
        let buf = encode_page(&[entry], 0);
        assert_eq!(&buf[..4], b"LPAG");
        assert_eq!(buf.len(), HEADER_BYTES + ROW_RECORD_BYTES + (4 + 1) + 3);
        let expected: [u8; ROW_RECORD_BYTES] = [
            7, 0, 0, 0, // docRow
            5, // level
            1, // flags：崩溃行
            0, // crashKind：Java
            0, // pad
            100, 0, 0, 0, // pid
            200, 0, 0, 0, // tid
            21, 0, 0, 0, // moff
            2, 0, 0, 0, // timeStart
            14, 0, 0, 0, // timeLen
            0, 0, 0, 0, 0, 0, 0, 0, // textOff
            3, 0, 0, 0, // textLen
            0, 0, 0, 0, // tagRef
            255, 255, 255, 255, // excRef
            255, 255, 255, 255, // pkgRef
            255, 255, 255, 255, // ecuRef
            255, 255, 255, 255, // apidRef
            255, 255, 255, 255, // ctidRef
            255, 255, 255, 255, // typeRef
            255, 255, 255, 255, // subtypeRef
            0, 0, 0, 0, // session（无会话）
            0, // messageCounter
            0, // noar
            0, 0, // pad
            0, 0, 0, 0, 0, 0, 0, 0, // tsSecs
            0, 0, 0, 0, // tsMicros
            0, 0, 0, 0, // pad
        ];
        assert_eq!(&buf[HEADER_BYTES..HEADER_BYTES + ROW_RECORD_BYTES], expected);
        let tail = HEADER_BYTES + ROW_RECORD_BYTES;
        assert_eq!(&buf[tail..tail + 5], [1, 0, 0, 0, b'T']);
        assert_eq!(&buf[tail + 5..], b"abc");
    }

    #[test]
    fn page_binary_header_start_ord() {
        let data = sample();
        let payload = parse_bytes(&data);
        let set = ResultSet::from_rows(vec![2, 5], 10);
        let rows = page_rows_for(&set, &payload, None, 0, 2);
        let entries = bind(&payload, rows, &data);
        let buf = encode_page(&entries, 1);
        assert_eq!(u32::from_le_bytes(buf[12..16].try_into().unwrap()), 1, "页头写首行 ord");
        let first = u32::from_le_bytes(buf[HEADER_BYTES..HEADER_BYTES + 4].try_into().unwrap());
        let second_at = HEADER_BYTES + ROW_RECORD_BYTES;
        let second = u32::from_le_bytes(buf[second_at..second_at + 4].try_into().unwrap());
        assert_eq!((first, second), (2, 5), "行记录写 docRow");
    }

    #[test]
    fn page_binary_string_tables_dedup() {
        let make = |doc_row: u32, tag: &str| PageEntry {
            row: PageRow {
                doc_row,
                level: 3,
                pid: 1,
                tid: 1,
                moff: 0,
                tag: Some(tag.into()),
                crash_kind: None,
                exc: None,
                pkg: None,
                marked: false,
                ..Default::default()
            },
            text: Vec::new(),
            time_start: 0,
            time_len: 0,
        };
        let buf = encode_page(&[make(0, "T"), make(1, "T"), make(2, "U")], 0);
        let tag_count = u32::from_le_bytes(buf[16..20].try_into().unwrap());
        assert_eq!(tag_count, 2, "页内去重");
        let refs: Vec<u32> = (0..3)
            .map(|i| {
                let at = HEADER_BYTES + i * ROW_RECORD_BYTES + 40;
                u32::from_le_bytes(buf[at..at + 4].try_into().unwrap())
            })
            .collect();
        assert_eq!(refs, vec![0, 0, 1]);
        let tables = HEADER_BYTES + 3 * ROW_RECORD_BYTES;
        assert_eq!(&buf[tables..tables + 10], [1, 0, 0, 0, b'T', 1, 0, 0, 0, b'U']);
    }

    #[test]
    fn page_binary_text_blob_concatenated() {
        let make = |doc_row: u32, text: &[u8]| PageEntry {
            row: PageRow {
                doc_row,
                level: 3,
                pid: 1,
                tid: 1,
                moff: 0,
                tag: None,
                crash_kind: None,
                exc: None,
                pkg: None,
                marked: false,
                ..Default::default()
            },
            text: text.to_vec(),
            time_start: 0,
            time_len: 0,
        };
        let buf = encode_page(&[make(0, b"abc"), make(1, b"de")], 0);
        let text_bytes = u64::from_le_bytes(buf[28..36].try_into().unwrap());
        assert_eq!(text_bytes, 5);
        let first_off = u64::from_le_bytes(
            buf[HEADER_BYTES + 28..HEADER_BYTES + 36].try_into().unwrap(),
        );
        let second = HEADER_BYTES + ROW_RECORD_BYTES;
        let second_off = u64::from_le_bytes(buf[second + 28..second + 36].try_into().unwrap());
        assert_eq!((first_off, second_off), (0, 3));
        let first_len = u32::from_le_bytes(buf[HEADER_BYTES + 36..HEADER_BYTES + 40].try_into().unwrap());
        let second_len = u32::from_le_bytes(buf[second + 36..second + 40].try_into().unwrap());
        assert_eq!((first_len, second_len), (3, 2));
        assert_eq!(&buf[buf.len() - 5..], b"abcde");
    }

    #[test]
    fn page_rows_for_identity_crash_fields() {
        let payload = parse_bytes(crash_sample());
        let set = ResultSet::identity(payload.row_count() as u32);
        let rows = page_rows_for(&set, &payload, None, 0, 8);
        assert_eq!(rows.len(), 8);

        assert_eq!(rows[0].crash_kind, Some(crate::crash::KIND_JAVA));
        assert_eq!(rows[0].exc.as_deref(), Some("java.lang.RuntimeException"));
        assert_eq!(rows[0].pkg.as_deref(), Some("com.example.app"));

        assert_eq!(rows[4].crash_kind, Some(crate::crash::KIND_JAVA));
        assert_eq!(rows[4].exc, None, "异常类型不在已知命名空间时为空");
        assert_eq!(rows[4].pkg.as_deref(), Some("com.example.other"));

        for i in [1, 2, 3, 5, 6, 7] {
            assert_eq!(rows[i].crash_kind, None, "非崩溃头不带崩溃字段（行 {i}）");
            assert_eq!((&rows[i].exc, &rows[i].pkg), (&None, &None));
        }
    }

    #[test]
    fn page_rows_for_result_uses_doc_row_for_text() {
        let data = sample();
        let payload = parse_bytes(&data);
        let set = ResultSet::from_rows(vec![0, 2, 5], 10);
        let rows = page_rows_for(&set, &payload, None, 0, 3);
        assert_eq!(
            rows.iter().map(|r| r.doc_row).collect::<Vec<_>>(),
            vec![0, 2, 5]
        );
        let entries = bind(&payload, rows, &data);
        for entry in &entries {
            let i = entry.row.doc_row as usize;
            let text = String::from_utf8_lossy(&entry.text);
            assert!(text.ends_with(&format!("line {i}")), "原文按 docRow 取：{text}");
            assert_eq!(
                entry.row.tag.as_deref(),
                Some(format!("Tag{}", i % 2).as_str())
            );
            let moff = payload.moff[i].max(0) as usize;
            assert_eq!(entry.row.moff, moff as u32);
            assert!(entry.text[moff..].starts_with(b"line "), "moff 按 docRow 取");
            assert_eq!((entry.time_start, entry.time_len), (0, 18));
        }
    }

    #[test]
    fn page_rows_for_result_crash_fields_follow_doc_row() {
        let payload = parse_bytes(crash_sample());
        let set = ResultSet::from_rows(vec![0, 4, 7], 8);
        let rows = page_rows_for(&set, &payload, None, 0, 3);
        assert_eq!(
            rows.iter().map(|r| r.doc_row).collect::<Vec<_>>(),
            vec![0, 4, 7]
        );

        assert_eq!(rows[0].crash_kind, Some(crate::crash::KIND_JAVA));
        assert_eq!(rows[0].exc.as_deref(), Some("java.lang.RuntimeException"));
        assert_eq!(rows[0].pkg.as_deref(), Some("com.example.app"));

        assert_eq!(rows[1].crash_kind, Some(crate::crash::KIND_JAVA));
        assert_eq!(rows[1].exc, None);
        assert_eq!(rows[1].pkg.as_deref(), Some("com.example.other"));

        assert_eq!(rows[2].crash_kind, None);
        assert_eq!((&rows[2].exc, &rows[2].pkg), (&None, &None));
    }

    fn entry_with(doc_row: u32, marked: bool, crash: bool) -> PageEntry {
        PageEntry {
            row: PageRow {
                doc_row,
                level: 3,
                pid: 1,
                tid: 1,
                moff: 0,
                tag: None,
                crash_kind: crash.then_some(0),
                exc: None,
                pkg: None,
                marked,
                ..Default::default()
            },
            text: b"x".to_vec(),
            time_start: 0,
            time_len: 0,
        }
    }

    #[test]
    fn page_flags_mark_bit() {
        let buf = encode_page(&[entry_with(0, true, false), entry_with(1, false, false)], 0);
        assert_eq!(buf[HEADER_BYTES + 5], 0b10, "已标记行 flags bit 1");
        assert_eq!(buf[HEADER_BYTES + ROW_RECORD_BYTES + 5], 0, "未标记行为 0");
    }

    #[test]
    fn page_flags_crash_and_mark() {
        let buf = encode_page(&[entry_with(0, true, true)], 0);
        assert_eq!(buf[HEADER_BYTES + 5], 0b11, "崩溃位与标记位可同时置位");
    }

    #[test]
    fn page_flags_no_mark_unchanged() {
        let plain = encode_page(&[entry_with(0, false, false)], 0);
        assert_eq!(plain[HEADER_BYTES + 5], 0);
        let crash = encode_page(&[entry_with(0, false, true)], 0);
        assert_eq!(crash[HEADER_BYTES + 5], 1, "未标记时 flags 仍只有崩溃位");
    }

    #[test]
    fn page_empty_header_unchanged() {
        let buf = encode_page(&[], 0);
        assert_eq!(buf.len(), HEADER_BYTES);
        assert_eq!(u32::from_le_bytes(buf[8..12].try_into().unwrap()), 0);
    }

    // GBK 字面量：「标签」= B1 EA C7 A9，「中文」= D6 D0 CE C4。
    const GBK_PAGE_LINE: &[u8] = b"11-14 12:00:01.123  1  2 I \xb1\xea\xc7\xa9: \xd6\xd0\xce\xc4";

    fn gbk_page_fixture(tag: &str) -> (Payload, std::path::PathBuf) {
        let dir = crate::testutil::temp_dir(tag);
        let path = dir.join("g.log");
        std::fs::write(&path, GBK_PAGE_LINE).unwrap();
        let mut store = crate::segment::Store::with_encoding(Encoding::Gbk);
        assert!(store.push_line(GBK_PAGE_LINE, 0));
        (store.into_payload(), path)
    }

    fn page_text_blob(buf: &[u8]) -> Vec<u8> {
        let text_bytes = u64::from_le_bytes(buf[28..36].try_into().unwrap()) as usize;
        buf[buf.len() - text_bytes..].to_vec()
    }

    #[test]
    fn page_text_gbk_transcoded() {
        let (payload, path) = gbk_page_fixture("page-gbk-text");
        let file = File::open(&path).unwrap();
        let set = ResultSet::identity(payload.row_count() as u32);
        let buf = read_page_bytes(
            &set,
            &payload,
            &file,
            "g",
            &Marks::new(),
            Encoding::Gbk,
            0,
            1,
        )
        .unwrap();
        assert_eq!(
            page_text_blob(&buf),
            "11-14 12:00:01.123  1  2 I 标签: 中文".as_bytes(),
            "页文本归一为 UTF-8"
        );
        let _ = std::fs::remove_dir_all(path.parent().unwrap());
    }

    #[test]
    fn page_moff_in_normalized_text() {
        let (payload, path) = gbk_page_fixture("page-gbk-moff");
        let file = File::open(&path).unwrap();
        let set = ResultSet::identity(payload.row_count() as u32);
        let buf = read_page_bytes(
            &set,
            &payload,
            &file,
            "g",
            &Marks::new(),
            Encoding::Gbk,
            0,
            1,
        )
        .unwrap();
        let row = HEADER_BYTES;
        let moff = u32::from_le_bytes(buf[row + 16..row + 20].try_into().unwrap()) as usize;
        let time_start = u32::from_le_bytes(buf[row + 20..row + 24].try_into().unwrap());
        let time_len = u32::from_le_bytes(buf[row + 24..row + 28].try_into().unwrap());
        let text_len = u32::from_le_bytes(buf[row + 36..row + 40].try_into().unwrap());
        let normalized = Encoding::Gbk.decode(GBK_PAGE_LINE);
        assert_eq!(moff, normalized.find("中文").unwrap(), "moff 在归一文本坐标系");
        assert_eq!((time_start, time_len), (0, 18), "时间区间在归一文本上计算");
        assert_eq!(text_len as usize, normalized.len());
        let _ = std::fs::remove_dir_all(path.parent().unwrap());
    }

    #[test]
    fn page_utf8_raw_bytes_preserved() {
        let data = sample();
        let payload = parse_bytes(&data);
        let dir = crate::testutil::temp_dir("page-utf8-raw");
        let path = dir.join("u.log");
        std::fs::write(&path, &data).unwrap();
        let file = File::open(&path).unwrap();
        let set = ResultSet::identity(payload.row_count() as u32);
        let buf = read_page_bytes(
            &set,
            &payload,
            &file,
            "u",
            &Marks::new(),
            Encoding::Utf8,
            0,
            payload.row_count(),
        )
        .unwrap();
        let mut expect = Vec::new();
        for i in 0..payload.row_count() {
            let off = payload.offs[i] as usize;
            let len = payload.lens[i] as usize;
            expect.extend_from_slice(&data[off..off + len]);
        }
        assert_eq!(page_text_blob(&buf), expect, "Utf8 源页原文保持源字节");
        let _ = std::fs::remove_dir_all(&dir);
    }

    fn u32_at(buf: &[u8], at: usize) -> u32 {
        u32::from_le_bytes(buf[at..at + 4].try_into().unwrap())
    }

    #[test]
    fn page_v4_empty() {
        let buf = encode_page(&[], 0);
        assert_eq!(buf.len(), 56);
        assert_eq!(HEADER_BYTES, 56);
        assert_eq!(ROW_RECORD_BYTES, 96, "v4 行记录步长不变（design D3）");
        assert_eq!(u32_at(&buf, 8), 0, "空页行数 0");
    }

    #[test]
    fn page_v4_version() {
        let buf = encode_page(&[], 0);
        assert_eq!(u32_at(&buf, 4), 4, "布局版本升为 4");
        assert_eq!(VERSION, 4);
    }

    #[test]
    fn page_v4_roundtrip_timestamp() {
        // 规范 DLT 行：行首时间直接反映存储头 seconds + micros
        let data = b"2026-12-13 08:00:00.476917 [MOBI] [1234] [7] [1] [APID] [CTID] [log] [info] body\n";
        let payload = parse_bytes(data);
        let set = ResultSet::identity(payload.row_count() as u32);
        let rows = page_rows_for(&set, &payload, None, 0, 1);
        let secs = crate::source::days_from_civil(2026, 12, 13) * 86_400 + 8 * 3600;
        assert_eq!(rows[0].ts_secs, secs as u64);
        assert_eq!(rows[0].ts_micros, 476_917);
        // 外部导出文本 / 未注入 tm 的行：相对时间戳无值
        assert!(!rows[0].has_tm);
        assert_eq!(rows[0].tm, 0);
        // 与时间列为同一时刻（不做时区换算）
        assert_eq!(
            crate::source::civil_from_days((rows[0].ts_secs / 86_400) as i64),
            (2026, 12, 13)
        );
        let entries = bind(&payload, rows, data);
        let buf = encode_page(&entries, 0);
        let rec = HEADER_BYTES;
        assert_eq!(
            u64::from_le_bytes(buf[rec + 80..rec + 88].try_into().unwrap()),
            secs as u64,
            "偏移 80 为整数秒"
        );
        assert_eq!(
            u32::from_le_bytes(buf[rec + 88..rec + 92].try_into().unwrap()),
            476_917,
            "偏移 88 为微秒"
        );
        assert_eq!(
            u32::from_le_bytes(buf[rec + 92..rec + 96].try_into().unwrap()),
            0,
            "无 tm 时原填充槽为零"
        );
        assert_eq!(buf[rec + 5] & 0x08, 0, "存在标志 bit3 为无");
    }

    #[test]
    fn page_v4_roundtrip_tm_presence() {
        // 二进制 DLT 源注入 tm 后：计数落填充槽、存在标志落 bit3，ts 两字段由装载侧清零
        let data = b"2026-12-13 08:00:00.000000 [MOBI] [1234] [7] [1] [APID] [CTID] [log] [info] body\n";
        let mut payload = parse_bytes(data);
        if let Some(dlt) = payload.dlt.as_mut() {
            dlt.ts_secs = vec![0];
            dlt.ts_micros = vec![0];
            dlt.tms = vec![72_453];
            dlt.has_tm = vec![true];
        }
        let set = ResultSet::identity(payload.row_count() as u32);
        let rows = page_rows_for(&set, &payload, None, 0, 1);
        assert!(rows[0].has_tm);
        assert_eq!(rows[0].tm, 72_453);
        assert_eq!((rows[0].ts_secs, rows[0].ts_micros), (0, 0));
        let entries = bind(&payload, rows, data);
        let buf = encode_page(&entries, 0);
        let rec = HEADER_BYTES;
        assert_eq!(
            u32::from_le_bytes(buf[rec + 92..rec + 96].try_into().unwrap()),
            72_453,
            "偏移 92 为相对时间戳计数"
        );
        assert_eq!(buf[rec + 5] & 0x08, 0x08, "存在标志 bit3 为有");
    }

    #[test]
    fn page_v4_non_dlt_timestamp_zero() {
        let data = b"11-14 12:00:00.000  1  2 I Tag: x\n";
        let payload = parse_bytes(data);
        let set = ResultSet::identity(payload.row_count() as u32);
        let rows = page_rows_for(&set, &payload, None, 0, 1);
        assert_eq!((rows[0].ts_secs, rows[0].ts_micros), (0, 0));
        assert!(!rows[0].has_tm);
        let entries = bind(&payload, rows, data);
        let buf = encode_page(&entries, 0);
        let rec = HEADER_BYTES;
        assert_eq!(&buf[rec + 80..rec + 96], &[0u8; 16], "非 DLT 源两字段与 tm 槽为零");
    }

    #[test]
    fn page_v2_logcat_rows_without_dlt_fields() {
        let data = sample();
        let payload = parse_bytes(&data);
        let set = ResultSet::identity(payload.row_count() as u32);
        let rows = page_rows_for(&set, &payload, None, 0, 1);
        assert_eq!(rows[0].ecu, None);
        assert_eq!(rows[0].session, None);
        assert_eq!(rows[0].message_counter, 0);
        assert_eq!(rows[0].noar, 0);
        let entries = bind(&payload, rows, &data);
        let buf = encode_page(&entries, 0);
        assert_eq!(u32_at(&buf, 36), 0, "ecu 表空");
        assert_eq!(u32_at(&buf, 40), 0, "apid 表空");
        assert_eq!(u32_at(&buf, 44), 0, "ctid 表空");
        assert_eq!(u32_at(&buf, 48), 0, "type 表空");
        assert_eq!(u32_at(&buf, 52), 0, "subtype 表空");
        let row = HEADER_BYTES;
        assert_eq!(buf[row + 5] & FLAG_SESSION, 0, "无会话位");
        assert_eq!(u32_at(&buf, row + 72), 0);
        assert_eq!(buf[row + 76], 0);
        assert_eq!(buf[row + 77], 0);
    }

    #[test]
    fn page_v2_non_dlt_defaults() {
        // 非 DLT 行：五张新表引用为 NO_REF，会话缺失、计数为零（零与无值语义分离）
        let data = b"11-14 12:00:00.000  1  2 I Tag: x\n";
        let payload = parse_bytes(data);
        let set = ResultSet::identity(payload.row_count() as u32);
        let entries = bind(&payload, page_rows_for(&set, &payload, None, 0, 1), data);
        let buf = encode_page(&entries, 0);
        for at in [row_ref_offset(0), row_ref_offset(1), row_ref_offset(2), row_ref_offset(3), row_ref_offset(4)] {
            assert_eq!(u32_at(&buf, at), u32::MAX, "空引用用 NO_REF");
        }
        assert_eq!(buf[HEADER_BYTES + 5] & FLAG_SESSION, 0);
    }

    fn row_ref_offset(i: usize) -> usize {
        // 行内偏移 52 起为新增五张表引用（ecu/apid/ctid/type/subtype）
        HEADER_BYTES + 52 + i * 4
    }

    #[test]
    fn page_v2_dlt_rows_full_fields() {
        let data = b"2026-10-13 08:00:00.000000 [MGUL] [1234] [77] [1] [MON] [CPUS] [log] [error] body\n";
        let payload = parse_bytes(data);
        assert!(payload.dlt.is_some(), "DLT 行应带元数据");
        let set = ResultSet::identity(payload.row_count() as u32);
        let rows = page_rows_for(&set, &payload, None, 0, 1);
        assert_eq!(rows[0].ecu.as_deref(), Some("MGUL"));
        assert_eq!(rows[0].session, Some(1234));
        assert_eq!(rows[0].message_counter, 77);
        assert_eq!(rows[0].noar, 1);
        assert_eq!(rows[0].apid.as_deref(), Some("MON"));
        assert_eq!(rows[0].ctid.as_deref(), Some("CPUS"));
        assert_eq!(rows[0].type_name.as_deref(), Some("log"));
        assert_eq!(rows[0].subtype_name.as_deref(), Some("error"));

        let entries = bind(&payload, rows, data);
        let buf = encode_page(&entries, 0);
        assert_eq!(u32_at(&buf, 36), 1, "ecu 表 1 条");
        assert_eq!(u32_at(&buf, 40), 1, "apid 表 1 条");
        assert_eq!(u32_at(&buf, 44), 1, "ctid 表 1 条");
        assert_eq!(u32_at(&buf, 48), 1, "type 表 1 条");
        assert_eq!(u32_at(&buf, 52), 1, "subtype 表 1 条");
        let row = HEADER_BYTES;
        assert_eq!(buf[row + 5] & FLAG_SESSION, FLAG_SESSION, "会话存在位");
        assert_eq!(u32_at(&buf, row + 72), 1234);
        assert_eq!(buf[row + 76], 77);
        assert_eq!(buf[row + 77], 1);
        for at in [row_ref_offset(0), row_ref_offset(1), row_ref_offset(2), row_ref_offset(3), row_ref_offset(4)] {
            assert_eq!(u32_at(&buf, at), 0, "五张表各自首条引用 0");
        }
    }

    // ── 取页批量读取（R13）──

    fn live_batch_fixture(
        tag: &str,
        lines: &[&[u8]],
    ) -> (Vec<Arc<Segment>>, LiveMeta, File, Vec<u8>, std::path::PathBuf) {
        let mut data = Vec::new();
        let mut store = crate::segment::Store::new();
        let mut off = 0u64;
        for line in lines {
            assert!(store.push_line(line, off));
            data.extend_from_slice(line);
            data.push(b'\n');
            off += line.len() as u64 + 1;
        }
        let segments = vec![store.freeze().expect("非空段")];
        let dir = crate::testutil::temp_dir(tag);
        let path = dir.join("live.log");
        std::fs::write(&path, &data).unwrap();
        let file = File::open(&path).unwrap();
        (segments, LiveMeta::default(), file, data, path)
    }

    #[test]
    fn page_batch_read_contiguous_matches_expected() {
        let data = sample();
        let payload = parse_bytes(&data);
        let dir = crate::testutil::temp_dir("page-batch-contiguous");
        let path = dir.join("c.log");
        std::fs::write(&path, &data).unwrap();
        let file = File::open(&path).unwrap();
        let set = ResultSet::identity(payload.row_count() as u32);
        let buf = read_page_bytes(
            &set,
            &payload,
            &file,
            "c",
            &Marks::new(),
            Encoding::Utf8,
            2,
            5,
        )
        .unwrap();
        let rows = page_rows_for(&set, &payload, None, 2, 5);
        let expected = encode_page(&bind(&payload, rows, &data), 2);
        assert_eq!(buf, expected, "整页连续行按段读取，结果与逐行一致");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn page_batch_read_sparse_runs_match_expected() {
        let data = sample();
        let payload = parse_bytes(&data);
        let dir = crate::testutil::temp_dir("page-batch-sparse");
        let path = dir.join("s.log");
        std::fs::write(&path, &data).unwrap();
        let file = File::open(&path).unwrap();
        let set = ResultSet::from_rows(vec![0, 2, 3, 7, 8], 10);
        let buf = read_page_bytes(
            &set,
            &payload,
            &file,
            "s",
            &Marks::new(),
            Encoding::Utf8,
            0,
            5,
        )
        .unwrap();
        let rows = page_rows_for(&set, &payload, None, 0, 5);
        assert_eq!(
            rows.iter().map(|r| r.doc_row).collect::<Vec<_>>(),
            vec![0, 2, 3, 7, 8]
        );
        let expected = encode_page(&bind(&payload, rows, &data), 0);
        assert_eq!(buf, expected, "稀疏结果集按连续段分段读取，逐行内容不变");
        let _ = std::fs::remove_dir_all(&dir);
    }

    fn batch_lines() -> Vec<Vec<u8>> {
        (0..10)
            .map(|i| {
                format!(
                    "11-14 12:00:{:02}.123  10  20 I Tag{}: line {i}",
                    i,
                    i % 2
                )
                .into_bytes()
            })
            .collect()
    }

    fn live_expected(
        segments: &[Arc<Segment>],
        rows: Vec<PageRow>,
        data: &[u8],
    ) -> Vec<PageEntry> {
        rows.into_iter()
            .map(|row| {
                let (off, len) = live_row_slice(segments, row.doc_row as usize).unwrap();
                row.with_text(data[off as usize..off as usize + len].to_vec())
            })
            .collect()
    }

    #[test]
    fn page_batch_read_live_matches_expected() {
        let lines = batch_lines();
        let refs: Vec<&[u8]> = lines.iter().map(|l| l.as_slice()).collect();
        let (segments, meta, file, data, path) = live_batch_fixture("page-batch-live", &refs);
        let buf = read_page_bytes_live(&segments, &meta, &file, "l", Encoding::Utf8, 3, 5).unwrap();
        let expected = live_expected(
            &segments,
            live_page_rows(&segments, &meta, 3, 5),
            &data,
        );
        assert_eq!(buf, encode_page(&expected, 3), "采集态连续页一次读结果不变");
        let _ = std::fs::remove_dir_all(path.parent().unwrap());
    }

    #[test]
    fn page_batch_read_live_doc_rows_matches_expected() {
        let lines = batch_lines();
        let refs: Vec<&[u8]> = lines.iter().map(|l| l.as_slice()).collect();
        let (segments, meta, file, data, path) =
            live_batch_fixture("page-batch-live-doc-rows", &refs);
        let doc_rows = vec![0u32, 2, 3, 7, 9];
        let buf = read_page_bytes_live_doc_rows(
            &doc_rows,
            &segments,
            &meta,
            &file,
            "l",
            Encoding::Utf8,
            1,
        )
        .unwrap();
        let rows: Vec<PageRow> = doc_rows
            .iter()
            .map(|&doc_row| {
                let mut one = live_page_rows(&segments, &meta, doc_row as usize, 1);
                one.pop().unwrap()
            })
            .collect();
        let expected = live_expected(&segments, rows, &data);
        assert_eq!(
            buf,
            encode_page(&expected, 1),
            "采集查询结果集按连续段读取，逐行内容不变"
        );
        let _ = std::fs::remove_dir_all(path.parent().unwrap());
    }
}