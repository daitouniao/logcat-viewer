/**
 * 页布局 v4 的行时间戳解码（change `dlt-columns-redefine` design D3/D5、
 * `dlt-tmtimestamp-index-copy-align` design D1/D3）。
 *
 * 与 `logcore-layout.test.ts` 的分工：那边逐字段覆盖既有布局，本文件钉
 * v3 起的两件事实——行记录 96 字节、版本校验，尾部数值时间戳字段派生的
 * `timestamp`（`秒.微秒`，微秒六位零填充，无值不下发）——以及 v4 的新增
 * 事实：原 4 字节填充槽改承载 DLT 相对时间戳 tm（flags bit3 置存在位），
 * 有 tm 时 `timestamp` 为 `分:秒.四位小数`（分不封顶），与数值时间戳口径互斥。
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
const FLAG_TM = 0x08;

interface TimestampRow {
  tsSecs: number;
  tsMicros: number;
  /** DLT 相对时间戳计数（0.1ms）；仅 hasTm 为真时有效。 */
  tm?: number;
  /** 相对时间戳存在标志；缺省为 false。 */
  hasTm?: boolean;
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

/** 依 page.rs 的 v4 编码逻辑合成一页：无字符串表，仅行记录与文本块。 */
function encodeV4Page(rows: TimestampRow[], version = VERSION): Uint8Array {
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
    records[base + 5] = row.hasTm ? FLAG_TM : 0; // flags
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
    // v4：原 4 字节填充槽承载 DLT 相对时间戳（无值时为零）。
    recordView.setUint32(base + 92, row.tm ?? 0, true);
    textOff += texts[index]!.length;
  });

  return concat([header, records, ...texts]);
}

describe('页布局 v4：行记录宽与版本', () => {
  it('版本 4、行记录 96 字节、页头保持 56 字节', () => {
    assert.equal(VERSION, 4);
    assert.equal(ROW_RECORD_BYTES, 96);
    assert.equal(HEADER_BYTES, 56);
  });

  it('按 96 字节步长切分行记录（两行页的文本块起点正确）', () => {
    const page = encodeV4Page([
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

describe('页布局 v3 承接：数值时间戳字段', () => {
  it('整数秒 + 微秒派生 秒.微秒，微秒六位零填充', () => {
    const rows = decodePage(
      encodeV4Page([
        { tsSecs: 1_311_688_847, tsMicros: 476_917, text: 'dlt line' },
      ]),
    );
    assert.equal(rows[0]?.tsSecs, 1_311_688_847);
    assert.equal(rows[0]?.tsMicros, 476_917);
    assert.equal(rows[0]?.timestamp, '1311688847.476917');
  });

  it('微秒不足六位时左侧补零', () => {
    const rows = decodePage(
      encodeV4Page([
        { tsSecs: 0, tsMicros: 5, text: 'early' },
        { tsSecs: 1_700_000_000, tsMicros: 42, text: 'late' },
      ]),
    );
    assert.equal(rows[0]?.timestamp, '0.000005');
    assert.equal(rows[1]?.timestamp, '1700000000.000042');
  });

  it('两字段皆为 0 视为无值，timestamp 为 null（调用方不下发）', () => {
    const rows = decodePage(encodeV4Page([{ tsSecs: 0, tsMicros: 0, text: 'non-dlt' }]));
    assert.equal(rows[0]?.tsSecs, 0);
    assert.equal(rows[0]?.tsMicros, 0);
    assert.equal(rows[0]?.timestamp, null);
  });
});

describe('页布局 v4：相对时间戳 tm', () => {
  it('timestamp_formats_tm_mm_ss_ffff：flags 置位时为 分:秒.四位小数', () => {
    const rows = decodePage(
      encodeV4Page([
        // 72453 计数 = 7.2453 秒 → 0:07.2453
        { tsSecs: 0, tsMicros: 0, tm: 72_453, hasTm: true, text: 'seconds' },
      ]),
    );
    assert.equal(rows[0]?.hasTm, true);
    assert.equal(rows[0]?.tm, 72_453);
    assert.equal(rows[0]?.timestamp, '0:07.2453');
  });

  it('timestamp_minutes_exceed_sixty：分超 60 不进位不折算', () => {
    const rows = decodePage(
      encodeV4Page([
        // 54000000 计数 = 90 分钟整 → 90:00.0000
        { tsSecs: 0, tsMicros: 0, tm: 54_000_000, hasTm: true, text: 'minutes' },
      ]),
    );
    assert.equal(rows[0]?.timestamp, '90:00.0000');
  });

  it('timestamp_zero_counts_zero_padded：计数为零时四位小数补零', () => {
    const rows = decodePage(
      encodeV4Page([
        { tsSecs: 0, tsMicros: 0, tm: 0, hasTm: true, text: 'zero' },
      ]),
    );
    assert.equal(rows[0]?.timestamp, '0:00.0000');
  });

  it('WTMS 缺省（flags 未置位）不下发：tm 槽值被忽略', () => {
    const rows = decodePage(
      encodeV4Page([
        { tsSecs: 1, tsMicros: 2, tm: 999_999, hasTm: false, text: 'no flag' },
        { tsSecs: 0, tsMicros: 0, tm: 999_999, hasTm: false, text: 'no flag no ts' },
      ]),
    );
    assert.equal(rows[0]?.hasTm, false);
    assert.equal(rows[0]?.timestamp, '1.000002');
    assert.equal(rows[1]?.timestamp, null);
  });
});

describe('页布局 v4：版本校验', () => {
  it('v3 页按不可用页拒绝（携带双方版本号）', () => {
    assert.throws(
      () => decodePage(encodeV4Page([], 3)),
      (error: unknown) => {
        assert.ok(error instanceof PageLayoutVersionError);
        assert.equal(error.expectedVersion, 4);
        assert.equal(error.actualVersion, 3);
        return true;
      },
    );
  });
});
