//! 段化列存与原子追加发布（D4）。
//!
//! 每块装配成不可变 [`Segment`]（按行区间持有 8 列），由 [`Store`] 统一维护
//! tag / 异常类型 / 包名三本字典与崩溃事件表；装载侧把冻结的段追加发布到
//! [`LiveIndex`]（`ArcSwap<Vec<Arc<Segment>>>`），读侧按行号定位段。
//! 崩溃前瞻的待定窗口跨段保留，因此分段结果与整份解析逐位一致。

use std::collections::HashMap;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Arc;

use arc_swap::ArcSwap;

use crate::crash;
use crate::encoding::Encoding;
use crate::parse::{is_banner, parse_line};
use crate::sidecar::{CrashEntry, DltMeta, Payload};

pub const FIRST_CHUNK_BYTES: usize = 4 * 1024 * 1024;
pub const STEADY_CHUNK_BYTES: usize = 32 * 1024 * 1024;

pub(crate) const LOOKAHEAD: usize = 3;

/// 不可变列段：按行区间持有 8 列（含 DLT 头部字段时追加 9 列）。
#[derive(Default)]
pub struct Segment {
    pub start_row: usize,
    pub offs: Vec<i64>,
    pub lens: Vec<i32>,
    pub moff: Vec<i32>,
    pub minutes: Vec<u8>,
    pub pids: Vec<i32>,
    pub tids: Vec<i32>,
    pub lvls: Vec<u8>,
    pub tag_ids: Vec<i32>,
    pub ecu_ids: Vec<i32>,
    pub apid_ids: Vec<i32>,
    pub ctid_ids: Vec<i32>,
    pub type_ids: Vec<i32>,
    pub subtype_ids: Vec<i32>,
    pub sessions: Vec<u32>,
    pub has_session: Vec<bool>,
    pub mcnts: Vec<u8>,
    pub noars: Vec<u8>,
    /// 数值时间戳（秒, 微秒）：DLT 行由解析层算出，非 DLT 行为零。
    pub ts_secs: Vec<u64>,
    pub ts_micros: Vec<u32>,
}

/// 小字典：值表 + 反查（DLT 头部字段共用）。
#[derive(Default)]
struct Dict {
    values: Vec<Arc<str>>,
    map: HashMap<String, i32>,
}

impl Dict {
    fn intern(&mut self, value: &str) -> i32 {
        match self.map.get(value) {
            Some(id) => *id,
            None => {
                let id = self.values.len() as i32;
                self.values.push(Arc::from(value));
                self.map.insert(value.to_string(), id);
                id
            }
        }
    }

    fn strings(&self) -> Vec<String> {
        self.values.iter().map(|s| s.to_string()).collect()
    }
}

impl Segment {
    pub fn row_count(&self) -> usize {
        self.offs.len()
    }
}

/// 崩溃头待定窗口：等最长 3 行前瞻齐后一次性提取（可跨段）。
struct PendingCrash {
    row: i32,
    pid: i32,
    tid: i32,
    lines: Vec<String>,
}

/// 段装配器：逐行追加列，按块冻结成段；字典与崩溃表全局共享。
#[derive(Default)]
pub struct Store {
    /// 行文本归一编码：`Utf8` 零拷贝，`Gbk` 先解码再解析。
    encoding: Encoding,
    tags: Vec<Arc<str>>,
    tag_map: HashMap<String, i32>,
    ecus: Dict,
    apids: Dict,
    ctids: Dict,
    types: Dict,
    subtypes: Dict,
    has_dlt: bool,
    exc_types: Vec<Arc<str>>,
    pkgs: Vec<Arc<str>>,
    crashes: Vec<CrashEntry>,
    pending: Vec<PendingCrash>,
    frozen: Vec<Arc<Segment>>,
    current: Segment,
    rows: usize,
    seg_start: usize,
    /// 已喂入的物理行数（含空行与横幅行）：对外行号的计号基准。
    phys_rows: u32,
    /// 未成记录的物理行区间（0 基闭区间、升序、互不重叠且不相邻）。
    skipped: Vec<(u32, u32)>,
    meta_cache: Option<Arc<LiveMeta>>,
    meta_dirty: bool,
}

impl Store {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn with_encoding(encoding: Encoding) -> Self {
        Self {
            encoding,
            ..Self::default()
        }
    }

    /// 当前行文本归一编码（行尾与 BOM 剥离按编码分支）。
    pub(crate) fn encoding(&self) -> Encoding {
        self.encoding
    }

    /// 已索引行数（跨段累计）。
    pub fn rows(&self) -> usize {
        self.rows
    }

    /// 字典/崩溃表的读侧快照；仅脏时重建（D4）。
    pub fn live_meta(&mut self) -> Arc<LiveMeta> {
        if !self.meta_dirty {
            if let Some(meta) = &self.meta_cache {
                return Arc::clone(meta);
            }
        }
        let meta = Arc::new(LiveMeta {
            tags: self.tags.clone(),
            exc_types: self.exc_types.clone(),
            pkgs: self.pkgs.clone(),
            crashes: self.crashes.clone(),
        });
        self.meta_cache = Some(Arc::clone(&meta));
        self.meta_dirty = false;
        meta
    }

    /// 未成记录的物理行区间只读视图（对外行号换算依据，design §2.1）。
    pub fn skipped_ranges(&self) -> &[(u32, u32)] {
        &self.skipped
    }

    /// 记入一条未成记录的物理行：相邻 / 重叠区间就地合并（调用按物理行序递增）。
    fn mark_skipped(&mut self, phys: u32) {
        match self.skipped.last_mut() {
            Some(last) if last.1.saturating_add(1) >= phys => {
                if phys > last.1 {
                    last.1 = phys;
                }
            }
            _ => self.skipped.push((phys, phys)),
        }
    }

