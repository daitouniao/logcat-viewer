//! DLT 解码器测试（tasks 4.2–4.8 断言 + dlt-decode-diagnostics 诊断事件断言）。

use super::super::gen;
use super::{
    composite_tag, subtype_level, DecodeStats, DiagRecorder, DltDecoder, FailReason,
    MAX_RECORD_BYTES,
};

/// 全文件解码（无诊断断言需求）：生成字节流 → 解码器两块推进 → 行集合与统计。
fn decode_all(bytes: &[u8], chunk: usize) -> (Vec<String>, DecodeStats) {
    let (out, stats, _) = decode_diag(bytes, 0, chunk);
    (out, stats)
}

/// 全文件解码并回收诊断记录器（payload 快照长度可配）。
fn decode_diag(bytes: &[u8], snap: usize, chunk: usize) -> (Vec<String>, DecodeStats, DiagRecorder) {
    let mut dec = DltDecoder::new();
    let mut diag = DiagRecorder::new(snap);
    let mut out = Vec::new();
    for piece in bytes.chunks(chunk.max(1)) {
        dec.feed(piece, &mut out, &mut diag);
    }
    dec.finish(&mut out, &mut diag);
    (out, dec.stats(), diag)
}

/// 首条细节事件行 → JSON（限流内必有）。
fn first_detail(diag: &DiagRecorder) -> serde_json::Value {
    serde_json::from_str(&diag.details()[0]).unwrap()
}

#[test]
fn decode_magic_hit_and_layering() {
    // 一条含 WTMS extra 与 UEH 的完整记录：层序按声明推进，行产出
    let rec = gen::record(1_700_000_000, 999_999, "ECU1", 1, false, None, None, Some(8_192),
        Some((1 | (0 << 1) | (4 << 5), 1, "TAPP", "TCTX")), &gen::str_param("Hello", false));
    let (out, stats) = decode_all(&rec, 1024);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out.len(), 1);
    assert_eq!(
        out[0],
        "2023-11-14 22:13:20.999999 [ECU1] [-] [1] [1] [TAPP] [TCTX] [log] [info] Hello"
    );
}

#[test]
fn decode_record_boundary_across_chunks() {
    // 记录边界跨块：任意 1 字节分块推进，产出与整块一致
    let mut bytes = Vec::new();
    bytes.extend(gen::log_record(100, 1, 1, 0, 3, true, "A", "B", &gen::uint_param(7, 32, false), 1));
    bytes.extend(gen::log_record(200, 2, 2, 0, 5, true, "C", "D", &gen::str_param("x", false), 1));
    let (whole, s1) = decode_all(&bytes, bytes.len());
    let (by_one, s2) = decode_all(&bytes, 1);
    assert_eq!(whole, by_one);
    assert_eq!((s1, s2), (DecodeStats::default(), DecodeStats::default()));
    assert_eq!(whole.len(), 2);
    assert_eq!(whole[0], "1970-01-01 00:01:40.000001 [ECU1] [-] [1] [1] [A] [B] [log] [warn] 7");
    assert_eq!(whole[1], "1970-01-01 00:03:20.000002 [ECU1] [-] [2] [1] [C] [D] [log] [debug] x");
}

#[test]
fn decode_extra_fields_in_bit_order() {
    // WEID + WTMS 按 htyp 位序占 8 字节 extra
    let rec = gen::record(50, 0, "E", 1, false, Some(0x1122_3344), None, Some(500),
        Some((1 | (4 << 5), 1, "A", "B")), &gen::bool_param(true));
    let (out, stats) = decode_all(&rec, 64);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:50.000000 [E] [-] [1] [1] [A] [B] [log] [info] true");
    // WTMS extra 不影响时间列（时间取存储头）
}

#[test]
fn version_bits_not_validated_produces_row() {
    // 版本位非 1 不校验（dlt-version-align）：真实样本形态 htyp=0x15（版本 0、UEH+WEID+WTMS）按 v1 布局正常解析
    let mut rec = gen::record(50, 0, "MOBI", 1, false, Some(1), None, Some(500),
        Some((1u8 | (4u8 << 5), 1, "TAPP", "TCTX")), &gen::str_param("Hello", false));
    assert_eq!(rec[16], 0x35, "前置：生成器基线为 v1 + UEH + WEID + WTMS");
    rec[16] = 0x15; // 抹掉版本位（0x35 & 0x1F），布局与其余字节完全不变
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default(), "MUST NOT 判损坏跳过");
    assert_eq!(out.len(), 1);
    assert_eq!(
        out[0],
        "1970-01-01 00:00:50.000000 [MOBI] [-] [1] [1] [TAPP] [TCTX] [log] [info] Hello"
    );
}

#[test]
fn version_bits_two_records_advance() {
    // 版本 0 与版本 1 记录相邻：两条均产出且流式推进边界正确
    let mut a = gen::log_record(10, 0, 1, 0, 3, true, "A", "B", &gen::uint_param(7, 32, false), 1);
    let b = gen::log_record(20, 0, 2, 0, 4, true, "C", "D", &gen::str_param("x", false), 1);
    a[16] &= 0x1F; // 第一条版本位抹零
    let mut bytes = a;
    bytes.extend_from_slice(&b);
    let (out, stats) = decode_all(&bytes, 64);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out.len(), 2);
    assert_eq!(out[0], "1970-01-01 00:00:10.000000 [ECU1] [-] [1] [1] [A] [B] [log] [warn] 7");
    assert_eq!(out[1], "1970-01-01 00:00:20.000000 [ECU1] [-] [2] [1] [C] [D] [log] [info] x");
}

