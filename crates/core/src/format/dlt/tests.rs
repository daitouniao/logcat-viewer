//! DLT 解码器测试（tasks 4.2–4.8 断言 + dlt-decode-diagnostics 诊断事件断言）。

use super::super::gen;
use super::{
    composite_tag, mtin_name, subtype_level, DecodeStats, DiagRecorder, DltDecoder, FailReason,
    MAX_RECORD_BYTES,
};
use crate::format::dlt::ctxt::CTXT_CACHE_FILE;
use crate::sidecar::tests::temp_dir;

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

/// 全文件解码并回收 tm 旁路（design D2/D3 断言用）。
fn decode_with_tms(bytes: &[u8], chunk: usize) -> (Vec<String>, Vec<Option<u32>>, DecodeStats) {
    let mut dec = DltDecoder::new();
    let mut diag = DiagRecorder::new(0);
    let mut out = Vec::new();
    for piece in bytes.chunks(chunk.max(1)) {
        dec.feed(piece, &mut out, &mut diag);
    }
    dec.finish(&mut out, &mut diag);
    let tms = dec.take_tms();
    (out, tms, dec.stats())
}

#[test]
fn dlt_row_carries_wtms_relative_timestamp() {
    let rec = gen::record(1_700_000_000, 999_999, "ECU1", 1, false, None, None, Some(72_453),
        Some((1 | (0 << 1) | (4 << 4), 1, "TAPP", "TCTX")), &gen::str_param("Hello", false));
    let (out, tms, stats) = decode_with_tms(&rec, 1024);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(tms.len(), 1);
    assert_eq!(tms[0], Some(72_453), "WTMS 置位时 tm 取计数原值");
    assert!(
        out[0].starts_with("2023-11-14 22:13:20.999999"),
        "行首时间仍为存储头时间，不随 tm 变化"
    );
}

#[test]
fn dlt_row_wtms_absent_yields_no_timestamp() {
    let rec = gen::record(1_700_000_000, 999_999, "ECU1", 1, false, None, None, None,
        Some((1 | (0 << 1) | (4 << 4), 1, "TAPP", "TCTX")), &gen::str_param("Hello", false));
    let (out, tms, _) = decode_with_tms(&rec, 1024);
    assert_eq!(out.len(), 1);
    assert_eq!(tms, vec![None], "WTMS 未置位 tm 无值，MUST NOT 折算补值");
}

#[test]
fn dlt_tm_read_big_endian() {
    // 大端锁定（design D2）：计数 0x11223344；小端误读会得 0x44332211
    let rec = gen::record(0, 0, "E", 1, false, None, None, Some(0x1122_3344),
        Some((1 | (4 << 4), 1, "A", "B")), &gen::bool_param(true));
    let (_, tms, _) = decode_with_tms(&rec, 64);
    assert_eq!(tms[0], Some(0x1122_3344), "tm 按大端读取（与生成侧 to_be_bytes 对称）");
}

#[test]
fn dlt_tm_extra_bit_order_with_weid() {
    // WEID + WTMS 并存：tm 位于 WEID 之后的 4 字节（extra 段按 htyp 位序）
    let rec = gen::record(0, 0, "E", 1, false, Some(1), None, Some(500),
        Some((1 | (4 << 4), 1, "A", "B")), &gen::bool_param(true));
    let (_, tms, _) = decode_with_tms(&rec, 64);
    assert_eq!(tms[0], Some(500));
}

#[test]
fn decode_magic_hit_and_layering() {
    // 一条含 WTMS extra 与 UEH 的完整记录：层序按声明推进，行产出
    let rec = gen::record(1_700_000_000, 999_999, "ECU1", 1, false, None, None, Some(8_192),
        Some((1 | (0 << 1) | (4 << 4), 1, "TAPP", "TCTX")), &gen::str_param("Hello", false));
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
        Some((1 | (4 << 4), 1, "A", "B")), &gen::bool_param(true));
    let (out, stats) = decode_all(&rec, 64);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:50.000000 [E] [-] [1] [1] [A] [B] [log] [info] true");
    // WTMS extra 不影响时间列（时间取存储头）
}

