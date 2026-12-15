//! DLT 记录解码器（design D1 / D10 / D11 / D16）。
//!
//! 解码器只吃 `.dlt` 二进制流：流式块推进、记录边界由标准头 `len`（BE，不含存储头）
//! 确定，长度不可信或层序校验失败时从下一个存储头魔数重新对齐（D11），并如实累计
//! 损坏 / 超长跳过计数（design D7 的两码）。产出规范文本行（design §规范文本形态）。

use crate::format::dlt::ctxt::CtxtState;
use crate::format::DLT_MAGIC;

/// 单条记录长度上限（design D16，编译期常量 1 MiB，不进配置快照）。
/// v1 标准头 `len` 为 u16，物理上限约 64 KiB + 头部，该上限实际不可达——
/// 保留为格式演进防御位（`DLT_TRUNCATED`），上限判定逻辑以单测直测。
pub const MAX_RECORD_BYTES: usize = 1024 * 1024;

const STORAGE_HEADER_BYTES: usize = 16;
const STD_HEADER_BYTES: usize = 4;
const UEH_BYTES: usize = 10;

/// 警告码线格式（与 `descriptor::WARNING_CODES` 对齐，测试断言用）。
pub const WIRE_DLT_RECORD_SKIPPED: &str = "DLT_RECORD_SKIPPED";
pub const WIRE_DLT_TRUNCATED: &str = "DLT_TRUNCATED";

/// 细分原因码线格式（design D3 十一码清单，只追加；聚合归属见 `FailReason::aggregate`）。
pub const WIRE_DLT_SKIP_MAGIC: &str = "DLT_SKIP_MAGIC";
pub const WIRE_DLT_SKIP_LEN_MIN: &str = "DLT_SKIP_LEN_MIN";
pub const WIRE_DLT_SKIP_LEN_MAX: &str = "DLT_SKIP_LEN_MAX";
pub const WIRE_DLT_SKIP_EOF_RESIDUE: &str = "DLT_SKIP_EOF_RESIDUE";
pub const WIRE_DLT_SKIP_LAYER: &str = "DLT_SKIP_LAYER";
pub const WIRE_DLT_SKIP_CONTROL_LEN: &str = "DLT_SKIP_CONTROL_LEN";
pub const WIRE_DLT_SKIP_NONVERBOSE_LEN: &str = "DLT_SKIP_NONVERBOSE_LEN";
pub const WIRE_DLT_SKIP_PARAM_TYPE: &str = "DLT_SKIP_PARAM_TYPE";
pub const WIRE_DLT_SKIP_PARAM_TYLE: &str = "DLT_SKIP_PARAM_TYLE";
pub const WIRE_DLT_SKIP_PARAM_SHORT: &str = "DLT_SKIP_PARAM_SHORT";
pub const WIRE_DLT_SKIP_PARAM_NOAR: &str = "DLT_SKIP_PARAM_NOAR";

/// 细分失败原因（诊断事件用；聚合口径两码是其下钻而非替代）。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum FailReason {
    Magic,
    LenMin,
    LenMax,
    EofResidue,
    Layer,
    ControlLen,
    NonVerboseLen,
    ParamType,
    ParamTyle,
    ParamShort,
    ParamNoar,
}

impl FailReason {
    pub const COUNT: usize = 11;

    pub const ALL: [FailReason; FailReason::COUNT] = [
        FailReason::Magic,
        FailReason::LenMin,
        FailReason::LenMax,
        FailReason::EofResidue,
        FailReason::Layer,
        FailReason::ControlLen,
        FailReason::NonVerboseLen,
        FailReason::ParamType,
        FailReason::ParamTyle,
        FailReason::ParamShort,
        FailReason::ParamNoar,
    ];

    /// 线格式码。
    pub fn wire(self) -> &'static str {
        match self {
            FailReason::Magic => WIRE_DLT_SKIP_MAGIC,
            FailReason::LenMin => WIRE_DLT_SKIP_LEN_MIN,
            FailReason::LenMax => WIRE_DLT_SKIP_LEN_MAX,
            FailReason::EofResidue => WIRE_DLT_SKIP_EOF_RESIDUE,
            FailReason::Layer => WIRE_DLT_SKIP_LAYER,
            FailReason::ControlLen => WIRE_DLT_SKIP_CONTROL_LEN,
            FailReason::NonVerboseLen => WIRE_DLT_SKIP_NONVERBOSE_LEN,
            FailReason::ParamType => WIRE_DLT_SKIP_PARAM_TYPE,
            FailReason::ParamTyle => WIRE_DLT_SKIP_PARAM_TYLE,
            FailReason::ParamShort => WIRE_DLT_SKIP_PARAM_SHORT,
            FailReason::ParamNoar => WIRE_DLT_SKIP_PARAM_NOAR,
        }
    }

    /// 聚合归属：超长类归 truncated，其余归 corrupt。
    pub fn aggregate(self) -> Skip {
        if self == FailReason::LenMax {
            Skip::Truncated
        } else {
            Skip::Corrupt
        }
    }
}

/// 单条诊断事件（spec「诊断事件内容与隐私分档」）。
#[derive(Clone, Debug)]
pub struct SkipEvent {
    pub offset: u64,
    pub reason: FailReason,
    pub declared_len: Option<usize>,
    pub htyp: Option<u8>,
    pub ecu: Option<String>,
    pub mcnt: Option<u8>,
    pub header_hex: String,
    pub payload_hex: Option<String>,
}