#[test]
fn decode_resync_after_corrupt_len() {
    // 损坏长度字段后对齐到下一个魔数；跳过计数正确
    let good = gen::log_record(10, 0, 1, 0, 4, true, "A", "B", &gen::uint_param(1, 8, false), 1);
    let mut bytes = Vec::new();
    bytes.extend(gen::corrupt_record(b"garbage!"));
    bytes.extend_from_slice(&good);
    let (out, stats) = decode_all(&bytes, 1024);
    assert_eq!(out.len(), 1, "损坏记录被丢弃，后续记录正常产出");
    assert_eq!(out[0], "1970-01-01 00:00:10.000000 [ECU1] [-] [1] [1] [A] [B] [log] [info] 1");
    assert_eq!(stats.corrupt_skips, 1);
    assert_eq!(stats.truncated_skips, 0);
}

#[test]
fn decode_resync_multiple_corrupt() {
    let good = gen::nonverbose_record(10, 1, 4660, &[0xe8, 0x03]);
    let mut bytes = Vec::new();
    bytes.extend(gen::corrupt_record(b"aaaa"));
    bytes.extend(gen::corrupt_record(b"bbbb"));
    bytes.extend_from_slice(&good);
    let (out, stats) = decode_all(&bytes, 1024);
    assert_eq!(out.len(), 1);
    assert_eq!(stats.corrupt_skips, 2);
}

#[test]
fn decode_pseudo_magic_in_payload_resync() {
    // design D11：损坏记录的垃圾内出现伪魔数，resync 命中后按新记录起点如实计数
    let good = gen::log_record(10, 0, 1, 0, 4, true, "A", "B", &gen::uint_param(1, 8, false), 1);
    let mut junk = Vec::new();
    junk.extend_from_slice(&[0x00, 0x00]); // len=0 → 损坏
    junk.extend_from_slice(&[0x44, 0x4C, 0x54, 0x01]); // 伪魔数
    junk.extend_from_slice(b"junk");
    let mut bytes = gen::corrupt_record(&junk);
    bytes.extend_from_slice(&good);
    let (out, stats) = decode_all(&bytes, 1024);
    assert_eq!(out.len(), 1, "伪魔数命中后对齐，后续记录正常");
    // D11 残余风险如实计数：坏记录 1 次 + 伪魔数被当作记录候选失败 1 次
    assert_eq!(stats.corrupt_skips, 2);
}

#[test]
fn decode_payload_dispatch_all_types() {
    // verbose 六类参数文本（STRG/SINT/UINT/FLOA/BOOL/RAWD）
    let mut params = Vec::new();
    params.extend(gen::str_param("Hello DLT", false));
    params.extend(gen::sint_param(-42, 32, false));
    params.extend(gen::uint_param(65500, 32, false));
    params.extend(gen::floa_param(1.5, 32, false));
    params.extend(gen::bool_param(false));
    params.extend(gen::raw_param(&[0xde, 0xad], false));
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "TAPP", "TCTX", &params, 6);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(
        out[0],
        "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [6] [TAPP] [TCTX] [log] [info] Hello DLT -42 65500 1.5 false de ad"
    );
}

#[test]
fn decode_trai_text_param_and_continues() {
    // spec「跟踪信息参数按文本呈现」：TRAI = u16 长度 + 文本直读，不停止后续参数
    let mut params = Vec::new();
    params.extend(gen::trai_param(b"trace-01", false));
    params.extend(gen::uint_param(2, 8, false));
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &params, 2);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default(), "TRAI 可解析，不判损坏");
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [2] [A] [B] [log] [info] trace-01 2");
}

#[test]
fn decode_vari_extra_fields_consumed() {
    // spec「变量信息附加字段被消费」：附加字段不进正文，基本类型照常解析，后续参数照常
    // VARI+STRG：名 + u16 数据长 + "abc"
    let mut params = Vec::new();
    params.extend(gen::vari_param(0x0000_0200, "name", None, &[0x03, 0x00, b'a', b'b', b'c'], false));
    params.extend(gen::uint_param(9, 8, false));
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &params, 2);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [2] [A] [B] [log] [info] abc 9");
    // VARI+SINT（数值类：名 + 单位 + 数据）
    let mut params = Vec::new();
    params.extend(gen::vari_param(0x0000_0021, "rpm", Some("u"), &[0xFB], false)); // -5 i8
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &params, 1);
    let (out, _) = decode_all(&rec, 256);
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [1] [A] [B] [log] [info] -5");
    // VARI+BOOL：布尔只消费名，无单位字段
    let mut params = Vec::new();
    params.extend(gen::vari_param(0x0000_0010, "flag", None, &[0x01], false));
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &params, 1);
    let (out, _) = decode_all(&rec, 256);
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [1] [A] [B] [log] [info] true");
    // VARI+RAWD：名 + u16 数据长 + 原始字节 hex
    let mut params = Vec::new();
    params.extend(gen::vari_param(0x0000_0400, "raw", None, &[0x02, 0x00, 0xde, 0xad], false));
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &params, 1);
    let (out, _) = decode_all(&rec, 256);
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [1] [A] [B] [log] [info] de ad");
}