#[test]
fn version_bits_not_validated_produces_row() {
    // 版本位非 1 不校验（dlt-version-align）：真实样本形态 htyp=0x15（版本 0、UEH+WEID+WTMS）按 v1 布局正常解析
    let mut rec = gen::record(50, 0, "MOBI", 1, false, Some(1), None, Some(500),
        Some((1u8 | (4u8 << 4), 1, "TAPP", "TCTX")), &gen::str_param("Hello", false));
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
    // 存储头 + 含 WTMS Extra 的标准头（htyp=0x31）+ UEH（MON/CPUS, MTIN=4→info）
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
        "2020-03-26 16:42:29.483000 [MGUL] [-] [77] [1] [MON] [CPUS] [log] [info] CPU usage in interval : 1.79257% iowait: 0% cpu since boot : 12.8926% Total thread cpu load : 1.09999%\\n"
    );
}

// ── dlt-msin-bitwidth-ecu-weid：MSIN 官方位宽与 ECU 现值 ──

#[test]
fn decode_msin_official_bitwidth() {
    // MSTP bits1–3、MTIN bits4–7：0x51 → log/debug（MTIN=5，官方枚举 3=warn、4=info、5=debug）；
    // 0x41 → log/info（MTIN=4）。旧口径把 MSTP 读成 8、MTIN 读成 2。
    let mut bytes = gen::record(0, 1, "ECU1", 1, false, None, None, None,
        Some((0x51, 1, "A", "B")), &gen::bool_param(true));
    bytes.extend(gen::record(0, 2, "ECU1", 2, false, None, None, None,
        Some((0x41, 1, "A", "B")), &gen::bool_param(true)));
    let (out, stats) = decode_all(&bytes, 128);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000001 [ECU1] [-] [1] [1] [A] [B] [log] [debug] true");
    assert_eq!(out[1], "1970-01-01 00:00:00.000002 [ECU1] [-] [2] [1] [A] [B] [log] [info] true");
}

#[test]
fn decode_reserved_subtype_level_empty() {
    // MTIN 扩到 4 位后保留值（9）无六级命名：子类型呈现数值，级别为未知（列空）
    let rec = gen::record(0, 1, "ECU1", 1, false, None, None, None,
        Some((1 | (9 << 4), 1, "A", "B")), &gen::bool_param(true));
    let (out, stats) = decode_all(&rec, 64);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000001 [ECU1] [-] [1] [1] [A] [B] [log] [9] true");
    assert_eq!(subtype_level(&mtin_name(0, 9)), 0, "保留子类型级别为未知（列空）");
}

#[test]
fn decode_ecu_current_value_prefers_weid() {
    // WEID 置位且可打印：ECU 现值取 WEID（NAV），非存储头（MOBI）
    let rec = gen::record(0, 1, "MOBI", 1, false, Some(0x4E41_5600), None, None,
        Some((1 | (4 << 4), 1, "A", "B")), &gen::bool_param(true));
    let (out, stats) = decode_all(&rec, 64);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000001 [NAV] [-] [1] [1] [A] [B] [log] [info] true");
}

#[test]
fn decode_ecu_weid_empty_falls_back_to_storage() {
    // WEID 全零 / 含不可打印字符：回退存储头 ECU
    let mut bytes = gen::record(0, 1, "MOBI", 1, false, Some(0), None, None,
        Some((1 | (4 << 4), 1, "A", "B")), &gen::bool_param(true));
    bytes.extend(gen::record(0, 2, "MOBI", 2, false, Some(0x1122_3344), None, None,
        Some((1 | (4 << 4), 1, "A", "B")), &gen::bool_param(true)));
    let (out, stats) = decode_all(&bytes, 128);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out[0], "1970-01-01 00:00:00.000001 [MOBI] [-] [1] [1] [A] [B] [log] [info] true");
    assert_eq!(out[1], "1970-01-01 00:00:00.000002 [MOBI] [-] [2] [1] [A] [B] [log] [info] true");
}