    /// 追加一行；空行 / 横幅返回 false（不成记录）。`offset` 为该行在文档中的起始字节。
    /// 解析坐标取归一文本，`lens` 始终记文件字节长度。
    pub fn push_line(&mut self, raw: &[u8], offset: u64) -> bool {
        let raw_len = raw.len();
        let text = self.encoding.normalize(raw);
        let line: &[u8] = &text;
        let phys = self.phys_rows;
        self.phys_rows = self.phys_rows.saturating_add(1);
        if line.is_empty() || is_banner(line) {
            self.feed_pending(line);
            self.mark_skipped(phys);
            return false;
        }
        let meta = parse_line(line);
        // Tombstone 块内 signal 行不单独登记为崩溃头。判定必须在 feed_pending 之前：
        // 第 3 行前瞻会在喂入时触发定稿并从待定集合移除。
        let consumed_by_tombstone = self.pending.iter().any(|p| {
            p.lines.len() < LOOKAHEAD + 1
                && p.lines
                    .first()
                    .is_some_and(|l| crash::is_tombstone_head(l))
        }) && {
            let msg = msg_text(line, meta.msg_offset);
            crash::find_signal(&msg).is_some() && !crash::is_tombstone_head(&msg)
        };
        self.feed_pending(line);
        let moff = meta.msg_offset.min(line.len()) as i32;
        self.current.offs.push(offset as i64);
        self.current.lens.push(raw_len as i32);
        self.current.moff.push(moff);
        self.current.minutes.push(meta.minute);
        self.current.pids.push(meta.pid);
        self.current.tids.push(meta.tid);
        self.current.lvls.push(meta.level);
        let tag_id = match meta.tag {
            None => -1,
            Some(tag) => match self.tag_map.get(&tag) {
                Some(id) => *id,
                None => {
                    let id = self.tags.len() as i32;
                    self.tags.push(Arc::from(tag.as_str()));
                    self.tag_map.insert(tag, id);
                    self.meta_dirty = true;
                    id
                }
            },
        };
        self.current.tag_ids.push(tag_id);
        // DLT 头部字段：非 DLT 行写无值（-1 / 0 / false），保持列宽一致
        match meta.dlt {
            Some(dlt) => {
                self.has_dlt = true;
                let ecu_id = if dlt.ecu.is_empty() { -1 } else { self.ecus.intern(&dlt.ecu) };
                let apid_id = if dlt.apid.is_empty() { -1 } else { self.apids.intern(&dlt.apid) };
                let ctid_id = if dlt.ctid.is_empty() { -1 } else { self.ctids.intern(&dlt.ctid) };
                let type_id = if dlt.mstp_name.is_empty() { -1 } else { self.types.intern(&dlt.mstp_name) };
                let subtype_id = if dlt.mtin_name.is_empty() { -1 } else { self.subtypes.intern(&dlt.mtin_name) };
                self.current.ecu_ids.push(ecu_id);
                self.current.apid_ids.push(apid_id);
                self.current.ctid_ids.push(ctid_id);
                self.current.type_ids.push(type_id);
                self.current.subtype_ids.push(subtype_id);
                self.current.sessions.push(dlt.session.unwrap_or(0));
                self.current.has_session.push(dlt.session.is_some());
                self.current.mcnts.push(dlt.mcnt);
                self.current.noars.push(dlt.noar);
                self.current.ts_secs.push(dlt.ts_secs);
                self.current.ts_micros.push(dlt.ts_micros);
            }
            None => {
                self.current.ecu_ids.push(-1);
                self.current.apid_ids.push(-1);
                self.current.ctid_ids.push(-1);
                self.current.type_ids.push(-1);
                self.current.subtype_ids.push(-1);
                self.current.sessions.push(0);
                self.current.has_session.push(false);
                self.current.mcnts.push(0);
                self.current.noars.push(0);
                self.current.ts_secs.push(0);
                self.current.ts_micros.push(0);
            }
        }
        self.rows += 1;
        if crash::contains_keyword(line) && !consumed_by_tombstone {
            self.pending.push(PendingCrash {
                row: (self.rows - 1) as i32,
                pid: meta.pid,
                tid: meta.tid,
                lines: vec![msg_text(line, meta.msg_offset)],
            });
        }
        true
    }

    /// 冻结当前段并返回（空段返回 None）。
    pub fn freeze(&mut self) -> Option<Arc<Segment>> {        if self.current.offs.is_empty() {
            return None;
        }
        let mut seg = std::mem::take(&mut self.current);
        seg.start_row = self.seg_start;
        self.seg_start = self.rows;
        let arc = Arc::new(seg);
        self.frozen.push(Arc::clone(&arc));
        Some(arc)
    }

    /// 已冻结的段（行序）。
    pub fn frozen(&self) -> &[Arc<Segment>] {
        &self.frozen
    }

    /// 装载结束（真 EOF）时收尾：前瞻不足 3 行的崩溃头也在此提取。
    pub fn finish_pending(&mut self) {
        for p in std::mem::take(&mut self.pending) {
            self.finish_crash(p);
        }
    }

    /// 收尾并同时给出整份 `Payload` 与全部段（段化结果 ≡ 整份结果）。
    pub fn into_parts(mut self) -> (Payload, Vec<Arc<Segment>>) {
        self.finish_pending();
        self.freeze();
        let segments = std::mem::take(&mut self.frozen);
        let mut payload = Payload::default();
        let mut dlt = DltMeta::default();
        for s in &segments {
            payload.offs.extend_from_slice(&s.offs);
            payload.lens.extend_from_slice(&s.lens);
            payload.moff.extend_from_slice(&s.moff);
            payload.minutes.extend_from_slice(&s.minutes);
            payload.pids.extend_from_slice(&s.pids);
            payload.tids.extend_from_slice(&s.tids);
            payload.lvls.extend_from_slice(&s.lvls);
            payload.tag_ids.extend_from_slice(&s.tag_ids);
            dlt.ecu_ids.extend_from_slice(&s.ecu_ids);
            dlt.apid_ids.extend_from_slice(&s.apid_ids);
            dlt.ctid_ids.extend_from_slice(&s.ctid_ids);
            dlt.type_ids.extend_from_slice(&s.type_ids);
            dlt.subtype_ids.extend_from_slice(&s.subtype_ids);
            dlt.sessions.extend_from_slice(&s.sessions);
            dlt.has_session.extend_from_slice(&s.has_session);
            dlt.mcnts.extend_from_slice(&s.mcnts);
            dlt.noars.extend_from_slice(&s.noars);
            dlt.ts_secs.extend_from_slice(&s.ts_secs);
            dlt.ts_micros.extend_from_slice(&s.ts_micros);
        }
        if self.has_dlt {
            dlt.ecus = self.ecus.strings();
            dlt.apids = self.apids.strings();
            dlt.ctids = self.ctids.strings();
            dlt.types = self.types.strings();
            dlt.subtypes = self.subtypes.strings();
            payload.dlt = Some(dlt);
        }
        payload.tags = self.tags.into_iter().map(|s| s.to_string()).collect();
        payload.exc_types = self.exc_types.into_iter().map(|s| s.to_string()).collect();
        payload.pkgs = self.pkgs.into_iter().map(|s| s.to_string()).collect();
        payload.crashes = self.crashes;
        payload.skipped = self.skipped;
        (payload, segments)
    }