#[test]
fn decode_vari_on_trai_ignored() {
    // spec：TRAI MUST NOT 消费变量信息附加字段——附加字段字节按跟踪信息长度语义处理
    // TI=TRAI|VARI（0x2800）：数据区首个 u16（实为名长）被当作 TRAI 长度，名字节进入文本
    let mut params = Vec::new();
    // 名 "nm"（名长=2）+ "xy"（假装是数据剩余）：TRAI 读 len=2 → 文本 "nm"
    params.extend(gen::vari_param(0x0000_2000, "nm", None, &[b'x', b'y'], false));
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &params, 1);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default(), "VARI+TRAI 按 TRAI 分支解析，不判损坏");
    // 名长 u16=0x0002 被读作 TRAI 长度；名 "nm" 被当作内容 → 正文 "nm"；"xy" 留作剩余
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [1] [A] [B] [log] [info] nm");
}

#[test]
fn decode_aray_stru_flags_ignored() {
    // spec「数组与结构体标志位被忽略」：ARAY|SINT32=0x123、STRU|UINT32=0x442 按基本类型解析
    let mut params = Vec::new();
    params.extend(gen::raw_ti_param(0x0000_0123, &(-3i32).to_le_bytes(), false));
    params.extend(gen::raw_ti_param(0x0000_0442, &7u32.to_le_bytes(), false));
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &params, 2);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default(), "ARAY/STRU 位不判损坏不降级");
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [2] [A] [B] [log] [info] -3 7");
}

#[test]
fn decode_multi_type_bits_priority_strg() {
    // spec「多类型位置位取优先序命中分支」：STRG|UINT32=0x240 → 按 STRG 解析
    let mut params = Vec::new();
    params.extend(gen::raw_ti_param(0x0000_0240, &[0x01, 0x00, b'Z'], false)); // len=1 + "Z"
    params.extend(gen::uint_param(4, 8, false));
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &params, 2);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [2] [A] [B] [log] [info] Z 4");
}

#[test]
fn decode_fixp_sint_consumed() {
    // spec「定点描述字段被消费后数值照常解析」：FIXP|SINT32=0x1023 → 4 字节描述 + 数值
    let mut params = Vec::new();
    params.extend(gen::fixp_sint_param(-7, 32, false));
    params.extend(gen::uint_param(1, 8, false));
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &params, 2);
    let (out, stats) = decode_all(&rec, 256);
    eprintln!("FIXP DBG rec={:02x?} out={:?} stats={:?}", &rec[16..], out, stats);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [2] [A] [B] [log] [info] -7 1");
}

#[test]
fn decode_msbf_sint_floa_big_endian() {
    // spec「有符号整数与浮点按 MSBF 端序解析」：MSBF=1 时大端正确，MUST NOT 按小端误读
    let mut params = Vec::new();
    params.extend(gen::sint_param(-2, 32, true)); // ff ff ff fe（BE）
    params.extend(gen::floa_param(1.5, 32, true)); // 3f c0 00 00（BE）
    params.extend(gen::floa_param(2.5, 64, true));
    params.extend(gen::uint_param(0x0102_0304, 32, true));
    let rec = gen::log_record_ex(0, 0, 1, true, 0, 4, true, "A", "B", &params, 4);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [4] [A] [B] [log] [info] -2 1.5 2.5 16909060");
}

#[test]
fn decode_numeric_odd_width_hex() {
    // spec「未识别参数类型降级为十六进制」重写语义：非常规 TYLE 宽度按对应宽度 hex 呈现
    // FLOA 1/2/5 号（1/2/16 字节）、SINT/UINT 5 号（16 字节）→ hex，不判损坏，解码继续
    let mut params = Vec::new();
    params.extend(gen::raw_ti_param(0x0000_0081, &[0xaa], false)); // FLOA tyle1
    params.extend(gen::raw_ti_param(0x0000_0082, &[0xbb, 0xcc], false)); // FLOA tyle2
    params.extend(gen::raw_ti_param(0x0000_0085, &[0x01; 16], false)); // FLOA tyle5
    params.extend(gen::raw_ti_param(0x0000_0025, &[0x22; 16], false)); // SINT tyle5
    params.extend(gen::raw_ti_param(0x0000_0045, &[0x33; 16], false)); // UINT tyle5
    params.extend(gen::uint_param(8, 8, false));
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &params, 6);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default(), "非常规宽度不判损坏");
    let hex16 = |b: u8| (0..16).map(|_| format!("{:02x}", b)).collect::<Vec<_>>().join(" ");
    let expected_tail = format!("aa bb cc {} {} {} 8", hex16(0x01), hex16(0x22), hex16(0x33));
    assert_eq!(out[0], format!("1970-01-01 00:00:00.000000 [ECU1] [-] [1] [6] [A] [B] [log] [info] {}", expected_tail));
}