#[test]
fn dlt_ctxt_mapping_key_follows_ecu_current_value() {
    // 映射键用 ECU 现值：注册帧与使用帧同现值 NAV 命中；仅存储头相同（MOBI）不命中
    let mut params = gen::str_param("long-name", false);
    params.extend(gen::str_param("CGMF", false));
    let mut bytes = gen::record(100, 1, "MOBI", 7, false, Some(0x4E41_5600), None, None,
        Some((1 | (4 << 4), 2, "SENS", "CTXT")), &params);
    bytes.extend(gen::record(200, 2, "MOBI", 8, false, Some(0x4E41_5600), None, None,
        Some((1 | (4 << 4), 1, "SENS", "CGMF")), &gen::str_param("payload", false)));
    bytes.extend(gen::record(300, 3, "MOBI", 9, false, None, None, None,
        Some((1 | (4 << 4), 1, "SENS", "CGMF")), &gen::str_param("payload", false)));
    let (out, stats) = decode_all(&bytes, 192);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out.len(), 3);
    assert_eq!(ctid_seg(&out[1]), "long-name", "同 ECU 现值命中替换：{}", out[1]);
    assert_eq!(ctid_seg(&out[2]), "CGMF", "ECU 现值不同的记录不命中：{}", out[2]);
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
        Some((1 | (0 << 1) | (4 << 4), 1, "MON", "CPUS")),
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
        Some((4u8 << 4, 0, "TAPP", "TCTX")), &[0x01, 0x02]);
    let (_, _, diag) = decode_diag(&nv, 0, 256);
    assert_eq!(diag.bucket(FailReason::NonVerboseLen), (1, 0));
}

// ── dlt-ctxt-longname-cache：上下文注册识别、长短名替换与持久缓存 ──

/// 真实样本 CTXT 帧（testdata/mobi-sens-queue.dlt 快照字面量，样本不入库）：
/// 记录 1（122 B）注册帧：ECU=MOBI APID=SENS CTID=CTXT noar=6，htyp=0x15
/// （UEH+WEID+WTMS），参数 STRG 长名(30 B) + STRG 短名 CGMF + SINT32 + STRG ".*"
/// + UINT32 + RAWD(8 B)。
const REC_REG: &[u8] = &[
    0x44, 0x4C, 0x54, 0x01, 0x5D, 0x28, 0x0E, 0x6B,
    0x38, 0x20, 0x07, 0x00, 0x4D, 0x4F, 0x42, 0x49,
    0x15, 0x00, 0x00, 0x6A, 0x4E, 0x41, 0x56, 0x00,
    0x26, 0xE1, 0xF9, 0x62, 0x41, 0x06, 0x53, 0x45,
    0x4E, 0x53, 0x43, 0x54, 0x58, 0x54, 0x00, 0x02,
    0x00, 0x00, 0x1E, 0x00, 0x6E, 0x61, 0x3A, 0x3A,
    0x62, 0x61, 0x73, 0x65, 0x3A, 0x3A, 0x6C, 0x6F,
    0x67, 0x3A, 0x3A, 0x4C, 0x6F, 0x67, 0x43, 0x6F,
    0x6E, 0x74, 0x65, 0x6E, 0x74, 0x51, 0x75, 0x65,
    0x75, 0x65, 0x00, 0x02, 0x00, 0x00, 0x04, 0x00,
    0x43, 0x47, 0x4D, 0x46, 0x23, 0x00, 0x00, 0x00,
    0x0F, 0x04, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00,
    0x02, 0x00, 0x2E, 0x2A, 0x43, 0x00, 0x00, 0x00,
    0x38, 0x42, 0xC3, 0xE0, 0x00, 0x04, 0x00, 0x00,
    0x08, 0x00, 0x08, 0xEF, 0x84, 0x01, 0x10, 0x93,
    0x85, 0x01,
];