/// 事件 → 单行 JSON（事件段行格式，design D6）。
fn event_json(ev: &SkipEvent) -> String {
    let mut obj = serde_json::Map::new();
    obj.insert("offset".into(), serde_json::json!(ev.offset));
    obj.insert("reason".into(), serde_json::json!(ev.reason.wire()));
    if let Some(v) = ev.declared_len {
        obj.insert("declaredLen".into(), serde_json::json!(v));
    }
    if let Some(v) = ev.htyp {
        obj.insert("htyp".into(), serde_json::json!(v));
    }
    if let Some(v) = &ev.ecu {
        obj.insert("ecu".into(), serde_json::json!(v));
    }
    if let Some(v) = ev.mcnt {
        obj.insert("mcnt".into(), serde_json::json!(v));
    }
    obj.insert("header".into(), serde_json::json!(ev.header_hex));
    if let Some(v) = &ev.payload_hex {
        obj.insert("payload".into(), serde_json::json!(v));
    }
    serde_json::Value::Object(obj).to_string()
}

/// 事件细节限额（design D6，编译期常量不进配置）：限额内记全量细节，
/// 超限仅按细分原因码累加分桶计数。
pub const DETAIL_LIMIT: usize = 100;

/// 诊断记录器（调用方持有，feed/finish 传入）。分桶累加恒进行（警告细分码来源），
/// 细节 JSON 行仅前 `DETAIL_LIMIT` 条——超限后单跳成本为分桶更新，有界。
pub struct DiagRecorder {
    snap_len: usize,
    details: Vec<String>,
    counts: [u64; FailReason::COUNT],
    firsts: [u64; FailReason::COUNT],
}

impl DiagRecorder {
    pub fn new(snap_len: usize) -> Self {
        Self {
            snap_len,
            details: Vec::new(),
            counts: [0; FailReason::COUNT],
            firsts: [0; FailReason::COUNT],
        }
    }

    /// payload 快照长度（打开选项 `dltPayloadSnapshot`，0 = 关）。
    pub fn snap_len(&self) -> usize {
        self.snap_len
    }

    /// 细节所需 payload 快照长度：限流内 `Some(snap_len)`，超限 `None`
    /// （跳过快照构建成本，分桶照常累加）。
    pub fn snap_detail(&self) -> Option<usize> {
        if self.wants_detail() {
            Some(self.snap_len)
        } else {
            None
        }
    }

    pub fn wants_detail(&self) -> bool {
        self.details.len() < DETAIL_LIMIT
    }

    pub fn push_detail(&mut self, line: String) {
        if self.details.len() < DETAIL_LIMIT {
            self.details.push(line);
        }
    }

    /// 分桶累加：计数 + 首次偏移。
    pub fn record(&mut self, offset: u64, reason: FailReason) {
        let i = reason as usize;
        if self.counts[i] == 0 {
            self.firsts[i] = offset;
        }
        self.counts[i] += 1;
    }

    /// 某细分原因的分桶：(计数, 首次偏移)。
    pub fn bucket(&self, reason: FailReason) -> (u64, u64) {
        let i = reason as usize;
        (self.counts[i], self.firsts[i])
    }

    /// 细节行（≤ DETAIL_LIMIT 条）。
    pub fn details(&self) -> &[String] {
        &self.details
    }

    /// 全部跳过总数（各分桶计数之和，用于一致性断言）。
    pub fn total_skips(&self) -> u64 {
        self.counts.iter().sum()
    }
}

