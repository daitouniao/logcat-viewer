/**
 * 页布局 v3 的行时间戳解码（change `dlt-columns-redefine` design D3/D5）。
 *
 * 与 `logcore-layout.test.ts` 的分工：那边逐字段覆盖既有布局，本文件只钉
 * v3 的两件新事实——行记录 96 字节、版本 3 校验，以及尾部两个数值时间戳
 * 字段派生的 `timestamp`（`秒.微秒`，微秒六位零填充，无值不下发）。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import {
  decodePage,
  HEADER_BYTES,
  PageLayoutVersionError,
  ROW_RECORD_BYTES,
  VERSION,
} from '../src/logcore/layout.js';

const MAGIC_LE = [0x4c, 0x50, 0x41, 0x47]; // "LPAG" 小端
const NO_REF = 0xffff_ffff;

interface TimestampRow {
  tsSecs: number;
  tsMicros: number;
  text: string;
}

function concat(parts: Uint8Array[]): Uint8Array {
  const total = parts.reduce((sum, part) => sum + part.length, 0);
  const out = new Uint8Array(total);
  let offset = 0;
  for (const part of parts) {
    out.set(part, offset);
    offset += part.length;
  }
  return out;
}

/** 依 page.rs 的 v3 编码逻辑合成一页：无字符串表，仅行记录与文本块。 */
function encodeV3Page(rows: TimestampRow[], version = VERSION): Uint8Array {
  const encoder = new TextEncoder();
  const texts = rows.map((row) => encoder.encode(row.text));
  const textBytes = texts.reduce((sum, text) => sum + text.length, 0);

  const header = new Uint8Array(HEADER_BYTES);
  const headerView = new DataView(header.buffer);
  header.set(MAGIC_LE, 0);
  headerView.setUint32(4, version, true);
  headerView.setUint32(8, rows.length, true);
  headerView.setBigUint64(28, BigInt(textBytes), true);

  const records = new Uint8Array(rows.length * ROW_RECORD_BYTES);
  const recordView = new DataView(records.buffer);
  let textOff = 0;
  rows.forEach((row, index) => {
    const base = index * ROW_RECORD_BYTES;
    recordView.setUint32(base, index, true);
    records[base + 4] = 3; // level
    records[base + 5] = 0; // flags
    recordView.setInt32(base + 8, -1, true);
    recordView.setInt32(base + 12, -1, true);
    recordView.setUint32(base + 16, 0, true);
    recordView.setBigUint64(base + 28, BigInt(textOff), true);
    recordView.setUint32(base + 36, texts[index]!.length, true);
    for (const offset of [40, 44, 48, 52, 56, 60, 64, 68]) {
      recordView.setUint32(base + offset, NO_REF, true);
    }
    recordView.setBigUint64(base + 80, BigInt(row.tsSecs), true);
    recordView.setUint32(base + 88, row.tsMicros, true);
    textOff += texts[index]!.length;
  });

  return concat([header, records, ...texts]);
}

describe('页布局 v3：行记录宽与版本', () => {
  it('版本 3、行记录 96 字节、页头保持 56 字节', () => {
    assert.equal(VERSION, 3);
    assert.equal(ROW_RECORD_BYTES, 96);
    assert.equal(HEADER_BYTES, 56);
  });

  it('按 96 字节步长切分行记录（两行页的文本块起点正确）', () => {
    const page = encodeV3Page([
      { tsSecs: 1, tsMicros: 0, text: 'first' },
      { tsSecs: 2, tsMicros: 0, text: 'second' },
    ]);
    assert.equal(
      page.length,
      HEADER_BYTES + 2 * ROW_RECORD_BYTES + 'first'.length + 'second'.length,
    );

    const rows = decodePage(page);
    assert.deepEqual(rows.map((row) => row.text), ['first', 'second']);
    assert.deepEqual(rows.map((row) => row.timestamp), ['1.000000', '2.000000']);
  });
});

describe('页布局 v3：时间戳字段', () => {
  it('整数秒 + 微秒派生 秒.微秒，微秒六位零填充', () => {
    const rows = decodePage(
      encodeV3Page([
        { tsSecs: 1_311_688_847, tsMicros: 476_917, text: 'dlt line' },
      ]),
    );
    assert.equal(rows[0]?.tsSecs, 1_311_688_847);
    assert.equal(rows[0]?.tsMicros, 476_917);
    assert.equal(rows[0]?.timestamp, '1311688847.476917');
  });

  it('微秒不足六位时左侧补零', () => {
    const rows = decodePage(
      encodeV3Page([
        { tsSecs: 0, tsMicros: 5, text: 'early' },
        { tsSecs: 1_700_000_000, tsMicros: 42, text: 'late' },
      ]),
    );
    assert.equal(rows[0]?.timestamp, '0.000005');
    assert.equal(rows[1]?.timestamp, '1700000000.000042');
  });

  it('两字段皆为 0 视为无值，timestamp 为 null（调用方不下发）', () => {
    const rows = decodePage(encodeV3Page([{ tsSecs: 0, tsMicros: 0, text: 'non-dlt' }]));
    assert.equal(rows[0]?.tsSecs, 0);
    assert.equal(rows[0]?.tsMicros, 0);
    assert.equal(rows[0]?.timestamp, null);
  });
});

describe('页布局 v3：版本校验', () => {
  it('v2 页按不可用页拒绝（携带双方版本号）', () => {
    assert.throws(
      () => decodePage(encodeV3Page([], 2)),
      (error: unknown) => {
        assert.ok(error instanceof PageLayoutVersionError);
        assert.equal(error.expectedVersion, 3);
        assert.equal(error.actualVersion, 2);
        return true;
      },
    );
  });
});