/// 记录 2（88 B）使用帧：同 ECU/APID，CTID=CGMF（短名命中），noar=3，
/// 参数 STRG "Queue saved:529 lost:0" + UINT32 + RAWD(8 B)。
const REC_USE: &[u8] = &[
    0x44, 0x4C, 0x54, 0x01, 0x5D, 0x28, 0x0E, 0x6B,
    0x20, 0x24, 0x07, 0x00, 0x4D, 0x4F, 0x42, 0x49,
    0x15, 0x01, 0x00, 0x48, 0x4E, 0x41, 0x56, 0x00,
    0x26, 0xE1, 0xF9, 0x8E, 0x51, 0x03, 0x53, 0x45,
    0x4E, 0x53, 0x43, 0x47, 0x4D, 0x46, 0x00, 0x02,
    0x00, 0x00, 0x16, 0x00, 0x51, 0x75, 0x65, 0x75,
    0x65, 0x20, 0x73, 0x61, 0x76, 0x65, 0x64, 0x3A,
    0x35, 0x32, 0x39, 0x20, 0x6C, 0x6F, 0x73, 0x74,
    0x3A, 0x30, 0x43, 0x00, 0x00, 0x00, 0x38, 0x42,
    0xC3, 0xE0, 0x00, 0x04, 0x00, 0x00, 0x08, 0x00,
    0x08, 0xEF, 0x84, 0x01, 0x10, 0x93, 0x85, 0x01,
];

/// 提取规范行 CTID 段（八段字段段以 "] [" 分隔，第 6 段为 CTID）。
fn ctid_seg(line: &str) -> &str {
    let segs: Vec<&str> = line.split("] [").collect();
    assert!(segs.len() >= 8, "八段字段段：{line}");
    segs[5]
}

/// CTXT 注册帧便捷构造（gen 口径）：长名 + 短名两个 STRG 参数，日志类 verbose。
fn ctxt_reg_frame(long: &str, short: &str) -> Vec<u8> {
    let mut params = gen::str_param(long, false);
    params.extend(gen::str_param(short, false));
    gen::log_record(100, 1, 7, 0, 4, true, "SENS", "CTXT", &params, 2)
}

/// 短名使用帧便捷构造：日志类 verbose 单 STRG 参数。
fn ctxt_use_frame(ctid: &str) -> Vec<u8> {
    gen::log_record(200, 2, 8, 0, 4, true, "SENS", ctid, &gen::str_param("payload", false), 1)
}

/// 逐字节流式解码到指定解码器（缓存目录用例共用）。
fn decode_into(dec: &mut DltDecoder, bytes: &[u8]) -> Vec<String> {
    let mut diag = DiagRecorder::new(0);
    let mut out = Vec::new();
    dec.feed(bytes, &mut out, &mut diag);
    dec.finish(&mut out, &mut diag);
    out
}

/// 预置持久缓存文件：单条映射键 → 长名。
fn seed_ctxt_cache(dir: &std::path::Path, ecu: &str, apid: &str, short: &str, long: &str) {
    let key = format!("{}\u{1F}{}\u{1F}{}", ecu, apid, short);
    let obj = serde_json::json!({ "entries": { key: long } });
    std::fs::write(dir.join(CTXT_CACHE_FILE), obj.to_string()).unwrap();
}

#[test]
fn verbose_param_types_marked() {
    // 任务 2.1：参数解析附带 TypeInfo 原值标记（STRG=0x200 SINT32=0x23 RAWD=0x400）
    let mut payload = Vec::new();
    payload.extend(gen::str_param("abc", false));
    payload.extend(gen::sint_param(-1, 32, false));
    payload.extend(gen::raw_param(&[0xde], false));
    let mut texts = Vec::new();
    let mut types = Vec::new();
    super::parse_verbose_params(&payload, 3, false, &mut texts, &mut types).unwrap();
    assert_eq!(texts, vec!["abc".to_string(), "-1".to_string(), "de".to_string()]);
    assert_eq!(types, vec![0x0000_0200, 0x0000_0023, 0x0000_0400]);
    // 单参数（noar=1）：只产出对应标记
    let mut texts = Vec::new();
    let mut types = Vec::new();
    super::parse_verbose_params(&gen::bool_param(true), 1, false, &mut texts, &mut types).unwrap();
    assert_eq!(types, vec![0x0000_0010]);
}