/// 跳过计数：损坏跳过（含 resync）与超长跳过。
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct DecodeStats {
    pub corrupt_skips: u64,
    pub truncated_skips: u64,
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum Skip {
    Corrupt,
    Truncated,
}

/// 流式 DLT 解码器：`feed` 推进块、`finish` 收尾，完整行文本经 `out` 产出。
/// 内部跟踪缓冲首字节的源内绝对偏移（解码对象恒从 0 起：直读文件本体、
/// 暂存副本或解压流），失败事件偏移锚定解码对象（design D4）。
pub struct DltDecoder {
    buf: Vec<u8>,
    stats: DecodeStats,
    base: u64,
    /// 上下文注册长短名缓存（dlt-ctxt-longname-cache，design D2–D5）。
    ctxt: CtxtState,
    /// 与 `out` 行序一一对应的相对时间戳旁路：WTMS 置位为 `Some(计数)`，否则 `None`。
    pending_tms: Vec<Option<u32>>,
}

impl DltDecoder {
    pub fn new() -> Self {
        Self {
            buf: Vec::new(),
            stats: DecodeStats::default(),
            base: 0,
            ctxt: CtxtState::new(),
            pending_tms: Vec::new(),
        }
    }

    /// 绑定宿主缓存目录并加载持久长短名映射（design D4：打开源时由调用方接线）。
    pub fn set_cache_dir(&mut self, dir: &std::path::Path) {
        self.ctxt.set_cache_dir(dir);
    }

    /// 合并写回持久长短名映射（design D5：仅解码阶段成功完成时调用；取消 / 失败
    /// MUST NOT 调用）。写失败静默忽略（缓存非解码产物，MUST NOT 影响解码结果）。
    pub fn persist_ctxt_cache(&self) {
        let _ = self.ctxt.persist();
    }

    /// 本次待写回条目数（测试断言用）。
    pub fn ctxt_pending_len(&self) -> usize {
        self.ctxt.pending_len()
    }

    pub fn feed(&mut self, chunk: &[u8], out: &mut Vec<String>, diag: &mut DiagRecorder) {
        self.buf.extend_from_slice(chunk);
        self.drain_records(out, diag, false);
    }

    /// EOF 收尾：残余不足一条完整记录按损坏计数，清空缓冲。
    pub fn finish(&mut self, out: &mut Vec<String>, diag: &mut DiagRecorder) {
        self.drain_records(out, diag, true);
        if !self.buf.is_empty() {
            self.skip(diag, FailReason::EofResidue, stream_event(self.base, FailReason::EofResidue, &self.buf));
            self.buf.clear();
        }
    }

    pub fn stats(&self) -> DecodeStats {
        self.stats
    }

    /// 取走并清空相对时间戳旁路（与已产出行序一一对应；调用方不取则丢弃）。
    pub fn take_tms(&mut self) -> Vec<Option<u32>> {
        std::mem::take(&mut self.pending_tms)
    }

    /// 聚合计数 + 分桶累加（事件细节在 wants_detail 时由调用点构造推送）。
    fn skip(&mut self, diag: &mut DiagRecorder, reason: FailReason, ev: SkipEvent) {
        diag.record(ev.offset, reason);
        if diag.wants_detail() {
            diag.push_detail(event_json(&ev));
        }
        match reason.aggregate() {
            Skip::Corrupt => self.stats.corrupt_skips += 1,
            Skip::Truncated => self.stats.truncated_skips += 1,
        }
    }

    /// 缓冲头部推进 n 字节并维护绝对偏移。
    fn advance(&mut self, n: usize) {
        self.buf.drain(..n);
        self.base += n as u64;
    }

    fn drain_records(&mut self, out: &mut Vec<String>, diag: &mut DiagRecorder, eof: bool) {
        loop {
            // 魔数不足 4 字节：等待更多数据；EOF 时残余按损坏计
            if self.buf.len() < DLT_MAGIC.len() {
                return;
            }
            if self.buf[..DLT_MAGIC.len()] != DLT_MAGIC {
                self.skip(diag, FailReason::Magic, stream_event(self.base, FailReason::Magic, &self.buf));
                self.resync();
                continue;
            }
            if self.buf.len() < STORAGE_HEADER_BYTES + STD_HEADER_BYTES {
                // len 字段在 buf[18..20]，不足即等待更多数据
                if eof && !self.buf.is_empty() {
                    self.skip(diag, FailReason::EofResidue, stream_event(self.base, FailReason::EofResidue, &self.buf));
                    self.advance(self.buf.len());
                }
                return;
            }
            let len = ((self.buf[18] as usize) << 8) | self.buf[19] as usize;
            if len < STD_HEADER_BYTES {
                self.skip(diag, FailReason::LenMin, stream_event(self.base, FailReason::LenMin, &self.buf));
                self.resync();
                continue;
            }
            if len > MAX_RECORD_BYTES {
                self.skip(diag, FailReason::LenMax, stream_event(self.base, FailReason::LenMax, &self.buf));
                self.resync();
                continue;
            }
            let need = STORAGE_HEADER_BYTES + len;
            if self.buf.len() < need {
                if eof {
                    self.skip(diag, FailReason::EofResidue, stream_event(self.base, FailReason::EofResidue, &self.buf));
                    self.advance(self.buf.len());
                }
                return;
            }
            match decode_record(&self.buf[..need], diag.snap_detail(), &mut self.ctxt) {
                Ok((line, tm)) => {
                    self.advance(need);
                    out.push(line);
                    self.pending_tms.push(tm);
                }
                Err(fail) => {
                    let ev = SkipEvent {
                        offset: self.base,
                        reason: fail.reason,
                        declared_len: fail.declared_len,
                        htyp: fail.htyp,
                        ecu: fail.ecu,
                        mcnt: fail.mcnt,
                        header_hex: hex_string(&self.buf[..need.min(STORAGE_HEADER_BYTES + STD_HEADER_BYTES)]),
                        payload_hex: fail.payload_hex,
                    };
                    self.skip(diag, fail.reason, ev);
                    self.resync();
                }
            }
        }
    }

    /// 从当前记录起点之后扫描下一个存储头魔数重新对齐（D11：伪魔数按命中处理）。
    /// 未命中时保留末尾 3 字节防魔数跨块，其余丢弃；EOF 时全部丢弃。
    fn resync(&mut self) {
        match find_magic(&self.buf[DLT_MAGIC.len()..]) {
            Some(rel) => {
                self.advance(DLT_MAGIC.len() + rel);
            }
            None => {
                let keep = if self.buf.len() > DLT_MAGIC.len() - 1 {
                    DLT_MAGIC.len() - 1
                } else {
                    self.buf.len()
                };
                let drop_to = self.buf.len() - keep;
                self.advance(drop_to);
                if self.buf.len() < DLT_MAGIC.len() {
                    let n = self.buf.len();
                    self.buf.clear();
                    self.base += n as u64;
                }
            }
        }
    }
}

/// 流层失败事件：头部快照取可得前 20 字节，结构字段在相应字节完整时读取。
fn stream_event(offset: u64, reason: FailReason, buf: &[u8]) -> SkipEvent {
    let head_len = buf.len().min(STORAGE_HEADER_BYTES + STD_HEADER_BYTES);
    SkipEvent {
        offset,
        reason,
        declared_len: if buf.len() >= 20 {
            Some(((buf[18] as usize) << 8) | buf[19] as usize)
        } else {
            None
        },
        htyp: if buf.len() >= 17 { Some(buf[16]) } else { None },
        ecu: if buf.len() >= 16 {
            Some(trim_name(&buf[12..16]))
        } else {
            None
        },
        mcnt: if buf.len() >= 18 { Some(buf[17]) } else { None },
        header_hex: hex_string(&buf[..head_len]),
        payload_hex: None,
    }
}

fn find_magic(buf: &[u8]) -> Option<usize> {
    if buf.len() < DLT_MAGIC.len() {
        return None;
    }
    (0..=buf.len() - DLT_MAGIC.len())
        .find(|&i| &buf[i..i + DLT_MAGIC.len()] == DLT_MAGIC)
}

// ── 记录解析 ──

/// 记录级失败：细分原因 + 可得头部结构字段 + payload 快照（仅限流内细节需要时构建）。
struct RecFail {
    reason: FailReason,
    declared_len: Option<usize>,
    htyp: Option<u8>,
    ecu: Option<String>,
    mcnt: Option<u8>,
    payload_hex: Option<String>,
}

/// payload 快照：从 `start` 起按 min(快照长度, payload 可得字节) 截取（spec 隐私分档）。
fn payload_snapshot(rec: &[u8], start: usize, snap: Option<usize>) -> Option<String> {
    let n = snap?;
    if n == 0 || start >= rec.len() {
        return None;
    }
    Some(hex_string(&rec[start..rec.len().min(start + n)]))
}

/// 解析一条完整记录（存储头 + 标准头 + extra + UEH + payload）为规范文本行。
/// 成功时随行返回相对时间戳：WTMS 置位取标准头扩展 tm 计数（大端，0.1ms 单位），
/// 未置位为 `None`（MUST NOT 以存储头时间替代，design D2/D3）。
/// 层序校验失败返回细分原因（调用方按损坏 resync）；`ctxt` 为上下文注册长短名
/// 缓存（注册识别在此产行时点进行，design D1/D2/D3/D7）。
fn decode_record(rec: &[u8], snap: Option<usize>, ctxt: &mut CtxtState) -> Result<(String, Option<u32>), RecFail> {
    if rec.len() < STORAGE_HEADER_BYTES + STD_HEADER_BYTES {
        return Err(RecFail {
            reason: FailReason::Layer,
            declared_len: None,
            htyp: None,
            ecu: None,
            mcnt: None,
            payload_hex: None,
        });
    }
    let len = ((rec[18] as usize) << 8) | rec[19] as usize;
    if rec.len() != STORAGE_HEADER_BYTES + len {
        return Err(RecFail {
            reason: FailReason::Layer,
            declared_len: Some(len),
            htyp: Some(rec[16]),
            ecu: Some(trim_name(&rec[12..16])),
            mcnt: Some(rec[17]),
            payload_hex: None,
        });
    }
    let htyp = rec[16];
    // 版本位（bit5-7）不参与校验：任何版本值一律按 v1 标准头布局解析
    // （对齐官方 dlt-viewer 索引口径——未知版本默认 lengthOffset=2 继续）。
    let msbf = htyp & 0x02 != 0;
    let seconds = u32::from_le_bytes([rec[4], rec[5], rec[6], rec[7]]);
    let micros = i32::from_le_bytes([rec[8], rec[9], rec[10], rec[11]]);
    let ecu_storage = trim_name(&rec[12..16]);
    let mcnt = rec[17];

    let extra_start = STORAGE_HEADER_BYTES + STD_HEADER_BYTES;
    let pos = extra_start + extra_bytes(htyp);
    let has_ueh = htyp & 0x01 != 0;
    let ueh_end = pos + if has_ueh { UEH_BYTES } else { 0 };
    if ueh_end > rec.len() {
        return Err(RecFail {
            reason: FailReason::Layer,
            declared_len: Some(len),
            htyp: Some(htyp),
            ecu: Some(ecu_storage.clone()),
            mcnt: Some(mcnt),
            payload_hex: None,
        });
    }
    // ECU 现值（design D2）：扩展头含 WEID（htyp bit2）且取值非空且可打印时取 WEID，
    // 为空、含不可打印字符或未置 WEID 位时取存储头；诊断事件的 ecu 字段仍取存储头（design D6）。
    let ecu = if htyp & 0x04 != 0 {
        let weid = rec
            .get(extra_start..extra_start + 4)
            .map(trim_name)
            .unwrap_or_default();
        if weid.is_empty() || !weid.chars().all(|c| c.is_ascii_graphic()) {
            ecu_storage.clone()
        } else {
            weid
        }
    } else {
        ecu_storage.clone()
    };
    // Session（SEID）取 WSID extra：WEID 存在时后移 4 字节；extra 字段为大端。
    let session = if htyp & 0x08 != 0 {
        let off = extra_start + if htyp & 0x04 != 0 { 4 } else { 0 };
        Some(u32::from_be_bytes([
            rec[off],
            rec[off + 1],
            rec[off + 2],
            rec[off + 3],
        ]))
    } else {
        None
    };
    let payload = &rec[ueh_end..];

    let (verb, mstp, mtin, noar, apid, ctid) = if has_ueh {
        let msin = rec[pos];
        let noar = rec[pos + 1];
        let apid = trim_name(&rec[pos + 2..pos + 6]);
        let ctid = trim_name(&rec[pos + 6..pos + 10]);
        (
            msin & 0x01 != 0,
            (msin >> 1) & 0x07,
            (msin >> 4) & 0x0F,
            noar,
            apid,
            ctid,
        )
    } else {
        (false, 0u8, 0u8, 0u8, String::new(), String::new())
    };

    let fail = |reason: FailReason| RecFail {
        reason,
        declared_len: Some(len),
        htyp: Some(htyp),
        ecu: Some(ecu_storage.clone()),
        mcnt: Some(mcnt),
        payload_hex: payload_snapshot(rec, ueh_end, snap),
    };

    // CTID 段现值：命中替换点在下方 verbose 分支（design D1），其余分支保持原值
    let mut ctid_out = ctid.clone();
    let message = if !has_ueh {
        hex_string(payload)
    } else if mstp == 3 {
        // 控制消息：服务 ID + 状态/参数（design payload 分派）
        if payload.len() < 4 {
            return Err(fail(FailReason::ControlLen));
        }
        let sid = read_u32(payload, msbf);
        format!("[{}] {}", service_name(sid), hex_string(&payload[4..]))
    } else if verb {
        let mut params = Vec::new();
        let mut types = Vec::new();
        if let Err(reason) = parse_verbose_params(payload, noar, msbf, &mut params, &mut types) {
            return Err(fail(reason));
        }
        // 上下文注册帧识别（design D2）：日志类 verbose + ctid `CTXT` + 前两参数均
        // 为 STRG。长名取第一参数、短名取第二参数，空名或含空白字符不注册（规范行
        // 字段段以空白分隔，含空白长名会拆碎字段段），形状不符照常产出不判损坏。
        let is_register = mstp == 0
            && ctid == "CTXT"
            && types.len() >= 2
            && types[0] & 0x200 != 0
            && types[1] & 0x200 != 0;
        if is_register {
            let (long, short) = (&params[0], &params[1]);
            if registrable_name(long) && registrable_name(short) {
                ctxt.register(&ecu, &apid, short, long);
            }
        } else if !ctid.is_empty() && !ctxt.map_is_empty() {
            // 命中替换（design D1/D3）：注册帧自身保持 `CTXT` 原值（design D7）；
            // 未命中保持原值，MUST NOT 产生诊断事件。
            if let Some(long) = ctxt.lookup(&ecu, &apid, &ctid) {
                ctid_out = long.to_string();
            }
        }
        params.join(" ")
    } else {
        // non-verbose：十进制标识 + 原始字节十六进制（design D10 同形口径）
        if payload.len() < 4 {
            return Err(fail(FailReason::NonVerboseLen));
        }
        let id = read_u32(payload, msbf);
        format!("[{}] {}", id, hex_string(&payload[4..]))
    };

    // 相对时间戳（design D2/D3）：WTMS 置位时 tm 位于 extra 段 WEID/WSID 之后，大端计数
    let tm = if htyp & 0x10 != 0 {
        let tm_off = extra_start + usize::from(htyp & 0x04 != 0) * 4 + usize::from(htyp & 0x08 != 0) * 4;
        Some(u32::from_be_bytes([rec[tm_off], rec[tm_off + 1], rec[tm_off + 2], rec[tm_off + 3]]))
    } else {
        None
    };

    Ok((
        format_line(
            seconds, micros, &ecu, session, mcnt, noar, &apid, &ctid_out, mstp, mtin, &message,
            has_ueh,
        ),
        tm,
    ))
}

fn extra_bytes(htyp: u8) -> usize {
    let mut n = 0;
    if htyp & 0x04 != 0 {
        n += 4; // WEID → ECID
    }
    if htyp & 0x08 != 0 {
        n += 4; // WSID → SEID
    }
    if htyp & 0x10 != 0 {
        n += 4; // WTMS → TMSP
    }
    n
}

/// verbose 参数逐个解析（design D1/D2/D4/D6，严格对齐官方
/// dlt-viewer `dlt_common.c::dlt_message_argument_print` 的 if 链口径）：
/// 基本类型按官方优先序分派（STRG > BOOL > SINT|UINT > FLOA > RAWD > TRAI），
/// 多类型位置位取首个命中分支；ARAY/STRU 位被官方忽略，此处同样掩掉不参与分派；
/// VARI 附加字段（u16 名长 + 名，数值类再 u16 单位长 + 单位）被消费不进正文
/// （TRAI 分支官方无 VARI 处理，其附加字段字节按 TRAI 长度语义处理）；FIXP 仅整数
/// 分支消费定点描述字段（TYLE 1/2/3 号 4 字节、4 号 8 字节、5 号 16 字节）后照常解析。
/// 无法按官方口径解析时返回细分原因判损坏重同步（design D4），细分口径：
/// `ParamType` 无基本类型位命中（含仅辅助位置位与 FIXP 单独置位）、`ParamTyle`
/// TYLE 宽度声明非法、`ParamShort` 参数数据或附加字段字节不足、`ParamNoar`
/// Noar 声明个数超出 payload 实际可解析参数个数（判据：下一参数的类型信息
/// 字段已读不到——声明个数超出 payload 可容纳参数个数）。每解析出一个参数，
/// `out` 追加文本、`types` 追加该参数的 TypeInfo 原值（dlt-ctxt-longname-cache
/// 任务 2.1：注册识别需按类型标记判 STRG）。
fn parse_verbose_params(
    payload: &[u8],
    noar: u8,
    msbf: bool,
    out: &mut Vec<String>,
    types: &mut Vec<u32>,
) -> Result<(), FailReason> {
    let mut rest = payload;
    for _ in 0..noar {
        if rest.len() < 4 {
            // 下一参数连类型信息字段都读不到：声明个数超出实际可容纳
            return Err(FailReason::ParamNoar);
        }
        let ti = read_u32(rest, msbf);
        rest = &rest[4..];
        types.push(ti);

        // 官方 AUTOSAR TypeInfo 位标志（dlt_protocol.h）：BOOL=0x10 SINT=0x20 UINT=0x40
        // FLOA=0x80 STRG=0x200 RAWD=0x400 TRAI=0x2000；定长类型数据宽度在 TYPE 低四位
        // （TYLE 1/2/3/4/5 → 1/2/4/8/16 字节）。SCOD 位（0x38000）与类型位不重叠且
        // 不影响长度语义，直接忽略（dlt-daemon UTF8 字符串即 STRG|SCOD_UTF8=0x8200）。
        // ARAY=0x100 STRU=0x4000 官方无分支处理，掩掉忽略。

        // VARI=0x800：字符串/布尔/整数/浮点/原始字节先消费变量名（u16 长度 + 字节），
        // 数值类再消费单位（u16 长度 + 字节）；TRAI 不消费（官方 TRAI 分支无 VARI 处理）。
        if ti & 0x800 != 0 && ti & 0x2000 == 0 {
            rest = consume_len_prefixed(rest, msbf).ok_or(FailReason::ParamShort)?;
            if ti & (0x20 | 0x40 | 0x80) != 0 {
                rest = consume_len_prefixed(rest, msbf).ok_or(FailReason::ParamShort)?;
            }
        }

        // 附加字段消费完毕后至少要有本参数的数据起点；后续分支按数据量自行校验
        match ti {
            t if t & 0x200 != 0 => {
                // STRG：u16 长度 + 字符串
                let slen = read_len_prefix(&mut rest, msbf).ok_or(FailReason::ParamShort)?;
                let mut s = take_bytes(&mut rest, slen).ok_or(FailReason::ParamShort)?;
                // UTF-8 编码字符串可能带 BOM（SCOD=UTF8）
                if s.starts_with(&[0xEF, 0xBB, 0xBF]) {
                    s = &s[3..];
                }
                // 声明长度含终止符：剥除尾部连续 NUL（中间 NUL 与换行不动）
                let s = String::from_utf8_lossy(s).trim_end_matches('\0').to_string();
                out.push(s);
            }
            t if t & 0x10 != 0 => {
                // BOOL：固定 1 字节
                if rest.is_empty() {
                    return Err(FailReason::ParamShort);
                }
                out.push(if rest[0] != 0 { "true" } else { "false" }.to_string());
                rest = &rest[1..];
            }
            t if t & (0x20 | 0x40) != 0 => {
                // SINT / UINT：数据宽度在 TYPE 低四位；SINT 位优先（官方 if 链先判 SINT）
                let size = match ti & 0x0F {
                    1 => 1,
                    2 => 2,
                    3 => 4,
                    4 => 8,
                    5 => 16,
                    // TYLE 声明非法（0/6/7 号）：判损坏（design D4，官方宽度分支同败）
                    _ => return Err(FailReason::ParamTyle),
                };
                // FIXP=0x1000 仅整数分支：先消费定点描述字段（官方同口径）
                if ti & 0x1000 != 0 {
                    let desc_len = match ti & 0x0F {
                        4 => 8,
                        5 => 16,
                        _ => 4,
                    };
                    take_bytes(&mut rest, desc_len).ok_or(FailReason::ParamShort)?;
                }
                let bytes = take_bytes(&mut rest, size).ok_or(FailReason::ParamShort)?;
                // TYLE 5 号（128bit）按原始字节十六进制呈现（spec 定稿口径）
                if size == 16 {
                    out.push(hex_string(bytes));
                    continue;
                }
                let text = if t & 0x20 != 0 {
                    // SINT：端序随标准头 MSBF（design D6，与官方 DLT_ENDIAN_GET 一致）
                    match size {
                        1 => (bytes[0] as i8).to_string(),
                        2 => {
                            let v = if msbf {
                                i16::from_be_bytes([bytes[0], bytes[1]])
                            } else {
                                i16::from_le_bytes([bytes[0], bytes[1]])
                            };
                            v.to_string()
                        }
                        4 => {
                            let v = if msbf {
                                i32::from_be_bytes(try_into4(bytes))
                            } else {
                                i32::from_le_bytes(try_into4(bytes))
                            };
                            v.to_string()
                        }
                        8 => {
                            let v = if msbf {
                                i64::from_be_bytes(try_into8(bytes))
                            } else {
                                i64::from_le_bytes(try_into8(bytes))
                            };
                            v.to_string()
                        }
                        _ => {
                            let v = if msbf {
                                i128::from_be_bytes(try_into16(bytes))
                            } else {
                                i128::from_le_bytes(try_into16(bytes))
                            };
                            v.to_string()
                        }
                    }
                } else {
                    let mut v: u128 = 0;
                    if msbf {
                        for b in bytes {
                            v = (v << 8) | *b as u128;
                        }
                    } else {
                        for (i, b) in bytes.iter().enumerate() {
                            v |= (*b as u128) << (8 * i);
                        }
                    }
                    v.to_string()
                };
                out.push(text);
            }
            t if t & 0x80 != 0 => {
                // FLOA：32/64bit 解析为浮点文本，1/2/5 号按对应宽度原始字节 hex 呈现
                let size = match ti & 0x0F {
                    1 => 1,
                    2 => 2,
                    3 => 4,
                    4 => 8,
                    5 => 16,
                    _ => return Err(FailReason::ParamTyle), // TYLE 0/6/7 非法：判损坏
                };
                let bytes = take_bytes(&mut rest, size).ok_or(FailReason::ParamShort)?;
                match size {
                    4 => {
                        let v = if msbf {
                            f32::from_be_bytes([bytes[0], bytes[1], bytes[2], bytes[3]])
                        } else {
                            f32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]])
                        };
                        out.push(format_float(v as f64));
                    }
                    8 => {
                        let v = if msbf {
                            f64::from_be_bytes(try_into8(bytes))
                        } else {
                            f64::from_le_bytes(try_into8(bytes))
                        };
                        out.push(format_float(v));
                    }
                    _ => out.push(hex_string(bytes)),
                }
            }
            t if t & 0x400 != 0 => {
                // RAWD：u16 长度 + 原始字节
                let rlen = read_len_prefix(&mut rest, msbf).ok_or(FailReason::ParamShort)?;
                let b = take_bytes(&mut rest, rlen).ok_or(FailReason::ParamShort)?;
                out.push(hex_string(b));
            }
            t if t & 0x2000 != 0 => {
                // TRAI：u16 长度 + 文本直读（官方 DLT_MSG_READ_STRING 口径；
                // VARI 位按上方条件已被跳过，附加字段字节由本长度语义消费）
                let tlen = read_len_prefix(&mut rest, msbf).ok_or(FailReason::ParamShort)?;
                let s = take_bytes(&mut rest, tlen).ok_or(FailReason::ParamShort)?;
                let text = String::from_utf8_lossy(s).trim_end_matches('\0').to_string();
                out.push(text);
            }
            // 无基本类型位命中（含仅辅助位置位与 FIXP 单独置位）：判损坏（design D4）
            _ => return Err(FailReason::ParamType),
        }
    }
    Ok(())
}

