//! DLT 记录解码器（design D1 / D10 / D11 / D16）。
//!
//! 解码器只吃 `.dlt` 二进制流：流式块推进、记录边界由标准头 `len`（BE，不含存储头）
//! 确定，长度不可信或层序校验失败时从下一个存储头魔数重新对齐（D11），并如实累计
//! 损坏 / 超长跳过计数（design D7 的两码）。产出规范文本行（design §规范文本形态）。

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
pub struct DltDecoder {
    buf: Vec<u8>,
    stats: DecodeStats,
}

impl DltDecoder {
    pub fn new() -> Self {
        Self {
            buf: Vec::new(),
            stats: DecodeStats::default(),
        }
    }

    pub fn feed(&mut self, chunk: &[u8], out: &mut Vec<String>) {
        self.buf.extend_from_slice(chunk);
        self.drain_records(out, false);
    }

    /// EOF 收尾：残余不足一条完整记录按损坏计数，清空缓冲。
    pub fn finish(&mut self, out: &mut Vec<String>) {
        self.drain_records(out, true);
        if !self.buf.is_empty() {
            self.stats.corrupt_skips += 1;
            self.buf.clear();
        }
    }

    pub fn stats(&self) -> DecodeStats {
        self.stats
    }

    fn drain_records(&mut self, out: &mut Vec<String>, eof: bool) {
        loop {
            // 魔数不足 4 字节：等待更多数据；EOF 时残余按损坏计
            if self.buf.len() < DLT_MAGIC.len() {
                return;
            }
            if self.buf[..DLT_MAGIC.len()] != DLT_MAGIC {
                self.resync(Skip::Corrupt);
                continue;
            }
            if self.buf.len() < STORAGE_HEADER_BYTES + STD_HEADER_BYTES {
                // len 字段在 buf[18..20]，不足即等待更多数据
                if eof && !self.buf.is_empty() {
                    self.stats.corrupt_skips += 1;
                    self.buf.clear();
                }
                return;
            }
            let len = ((self.buf[18] as usize) << 8) | self.buf[19] as usize;
            if len < STD_HEADER_BYTES {
                self.resync(Skip::Corrupt);
                continue;
            }
            if len > MAX_RECORD_BYTES {
                self.resync(Skip::Truncated);
                continue;
            }
            let need = STORAGE_HEADER_BYTES + len;
            if self.buf.len() < need {
                if eof {
                    self.stats.corrupt_skips += 1;
                    self.buf.clear();
                }
                return;
            }
            match decode_record(&self.buf[..need]) {
                Some(line) => {
                    self.buf.drain(..need);
                    out.push(line);
                }
                None => {
                    self.resync(Skip::Corrupt);
                }
            }
        }
    }