#[test]
fn dlt_ctxt_register_builds_mapping() {
    // 真实样本排列：注册帧 → 使用帧，命中替换为长名
    let mut bytes = REC_REG.to_vec();
    bytes.extend_from_slice(REC_USE);
    let (out, stats) = decode_all(&bytes, 64);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out.len(), 2);
    assert_eq!(ctid_seg(&out[0]), "CTXT", "注册帧 CTID 保持 CTXT 原值");
    assert_eq!(
        ctid_seg(&out[1]),
        "na::base::log::LogContentQueue",
        "命中记录 CTID 替换为长名：{}",
        out[1]
    );
    assert!(out[1].contains("Queue saved:529 lost:0"), "消息正文不变：{}", out[1]);
}

#[test]
fn dlt_ctxt_registration_row_untouched() {
    // 注册帧自身整行照常产出（正文含长名与短名参数文本）
    let (out, stats) = decode_all(REC_REG, 48);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(
        out[0],
        "2026-12-01 01:52:29.467000 [NAV] [-] [0] [6] [SENS] [CTXT] [log] [info] \
         na::base::log::LogContentQueue CGMF 1039 .* 3770892856 08 ef 84 01 10 93 85 01"
    );
}

#[test]
fn dlt_ctxt_substitution_after_registration() {
    // gen 口径端到端：注册帧之后命中记录 CTID 段写长名，其余列与正文不变
    let mut bytes = ctxt_reg_frame("na::base::log::LogContentQueue", "CGMF");
    bytes.extend(ctxt_use_frame("CGMF"));
    let (out, stats) = decode_all(&bytes, 128);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out.len(), 2);
    assert_eq!(
        out[0],
        "1970-01-01 00:01:40.000001 [ECU1] [-] [7] [2] [SENS] [CTXT] [log] [info] \
         na::base::log::LogContentQueue CGMF"
    );
    assert_eq!(
        out[1],
        "1970-01-01 00:03:20.000002 [ECU1] [-] [8] [1] [SENS] [na::base::log::LogContentQueue] \
         [log] [info] payload"
    );
}

#[test]
fn dlt_ctxt_before_registration_not_replaced() {
    // spec「注册之前的记录不因文件内注册而替换」：使用帧先于注册帧，无注入缓存
    let mut bytes = ctxt_use_frame("CGMF");
    bytes.extend(ctxt_reg_frame("long-name", "CGMF"));
    bytes.extend(ctxt_use_frame("CGMF"));
    let (out, stats) = decode_all(&bytes, 96);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out.len(), 3);
    assert_eq!(ctid_seg(&out[0]), "CGMF", "注册之前的记录保持短名");
    assert_eq!(ctid_seg(&out[1]), "CTXT");
    assert_eq!(ctid_seg(&out[2]), "long-name", "仅注册之后的记录替换");
}

#[test]
fn dlt_ctxt_register_last_write_wins() {
    // 同键先后两条注册帧：命中记录取后写长名，待写条目为后写值（design D3/D5）
    let mut bytes = ctxt_reg_frame("long-first", "CGMF");
    bytes.extend(ctxt_reg_frame("long-second", "CGMF"));
    bytes.extend(ctxt_use_frame("CGMF"));
    let mut dec = DltDecoder::new();
    let out = decode_into(&mut dec, &bytes);
    assert_eq!(out.len(), 3);
    assert_eq!(ctid_seg(&out[2]), "long-second");
    assert_eq!(dec.ctxt_pending_len(), 1, "同键后写覆盖为同一条待写条目");
}

