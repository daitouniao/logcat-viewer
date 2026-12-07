//! 合成 `.dlt` 生成器（design D13，仅测试）：已知答案覆盖六类参数、控制报文、
//! non-verbose、层序组合（有无 Extra/UEH/MSBF/WTMS）、损坏记录，以及辅助信息位
//! 组合（TRAI/VARI/FIXP/ARAY/STRU）与非常规 TYLE 宽度用例。
//! 与采集样本 `sample_gen.rs` 分立。v1 标准头 len 为 u16，超长记录物理不可达
//! （design D16），超长触发路径以逻辑单测直测，不在此造样本。

use crate::format::DLT_MAGIC;

/// 存储头：魔数 + seconds + microseconds + ECU（LE）。
pub fn storage(seconds: u32, micros: i32, ecu: &str) -> Vec<u8> {
    let mut v = DLT_MAGIC.to_vec();
    v.extend_from_slice(&seconds.to_le_bytes());
    v.extend_from_slice(&micros.to_le_bytes());
    let mut ecu_b = ecu.as_bytes().to_vec();
    ecu_b.resize(4, 0);
    v.extend_from_slice(&ecu_b);
    v
}

/// 参数：STRG（TypeInfo + u16 长度 + 字节）。官方 TypeInfo：STRG=0x200。
pub fn str_param(s: &str, msbf: bool) -> Vec<u8> {
    let mut v = 0x0000_0200u32.to_le_bytes().to_vec();
    let bytes = s.as_bytes();
    let mut body = (bytes.len() as u16).to_le_bytes().to_vec();
    body.extend_from_slice(bytes);
    if msbf {
        v = 0x0000_0200u32.to_be_bytes().to_vec();
        body[0..2].copy_from_slice(&(bytes.len() as u16).to_be_bytes());
    }
    v.extend_from_slice(&body);
    v
}

/// 参数：SINT（有符号，bits=8/16/32/64）。
pub fn sint_param(v: i64, bits: u32, msbf: bool) -> Vec<u8> {
    let tyle = match bits {
        8 => 0x1u32,
        16 => 0x2,
        32 => 0x3,
        64 => 0x4,
        _ => unreachable!("gen: 不支持的位宽"),
    };
    // 官方 TypeInfo：SINT=0x20，数据宽度在 TYPE 低四位
    let ti = 0x0000_0020 | tyle;
    let mut out = param_word(ti, msbf);
    let nb = (bits / 8) as usize;
    let mut b = v.to_le_bytes()[..nb].to_vec();
    if msbf {
        b = v.to_be_bytes()[8 - nb..].to_vec();
    }
    out.extend_from_slice(&b);
    out
}

/// 参数：UINT（无符号，bits=8/16/32/64/128）。
pub fn uint_param(v: u128, bits: u32, msbf: bool) -> Vec<u8> {
    let tyle = match bits {
        8 => 0x1u32,
        16 => 0x2,
        32 => 0x3,
        64 => 0x4,
        128 => 0x5,
        _ => unreachable!("gen: 不支持的位宽"),
    };
    // 官方 TypeInfo：UINT=0x40，数据宽度在 TYPE 低四位
    let ti = 0x0000_0040 | tyle;
    let mut out = param_word(ti, msbf);
    let nb = (bits / 8) as usize;
    let le = v.to_le_bytes()[..nb].to_vec();
    if msbf {
        out.extend_from_slice(&v.to_be_bytes()[16 - nb..]);
    } else {
        out.extend_from_slice(&le);
    }
    out
}

/// 参数：FLOA（bits=32/64）。
pub fn floa_param(v: f64, bits: u32, msbf: bool) -> Vec<u8> {
    let tyle = match bits {
        32 => 0x3u32,
        64 => 0x4,
        _ => unreachable!("gen: 不支持的位宽"),
    };
    // 官方 TypeInfo：FLOA=0x80，数据宽度在 TYPE 低四位
    let ti = 0x0000_0080 | tyle;
    let mut out = param_word(ti, msbf);
    if bits == 32 {
        let b = (v as f32).to_le_bytes();
        if msbf {
            out.extend_from_slice(&(v as f32).to_be_bytes());
        } else {
            out.extend_from_slice(&b);
        }
    } else if msbf {
        out.extend_from_slice(&v.to_be_bytes());
    } else {
        out.extend_from_slice(&v.to_le_bytes());
    }
    out
}

/// 参数：BOOL（1 字节）。官方 TypeInfo：BOOL=0x10。
pub fn bool_param(v: bool) -> Vec<u8> {
    let mut out = 0x0000_0010u32.to_le_bytes().to_vec();
    out.push(v as u8);
    out
}

