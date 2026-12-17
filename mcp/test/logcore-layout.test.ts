/**
 * 页布局 v4 解码测试。
 *
 * 直接按 `crates/core/src/page.rs` 的编码逻辑合成缓冲，验证解码器与引擎
 * 布局的逐字段对齐；幻数不符、版本不符、缓冲截断、表计数不一致均须抛布局错误。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import {
  decodePage,
  HEADER_BYTES,
  PageLayoutError,
  PageLayoutVersionError,
  ROW_RECORD_BYTES,
  VERSION,
} from '../src/logcore/layout.js';

const MAGIC_LE = [0x4c, 0x50, 0x41, 0x47]; // "LPAG" 小端字节序

interface EncodedRow {
  docRow: number;
  level: number;
  pid: number;
  tid: number;
  moff: number;
  crashKind: number | null;
  text: string;
  tag: number;
  exc: number;
  pkg: number;
  ecu?: number;
  apid?: number;
  ctid?: number;
  type?: number;
  subtype?: number;
  session?: number | null;
  mcnt?: number;
  noar?: number;
  /** DLT 时间戳整数秒（自 UTC 纪元）；非 DLT 行缺省。 */
  tsSecs?: number;
  /** DLT 时间戳微秒；非 DLT 行缺省。 */
  tsMicros?: number;
  /** DLT 相对时间戳计数（0.1ms）；hasTm 为假时缺省（值为 0 也无效）。 */
  tm?: number;
  /** 相对时间戳存在标志；缺省为 false。 */
  hasTm?: boolean;
}

const NO_REF = 0xffff_ffff;

/** 依引擎编码逻辑合成一页（见 page.rs encode_page）。 */
function encodePage(rows: EncodedRow[]): Uint8Array {
  const tagTable = collectTable(rows.map((r) => r.tag));
  const excTable = collectTable(rows.map((r) => r.exc));
  const pkgTable = collectTable(rows.map((r) => r.pkg));
  const ecuTable = collectTable(rows.map((r) => r.ecu ?? NO_REF));
  const apidTable = collectTable(rows.map((r) => r.apid ?? NO_REF));
  const ctidTable = collectTable(rows.map((r) => r.ctid ?? NO_REF));
  const typeTable = collectTable(rows.map((r) => r.type ?? NO_REF));
  const subtypeTable = collectTable(rows.map((r) => r.subtype ?? NO_REF));
  const encoder = new TextEncoder();
  const texts = rows.map((r) => encoder.encode(r.text));
  const textBytes = texts.reduce((sum, t) => sum + t.length, 0);

  const header = new Uint8Array(HEADER_BYTES);
  const view = new DataView(header.buffer);
  header.set(MAGIC_LE, 0);
  view.setUint32(4, VERSION, true); // version
  view.setUint32(8, rows.length, true);
  view.setUint32(12, rows.length > 0 ? 0 : 0, true); // ordStart
  view.setUint32(16, tagTable.length, true);
  view.setUint32(20, excTable.length, true);
  view.setUint32(24, pkgTable.length, true);
  view.setBigUint64(28, BigInt(textBytes), true);
  view.setUint32(36, ecuTable.length, true);
  view.setUint32(40, apidTable.length, true);
  view.setUint32(44, ctidTable.length, true);
  view.setUint32(48, typeTable.length, true);
  view.setUint32(52, subtypeTable.length, true);

  const records = new Uint8Array(rows.length * ROW_RECORD_BYTES);
  const recordView = new DataView(records.buffer);
  let textOff = 0;
  rows.forEach((row, index) => {
    const base = index * ROW_RECORD_BYTES;
    recordView.setUint32(base, row.docRow, true);
    records[base + 4] = row.level;
    records[base + 5] =
      (row.crashKind === null ? 0 : 0x01) | (row.session == null ? 0 : 0x04) |
      (row.hasTm ? 0x08 : 0);
    records[base + 6] = row.crashKind ?? 0;
    records[base + 7] = 0;
    recordView.setInt32(base + 8, row.pid, true);
    recordView.setInt32(base + 12, row.tid, true);
    recordView.setUint32(base + 16, row.moff, true);
    recordView.setUint32(base + 20, 0, true); // timeStart
    recordView.setUint32(base + 24, 0, true); // timeLen
    recordView.setBigUint64(base + 28, BigInt(textOff), true);
    recordView.setUint32(base + 36, texts[index]!.length, true);
    recordView.setUint32(base + 40, row.tag, true);
    recordView.setUint32(base + 44, row.exc, true);
    recordView.setUint32(base + 48, row.pkg, true);
    recordView.setUint32(base + 52, row.ecu ?? NO_REF, true);
    recordView.setUint32(base + 56, row.apid ?? NO_REF, true);
    recordView.setUint32(base + 60, row.ctid ?? NO_REF, true);
    recordView.setUint32(base + 64, row.type ?? NO_REF, true);
    recordView.setUint32(base + 68, row.subtype ?? NO_REF, true);
    recordView.setUint32(base + 72, row.session ?? 0, true);
    records[base + 76] = row.mcnt ?? 0;
    records[base + 77] = row.noar ?? 0;
    recordView.setBigUint64(base + 80, BigInt(row.tsSecs ?? 0), true);
    recordView.setUint32(base + 88, row.tsMicros ?? 0, true);
    // v4：原 4 字节填充槽承载 DLT 相对时间戳（无值时为零）。
    recordView.setUint32(base + 92, row.tm ?? 0, true);
    textOff += texts[index]!.length;
  });

  // 表内容无表级计数前缀（计数在页头）：仅依页头条数顺序读 {len, bytes}。
  const table = (values: (string | null)[]): Uint8Array => {
    const parts: Uint8Array[] = [];
    for (const value of values) {
      const bytes = value === null ? new Uint8Array(0) : encoder.encode(value);
      const lenView = new DataView(new ArrayBuffer(4));
      lenView.setUint32(0, bytes.length, true);
      parts.push(new Uint8Array(lenView.buffer), bytes);
    }
    return concat(parts);
  };

  const textBlob = concat(texts);
  return concat([
    header,
    records,
    table(tagTable.values),
    table(excTable.values),
    table(pkgTable.values),
    table(ecuTable.values),
    table(apidTable.values),
    table(ctidTable.values),
    table(typeTable.values),
    table(subtypeTable.values),
    textBlob,
  ]);
}