    /// 从当前记录起点之后扫描下一个存储头魔数重新对齐（D11：伪魔数按命中处理）。
    /// 未命中时保留末尾 3 字节防魔数跨块，其余丢弃；EOF 时全部丢弃。
    fn resync(&mut self, kind: Skip) {
        match find_magic(&self.buf[DLT_MAGIC.len()..]) {
            Some(rel) => {
                self.buf.drain(..DLT_MAGIC.len() + rel);
            }
            None => {
                let keep = if self.buf.len() > DLT_MAGIC.len() - 1 {
                    DLT_MAGIC.len() - 1
                } else {
                    self.buf.len()
                };
                let drop_to = self.buf.len() - keep;
                self.buf.drain(..drop_to);
                if self.buf.len() < DLT_MAGIC.len() {
                    self.buf.clear();
                }
            }
        }
        match kind {
            Skip::Corrupt => self.stats.corrupt_skips += 1,
            Skip::Truncated => self.stats.truncated_skips += 1,
        }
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

/// 解析一条完整记录（存储头 + 标准头 + extra + UEH + payload）为规范文本行。
/// 层序校验失败返回 `None`（调用方按损坏 resync）。
fn decode_record(rec: &[u8]) -> Option<String> {
    if rec.len() < STORAGE_HEADER_BYTES + STD_HEADER_BYTES {
        return None;
    }
    let len = ((rec[18] as usize) << 8) | rec[19] as usize;
    if rec.len() != STORAGE_HEADER_BYTES + len {
        return None;
    }
    let htyp = rec[16];
    if htyp >> 5 != 1 {
        // 仅支持 v1（design Non-Goals：非 v1 不在本期）
        return None;
    }
    let msbf = htyp & 0x02 != 0;
    let seconds = u32::from_le_bytes([rec[4], rec[5], rec[6], rec[7]]);
    let micros = i32::from_le_bytes([rec[8], rec[9], rec[10], rec[11]]);
    let ecu = trim_name(&rec[12..16]);
    let mcnt = rec[17];

    let extra_start = STORAGE_HEADER_BYTES + STD_HEADER_BYTES;
    let pos = extra_start + extra_bytes(htyp);
    let has_ueh = htyp & 0x01 != 0;
    let ueh_end = pos + if has_ueh { UEH_BYTES } else { 0 };
    if ueh_end > rec.len() {
        return None;
    }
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
            (msin >> 1) & 0x0F,
            msin >> 5,
            noar,
            apid,
            ctid,
        )
    } else {
        (false, 0u8, 0u8, 0u8, String::new(), String::new())
    };

    let message = if !has_ueh {
        hex_string(payload)
    } else if mstp == 3 {
        // 控制消息：服务 ID + 状态/参数（design payload 分派）
        if payload.len() < 4 {
            return None;
        }
        let sid = read_u32(payload, msbf);
        format!("[{}] {}", service_name(sid), hex_string(&payload[4..]))
    } else if verb {
        let mut params = Vec::new();
        parse_verbose_params(payload, noar, msbf, &mut params)?;
        params.join(" ")
    } else {
        // non-verbose：十进制标识 + 原始字节十六进制（design D10 同形口径）
        if payload.len() < 4 {
            return None;
        }
        let id = read_u32(payload, msbf);
        format!("[{}] {}", id, hex_string(&payload[4..]))
    };