/// 消费一个 u16 长度前缀 + 其声明的字节（VARI 名/单位、STRG、RAWD、TRAI 共用）。
fn read_len_prefix<'a>(rest: &mut &'a [u8], msbf: bool) -> Option<usize> {
    if rest.len() < 2 {
        return None;
    }
    let n = read_u16(rest, msbf) as usize;
    *rest = &rest[2..];
    Some(n)
}

fn consume_len_prefixed(mut rest: &[u8], msbf: bool) -> Option<&[u8]> {
    if rest.len() < 2 {
        return None;
    }
    let n = read_u16(rest, msbf) as usize;
    rest = &rest[2..];
    if rest.len() < n {
        return None;
    }
    Some(&rest[n..])
}

fn take_bytes<'a>(rest: &mut &'a [u8], n: usize) -> Option<&'a [u8]> {
    if rest.len() < n {
        return None;
    }
    let b = &rest[..n];
    *rest = &rest[n..];
    Some(b)
}

fn try_into4(b: &[u8]) -> [u8; 4] {
    let mut a = [0u8; 4];
    a.copy_from_slice(&b[..4]);
    a
}

fn try_into8(b: &[u8]) -> [u8; 8] {
    let mut a = [0u8; 8];
    a.copy_from_slice(&b[..8]);
    a
}