/// 参数：RAWD（TypeInfo + u16 长度 + 原始字节）。官方 TypeInfo：RAWD=0x400。
pub fn raw_param(bytes: &[u8], msbf: bool) -> Vec<u8> {
    let mut out = param_word(0x0000_0400, msbf);
    if msbf {
        out.extend_from_slice(&(bytes.len() as u16).to_be_bytes());
    } else {
        out.extend_from_slice(&(bytes.len() as u16).to_le_bytes());
    }
    out.extend_from_slice(bytes);
    out
}

/// 参数：TRAI（跟踪信息，TypeInfo + u16 长度 + 内容）。官方 TypeInfo：TRAI=0x2000。
pub fn trai_param(bytes: &[u8], msbf: bool) -> Vec<u8> {
    let mut out = param_word(0x0000_2000, msbf);
    if msbf {
        out.extend_from_slice(&(bytes.len() as u16).to_be_bytes());
    } else {
        out.extend_from_slice(&(bytes.len() as u16).to_le_bytes());
    }
    out.extend_from_slice(bytes);
    out
}

/// 参数：VARI（变量信息位）与基本类型同置（官方 TypeInfo：VARI=0x800）。
/// 官方 qdltargument 口径：VARI 置位时先读 u16 名长 + 名；数值类（SINT/UINT/FLOA）
/// 再读 u16 单位长 + 单位；STRG/BOOL/RAWD 无单位字段。附加字段后接基本类型数据。
pub fn vari_param(ti_base: u32, name: &str, unit: Option<&str>, data: &[u8], msbf: bool) -> Vec<u8> {
    let mut out = param_word(ti_base | 0x0000_0800, msbf);
    let push_len_prefixed = |out: &mut Vec<u8>, b: &[u8], msbf: bool| {
        if msbf {
            out.extend_from_slice(&(b.len() as u16).to_be_bytes());
        } else {
            out.extend_from_slice(&(b.len() as u16).to_le_bytes());
        }
        out.extend_from_slice(b);
    };
    push_len_prefixed(&mut out, name.as_bytes(), msbf);
    if let Some(u) = unit {
        push_len_prefixed(&mut out, u.as_bytes(), msbf);
    }
    out.extend_from_slice(data);
    out
}

/// 参数：FIXP（定点标志位）与 SINT 同置（官方 TypeInfo：FIXP=0x1000）。
/// 官方口径：先消费定点描述字段（TYLE 1/2/3 号 4 字节、4 号 8 字节、5 号 16 字节），
/// 再读数值本体。bits=8/16/32 → 4 字节描述；bits=64 → 8 字节。
pub fn fixp_sint_param(v: i64, bits: u32, msbf: bool) -> Vec<u8> {
    let tyle = match bits {
        8 => 0x1u32,
        16 => 0x2,
        32 => 0x3,
        64 => 0x4,
        _ => unreachable!("gen: 不支持的位宽"),
    };
    let ti = 0x0000_0020 | 0x0000_1000 | tyle;
    let mut out = param_word(ti, msbf);
    let desc_len: usize = if bits == 64 { 8 } else { 4 };
    out.extend_from_slice(&vec![0u8; desc_len]);
    let nb = (bits / 8) as usize;
    let mut b = v.to_le_bytes()[..nb].to_vec();
    if msbf {
        b = v.to_be_bytes()[8 - nb..].to_vec();
    }
    out.extend_from_slice(&b);
    out
}

/// 原始参数：给定 TypeInfo 字与数据字节（不解释），用于多类型位组合、
/// 非常规 TYLE 宽度与损坏类（无类型位 / 仅辅助位 / TYLE 非法）用例。
pub fn raw_ti_param(ti: u32, data: &[u8], msbf: bool) -> Vec<u8> {
    let mut out = param_word(ti, msbf);
    out.extend_from_slice(data);
    out
}

fn param_word(ti: u32, msbf: bool) -> Vec<u8> {
    (if msbf { ti.to_be_bytes() } else { ti.to_le_bytes() }).to_vec()
}

