/**
 * 页布局 v1 解码测试。
 *
 * 直接按 `crates/core/src/page.rs` 的编码逻辑合成缓冲，验证解码器与引擎
 * 布局的逐字段对齐；幻数不符、缓冲截断、表计数不一致均须抛布局错误。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import {
  decodePage,
  HEADER_BYTES,
  PageLayoutError,
  ROW_RECORD_BYTES,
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
}

const NO_REF = 0xffff_ffff;

/** 依引擎编码逻辑合成一页（见 page.rs encode_page）。 */
function encodePage(rows: EncodedRow[]): Uint8Array {
  const tagTable = collectTable(rows.map((r) => r.tag));
  const excTable = collectTable(rows.map((r) => r.exc));
  const pkgTable = collectTable(rows.map((r) => r.pkg));
  const encoder = new TextEncoder();
  const texts = rows.map((r) => encoder.encode(r.text));
  const textBytes = texts.reduce((sum, t) => sum + t.length, 0);

  const header = new Uint8Array(HEADER_BYTES);
  const view = new DataView(header.buffer);
  header.set(MAGIC_LE, 0);
  view.setUint32(4, 1, true); // version
  view.setUint32(8, rows.length, true);
  view.setUint32(12, rows.length > 0 ? 0 : 0, true); // ordStart
  view.setUint32(16, tagTable.length, true);
  view.setUint32(20, excTable.length, true);
  view.setUint32(24, pkgTable.length, true);
  view.setBigUint64(28, BigInt(textBytes), true);

  const records = new Uint8Array(rows.length * ROW_RECORD_BYTES);
  const recordView = new DataView(records.buffer);
  let textOff = 0;
  rows.forEach((row, index) => {
    const base = index * ROW_RECORD_BYTES;
    recordView.setUint32(base, row.docRow, true);
    records[base + 4] = row.level;
    records[base + 5] = row.crashKind === null ? 0 : 1;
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
  return concat([header, records, table(tagTable.values), table(excTable.values), table(pkgTable.values), textBlob]);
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

describe('页布局 v1 解码', () => {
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