fn try_into16(b: &[u8]) -> [u8; 16] {
    let mut a = [0u8; 16];
    a.copy_from_slice(&b[..16]);
    a
}

fn read_u32(b: &[u8], msbf: bool) -> u32 {
    if msbf {
        u32::from_be_bytes([b[0], b[1], b[2], b[3]])
    } else {
        u32::from_le_bytes([b[0], b[1], b[2], b[3]])
    }
}

fn read_u16(b: &[u8], msbf: bool) -> u16 {
    if msbf {
        u16::from_be_bytes([b[0], b[1]])
    } else {
        u16::from_le_bytes([b[0], b[1]])
    }
}

fn format_float(v: f64) -> String {
    if v == v.trunc() && v.abs() < 1e15 {
        format!("{}", v as i64)
    } else {
        format!("{}", v)
    }
}

/// 字节序列十六进制（小写、空格分隔，与 dlt-viewer 呈现同形）。
pub fn hex_string(bytes: &[u8]) -> String {
    let mut s = String::with_capacity(bytes.len() * 3);
    for (i, b) in bytes.iter().enumerate() {
        if i > 0 {
            s.push(' ');
        }
        s.push_str(&format!("{:02x}", b));
    }
    s
}

/// 注册可用名称（design D2）：非空且不含空白字符——规范行字段段以空白分隔，
/// 含空白的长名会拆碎字段段，拒绝注册保行形态完整。
fn registrable_name(s: &str) -> bool {
    !s.is_empty() && !s.chars().any(char::is_whitespace)
}