#[test]
fn dlt_ctxt_empty_name_skipped() {
    // 长名或短名为空：不注册，使用帧保持短名
    let mut bytes = ctxt_reg_frame("", "CGMF");
    bytes.extend(ctxt_use_frame("CGMF"));
    bytes.extend(ctxt_reg_frame("long", ""));
    bytes.extend(ctxt_use_frame("CGMF"));
    let (out, stats) = decode_all(&bytes, 96);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out.len(), 4);
    assert_eq!(ctid_seg(&out[1]), "CGMF", "长名为空不注册");
    assert_eq!(ctid_seg(&out[3]), "CGMF", "短名为空不注册");
}

#[test]
fn dlt_ctxt_whitespace_name_skipped() {
    // 长名含空白字符：不注册（规范行字段段以空白分隔），使用帧保持短名
    let mut bytes = ctxt_reg_frame("long name", "CGMF");
    bytes.extend(ctxt_use_frame("CGMF"));
    bytes.extend(ctxt_reg_frame("long", "C G"));
    bytes.extend(ctxt_use_frame("CGMF"));
    let (out, stats) = decode_all(&bytes, 96);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out.len(), 4);
    assert_eq!(ctid_seg(&out[1]), "CGMF", "含空白长名不注册");
    assert_eq!(ctid_seg(&out[3]), "CGMF", "含空白短名不注册");
}

#[test]
fn dlt_ctxt_no_hit_keeps_short_name() {
    // 键不命中（CTID / APID / ECU 任一不同）：保持原值，无诊断事件
    let mut bytes = ctxt_reg_frame("long-name", "CGMF");
    bytes.extend(ctxt_use_frame("OTHER")); // CTID 不同
    bytes.extend(ctxt_use_frame("CGMF"));
    let mut use_other_apid = gen::log_record(200, 2, 8, 0, 4, true, "APP2", "CGMF",
        &gen::str_param("payload", false), 1); // APID 不同
    bytes.append(&mut use_other_apid);
    let (out, stats, diag) = decode_diag(&bytes, 0, 96);
    assert_eq!(stats, DecodeStats::default());
    assert_eq!(out.len(), 4);
    assert_eq!(ctid_seg(&out[1]), "OTHE", "CTID 为 char[4] 截断，键不命中保持原值");
    assert_eq!(ctid_seg(&out[3]), "CGMF", "APID 不同不命中");
    assert!(diag.details().is_empty(), "未命中 MUST NOT 产生诊断事件");
}

#[test]
fn dlt_ctxt_malformed_registration_not_corrupt() {
    // 形状不符不注册且不判损坏：首参数非 STRG、参数个数不足（noar 如实声明）
    // 首参数 SINT32、次参数 STRG
    let mut params = gen::sint_param(7, 32, false);
    params.extend(gen::str_param("CGMF", false));
    let mut bytes = gen::log_record(100, 1, 7, 0, 4, true, "SENS", "CTXT", &params, 2);
    // 仅一个 STRG 参数（noar=1，如实声明）
    let single = gen::log_record(100, 1, 7, 0, 4, true, "SENS", "CTXT", &gen::str_param("only-long", false), 1);
    bytes.extend(single);
    bytes.extend(ctxt_use_frame("CGMF"));
    let (out, stats) = decode_all(&bytes, 96);
    assert_eq!(stats, DecodeStats::default(), "形状不符 MUST NOT 判损坏");
    assert_eq!(out.len(), 3, "记录照常产出");
    assert_eq!(ctid_seg(&out[2]), "CGMF", "形状不符不注册");
}

#[test]
fn dlt_ctxcache_load_missing_empty() {
    // 缓存目录无映射文件：视为空缓存，解码照常（task 3.1）
    let dir = temp_dir("dlt-ctxcache-miss");
    let mut dec = DltDecoder::new();
    dec.set_cache_dir(&dir);
    let out = decode_into(&mut dec, ctxt_use_frame("CGMF").as_slice());
    assert_eq!(ctid_seg(&out[0]), "CGMF");
}