    pub fn into_payload(self) -> Payload {
        self.into_parts().0
    }

    fn feed_pending(&mut self, line: &[u8]) {
        if self.pending.is_empty() {
            return;
        }
        let text = line_text(line);
        for p in &mut self.pending {
            if p.lines.len() < LOOKAHEAD + 1 {
                p.lines.push(text.clone());
            }
        }
        let ready = std::mem::take(&mut self.pending);
        for p in ready {
            if p.lines.len() == LOOKAHEAD + 1 {
                self.finish_crash(p);
            } else {
                self.pending.push(p);
            }
        }
    }

    fn finish_crash(&mut self, p: PendingCrash) {
        let refs: Vec<&str> = p.lines.iter().map(String::as_str).collect();
        let Some(m) = crash::try_extract(&refs) else {
            return;
        };
        let exc_id = intern(&mut self.exc_types, m.exc);
        let pkg_id = intern(&mut self.pkgs, m.pkg);
        self.crashes.push(CrashEntry {
            row: p.row,
            exc_id,
            pkg_id,
            pid: p.pid,
            tid: p.tid,
            kind: m.kind,
        });
        self.meta_dirty = true;
    }
}

/// 读侧字典/崩溃快照（D3/D4）：元素共享只读，重建只复制指针表。
#[derive(Default)]
pub struct LiveMeta {
    pub tags: Vec<Arc<str>>,
    pub exc_types: Vec<Arc<str>>,
    pub pkgs: Vec<Arc<str>>,
    pub crashes: Vec<CrashEntry>,
}

/// 一次原子发布的读侧快照：段与字典/崩溃表严格配对。
/// `finalized` 为流结束定稿标记：定稿快照在发布锁内随快照一起可见，读取方据此判定尾部是否已定稿。
#[derive(Default)]
pub struct LiveSnapshot {
    pub segments: Vec<Arc<Segment>>,
    pub meta: Arc<LiveMeta>,
    pub finalized: bool,
}

/// 追加发布的段快照：装载/消化线程持写端，读侧取快照按行号定位段。
#[derive(Default)]
pub struct LiveIndex {
    snapshot: ArcSwap<LiveSnapshot>,
    rows: AtomicU64,
}

impl LiveIndex {
    pub fn new() -> Self {
        Self::default()
    }

    /// 整份替换为给定段与字典/崩溃快照并更新行数（调用方按行序传入）。
    /// 先发布快照、后发布行数：读侧按「行数 → 快照」读取时，绝不会看到行数超出可见段。
    pub fn publish(&self, segments: Vec<Arc<Segment>>, meta: Arc<LiveMeta>) {
        self.publish_snapshot(Arc::new(LiveSnapshot {
            segments,
            meta,
            finalized: false,
        }));
    }

    /// 发布已装配好的快照：采集查询与源读侧共享同一份段/字典引用。
    pub fn publish_snapshot(&self, snapshot: Arc<LiveSnapshot>) {
        let rows = snapshot
            .segments
            .iter()
            .map(|s| s.row_count() as u64)
            .sum();
        self.snapshot.store(snapshot);
        self.rows.store(rows, Ordering::SeqCst);
    }

    pub fn rows(&self) -> u64 {
        self.rows.load(Ordering::SeqCst)
    }

    pub fn snapshot(&self) -> Arc<LiveSnapshot> {
        self.snapshot.load_full()
    }

    pub fn segment_count(&self) -> usize {
        self.snapshot.load().segments.len()
    }
}

/// 取消息文本：`msg_offset` 之后；0 取整行；越界取空（与 C# `MsgTextOfLine` 同口径）。
fn msg_text(line: &[u8], msg_offset: usize) -> String {
    let len = line.len();
    if msg_offset >= len {
        return String::new();
    }
    let text = if msg_offset > 0 {
        &line[msg_offset..]
    } else {
        line
    };
    String::from_utf8_lossy(text).into_owned()
}

fn line_text(line: &[u8]) -> String {
    if line.is_empty() {
        return String::new();
    }
    msg_text(line, parse_line(line).msg_offset)
}

/// 字符串入字典：已存在返回旧 id，否则追加；空不下发（返回 -1）。
fn intern(dict: &mut Vec<Arc<str>>, value: Option<String>) -> i32 {
    let Some(v) = value else {
        return -1;
    };
    match dict.iter().position(|s| **s == *v) {
        Some(i) => i as i32,
        None => {
            dict.push(Arc::from(v.as_str()));
            (dict.len() - 1) as i32
        }
    }
}

/// 按块（首块 `first`、稳态 `steady` 字节）装载整份字节：块边界对齐换行，
/// 崩溃前瞻窗口跨块保留；结果必须与 [`crate::parse::parse_bytes`] 逐位一致。
pub fn parse_chunked(data: &[u8], first: usize, steady: usize) -> (Payload, Vec<Arc<Segment>>) {
    let mut store = Store::new();
    for (start, end) in chunk_ranges(data, first, steady) {
        feed_range(&mut store, data, start, end);
        store.freeze();
    }
    store.into_parts()
}

/// 块区间：首块取 `first`，其后取 `steady`；每块向右扩到下一个换行之后（含）。
pub fn chunk_ranges(data: &[u8], first: usize, steady: usize) -> Vec<(usize, usize)> {
    let mut out = Vec::new();
    let mut pos = 0usize;
    let mut limit = first.max(1);
    while pos < data.len() {
        let mut end = pos.saturating_add(limit).min(data.len());
        if end < data.len() {
            end = match data[end..].iter().position(|b| *b == b'\n') {
                Some(i) => end + i + 1,
                None => data.len(),
            };
        }
        out.push((pos, end));
        pos = end;
        limit = steady.max(1);
    }
    out
}