/// char[4] 名称（apid/ctid/ecu）：截到首个 NUL，去尾空白；全空返回空串。
fn trim_name(b: &[u8]) -> String {    let end = b.iter().position(|&c| c == 0).unwrap_or(b.len());
    let s = &b[..end];
    let stop = s.iter().rposition(|c| !c.is_ascii_whitespace()).map_or(0, |p| p + 1);
    String::from_utf8_lossy(&s[..stop]).into_owned()
}

/// 控制消息服务名（已知映射，未知按十进制标识呈现）。
pub fn service_name(id: u32) -> String {
    match id {
        0x01 => "set_log_level".into(),
        0x02 => "set_trace_status".into(),
        0x03 => "get_log_level".into(),
        0x04 => "get_trace_status".into(),
        0x05 => "get_default_log_level".into(),
        0x06 => "get_default_trace_status".into(),
        0x07 => "store_config".into(),
        0x08 => "load_config".into(),
        0x09 => "load_default_config".into(),
        0x0A => "reset_to_factory_default".into(),
        0x0B => "sw_version".into(),
        0x0C => "connection_info".into(),
        0x0D => "timezone".into(),
        0x0E => "unregister_context".into(),
        0x0F => "register_connection".into(),
        0x10 => "register_application".into(),
        0x11 => "unregister_application".into(),
        0x12 => "register_context".into(),
        _ => id.to_string(),
    }
}