/// 组装一条完整记录：标准头（htyp/mcnt/len BE）+ Extra + UEH + payload。
#[allow(clippy::too_many_arguments)]
pub fn record(
    seconds: u32,
    micros: i32,
    ecu: &str,
    mcnt: u8,
    msbf: bool,
    weid: Option<u32>,
    wsid: Option<u32>,
    wtms: Option<u32>,
    ueh: Option<(u8, u8, &str, &str)>, // (msin, noar, apid, ctid)
    payload: &[u8],
) -> Vec<u8> {
    let mut body = Vec::new();
    body.push(0x01 | (if msbf { 0x02 } else { 0 })); // UEH 位由 ueh 参数决定，见下
    body.push(mcnt);
    let mut htyp = 0x20u8; // v1（高 3 位 = 001）
    let mut extra = Vec::new();
    if let Some(v) = weid {
        htyp |= 0x04;
        extra.extend_from_slice(&v.to_be_bytes());
    }
    if let Some(v) = wsid {
        htyp |= 0x08;
        extra.extend_from_slice(&v.to_be_bytes());
    }
    if let Some(v) = wtms {
        htyp |= 0x10;
        extra.extend_from_slice(&v.to_be_bytes());
    }
    let mut ueh_bytes = Vec::new();
    if let Some((msin, noar, apid, ctid)) = ueh {
        htyp |= 0x01;
        ueh_bytes.push(msin);
        ueh_bytes.push(noar);
        let mut a = apid.as_bytes().to_vec();
        a.resize(4, 0);
        ueh_bytes.extend_from_slice(&a);
        let mut c = ctid.as_bytes().to_vec();
        c.resize(4, 0);
        ueh_bytes.extend_from_slice(&c);
    }
    body[0] = htyp | (if msbf { 0x02 } else { 0 });
    let len = STD + extra.len() + ueh_bytes.len() + payload.len();
    body.extend_from_slice(&(len as u16).to_be_bytes());
    body.extend_from_slice(&extra);
    body.extend_from_slice(&ueh_bytes);
    body.extend_from_slice(payload);

    let mut v = storage(seconds, micros, ecu);
    v.extend_from_slice(&body);
    v
}

const STD: usize = 4; // 标准头 htyp + mcnt + len

/// verbose 日志记录便捷构造（无 Extra，MSBF=0 小端）。
pub fn log_record(
    seconds: u32,
    micros: i32,
    mcnt: u8,
    mstp: u8,
    mtin: u8,
    verbose: bool,
    apid: &str,
    ctid: &str,
    params: &[u8],
    noar: u8,
) -> Vec<u8> {
    log_record_ex(seconds, micros, mcnt, false, mstp, mtin, verbose, apid, ctid, params, noar)
}

/// verbose 日志记录便捷构造（无 Extra，MSBF 可选——大端层序用例用）。
#[allow(clippy::too_many_arguments)]
pub fn log_record_ex(
    seconds: u32,
    micros: i32,
    mcnt: u8,
    msbf: bool,
    mstp: u8,
    mtin: u8,
    verbose: bool,
    apid: &str,
    ctid: &str,
    params: &[u8],
    noar: u8,
) -> Vec<u8> {
    let msin = (verbose as u8) | (mstp << 1) | (mtin << 5);
    record(seconds, micros, "ECU1", mcnt, msbf, None, None, None, Some((msin, noar, apid, ctid)), params)
}

/// 控制记录便捷构造。
pub fn control_record(seconds: u32, mcnt: u8, payload: &[u8]) -> Vec<u8> {
    let msin = (3u8 << 1) | (0u8 << 5); // MSTP=control, MTIN=request, VERB=0
    record(seconds, 0, "ECU1", mcnt, false, None, None, None, Some((msin, 0, "CM", "TST")), payload)
}

/// non-verbose 记录便捷构造（与 dlt-viewer 实测形态对齐：log + info 子类型）。
pub fn nonverbose_record(seconds: u32, mcnt: u8, id: u32, data: &[u8]) -> Vec<u8> {
    let msin = (0u8 << 1) | (4u8 << 5); // MSTP=log, MTIN=info, VERB=0
    let mut payload = id.to_le_bytes().to_vec();
    payload.extend_from_slice(data);
    record(seconds, 0, "ECU1", mcnt, false, None, None, None, Some((msin, 0, "TAPP", "TCTX")), &payload)
}