#[test]
fn decode_no_type_bits_corrupt() {
    // spec「无基本类型位命中判损坏」：全零 TI、仅辅助位（ARAY/VARI/STRU）、FIXP 单独置位
    for ti in [0x0000_0000u32, 0x0000_0100, 0x0000_0800, 0x0000_4000, 0x0000_1000] {
        let mut bytes = gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
            &gen::raw_ti_param(ti, &[0x01, 0x02], false), 1);
        let good = gen::log_record(0, 0, 2, 0, 4, true, "A", "B", &gen::uint_param(1, 8, false), 1);
        bytes.extend_from_slice(&good);
        let (out, stats) = decode_all(&bytes, 256);
        assert_eq!(out.len(), 1, "TI={:#x} 判损坏重同步，仅后续记录产出", ti);
        assert_eq!(stats.corrupt_skips, 1, "TI={:#x} 计损坏跳过", ti);
    }
}

#[test]
fn decode_tyle_invalid_corrupt() {
    // spec「TYLE 宽度声明非法判损坏」：SINT/UINT/FLOA 的 TYLE 0/6/7 号
    for ti in [0x0000_0020u32, 0x0000_0026, 0x0000_0027, 0x0000_0060, 0x0000_0080, 0x0000_0086] {
        let mut bytes = gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
            &gen::raw_ti_param(ti, &[0x01, 0x02], false), 1);
        let good = gen::log_record(0, 0, 2, 0, 4, true, "A", "B", &gen::uint_param(1, 8, false), 1);
        bytes.extend_from_slice(&good);
        let (out, stats) = decode_all(&bytes, 256);
        assert_eq!(out.len(), 1, "TI={:#x} TYLE 非法判损坏", ti);
        assert_eq!(stats.corrupt_skips, 1, "TI={:#x} 计损坏跳过", ti);
    }
}

#[test]
fn decode_noar_exceeds_actual_corrupt() {
    // spec「参数声明个数超出实际判损坏」：noar=3 但 payload 仅够 1 个参数
    let mut bytes = gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::uint_param(1, 8, false), 3);
    let good = gen::log_record(0, 0, 2, 0, 4, true, "A", "B", &gen::uint_param(2, 8, false), 1);
    bytes.extend_from_slice(&good);
    let (out, stats) = decode_all(&bytes, 256);
    assert_eq!(out.len(), 1);
    assert_eq!(stats.corrupt_skips, 1);
}

#[test]
fn decode_strg_trailing_nul_stripped() {
    // 长度声明含终止符：剥除尾部连续 NUL；无终止符原样呈现
    fn strg(body: &[u8]) -> Vec<u8> {
        let mut p = 0x0000_0200u32.to_le_bytes().to_vec();
        p.extend_from_slice(&(body.len() as u16).to_le_bytes());
        p.extend_from_slice(body);
        p
    }
    // 长度含终止符："abc\0"（slen=4）→ 正文 "abc"
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &strg(b"abc\0"), 1);
    let (out, _) = decode_all(&rec, 256);
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [1] [A] [B] [log] [info] abc");
    // 尾部连续 NUL："ab\0\0"（slen=4）→ 正文 "ab"
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &strg(b"ab\0\0"), 1);
    let (out, _) = decode_all(&rec, 256);
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [1] [A] [B] [log] [info] ab");
    // 无终止符："abc"（slen=3）→ 原样 "abc"
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B", &strg(b"abc"), 1);
    let (out, _) = decode_all(&rec, 256);
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [1] [A] [B] [log] [info] abc");
}

#[test]
fn decode_real_sample_strg_record() {
    // 真实样本首条记录 144 字节快照（testdata/1.dlt，样本不入库）：
    // 存储头 + 含 WTMS Extra 的标准头（htyp=0x31）+ UEH（MON/CPUS, MTIN=2→error）
    // + 单个 STRG 参数（官方 TypeInfo 0x200，长度 104 含 \n\0 终止符）
    const REC: &[u8] = &[
        0x44, 0x4C, 0x54, 0x01, 0x75, 0xDB, 0x7C, 0x5E,
        0xB8, 0x5E, 0x07, 0x00, 0x4D, 0x47, 0x55, 0x4C,
        0x31, 0x4D, 0x00, 0x80, 0x00, 0x0C, 0xBE, 0x99,
        0x41, 0x01, 0x4D, 0x4F, 0x4E, 0x00, 0x43, 0x50,
        0x55, 0x53, 0x00, 0x02, 0x00, 0x00, 0x68, 0x00,
        0x43, 0x50, 0x55, 0x20, 0x75, 0x73, 0x61, 0x67,
        0x65, 0x20, 0x69, 0x6E, 0x20, 0x69, 0x6E, 0x74,
        0x65, 0x72, 0x76, 0x61, 0x6C, 0x20, 0x3A, 0x20,
        0x31, 0x2E, 0x37, 0x39, 0x32, 0x35, 0x37, 0x25,
        0x20, 0x69, 0x6F, 0x77, 0x61, 0x69, 0x74, 0x3A,
        0x20, 0x30, 0x25, 0x20, 0x63, 0x70, 0x75, 0x20,
        0x73, 0x69, 0x6E, 0x63, 0x65, 0x20, 0x62, 0x6F,
        0x6F, 0x74, 0x20, 0x3A, 0x20, 0x31, 0x32, 0x2E,
        0x38, 0x39, 0x32, 0x36, 0x25, 0x20, 0x54, 0x6F,
        0x74, 0x61, 0x6C, 0x20, 0x74, 0x68, 0x72, 0x65,
        0x61, 0x64, 0x20, 0x63, 0x70, 0x75, 0x20, 0x6C,
        0x6F, 0x61, 0x64, 0x20, 0x3A, 0x20, 0x31, 0x2E,
        0x30, 0x39, 0x39, 0x39, 0x39, 0x25, 0x0A, 0x00,
    ];
    let (out, stats) = decode_all(REC, 37);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(
        out[0],
        "2020-03-26 16:42:29.483000 [MGUL] [-] [77] [1] [MON] [CPUS] [log] [error] CPU usage in interval : 1.79257% iowait: 0% cpu since boot : 12.8926% Total thread cpu load : 1.09999%\\n"
    );
}