/// 消息类型名（字段段方括号内容）。
pub fn mstp_name(mstp: u8) -> String {
    match mstp {
        0 => "log".into(),
        1 => "app-trace".into(),
        2 => "nw-trace".into(),
        3 => "control".into(),
        _ => mstp.to_string(),
    }
}

/// 消息子类型名（字段段方括号内容）。
pub fn mtin_name(mstp: u8, mtin: u8) -> String {
    match mstp {
        0 => match mtin {
            0 => "off".into(),
            1 => "fatal".into(),
            2 => "error".into(),
            3 => "warn".into(),
            4 => "info".into(),
            5 => "debug".into(),
            6 => "verbose".into(),
            _ => mtin.to_string(),
        },
        1 => match mtin {
            0 => "variable".into(),
            1 => "function_in".into(),
            2 => "function_out".into(),
            3 => "state".into(),
            4 => "vfb".into(),
            _ => mtin.to_string(),
        },
        3 => match mtin {
            0 => "request".into(),
            1 => "response".into(),
            2 => "time".into(),
            _ => mtin.to_string(),
        },
        _ => mtin.to_string(),
    }
}

/// 子类型名 → logcat 级别码（parse 侧共用映射）：
/// fatal→F(6) error→E(5) warn→W(4) info→I(3) debug→D(2) verbose→V(1)；其余空（0）。
pub fn subtype_level(name: &str) -> u8 {
    match name {
        "fatal" => 6,
        "error" => 5,
        "warn" => 4,
        "info" => 3,
        "debug" => 2,
        "verbose" => 1,
        _ => 0,
    }
}