    Some(format_line(
        seconds, micros, &ecu, session, mcnt, noar, &apid, &ctid, mstp, mtin, &message, has_ueh,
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

/// verbose 参数逐个解析（design D10）：TypeInfo 按官方 AUTOSAR 位标志识别六类已知类型；
/// 未知类型或辅助结构位把剩余 payload 全部按十六进制降级呈现并停止后续参数（MUST NOT 判损坏）；
/// 参数字节不足（层序不可信）返回 `None`。
fn parse_verbose_params(payload: &[u8], noar: u8, msbf: bool, out: &mut Vec<String>) -> Option<()> {
    let mut rest = payload;
    for _ in 0..noar {
        if rest.len() < 4 {
            return None;
        }
        let ti = read_u32(rest, msbf);
        rest = &rest[4..];
        // 官方 AUTOSAR TypeInfo 为独立位标志（对照 dlt-daemon dlt_protocol.h）：
        // BOOL=0x10 SINT=0x20 UINT=0x40 FLOA=0x80 STRG=0x200 RAWD=0x400，定长类型
        // 数据宽度在 TYPE 低四位（1/2/3/4/5 → 1/2/4/8/16 字节）；SCOD 位（0x38000）
        // 与类型位不重叠，直接忽略（dlt-daemon UTF8 字符串即 STRG|SCOD_UTF8=0x8200）；
        // 辅助结构位 ARAY=0x100 VARI=0x800 FIXP=0x1000 TRAI=0x2000 STRU=0x4000 任一
        // 置位时 TI 与数据间存在本代不解析的附加字段，按未识别降级（防误析、不判损坏）。
        const AUX_BITS: u32 = 0x100 | 0x800 | 0x1000 | 0x2000 | 0x4000;
        const TYPE_BITS: u32 = 0x10 | 0x20 | 0x40 | 0x80 | 0x200 | 0x400;
        let type_bits = ti & TYPE_BITS;
        if ti & AUX_BITS != 0 || type_bits == 0 || type_bits & (type_bits - 1) != 0 {
            // 未识别（design D10）：剩余全部按十六进制呈现，停止后续参数
            out.push(hex_string(rest));
            break;
        }
        match type_bits {
            0x200 => {
                // STRG：u16 长度 + 字符串
                if rest.len() < 2 {
                    return None;
                }
                let slen = read_u16(rest, msbf) as usize;
                rest = &rest[2..];
                if rest.len() < slen {
                    return None;
                }
                let mut s = &rest[..slen];
                // UTF-8 编码字符串可能带 BOM（SCOD=UTF8）
                if s.starts_with(&[0xEF, 0xBB, 0xBF]) {
                    s = &s[3..];
                }
                // 声明长度含终止符：剥除尾部连续 NUL（中间 NUL 与换行不动）
                let s = String::from_utf8_lossy(s).trim_end_matches('\0').to_string();
                out.push(s);
                rest = &rest[slen..];
            }
            0x400 => {
                // RAWD：u16 长度 + 原始字节
                if rest.len() < 2 {
                    return None;
                }
                let rlen = read_u16(rest, msbf) as usize;
                rest = &rest[2..];
                if rest.len() < rlen {
                    return None;
                }
                out.push(hex_string(&rest[..rlen]));
                rest = &rest[rlen..];
            }
            t @ (0x20 | 0x40) => {
                // SINT / UINT：数据宽度在 TYPE 低四位
                let size = match ti & 0x0F {
                    1 => 1,
                    2 => 2,
                    3 => 4,
                    4 => 8,
                    5 => 16,
                    _ => {
                        // 宽度声明非法：按未知类型降级（不判损坏）
                        out.push(hex_string(rest));
                        break;
                    }
                };
                if rest.len() < size {
                    return None;
                }
                let bytes = &rest[..size];
                rest = &rest[size..];
                let text = match t {
                    0x20 => match size {
                        1 => (bytes[0] as i8).to_string(),
                        2 => i16::from_le_bytes([bytes[0], bytes[1]]).to_string(),
                        4 => i32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]])
                            .to_string(),
                        8 => i64::from_le_bytes(try_into8(bytes)).to_string(),
                        _ => i128::from_le_bytes(try_into16(bytes)).to_string(),
                    },
                    _ => {
                        let mut v: u128 = 0;
                        // MSBF 位只影响多字节参数的端序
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
                    }
                };
                out.push(text);
            }
            0x80 => {
                // FLOA：数据宽度在 TYPE 低四位
                let size = match ti & 0x0F {
                    3 => 4,
                    4 => 8,
                    _ => {
                        out.push(hex_string(rest));
                        break;
                    }
                };
                if rest.len() < size {
                    return None;
                }
                let bytes = &rest[..size];
                rest = &rest[size..];
                if size == 4 {
                    let v = f32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]);
                    out.push(format_float(v as f64));
                } else {
                    let v = f64::from_le_bytes(try_into8(bytes));
                    out.push(format_float(v));
                }
            }
            _ => {
                // 前置检查保证此处只剩 BOOL：固定 1 字节
                if rest.is_empty() {
                    return None;
                }
                out.push(if rest[0] != 0 { "true" } else { "false" }.to_string());
                rest = &rest[1..];
            }
        }
    }
    // noar 声明数超出实际参数量时按实际呈现（不判损坏，剩余已消费）
    Some(())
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

/// char[4] 名称（apid/ctid/ecu）：截到首个 NUL，去尾空白；全空返回空串。
fn trim_name(b: &[u8]) -> String {
    let end = b.iter().position(|&c| c == 0).unwrap_or(b.len());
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