/// 单行喂入：按编码剥行尾回车与首行 BOM。
/// UTF-8 剥单字节 `\r` 与 3 字节 BOM；UTF-16 剥双字节 `U+000D` 与 2 字节 BOM（偏移后移 2）。
fn feed_line(store: &mut Store, raw: &[u8], offset: u64) {
    let encoding = store.encoding();
    let mut line = raw;
    if encoding.is_utf16() {
        let cr = match encoding {
            Encoding::Utf16Le => [0x0D, 0x00],
            Encoding::Utf16Be => [0x00, 0x0D],
            _ => unreachable!(),
        };
        if line.ends_with(&cr) {
            line = &line[..line.len() - 2];
        }
    } else if line.last() == Some(&b'\r') {
        line = &line[..line.len() - 1];
    }
    let mut off = offset;
    if off == 0 {
        match encoding {
            Encoding::Utf8 if line.starts_with(&[0xEF, 0xBB, 0xBF]) => {
                off += 3;
                line = &line[3..];
            }
            Encoding::Utf16Le if line.starts_with(&[0xFF, 0xFE]) => {
                off += 2;
                line = &line[2..];
            }
            Encoding::Utf16Be if line.starts_with(&[0xFE, 0xFF]) => {
                off += 2;
                line = &line[2..];
            }
            _ => {}
        }
    }
    store.push_line(line, off);
}

/// 把 `[start, end)` 内的完整行喂给段装配器；`start == 0` 时剥首行 UTF-8 BOM。
pub fn feed_range(store: &mut Store, data: &[u8], start: usize, end: usize) {
    let mut pos = start;
    while pos < end {
        let nl = data[pos..end]
            .iter()
            .position(|b| *b == b'\n')
            .map(|i| pos + i);
        let line_end = nl.unwrap_or(end);
        feed_line(store, &data[pos..line_end], pos as u64);
        pos = match nl {
            Some(n) => n + 1,
            None => end,
        };
    }
}

/// 跨块切行器：调用方按块写入字节，完整行即时喂给 [`Store`]，残行留到下一块。
/// 块边界可以落在行内任意位置（含 `\r\n` 中间、BOM 中间）。
/// UTF-16 按 2 字节代码单元定位换行/回车，块边界只剩半个代码单元时残行跨块保留。
pub struct LineFeeder {
    buf: Vec<u8>,
    /// 已扫描但未成行的尾部字节数（这些字节不会有换行，下次从 `buf[carry]` 起续扫）。
    carry: usize,
    /// `buf[0]` 在文档中的绝对字节偏移。
    base: u64,
    encoding: Encoding,
}

impl Default for LineFeeder {
    fn default() -> Self {
        Self::new(Encoding::Utf8)
    }
}

impl LineFeeder {
    pub fn new(encoding: Encoding) -> Self {
        Self {
            buf: Vec::new(),
            carry: 0,
            base: 0,
            encoding,
        }
    }

    /// 预留 `n` 字节写入位（缓冲按需扩容，残行总在最前）。
    pub fn reserve(&mut self, n: usize) -> &mut [u8] {
        self.buf.resize(self.carry + n, 0);
        &mut self.buf[self.carry..]
    }

    /// 提交刚写入的 `n` 字节：完整行喂入 `store`，残行（无换行的尾巴）留在缓冲里。
    pub fn commit(&mut self, store: &mut Store, n: usize) {
        let end = self.carry + n;
        let mut start = 0usize;
        if self.encoding.is_utf16() {
            let mut scan = self.carry;
            // 残行尾部若只有半个代码单元，回退 1 字节重扫成对。
            if (self.base + scan as u64) % 2 == 1 {
                scan -= 1;
            }
            while scan + 1 < end {
                if (self.base + scan as u64) % 2 == 1 {
                    scan += 1;
                    continue;
                }
                let unit = match self.encoding {
                    Encoding::Utf16Le => u16::from_le_bytes([self.buf[scan], self.buf[scan + 1]]),
                    Encoding::Utf16Be => u16::from_be_bytes([self.buf[scan], self.buf[scan + 1]]),
                    _ => unreachable!(),
                };
                if unit == 0x000A {
                    feed_line(store, &self.buf[start..scan], self.base + start as u64);
                    start = scan + 2;
                    scan = start;
                } else {
                    scan += 2;
                }
            }
            let tail = end - start;
            self.buf.copy_within(start..end, 0);
            self.buf.truncate(tail);
            self.base += start as u64;
            self.carry = tail;
            return;
        }
        let mut scan = self.carry;
        while scan < end {
            match self.buf[scan..end].iter().position(|b| *b == b'\n') {
                Some(i) => {
                    let nl = scan + i;
                    feed_line(store, &self.buf[start..nl], self.base + start as u64);
                    start = nl + 1;
                    scan = start;
                }
                None => break,
            }
        }
        let tail = end - start;
        self.buf.copy_within(start..end, 0);
        self.buf.truncate(tail);
        self.base += start as u64;
        self.carry = tail;
    }