function collectTable(refs: number[]): { length: number; values: (string | null)[] } {
  // 测试里直接以「引用下标即内容下标」的方式构造：内容表由调用侧语义决定，
  // 这里统一产出内容表为引用去重后的占位串即可，解码只关心引用一致性。
  const unique = [...new Set(refs.filter((r) => r !== NO_REF))];
  const values = unique.map((r) => `value-${r}`);
  return { length: unique.length, values };
}

function concat(parts: Uint8Array[]): Uint8Array {
  const total = parts.reduce((sum, p) => sum + p.length, 0);
  const out = new Uint8Array(total);
  let offset = 0;
  for (const part of parts) {
    out.set(part, offset);
    offset += part.length;
  }
  return out;
}

describe('页布局 v4 解码', () => {
  it('逐字段解码引擎编码的一页', () => {
    const page = encodePage([
      {
        docRow: 0,
        level: 3,
        pid: 100,
        tid: 200,
        moff: 30,
        crashKind: null,
        text: '11-28 20:00:00.000  100  200 D ActivityManager: started',
        tag: NO_REF,
        exc: NO_REF,
        pkg: NO_REF,
      },
      {
        docRow: 41,
        level: 6,
        pid: -1,
        tid: 999,
        moff: 55,
        crashKind: 2,
        text: '11-28 20:00:01.000  999  999 E AndroidRuntime: FATAL EXCEPTION',
        tag: 0,
        exc: 0,
        pkg: 0,
      },
    ]);

    const rows = decodePage(page);
    assert.equal(rows.length, 2);

    assert.equal(rows[0]?.engineRow, 0);
    assert.equal(rows[0]?.level, 3);
    assert.equal(rows[0]?.pid, 100);
    assert.equal(rows[0]?.tid, 200);
    assert.equal(rows[0]?.messageOffset, 30);
    assert.equal(rows[0]?.tag, null);
    assert.equal(rows[0]?.crashKind, null);
    assert.match(rows[0]?.text ?? '', /^11-28 20:00:00/);
    assert.match(rows[0]?.text ?? '', /started$/);

    assert.equal(rows[1]?.engineRow, 41);
    assert.equal(rows[1]?.crashKind, 2);
    assert.equal(rows[1]?.tag, 'value-0');
    assert.equal(rows[1]?.exception, 'value-0');
    assert.equal(rows[1]?.pkg, 'value-0');
    assert.match(rows[1]?.text ?? '', /FATAL EXCEPTION$/);

    // 非 DLT 行：新增字段缺省
    assert.equal(rows[0]?.ecu, null);
    assert.equal(rows[0]?.apid, null);
    assert.equal(rows[0]?.ctid, null);
    assert.equal(rows[0]?.type, null);
    assert.equal(rows[0]?.subtype, null);
    assert.equal(rows[0]?.session, null);
    assert.equal(rows[0]?.mcnt, 0);
    assert.equal(rows[0]?.noar, 0);
    assert.equal(rows[0]?.tsSecs, 0);
    assert.equal(rows[0]?.tsMicros, 0);
    assert.equal(rows[0]?.timestamp, null, '非 DLT 行无时间戳');
  });

  it('decodePage v4 DLT row（无 tm 时走数值时间戳）', () => {
    const rows = decodePage(encodePage([
      {
        docRow: 7,
        level: 3,
        pid: -1,
        tid: -1,
        moff: 40,
        crashKind: null,
        text: '2023-11-14 22:13:20.000000 [MGUL] [100] [77] [1] [MON] [CPUS] [log] [info] ready',
        tag: NO_REF,
        exc: NO_REF,
        pkg: NO_REF,
        ecu: 0,
        apid: 0,
        ctid: 0,
        type: 0,
        subtype: 0,
        session: 100,
        mcnt: 77,
        noar: 1,
        tsSecs: 1_311_688_847,
        tsMicros: 476_917,
      },
    ]));

    const row = rows[0];
    assert.equal(row?.ecu, 'value-0');
    assert.equal(row?.apid, 'value-0');
    assert.equal(row?.ctid, 'value-0');
    assert.equal(row?.type, 'value-0');
    assert.equal(row?.subtype, 'value-0');
    assert.equal(row?.session, 100);
    assert.equal(row?.mcnt, 77);
    assert.equal(row?.noar, 1);
    assert.equal(row?.tsSecs, 1_311_688_847);
    assert.equal(row?.tsMicros, 476_917);
    assert.equal(row?.timestamp, '1311688847.476917');
    assert.match(row?.text ?? '', /\[MGUL\] \[100\]/);
  });

  it('decodePage v4：携带 tm 的行按 分:秒.四位小数 下发', () => {
    const rows = decodePage(encodePage([
      {
        docRow: 0,
        level: 3,
        pid: -1,
        tid: -1,
        moff: 0,
        crashKind: null,
        text: 'dlt relative line',
        tag: NO_REF,
        exc: NO_REF,
        pkg: NO_REF,
        ecu: 0,
        session: 100,
        mcnt: 1,
        noar: 1,
        tm: 72_453,
        hasTm: true,
      },
      {
        docRow: 1,
        level: 3,
        pid: -1,
        tid: -1,
        moff: 0,
        crashKind: null,
        text: 'dlt relative minutes',
        tag: NO_REF,
        exc: NO_REF,
        pkg: NO_REF,
        ecu: 0,
        session: 100,
        mcnt: 2,
        noar: 1,
        tm: 54_000_000,
        hasTm: true,
      },
    ]));

    // 72453 计数 = 7.2453 秒 → 0:07.2453；54000000 计数 = 90 分钟整 → 90:00.0000。
    assert.equal(rows[0]?.hasTm, true);
    assert.equal(rows[0]?.tm, 72_453);
    assert.equal(rows[0]?.timestamp, '0:07.2453');
    assert.equal(rows[1]?.timestamp, '90:00.0000');
  });

  it('decodePage v4：flags 未置 tm 位时 tm 值被忽略', () => {
    const rows = decodePage(encodePage([
      {
        docRow: 0,
        level: 3,
        pid: -1,
        tid: -1,
        moff: 0,
        crashKind: null,
        text: 'no tm flag',
        tag: NO_REF,
        exc: NO_REF,
        pkg: NO_REF,
        ecu: 0,
        session: 100,
        mcnt: 1,
        noar: 1,
        tsSecs: 1,
        tsMicros: 2,
        tm: 999_999,
        hasTm: false,
      },
    ]));

    assert.equal(rows[0]?.hasTm, false);
    assert.equal(rows[0]?.tm, 999_999);
    // 未置位即走数值时间戳口径，tm 不参与。
    assert.equal(rows[0]?.timestamp, '1.000002');
  });

  it('decodePage v4 non-DLT defaults', () => {
    const rows = decodePage(encodePage([
      {
        docRow: 0,
        level: 3,
        pid: 1,
        tid: 2,
        moff: 0,
        crashKind: null,
        text: 'plain line',
        tag: NO_REF,
        exc: NO_REF,
        pkg: NO_REF,
      },
    ]));

    assert.equal(rows[0]?.ecu, null);
    assert.equal(rows[0]?.apid, null);
    assert.equal(rows[0]?.ctid, null);
    assert.equal(rows[0]?.type, null);
    assert.equal(rows[0]?.subtype, null);
    assert.equal(rows[0]?.session, null);
    assert.equal(rows[0]?.mcnt, 0);
    assert.equal(rows[0]?.noar, 0);
    assert.equal(rows[0]?.tsSecs, 0);
    assert.equal(rows[0]?.tsMicros, 0);
    assert.equal(rows[0]?.timestamp, null);
  });

  it('decodePage rejects unknown version', () => {
    const page = encodePage([]);
    const view = new DataView(page.buffer, page.byteOffset, page.byteLength);
    view.setUint32(4, 1, true);
    assert.throws(() => decodePage(page), PageLayoutError);
  });

  it('版本不符时抛出携带双方版本号的失败（design D2）', () => {
    // 不同代是「宿主与引擎产物不匹配」这一根因，须能据此构造可定位失败，
    // 而非笼统的布局错误。
    const page = encodePage([]);
    const view = new DataView(page.buffer, page.byteOffset, page.byteLength);
    view.setUint32(4, 1, true);
    assert.throws(
      () => decodePage(page),
      (error: unknown) => {
        assert.ok(error instanceof PageLayoutVersionError);
        assert.equal(error.expectedVersion, VERSION);
        assert.equal(error.actualVersion, 1);
        return true;
      },
    );
  });

  it('版本不符的失败消息含期望与实际版本号', () => {
    const page = encodePage([]);
    const view = new DataView(page.buffer, page.byteOffset, page.byteLength);
    view.setUint32(4, 1, true);
    try {
      decodePage(page);
      assert.fail('应当抛出版本不符的失败');
    } catch (error) {
      assert.ok(error instanceof PageLayoutVersionError);
      assert.match(error.message, /v4/);
      assert.match(error.message, /v1/);
    }
  });

  it('空页返回空数组', () => {
    const rows = decodePage(encodePage([]));
    assert.deepEqual(rows, []);
  });

  it('幻数不符抛布局错误', () => {
    const page = encodePage([]);
    page[0] = 0x00;
    assert.throws(() => decodePage(page), PageLayoutError);
  });

  it('缓冲截断抛布局错误', () => {
    const page = encodePage([
      {
        docRow: 0,
        level: 3,
        pid: 1,
        tid: 1,
        moff: 0,
        crashKind: null,
        text: 'hello',
        tag: NO_REF,
        exc: NO_REF,
        pkg: NO_REF,
      },
    ]);
    assert.throws(() => decodePage(page.subarray(0, page.length - 2)), PageLayoutError);
  });

  it('短于头部的缓冲抛布局错误', () => {
    assert.throws(() => decodePage(new Uint8Array(4)), PageLayoutError);
  });
});