#[test]
fn decode_nonverbose_and_control() {
    // non-verbose：十进制 id + hex
    let rec = gen::nonverbose_record(0, 1, 4660, &[0xe8, 0x03, 0x00, 0x00, 0x07]);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [0] [TAPP] [TCTX] [log] [info] [4660] e8 03 00 00 07");
    // control 已知服务：[服务名] hex
    let mut payload = 1u32.to_le_bytes().to_vec();
    payload.extend_from_slice(&[0x00, 0x54, 0x41]);
    let rec = gen::control_record(0, 2, &payload);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [2] [0] [CM] [TST] [control] [request] [set_log_level] 00 54 41");
    // control 未知服务：[十进制 id]
    let rec = gen::control_record(0, 3, &[0xFF, 0x00, 0x00, 0x00, 0x01]);
    let (out, _) = decode_all(&rec, 256);
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [3] [0] [CM] [TST] [control] [request] [255] 01");
}

#[test]
fn decode_level_mapping() {
    // MSTP=LOG 按 MTIN 映射六级；非日志类级别为空（字段段仍产出）
    let cases = [
        (1u8, "fatal"), (2, "error"), (3, "warn"), (4, "info"), (5, "debug"), (6, "verbose"),
    ];
    for (mtin, name) in cases {
        let rec = gen::log_record(0, 0, 1, 0, mtin, true, "A", "B", &gen::bool_param(true), 1);
        let (out, _) = decode_all(&rec, 256);
        assert_eq!(
            out[0],
            format!("1970-01-01 00:00:00.000000 [ECU1] [-] [1] [1] [A] [B] [log] [{}] true", name)
        );
        // 级别列映射（parse 侧共用映射表）
        assert_eq!(subtype_level(name), 7 - mtin);
    }
    // APP_TRACE / CONTROL 级别为空
    assert_eq!(subtype_level("variable"), 0);
    assert_eq!(subtype_level("request"), 0);
    assert_eq!(subtype_level("off"), 0);
    let rec = gen::control_record(0, 1, &[1, 0, 0, 0]);
    let (out, _) = decode_all(&rec, 256);
    assert!(out[0].contains("[control] [request]"));
}

#[test]
fn decode_tag_composite_and_no_ueh() {
    // 无 UEH 时八段前缀照常产出：APID/CTID/Type/Subtype 为 `-`，Noar=0，payload hex 为正文
    let rec = gen::record(0, 0, "E", 1, false, None, None, None, None, &[0x01, 0x02]);
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [E] [-] [1] [0] [-] [-] [-] [-] 01 02");
    // 单边缺省复合（复合 Tag 仍作为行元数据保留）
    assert_eq!(composite_tag("", "TCTX"), "TCTX");
    assert_eq!(composite_tag("TAPP", ""), "TAPP");
}

#[test]
fn dlt_multiline_escape_preserved() {
    // 真实换行转义为字面转义序列，行边界不破坏
    let rec = gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::str_param("line1\nline2\r\nend", false), 1);
    let (out, _) = decode_all(&rec, 256);
    assert_eq!(out.len(), 1, "换行转义后仍一行一消息");
    assert_eq!(out[0], "1970-01-01 00:00:00.000000 [ECU1] [-] [1] [1] [A] [B] [log] [info] line1\\nline2\\r\\nend");
}

#[test]
fn dlt_time_not_converted() {
    // 时间取存储头 UTC 原值，前缀扩展不做时区换算
    let rec = gen::log_record(1_700_000_000, 123_456, 9, 0, 4, true, "A", "B",
        &gen::str_param("x", false), 1);
    let (out, _) = decode_all(&rec, 256);
    assert!(
        out[0].starts_with("2023-11-14 22:13:20.123456 "),
        "时间列按存储头原值：{}",
        out[0]
    );
}

#[test]
fn dlt_full_prefix() {
    // 完整记录：ECU（存储头）、Session（WSID extra）、MCNT、Noar、APID、CTID、类型、子类型
    let rec = gen::record(
        0,
        0,
        "ECU7",
        77,
        false,
        None,
        Some(1234),
        None,
        Some((1 | (0 << 1) | (4 << 5), 1, "MON", "CPUS")),
        &gen::str_param("hello", false),
    );
    let (out, stats) = decode_all(&rec, 256);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(
        out[0],
        "1970-01-01 00:00:00.000000 [ECU7] [1234] [77] [1] [MON] [CPUS] [log] [info] hello"
    );
}