    /// 来源结束：末尾没有换行的最后一行在此喂入。
    pub fn finish(&mut self, store: &mut Store) {
        if self.carry > 0 {
            let line = std::mem::take(&mut self.buf);
            let off = self.base;
            self.base += line.len() as u64;
            self.carry = 0;
            feed_line(store, &line, off);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn publish_never_reports_rows_beyond_visible_segments() {
        use std::sync::atomic::AtomicBool;

        let live = LiveIndex::new();
        let stop = AtomicBool::new(false);
        std::thread::scope(|s| {
            s.spawn(|| {
                for total in 1..=2_000u64 {
                    let mut segs = Vec::new();
                    let mut made = 0u64;
                    while made < total {
                        let take = (total - made).min(7) as usize;
                        segs.push(Arc::new(Segment {
                            offs: vec![0; take],
                            ..Default::default()
                        }));
                        made += take as u64;
                    }
                    live.publish(segs, Arc::new(LiveMeta::default()));
                }
                stop.store(true, Ordering::SeqCst);
            });
            while !stop.load(Ordering::SeqCst) {
                let rows = live.rows();
                let visible: u64 = live
                    .snapshot()
                    .segments
                    .iter()
                    .map(|s| s.row_count() as u64)
                    .sum();
                assert!(rows <= visible, "rows {rows} > visible {visible}");
            }
        });
    }

    #[test]
    fn snapshot_carries_segments_and_meta_together() {
        let mut store = Store::new();
        let lines: [&[u8]; 4] = [
            b"11-14 12:00:01.123  1  2 E R: FATAL EXCEPTION: main",
            b"11-14 12:00:01.124  1  2 E R: Process: com.example.app, PID: 1",
            b"11-14 12:00:01.125  1  2 E R: java.lang.RuntimeException: boom",
            b"11-14 12:00:01.126  1  2 I R: tail",
        ];
        let mut off = 0u64;
        for line in lines {
            assert!(store.push_line(line, off));
            off += line.len() as u64 + 1;
        }
        store.finish_pending();
        store.freeze();
        let meta = store.live_meta();
        assert!(meta.tags.iter().any(|t| &**t == "R"), "快照应携带 tag 字典");
        assert_eq!(meta.exc_types.len(), 1, "快照应携带异常类型");
        assert_eq!(meta.crashes.len(), 1, "快照应携带已定稿崩溃");

        let live = LiveIndex::new();
        live.publish(store.frozen().to_vec(), Arc::clone(&meta));
        let snap = live.snapshot();
        assert_eq!(snap.segments.len(), 1);
        assert!(Arc::ptr_eq(&snap.meta, &meta), "段与字典随同一快照发布");
        assert_eq!(live.rows(), 4);
    }

    #[test]
    fn live_meta_rebuilds_only_when_dirty() {
        let mut store = Store::new();
        assert!(store.live_meta().tags.is_empty());
        store.push_line(b"11-14 12:00:01.123  1  2 I TagA: x", 0);
        let a = store.live_meta();
        assert_eq!(a.tags.len(), 1);
        let b = store.live_meta();
        assert!(Arc::ptr_eq(&a, &b), "无新增时复用同一快照");
        store.push_line(b"11-14 12:00:01.124  1  2 I TagB: y", 40);
        let c = store.live_meta();
        assert!(!Arc::ptr_eq(&a, &c), "新增 tag 后重建");
        assert_eq!(c.tags.len(), 2);
    }

    #[test]
    fn chunked_bom_stripped_on_first_line() {
        let mut data = vec![0xEF, 0xBB, 0xBF];
        data.extend_from_slice(b"11-14 12:00:01.123  1  2 I BOM: x\n");
        data.extend_from_slice(b"11-14 12:00:02.000  3  4 I BOM: y\n");

        let whole = crate::parse::parse_bytes(&data);
        let (chunked, segments) = parse_chunked(&data, 7, 5);
        assert_eq!(chunked, whole, "分块 ≡ 整份（含 BOM）");
        assert_eq!(chunked.row_count(), 2);
        assert_eq!(chunked.offs[0], 3, "首行剥离 BOM 后从字节 3 起");
        let rows: usize = segments.iter().map(|s| s.row_count()).sum();
        assert_eq!(rows, 2);
    }

    /// 按给定块长循环把数据喂给切行器，装载结束再收尾。
    fn feed_chunks(data: &[u8], sizes: &[usize]) -> (Payload, Vec<Arc<Segment>>) {
        let mut store = Store::new();
        let mut feeder = LineFeeder::new(Encoding::Utf8);
        let mut pos = 0usize;
        let mut i = 0usize;
        while pos < data.len() {
            let n = sizes[i % sizes.len()].max(1).min(data.len() - pos);
            feeder.reserve(n).copy_from_slice(&data[pos..pos + n]);
            feeder.commit(&mut store, n);
            pos += n;
            i += 1;
        }
        feeder.finish(&mut store);
        store.into_parts()
    }

    fn sample_lines(count: usize) -> Vec<u8> {
        let mut data = Vec::new();
        for i in 0..count {
            data.extend_from_slice(
                format!("11-14 12:00:{:02}.123  1  2 I T{}: line {i}\n", i % 60, i % 3).as_bytes(),
            );
        }
        data
    }

    #[test]
    fn stream_feeder_handles_line_split_across_chunks() {
        let data = sample_lines(25);
        let whole = crate::parse::parse_bytes(&data);
        for sizes in [&[7usize, 5][..], &[1], &[31, 2]] {
            let (payload, segments) = feed_chunks(&data, sizes);
            assert_eq!(payload, whole, "切行器 ≡ 整份（sizes={sizes:?}）");
            assert_eq!(payload.row_count(), 25);
            let rows: usize = segments.iter().map(|s| s.row_count()).sum();
            assert_eq!(rows, 25);
        }
    }

    #[test]
    fn stream_feeder_crlf_split_across_chunks() {
        let mut data = Vec::new();
        for i in 0..6 {
            data.extend_from_slice(
                format!("11-14 12:00:{:02}.123  1  2 I T: crlf {i}\r\n", i).as_bytes(),
            );
        }
        let whole = crate::parse::parse_bytes(&data);
        // 首块恰在第一个 `\r` 之后断开，`\n` 落在下一块
        let after_cr = data.iter().position(|b| *b == b'\r').unwrap() + 1;
        let (payload, _) = feed_chunks(&data, &[after_cr, 1, 2, 3]);
        assert_eq!(payload, whole, "`\\r` 与 `\\n` 分属两块时结果一致");
        let first_line_len = "11-14 12:00:00.123  1  2 I T: crlf 0".len() as i32;
        assert_eq!(payload.lens[0], first_line_len, "行尾 `\\r` 已剥");
    }

    #[test]
    fn stream_feeder_bom_only_first_line() {
        let mut data = vec![0xEF, 0xBB, 0xBF];
        data.extend_from_slice(b"11-14 12:00:01.123  1  2 I B: one\n");
        let second_start = data.len() as u64;
        // 第二行以 BOM 字节开头：不是文档首行，按内容保留
        data.extend_from_slice(&[0xEF, 0xBB, 0xBF]);
        data.extend_from_slice(b"11-14 12:00:02.000  3  4 I B: two\n");
        let whole = crate::parse::parse_bytes(&data);
        let (payload, _) = feed_chunks(&data, &[5, 3]);
        assert_eq!(payload, whole);
        assert_eq!(payload.offs[0], 3, "首行剥离 BOM");
        assert_eq!(payload.offs[1], second_start as i64, "非首行 BOM 不剥");
    }

    #[test]
    fn stream_feeder_bom_split_across_two_byte_chunks() {
        let mut data = vec![0xEF, 0xBB, 0xBF];
        data.extend_from_slice(b"11-14 12:00:01.123  1  2 I B: x\n");
        let whole = crate::parse::parse_bytes(&data);
        let (payload, _) = feed_chunks(&data, &[2]);
        assert_eq!(payload, whole);
        assert_eq!(payload.row_count(), 1);
        assert_eq!(payload.offs[0], 3, "BOM 跨两块仍整体剥离");
    }

    #[test]
    fn stream_feeder_trailing_line_without_newline() {
        let mut data = sample_lines(3);
        let full_len = data.len() as u64;
        data.extend_from_slice(b"11-14 12:00:09.999  5  6 I T: tail");
        let whole = crate::parse::parse_bytes(&data);
        let (payload, _) = feed_chunks(&data, &[4]);
        assert_eq!(payload, whole, "无换行结尾的末行不丢");
        assert_eq!(payload.row_count(), 4);
        let last = payload.row_count() - 1;
        assert_eq!(payload.offs[last], full_len as i64);
        assert_eq!(payload.lens[last] as usize, "11-14 12:00:09.999  5  6 I T: tail".len());
    }

    #[test]
    fn msg_text_out_of_range_is_empty() {
        assert_eq!(msg_text(b"Tag: msg", 0), "Tag: msg");
        assert_eq!(msg_text(b"Tag: msg", 5), "msg");
        assert_eq!(msg_text(b"Tag: msg", 8), "");
        assert_eq!(msg_text(b"Tag: msg", 9), "");
    }

    // ── 跳过行区间（physical-line-number design §2.1）──

    const BANNER: &[u8] = b"--------- beginning of main";
    const LOG_A: &[u8] = b"11-14 12:00:01.123  1  2 I T: a";
    const LOG_B: &[u8] = b"11-14 12:00:02.000  3  4 E T: b";

    /// 按物理行序喂入一组行（空串为空行），返回段装配器。
    fn push_lines(lines: &[&[u8]]) -> Store {
        let mut store = Store::new();
        let mut off = 0u64;
        for line in lines {
            store.push_line(line, off);
            off += line.len() as u64 + 1;
        }
        store
    }

    #[test]
    fn skipped_ranges_record_banner_and_blank() {
        // 首行横幅 + 第 3 行空行：两条记录分别落到物理行 1 与 3
        let store = push_lines(&[BANNER, LOG_A, b"", LOG_B]);
        assert_eq!(store.rows(), 2);
        assert_eq!(store.skipped_ranges(), &[(0, 0), (2, 2)]);
    }

    #[test]
    fn skipped_ranges_merge_contiguous() {
        let store = push_lines(&[LOG_A, BANNER, BANNER, b"", b"", LOG_B]);
        assert_eq!(store.rows(), 2);
        assert_eq!(store.skipped_ranges(), &[(1, 4)], "相邻跳过行合并为一段");
    }

    #[test]
    fn skipped_ranges_empty_when_dense() {
        let store = push_lines(&[LOG_A, LOG_B]);
        assert!(store.skipped_ranges().is_empty());
    }

    #[test]
    fn skipped_ranges_trailing_blank() {
        let store = push_lines(&[LOG_A, b"", b""]);
        assert_eq!(store.rows(), 1);
        assert_eq!(store.skipped_ranges(), &[(1, 2)], "尾部空行占号");
    }

    #[test]
    fn skipped_ranges_none_for_dense_log() {
        let payload = crate::parse::parse_bytes(sample_lines(5).as_slice());
        assert_eq!(payload.row_count(), 5);
        assert!(payload.skipped.is_empty());
    }

    #[test]
    fn skipped_ranges_empty_document() {
        let payload = crate::parse::parse_bytes(b"");
        assert_eq!(payload.row_count(), 0);
        assert!(payload.skipped.is_empty());
    }

    #[test]
    fn skipped_ranges_survive_chunked_load() {
        let mut data = Vec::new();
        data.extend_from_slice(BANNER);
        data.extend_from_slice(b"\n\n");
        data.extend_from_slice(sample_lines(4).as_slice());
        data.extend_from_slice(b"\n");
        let whole = crate::parse::parse_bytes(&data);
        assert_eq!(whole.skipped, vec![(0, 1), (6, 6)], "首行横幅与两个空行段均占号");
        for (first, steady) in [(7, 5), (64, 32)] {
            let (chunked, _) = parse_chunked(&data, first, steady);
            assert_eq!(chunked.skipped, whole.skipped, "分块装载的跳过行区间与整份一致");
        }
    }

    #[test]
    fn chunk_boundary_alignment() {
        let mut data = Vec::new();
        for i in 0..40 {
            let line = format!(
                "11-14 12:00:{:02}.123  1  2 I T{}: line {i}\n",
                i % 60,
                i % 3
            );
            data.extend_from_slice(line.as_bytes());
        }
        // 崩溃块紧贴末尾，分块后会落在首块 / 稳态块边界附近
        data.extend_from_slice(
            b"11-14 12:00:50.000  100  200 E R: FATAL EXCEPTION: main\n\
11-14 12:00:50.001  100  200 E R: Process: com.example.app, PID: 100\n\
11-14 12:00:50.002  100  200 E R: java.lang.RuntimeException: boom\n",
        );

        let whole = crate::parse::parse_bytes(&data);
        for (first, steady) in [(7, 5), (64, 32), (1000, 17)] {
            let (chunked, segments) = parse_chunked(&data, first, steady);
            assert_eq!(
                chunked, whole,
                "分块 ≡ 整份（first={first}, steady={steady}）"
            );
            let mut expect_start = 0;
            for s in &segments {
                assert_eq!(s.start_row, expect_start, "段起始行连续");
                expect_start += s.row_count();
            }
            assert_eq!(expect_start, whole.row_count(), "段覆盖全部行");
        }
    }

    // GBK 字面量：「标签」= B1 EA C7 A9，「中文」= D6 D0 CE C4。
    const GBK_LINE: &[u8] = b"11-14 12:00:01.123  1  2 I \xb1\xea\xc7\xa9: \xd6\xd0\xce\xc4";

    #[test]
    fn gbk_tag_decoded_to_utf8() {
        let mut store = Store::with_encoding(Encoding::Gbk);
        assert!(store.push_line(GBK_LINE, 0));
        let payload = store.into_payload();
        assert_eq!(payload.tags, vec!["标签".to_string()], "tag 字典为归一 UTF-8");
        assert_eq!(
            payload.lens[0], GBK_LINE.len() as i32,
            "lens 记文件字节长度"
        );
    }

    #[test]
    fn gbk_moff_points_to_message_in_normalized_text() {
        let mut store = Store::with_encoding(Encoding::Gbk);
        assert!(store.push_line(GBK_LINE, 0));
        let payload = store.into_payload();
        let normalized = Encoding::Gbk.decode(GBK_LINE);
        let expect = normalized.find("中文").unwrap();
        assert_eq!(payload.moff[0] as usize, expect, "moff 在归一文本坐标系");
        assert!(payload.moff[0] as usize > GBK_LINE.len() - 4);
    }

    #[test]
    fn gbk_crash_scan_uses_normalized_text() {
        let lines: [&[u8]; 4] = [
            b"11-14 12:00:01.123  1  2 E \xb1\xea\xc7\xa9: FATAL EXCEPTION: main",
            b"11-14 12:00:01.124  1  2 E \xb1\xea\xc7\xa9: Process: com.example.app, PID: 869",
            b"11-14 12:00:01.125  1  2 E \xb1\xea\xc7\xa9: java.lang.RuntimeException: \xd6\xd0\xce\xc4",
            b"11-14 12:00:01.126  1  2 E \xb1\xea\xc7\xa9: next",
        ];
        let mut store = Store::with_encoding(Encoding::Gbk);
        let mut off = 0u64;
        for line in lines {
            assert!(store.push_line(line, off));
            off += line.len() as u64 + 1;
        }
        let payload = store.into_payload();
        assert_eq!(payload.crashes.len(), 1, "归一文本上命中崩溃头");
        assert_eq!(payload.crashes[0].kind, crash::KIND_JAVA);
        assert_eq!(payload.exc_types[0], "java.lang.RuntimeException");
        assert_eq!(payload.pkgs[0], "com.example.app");
    }

    fn push_all(lines: &[&[u8]]) -> Payload {
        let mut store = Store::new();
        let mut off = 0u64;
        for line in lines {
            assert!(store.push_line(line, off));
            off += line.len() as u64 + 1;
        }
        store.into_payload()
    }

    #[test]
    fn tombstone_block_yields_single_crash() {
        let payload = push_all(&[
            b"11-14 12:00:01.100  1  2 F DEBUG: *** *** *** *** *** *** *** *** *** *** *** *** *** *** *** ***",
            b"11-14 12:00:01.101  1  2 F DEBUG: Build fingerprint: 'x'",
            b"11-14 12:00:01.102  1  2 F DEBUG: signal 6 (SIGABRT), code -6",
            b"11-14 12:00:01.103  1  2 F DEBUG: tail",
        ]);
        assert_eq!(payload.crashes.len(), 1, "Tombstone 块只产出一条摘要");
        assert_eq!(payload.crashes[0].row, 0);
        assert_eq!(payload.crashes[0].kind, crash::KIND_TOMBSTONE);
        assert_eq!(
            payload.exc_types[payload.crashes[0].exc_id as usize],
            "SIGABRT"
        );
    }

    #[test]
    fn tombstone_signal_at_last_lookahead_suppressed() {
        let payload = push_all(&[
            b"11-14 12:00:01.100  1  2 F DEBUG: *** *** *** *** *** *** *** *** *** *** *** *** *** *** *** ***",
            b"11-14 12:00:01.101  1  2 F DEBUG: Build fingerprint: 'x'",
            b"11-14 12:00:01.102  1  2 F DEBUG: Revision: '0'",
            b"11-14 12:00:01.103  1  2 F DEBUG: SIGNAL 6 (SIGABRT), code -6",
            b"11-14 12:00:01.104  1  2 F DEBUG: tail",
        ]);
        assert_eq!(payload.crashes.len(), 1, "第 3 行前瞻的 signal 也不得单独成条");
        assert_eq!(payload.crashes[0].row, 0);
        assert_eq!(payload.crashes[0].kind, crash::KIND_TOMBSTONE);
    }

    #[test]
    fn signal_beyond_tombstone_window_stays_native() {
        let payload = push_all(&[
            b"11-14 12:00:01.100  1  2 F DEBUG: *** *** *** *** *** *** *** *** *** *** *** *** *** *** *** ***",
            b"11-14 12:00:01.101  1  2 F DEBUG: a",
            b"11-14 12:00:01.102  1  2 F DEBUG: b",
            b"11-14 12:00:01.103  1  2 F DEBUG: c",
            b"11-14 12:00:01.104  1  2 F DEBUG: signal 11 (SIGSEGV), code 1",
            b"11-14 12:00:01.105  1  2 F DEBUG: tail",
        ]);
        assert_eq!(payload.crashes.len(), 1, "窗口外 signal 按独立 Native 处理");
        assert_eq!(payload.crashes[0].row, 4);
        assert_eq!(payload.crashes[0].kind, crash::KIND_NATIVE);
        assert_eq!(
            payload.exc_types[payload.crashes[0].exc_id as usize],
            "SIGSEGV"
        );
    }

    #[test]
    fn payload_dlt_meta_only_for_dlt() {
        // 非 DLT：不产 dlt 子结构
        let plain = push_all(&[b"11-14 12:00:01.123  1  2 I Tag: hello"]);
        assert!(plain.dlt.is_none());
        // DLT：八字段回填且与字典 id 对齐
        let dlt = push_all(&[
            b"2026-10-13 08:00:00.000000 [MGUL] [7] [77] [1] [MON] [CPUS] [log] [error] body",
            b"2026-10-13 08:00:01.000000 [MGUL] [-] [78] [0] [-] [-] [-] [-] raw",
        ]);
        let meta = dlt.dlt.expect("DLT 源应带 dlt 元数据");
        assert_eq!(meta.ecu_ids.len(), 2);
        assert_eq!(meta.ecus[meta.ecu_ids[0] as usize], "MGUL");
        assert_eq!(meta.ecus[meta.ecu_ids[1] as usize], "MGUL");
        assert_eq!(meta.types[meta.type_ids[0] as usize], "log");
        assert_eq!(meta.subtypes[meta.subtype_ids[0] as usize], "error");
        assert_eq!(meta.apids[meta.apid_ids[0] as usize], "MON");
        assert_eq!(meta.apid_ids[1], -1, "第二行 APID 缺失为 -1");
        assert_eq!(meta.sessions, vec![7, 0]);
        assert_eq!(meta.has_session, vec![true, false]);
        assert_eq!(meta.mcnts, vec![77, 78]);
        assert_eq!(meta.noars, vec![1, 0]);
    }

    #[test]
    fn payload_dlt_timestamp_columns() {
        let dlt = push_all(&[
            b"2026-10-13 08:00:00.000000 [MGUL] [7] [77] [1] [MON] [CPUS] [log] [error] body",
            b"2026-10-13 08:00:01.250000 [MGUL] [-] [78] [0] [-] [-] [-] [-] raw",
        ]);
        let meta = dlt.dlt.expect("DLT 源应带时间戳列");
        let secs = crate::source::days_from_civil(2026, 10, 13) * 86_400 + 8 * 3600;
        assert_eq!(meta.ts_secs, vec![secs as u64, secs as u64 + 1]);
        assert_eq!(meta.ts_micros, vec![0, 250_000]);
    }

    #[test]
    fn payload_dlt_absent_for_logcat() {
        let plain = push_all(&[b"11-14 12:00:01.123  1  2 I Tag: hello"]);
        assert!(plain.dlt.is_none(), "非 DLT 源不产生时间戳列");
    }

    // UTF-16 字节字面量（不经编码器生成，避免同库自证）。
    const UTF16_LE_BOM: [u8; 2] = [0xFF, 0xFE];
    const UTF16_BE_BOM: [u8; 2] = [0xFE, 0xFF];
    // "aa\nbb\n"：LE 为 61 00 61 00 0A 00 62 00 62 00 0A 00。
    const UTF16_LE_LINES: &[u8] = &[0x61, 0x00, 0x61, 0x00, 0x0A, 0x00, 0x62, 0x00, 0x62, 0x00, 0x0A, 0x00];
    // "aa\nbb\n"：BE 为 00 61 00 61 00 0A 00 62 00 62 00 0A。
    const UTF16_BE_LINES: &[u8] = &[0x00, 0x61, 0x00, 0x61, 0x00, 0x0A, 0x00, 0x62, 0x00, 0x62, 0x00, 0x0A];

    fn feed_utf16(data: &[u8], encoding: Encoding, sizes: &[usize]) -> (Payload, Vec<Arc<Segment>>) {
        let mut store = Store::with_encoding(encoding);
        let mut feeder = LineFeeder::new(encoding);
        let mut pos = 0usize;
        let mut i = 0usize;
        while pos < data.len() {
            let n = sizes[i % sizes.len()].max(1).min(data.len() - pos);
            feeder.reserve(n).copy_from_slice(&data[pos..pos + n]);
            feeder.commit(&mut store, n);
            pos += n;
            i += 1;
        }
        feeder.finish(&mut store);
        store.into_parts()
    }

    fn line_texts(payload: &Payload, data: &[u8], encoding: Encoding) -> Vec<String> {
        (0..payload.offs.len())
            .map(|i| {
                let off = payload.offs[i] as usize;
                let len = payload.lens[i] as usize;
                encoding.decode(&data[off..off + len]).into_owned()
            })
            .collect()
    }

    #[test]
    fn utf16le_line_split_keeps_code_units() {
        let mut data = UTF16_LE_BOM.to_vec();
        data.extend_from_slice(UTF16_LE_LINES);
        for sizes in [&[1usize][..], &[2, 3, 5][..], &[64][..]] {
            let (payload, _) = feed_utf16(&data, Encoding::Utf16Le, sizes);
            assert_eq!(line_texts(&payload, &data, Encoding::Utf16Le), vec!["aa", "bb"]);
        }
    }

    #[test]
    fn utf16be_line_split_keeps_code_units() {
        let mut data = UTF16_BE_BOM.to_vec();
        data.extend_from_slice(UTF16_BE_LINES);
        for sizes in [&[1usize][..], &[2, 3, 5][..], &[64][..]] {
            let (payload, _) = feed_utf16(&data, Encoding::Utf16Be, sizes);
            assert_eq!(line_texts(&payload, &data, Encoding::Utf16Be), vec!["aa", "bb"]);
        }
    }

    #[test]
    fn utf16_crlf_stripped_per_encoding() {
        let le = [
            UTF16_LE_BOM.as_slice(),
            &[0x61, 0x00, 0x61, 0x00, 0x0D, 0x00, 0x0A, 0x00, 0x62, 0x00, 0x62, 0x00, 0x0D, 0x00, 0x0A, 0x00],
        ]
        .concat();
        let (payload, _) = feed_utf16(&le, Encoding::Utf16Le, &[3]);
        assert_eq!(line_texts(&payload, &le, Encoding::Utf16Le), vec!["aa", "bb"]);
        assert!(line_texts(&payload, &le, Encoding::Utf16Le).iter().all(|t| !t.contains('\r')));

        let be = [
            UTF16_BE_BOM.as_slice(),
            &[0x00, 0x61, 0x00, 0x61, 0x00, 0x0D, 0x00, 0x0A, 0x00, 0x62, 0x00, 0x62, 0x00, 0x0D, 0x00, 0x0A],
        ]
        .concat();
        let (payload, _) = feed_utf16(&be, Encoding::Utf16Be, &[3]);
        assert_eq!(line_texts(&payload, &be, Encoding::Utf16Be), vec!["aa", "bb"]);
        assert!(line_texts(&payload, &be, Encoding::Utf16Be).iter().all(|t| !t.contains('\r')));
    }

    #[test]
    fn utf16_bom_stripped_offset_shift() {
        let mut data = UTF16_LE_BOM.to_vec();
        data.extend_from_slice(UTF16_LE_LINES);
        let (payload, _) = feed_utf16(&data, Encoding::Utf16Le, &[3]);
        assert_eq!(payload.offs[0], 2, "首行剥离 BOM 后从字节 2 起");
        assert_eq!(payload.lens[0], 4, "lens 不含 BOM 与换行");
        assert_eq!(line_texts(&payload, &data, Encoding::Utf16Le)[0], "aa");
    }

    #[test]
    fn utf16_inner_bom_preserved() {
        // 第二行行首是合法 U+FEFF（LE: FF FE），只有文档首行才剥 BOM。
        let data = [
            UTF16_LE_BOM.as_slice(),
            &[0x61, 0x00, 0x0A, 0x00],
            &[0xFF, 0xFE, 0x62, 0x00, 0x0A, 0x00],
        ]
        .concat();
        let (payload, _) = feed_utf16(&data, Encoding::Utf16Le, &[3]);
        assert_eq!(line_texts(&payload, &data, Encoding::Utf16Le), vec!["a", "\u{FEFF}b"]);
    }

    #[test]
    fn utf16_odd_tail_replaced() {
        let mut data = UTF16_LE_BOM.to_vec();
        data.extend_from_slice(&[0x61, 0x00, 0x62, 0x00, 0x41]);
        let (payload, _) = feed_utf16(&data, Encoding::Utf16Le, &[3]);
        assert_eq!(line_texts(&payload, &data, Encoding::Utf16Le), vec!["ab\u{FFFD}"]);
    }

    #[test]
    fn stream_load_utf16_matches_whole_across_chunk_sizes() {
        let mut data = UTF16_LE_BOM.to_vec();
        data.extend_from_slice(UTF16_LE_LINES);
        let (whole, _) = feed_utf16(&data, Encoding::Utf16Le, &[data.len()]);
        for sizes in [&[1usize][..], &[2, 3, 5][..], &[7, 4][..]] {
            let (chunked, _) = feed_utf16(&data, Encoding::Utf16Le, sizes);
            assert_eq!(chunked, whole, "UTF-16 分块 ≡ 整份（sizes={sizes:?}）");
        }
    }
}