/// 损坏记录：给定长度字段的垃圾块（魔数命中但内容非法）。
pub fn corrupt_record(garbage: &[u8]) -> Vec<u8> {
    let mut v = storage(0, 0, "ECU1");
    // 标准头：v1、len=0（< 4 → 层序不可信）
    v.extend_from_slice(&[0x20, 0x01, 0x00, 0x00]);
    v.extend_from_slice(garbage);
    v
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn gen_storage_header_layout() {
        let s = storage(1_700_000_000, 123_456, "ECU1");
        assert_eq!(&s[0..4], &[0x44, 0x4C, 0x54, 0x01]);
        assert_eq!(&s[4..8], &1_700_000_000u32.to_le_bytes());
        assert_eq!(&s[8..12], &123_456i32.to_le_bytes());
        assert_eq!(&s[12..16], b"ECU1");
        assert_eq!(s.len(), 16);
    }

    #[test]
    fn gen_record_len_is_big_endian_and_excludes_storage() {
        let rec = log_record(100, 0, 7, 0, 4, true, "AP", "CT", &str_param("hi", false), 1);
        // 标准 htyp: v1|UEH = 0x21
        assert_eq!(rec[16], 0x21);
        assert_eq!(rec[17], 7);
        let len = ((rec[18] as usize) << 8) | rec[19] as usize;
        assert_eq!(len, rec.len() - 16);
        // 无 Extra：UEH 从 rec[20] 起。msin = VERB|MSTP<<1|MTIN<<5 = 1|0|4<<5
        assert_eq!(rec[20], 1 | (4 << 5));
        assert_eq!(rec[21], 1); // noar
        assert_eq!(&rec[22..26], b"AP\0\0");
        assert_eq!(&rec[26..30], b"CT\0\0");
        // payload = str_param("hi")：官方 STRG TypeInfo = 0x200
        assert_eq!(&rec[30..34], &0x0000_0200u32.to_le_bytes());
    }

    #[test]
    fn gen_uint_param_word_layout() {
        let p = uint_param(65500, 32, false);
        // 官方 TypeInfo：UINT=0x40，TYPE=3（32 位）
        assert_eq!(&p[..4], &0x0000_0043u32.to_le_bytes());
        assert_eq!(&p[4..8], &65500u32.to_le_bytes());
        let pbe = uint_param(65500, 32, true);
        assert_eq!(&pbe[4..8], &65500u32.to_be_bytes());
    }

    #[test]
    fn gen_official_typeinfo_layout() {
        // 六类参数 TypeInfo 与官方 AUTOSAR 位标志逐值对齐
        // （BOOL=0x10 SINT=0x20 UINT=0x40 FLOA=0x80 STRG=0x200 RAWD=0x400，宽度在低四位）
        assert_eq!(&str_param("x", false)[..4], &0x0000_0200u32.to_le_bytes());
        assert_eq!(&sint_param(-1, 8, false)[..4], &0x0000_0021u32.to_le_bytes());
        assert_eq!(&uint_param(1, 64, false)[..4], &0x0000_0044u32.to_le_bytes());
        assert_eq!(&floa_param(1.0, 32, false)[..4], &0x0000_0083u32.to_le_bytes());
        assert_eq!(&floa_param(1.0, 64, false)[..4], &0x0000_0084u32.to_le_bytes());
        assert_eq!(&bool_param(true)[..4], &0x0000_0010u32.to_le_bytes());
        assert_eq!(&raw_param(&[0xab], false)[..4], &0x0000_0400u32.to_le_bytes());
    }

    #[test]
    fn gen_aux_bits_layout() {
        // 辅助位组合 TypeInfo 与官方 AUTOSAR 位标志对齐（TRAI=0x2000 VARI=0x800 FIXP=0x1000
        // ARAY=0x100 STRU=0x4000）
        assert_eq!(&trai_param(b"t", false)[..4], &0x0000_2000u32.to_le_bytes());
        // VARI+STRG：名长 + 名 + 数据（STRG 数据含 u16 长度前缀 + "abc"）
        let v = vari_param(0x0000_0200, "nm", None, &[0x03, 0x00, 0x61, 0x62, 0x63], false);
        assert_eq!(&v[..4], &0x0000_0A00u32.to_le_bytes());
        assert_eq!(&v[4..6], &2u16.to_le_bytes()); // 名长
        assert_eq!(&v[6..8], b"nm");
        assert_eq!(&v[8..], &[0x03, 0x00, 0x61, 0x62, 0x63]);
        // VARI+SINT32+单位：名 + 单位 + 4 字节数据
        let v2 = vari_param(0x0000_0023, "v", Some("u"), &1i32.to_le_bytes(), false);
        assert_eq!(&v2[..4], &0x0000_0823u32.to_le_bytes());
        assert_eq!(&v2[4..6], &1u16.to_le_bytes());
        assert_eq!(&v2[6..7], b"v");
        assert_eq!(&v2[7..9], &1u16.to_le_bytes());
        assert_eq!(&v2[9..10], b"u");
        assert_eq!(&v2[10..], &1i32.to_le_bytes());
        // FIXP+SINT32：4 字节描述字段 + 4 字节数据
        let f = fixp_sint_param(-7, 32, false);
        assert_eq!(&f[..4], &0x0000_1023u32.to_le_bytes());
        assert_eq!(&f[4..8], &[0u8; 4]);
        assert_eq!(&f[8..], &(-7i32).to_le_bytes());
        // 原始 TI 字：ARAY|SINT32 与 STRG|UINT32 多类型位组合
        assert_eq!(&raw_ti_param(0x0000_0123, &[9], false)[..4], &0x0000_0123u32.to_le_bytes());
        assert_eq!(&raw_ti_param(0x0000_0240, &[1, 0, b'x'], false)[..4], &0x0000_0240u32.to_le_bytes());
    }
}