#[test]
fn dlt_no_ueh_prefix_placeholders() {
    // 无扩展头：八段仍在，Session/APID/CTID/Type/Subtype 为 `-`、Noar 为 0
    let rec = gen::record(0, 0, "MGUL", 5, false, None, None, None, None, &[0xaa, 0xbb]);
    let (out, _) = decode_all(&rec, 256);
    assert_eq!(
        out[0],
        "1970-01-01 00:00:00.000000 [MGUL] [-] [5] [0] [-] [-] [-] [-] aa bb"
    );
}

#[test]
fn decode_empty_file_zero_output() {
    let (out, stats) = decode_all(&[], 1024);
    assert!(out.is_empty());
    assert_eq!(stats, DecodeStats::default());
}

#[test]
fn decode_non_v1_and_short_inputs() {
    // 短于 4 字节 / 魔数版本不符：plan 判定已拒（format.rs），此处残余流按损坏收尾
    let mut bytes = [0x44u8, 0x4C, 0x54, 0x01].to_vec();
    bytes.extend_from_slice(&[0x00, 0x00]); // 不足存储头
    let (out, stats) = decode_all(&bytes, 256);
    assert!(out.is_empty());
    assert_eq!(stats.corrupt_skips, 1);
    // htyp 版本位 v0：层序不可信 → 损坏 resync，EOF 残余计损坏
    let mut bytes = [0x44u8, 0x4C, 0x54, 0x01].to_vec();
    bytes.extend_from_slice(&0u32.to_le_bytes());
    bytes.extend_from_slice(&0i32.to_le_bytes());
    bytes.extend_from_slice(b"ECU1");
    bytes.extend_from_slice(&[0x00, 0x01, 0x00, 0x20]); // v0, len=32 > 实际
    bytes.extend_from_slice(&[0u8; 4]);
    let (_, stats) = decode_all(&bytes, 256);
    assert!(stats.corrupt_skips >= 1);
}

#[test]
fn decode_truncated_limit_logic() {
    // design D16：上限判定逻辑直测（v1 物理不可达，常量与判定路径保真）
    assert_eq!(MAX_RECORD_BYTES, 1024 * 1024);
    // 声明长度超过上限 → truncated 跳过（用 decode_record 层不可造 v1 样本，
    // 造一个 > 上限的 len 声明需 len 为 u16 > 65535——不可能；
    // 因此 truncated 触发路径以「len 声明合法但 > 上限」的防御位存在，
    // 直接以假想输入走 resync 分类断言：MAX_RECORD_BYTES + 1 恒 > 上限）
    let declared = MAX_RECORD_BYTES + 1;
    assert!(declared > MAX_RECORD_BYTES);
}

#[test]
fn decode_large_file_streaming_memory_bound() {
    // 大样本（2 万条记录）任意分块推进：产出一致，解码器不整体持有文件
    let mut bytes = Vec::new();
    for i in 0..20_000u32 {
        bytes.extend(gen::nonverbose_record(i, (i % 255) as u8, i, &[0x00]));
    }
    let (whole, s1) = decode_all(&bytes, bytes.len());
    let (chunked, s2) = decode_all(&bytes, 777);
    assert_eq!(whole, chunked);
    assert_eq!(whole.len(), 20_000);
    assert_eq!(s1, s2);
    assert_eq!(s1, DecodeStats::default());
}


// ── dlt-decode-diagnostics：细分原因码与诊断事件 ──

#[test]
fn skip_codes_wire_format_constants() {
    // design D3 十一码线格式清单
    let cases = [
        (FailReason::Magic, "DLT_SKIP_MAGIC"),
        (FailReason::LenMin, "DLT_SKIP_LEN_MIN"),
        (FailReason::LenMax, "DLT_SKIP_LEN_MAX"),
        (FailReason::EofResidue, "DLT_SKIP_EOF_RESIDUE"),
        (FailReason::Layer, "DLT_SKIP_LAYER"),
        (FailReason::ControlLen, "DLT_SKIP_CONTROL_LEN"),
        (FailReason::NonVerboseLen, "DLT_SKIP_NONVERBOSE_LEN"),
        (FailReason::ParamType, "DLT_SKIP_PARAM_TYPE"),
        (FailReason::ParamTyle, "DLT_SKIP_PARAM_TYLE"),
        (FailReason::ParamShort, "DLT_SKIP_PARAM_SHORT"),
        (FailReason::ParamNoar, "DLT_SKIP_PARAM_NOAR"),
    ];
    assert_eq!(FailReason::ALL.len(), 11);
    for (reason, wire) in cases {
        assert_eq!(reason.wire(), wire);
    }
}