/// 已知消息类型名集（parse 侧 DLT 分支的括号段判据）。
pub fn is_type_name(name: &str) -> bool {
    matches!(name, "log" | "app-trace" | "nw-trace" | "control")
}

/// 规范文本行组装：连字符日期 + 固定六位小数秒 + 八段固定前缀 + 消息正文。
/// 八段顺序：ECU、Session、消息计数、Noar、APID、CTID、类型、子类型；缺失字段用 `-`，
/// 无扩展头时 APID/CTID/类型/子类型均为 `-`、Noar 为 0。
#[allow(clippy::too_many_arguments)]
fn format_line(
    seconds: u32,
    micros: i32,
    ecu: &str,
    session: Option<u32>,
    mcnt: u8,
    noar: u8,
    apid: &str,
    ctid: &str,
    mstp: u8,
    mtin: u8,
    message: &str,
    has_ueh: bool,
) -> String {
    let days = (seconds / 86_400) as i64;
    let rem = seconds % 86_400;
    let (y, m, d) = crate::source::civil_from_days(days);
    let mut line = format!(
        "{:04}-{:02}-{:02} {:02}:{:02}:{:02}.{:06}",
        y,
        m,
        d,
        rem / 3600,
        (rem % 3600) / 60,
        rem % 60,
        micros.max(0)
    );
    let dash = "-";
    let ecu_seg = if ecu.is_empty() { dash } else { ecu };
    let session_seg = session.map(|v| v.to_string()).unwrap_or_else(|| dash.to_string());
    let noar = if has_ueh { noar } else { 0 };
    let apid_seg = if apid.is_empty() { dash } else { apid };
    let ctid_seg = if ctid.is_empty() { dash } else { ctid };
    let type_seg = if has_ueh { mstp_name(mstp) } else { dash.to_string() };
    let subtype_seg = if has_ueh {
        mtin_name(mstp, mtin)
    } else {
        dash.to_string()
    };
    line.push_str(&format!(
        " [{}] [{}] [{}] [{}] [{}] [{}] [{}] [{}] ",
        ecu_seg, session_seg, mcnt, noar, apid_seg, ctid_seg, type_seg, subtype_seg
    ));
    line.push_str(&escape_newlines(message));
    line
}

/// Tag 复合形态：`APID/CTID`（单边缺省时只出一边，双边皆空不产段）。
pub fn composite_tag(apid: &str, ctid: &str) -> String {
    match (apid.is_empty(), ctid.is_empty()) {
        (true, false) => ctid.to_string(),
        (false, true) => apid.to_string(),
        _ => format!("{}/{}", apid, ctid),
    }
}

/// 真实换行转义为字面转义序列（design：保证行边界不破坏；其余字符原样）。
pub fn escape_newlines(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    for c in s.chars() {
        match c {
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            _ => out.push(c),
        }
    }
    out
}

#[cfg(test)]
#[path = "tests.rs"]
mod tests;