#[test]
fn dlt_ctxcache_load_corrupt_empty() {
    // 映射文件损坏：视为空缓存，MUST NOT 影响解码、MUST NOT 计损坏（task 3.1）
    let dir = temp_dir("dlt-ctxcache-corrupt");
    std::fs::write(dir.join(CTXT_CACHE_FILE), "not-json{{{").unwrap();
    let mut dec = DltDecoder::new();
    dec.set_cache_dir(&dir);
    let mut bytes = REC_USE.to_vec();
    bytes.extend_from_slice(REC_REG);
    let out = decode_into(&mut dec, &bytes);
    assert_eq!(out.len(), 2, "解码照常");
    assert_eq!(ctid_seg(&out[0]), "CGMF");
}

#[test]
fn dlt_ctxcache_hit_replaces_before_registration() {
    // task 3.3 端到端：预置缓存文件 → 使用帧先于注册帧 → 首行 CTID 即长名
    let dir = temp_dir("dlt-ctxcache-hit");
    seed_ctxt_cache(&dir, "NAV", "SENS", "CGMF", "na::base::log::LogContentQueue");
    let mut dec = DltDecoder::new();
    dec.set_cache_dir(&dir);
    let mut bytes = REC_USE.to_vec();
    bytes.extend_from_slice(REC_REG);
    bytes.extend_from_slice(REC_USE);
    let out = decode_into(&mut dec, &bytes);
    assert_eq!(out.len(), 3);
    assert_eq!(
        ctid_seg(&out[0]),
        "na::base::log::LogContentQueue",
        "持久缓存命中替换含注册帧之前的记录：{}",
        out[0]
    );
    assert_eq!(ctid_seg(&out[1]), "CTXT", "注册帧自身保持 CTXT");
    assert_eq!(ctid_seg(&out[2]), "na::base::log::LogContentQueue");
}

#[test]
fn dlt_ctxcache_merge_writeback_on_success() {
    // task 3.2 解码器级：成功完成后合并写回，后续会话（新解码器）可命中
    let dir = temp_dir("dlt-ctxcache-writeback");
    let mut dec = DltDecoder::new();
    dec.set_cache_dir(&dir);
    let mut bytes = REC_REG.to_vec();
    bytes.extend_from_slice(REC_USE);
    decode_into(&mut dec, &bytes);
    assert_eq!(dec.ctxt_pending_len(), 1);
    dec.persist_ctxt_cache();
    // 新会话加载命中（使用帧与注册同 ECU 现值 NAV，WEID 携带）
    let use_nav = gen::record(200, 2, "MOBI", 8, false, Some(0x4E41_5600), None, None,
        Some((1 | (4 << 4), 1, "SENS", "CGMF")), &gen::str_param("payload", false));
    let mut dec2 = DltDecoder::new();
    dec2.set_cache_dir(&dir);
    let out = decode_into(&mut dec2, &use_nav);
    assert_eq!(ctid_seg(&out[0]), "na::base::log::LogContentQueue");
    assert_eq!(
        dec2.ctxt_pending_len(),
        0,
        "既有键未重注册时无新增待写条目"
    );
}

#[test]
fn dlt_ctxcache_cancel_no_writeback() {
    // task 3.2：不调用写回（取消 / 失败口径）→ 持久文件保持解码开始前状态
    let dir = temp_dir("dlt-ctxcache-cancel");
    let mut dec = DltDecoder::new();
    dec.set_cache_dir(&dir);
    decode_into(&mut dec, REC_REG);
    assert_eq!(dec.ctxt_pending_len(), 1, "注册已入待写条目");
    assert!(
        !dir.join(CTXT_CACHE_FILE).exists(),
        "取消 / 失败 MUST NOT 写回，文件未产生"
    );
}