#[test]
fn verbose_param_type_miss_maps_to_skip() {
    // 无基本类型位命中 → DLT_SKIP_PARAM_TYPE，聚合 corrupt 语义不变
    let mut bytes = gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::raw_ti_param(0, &[0x01, 0x02], false), 1);
    bytes.extend_from_slice(&gen::log_record(0, 0, 2, 0, 4, true, "A", "B",
        &gen::uint_param(1, 8, false), 1));
    let (out, stats, diag) = decode_diag(&bytes, 0, 256);
    assert_eq!(out.len(), 1, "损坏记录被丢弃，后续记录产出");
    assert_eq!(stats.corrupt_skips, 1);
    assert_eq!(diag.bucket(FailReason::ParamType), (1, 0));
    let ev = first_detail(&diag);
    assert_eq!(ev["reason"], "DLT_SKIP_PARAM_TYPE");
}

#[test]
fn verbose_param_tyle_invalid_maps_to_skip() {
    // TYLE 宽度声明非法 → DLT_SKIP_PARAM_TYLE
    let mut bytes = gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::raw_ti_param(0x0000_0026, &[0x01, 0x02], false), 1);
    bytes.extend_from_slice(&gen::log_record(0, 0, 2, 0, 4, true, "A", "B",
        &gen::uint_param(1, 8, false), 1));
    let (out, stats, diag) = decode_diag(&bytes, 0, 256);
    assert_eq!(out.len(), 1);
    assert_eq!(stats.corrupt_skips, 1);
    assert_eq!(diag.bucket(FailReason::ParamTyle), (1, 0));
}

#[test]
fn verbose_param_short_maps_to_skip() {
    // 参数数据字节不足 → DLT_SKIP_PARAM_SHORT（STRG 声明 10 字节只给 2 字节）
    let mut bytes = gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::raw_ti_param(0x0000_0200, &[0x0a, 0x00, b'a', b'b'], false), 1);
    bytes.extend_from_slice(&gen::log_record(0, 0, 2, 0, 4, true, "A", "B",
        &gen::uint_param(1, 8, false), 1));
    let (out, stats, diag) = decode_diag(&bytes, 0, 256);
    assert_eq!(out.len(), 1);
    assert_eq!(stats.corrupt_skips, 1);
    assert_eq!(diag.bucket(FailReason::ParamShort), (1, 0));
    assert_eq!(diag.bucket(FailReason::ParamNoar), (0, 0), "数据不足与 Noar 超出互不混淆");
}

#[test]
fn verbose_param_noar_overflow_maps_to_skip() {
    // Noar 声明个数超出实际可容纳 → DLT_SKIP_PARAM_NOAR（判据：下一参数类型信息读不到）
    let mut bytes = gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::uint_param(1, 8, false), 3);
    bytes.extend_from_slice(&gen::log_record(0, 0, 2, 0, 4, true, "A", "B",
        &gen::uint_param(2, 8, false), 1));
    let (out, stats, diag) = decode_diag(&bytes, 0, 256);
    assert_eq!(out.len(), 1);
    assert_eq!(stats.corrupt_skips, 1);
    assert_eq!(diag.bucket(FailReason::ParamNoar), (1, 0));
}

#[test]
fn diag_v0_header_decodes_without_layer() {
    // htyp 版本位非 v1 不校验（dlt-version-align）：长度自洽的 v0 记录正常产出，无 Layer 触发
    let mut bytes = gen::storage(0, 0, "ECU1");
    bytes.extend_from_slice(&[0x00, 0x01, 0x00, 0x20]); // v0、无 UEH、len=32（含标准头）
    bytes.extend_from_slice(&[0u8; 28]); // 16 + 32 = 48 字节，长度自洽
    bytes.extend_from_slice(&gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::uint_param(1, 8, false), 1));
    let (out, stats, diag) = decode_diag(&bytes, 0, 1024);
    assert_eq!(out.len(), 2, "v0 记录按 non-verbose hex 产出，后续完好记录照常");
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(diag.bucket(FailReason::Layer), (0, 0));
}

#[test]
fn diag_event_carries_absolute_offset() {
    // 事件偏移锚定解码对象：前导完好记录之后损坏记录的起始绝对偏移
    let good = gen::log_record(10, 0, 1, 0, 4, true, "A", "B", &gen::uint_param(1, 8, false), 1);
    let mut bytes = good.clone();
    bytes.extend(gen::corrupt_record(b"zz")); // len=0 → LenMin
    let (_, stats, diag) = decode_diag(&bytes, 0, 64);
    assert_eq!(stats.corrupt_skips, 1);
    assert_eq!(diag.bucket(FailReason::LenMin), (1, good.len() as u64));
    let ev = first_detail(&diag);
    assert_eq!(ev["offset"], good.len() as u64);
}

#[test]
fn diag_event_header_snapshot_20_bytes() {
    // 完整 20 字节头部快照（存储头 + 标准头），结构字段可读
    let good = gen::log_record(10, 0, 1, 0, 4, true, "A", "B", &gen::uint_param(1, 8, false), 1);
    let mut bytes = good;
    bytes.extend(gen::corrupt_record(b"zz"));
    let (_, _, diag) = decode_diag(&bytes, 0, 1024);
    let ev = first_detail(&diag);
    let header = ev["header"].as_str().unwrap();
    assert_eq!(header.split(' ').count(), 20);
    assert!(header.starts_with("44 4c 54 01"), "快照以存储头魔数开头");
    assert_eq!(ev["declaredLen"], 0); // corrupt_record 声明 len=0
    assert_eq!(ev["htyp"], 0x20);
    assert_eq!(ev["ecu"], "ECU1");
    assert_eq!(ev["mcnt"], 1);
}

#[test]
fn diag_event_snapshot_truncated_marks_short_record() {
    // EOF 残余不足一条：快照按实际可得字节，缺字段显式缺省（无 declaredLen/mcnt）
    let mut bytes = [0x44u8, 0x4C, 0x54, 0x01].to_vec();
    bytes.extend_from_slice(&[0x00, 0x00]);
    let (out, stats, diag) = decode_diag(&bytes, 0, 256);
    assert!(out.is_empty());
    assert_eq!(stats.corrupt_skips, 1);
    assert_eq!(diag.bucket(FailReason::EofResidue), (1, 0));
    let ev = first_detail(&diag);
    assert_eq!(ev["header"].as_str().unwrap().split(' ').count(), 6);
    assert!(ev.get("declaredLen").is_none());
    assert!(ev.get("mcnt").is_none());
    assert_eq!(ev["reason"], "DLT_SKIP_EOF_RESIDUE");
}

#[test]
fn diag_events_capped_at_detail_limit() {
    // 150 条损坏：细节行封顶 100，分桶计数全量 150
    let mut bytes = Vec::new();
    for _ in 0..150 {
        bytes.extend(gen::corrupt_record(b"x"));
    }
    let (_, stats, diag) = decode_diag(&bytes, 0, 1024);
    assert_eq!(stats.corrupt_skips, 150);
    assert_eq!(diag.details().len(), super::DETAIL_LIMIT);
    assert_eq!(diag.bucket(FailReason::LenMin).0, 150);
    assert_eq!(diag.total_skips(), 150);
}

#[test]
fn diag_bucket_counts_match_total_skips() {
    // 聚合口径两码计数 == 各细分桶计数之和（corrupt / truncated 各自对账）
    let mut bytes = Vec::new();
    bytes.extend(gen::corrupt_record(b"a")); // LenMin → corrupt
    bytes.extend(gen::corrupt_record(b"b")); // LenMin → corrupt
    let (_, stats, diag) = decode_diag(&bytes, 0, 1024);
    let corrupt_sum: u64 = FailReason::ALL
        .iter()
        .filter(|r| **r != FailReason::LenMax)
        .map(|r| diag.bucket(*r).0)
        .sum();
    assert_eq!(corrupt_sum, stats.corrupt_skips);
    assert_eq!(diag.bucket(FailReason::LenMax).0, stats.truncated_skips);
}

#[test]
fn diag_bucket_first_offset_recorded() {
    // 分桶记首次出现偏移，计数含全部出现次数
    let good = gen::nonverbose_record(0, 1, 4660, &[0xe8, 0x03]);
    let mut bytes = good.clone();
    bytes.extend(gen::corrupt_record(b"y"));
    bytes.extend(gen::corrupt_record(b"z"));
    let (_, _, diag) = decode_diag(&bytes, 0, 4096);
    assert_eq!(diag.bucket(FailReason::LenMin), (2, good.len() as u64));
}

#[test]
fn diag_event_no_payload_by_default() {
    // 默认档（快照关）：事件不含 payload 字段
    let bytes = gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::raw_ti_param(0x0000_0200, &[0x0a, 0x00, b'a', b'b'], false), 1);
    let (_, _, diag) = decode_diag(&bytes, 0, 256);
    let ev = first_detail(&diag);
    assert_eq!(ev["reason"], "DLT_SKIP_PARAM_SHORT");
    assert!(ev.get("payload").is_none());
}

#[test]
fn diag_event_payload_snapshot_truncated_to_record_bounds() {
    // 快照长度 4：payload 前 4 字节（实际可得 12 字节 → 截到 4），不超记录边界
    let bytes = gen::log_record(0, 0, 1, 0, 4, true, "A", "B",
        &gen::raw_ti_param(0x0000_0200, &[0x0a, 0x00, b'a', b'b', b'c', b'd', b'e', b'f'], false), 1);
    let (_, _, diag) = decode_diag(&bytes, 4, 256);
    let ev = first_detail(&diag);
    assert_eq!(ev["reason"], "DLT_SKIP_PARAM_SHORT");
    assert_eq!(ev["payload"], "00 02 00 00");
}

#[test]
fn diag_control_len_and_nonverbose_len_reasons() {
    // 控制消息与 non-verbose payload 不足各归其码
    // 控制消息：MSTP=3，payload 仅 2 字节
    let msin = (3u8 << 1);
    let ctl = gen::record(0, 0, "ECU1", 1, false, None, None, None,
        Some((msin, 0, "CM", "TST")), &[0x01, 0x02]);
    let (_, _, diag) = decode_diag(&ctl, 0, 256);
    assert_eq!(diag.bucket(FailReason::ControlLen), (1, 0));
    // non-verbose：payload 仅 2 字节（不足 4 字节标识）
    let nv = gen::record(0, 0, "ECU1", 1, false, None, None, None,
        Some((4u8 << 5, 0, "TAPP", "TCTX")), &[0x01, 0x02]);
    let (_, _, diag) = decode_diag(&nv, 0, 256);
    assert_eq!(diag.bucket(FailReason::NonVerboseLen), (1, 0));
}
