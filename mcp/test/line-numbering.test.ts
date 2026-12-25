/**
 * 对外行号口径的换算单元（physical-line-number tasks 5.1）：供 next 宿主与 MCP
 * 共用的测试向量，覆盖两方向、边界（首行 / 末行 / 区间端点 / 空文档）与描述解析。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import {
  DOCUMENT_NUMBERING,
  isSkippedLine,
  lastDisplayLine,
  parseLineNumbering,
  toDisplayLine,
  toDocumentRow,
} from '../src/docs/line-numbering.js';
import { presentRow } from '../src/docs/manager.js';

const PHYSICAL = { physical: true, skipped: [[0, 0], [15, 16]] as Array<readonly [number, number]> };

describe('line numbering conversion', () => {
  it('maps document rows to physical lines', () => {
    // 物理行 0 是横幅、15 与 16 是空行
    assert.equal(toDisplayLine(PHYSICAL, 0), 1);
    assert.equal(toDisplayLine(PHYSICAL, 1), 2);
    assert.equal(toDisplayLine(PHYSICAL, 14), 17);
    assert.equal(toDisplayLine(PHYSICAL, 15), 18);
  });

  it('maps physical lines back to document rows', () => {
    assert.equal(toDocumentRow(PHYSICAL, 1), 0);
    assert.equal(toDocumentRow(PHYSICAL, 2), 1);
    assert.equal(toDocumentRow(PHYSICAL, 17), 14);
    assert.equal(toDocumentRow(PHYSICAL, 18), 15);
  });

  it('round-trips every record line', () => {
    for (let doc = 0; doc < 40; doc += 1) {
      assert.equal(toDocumentRow(PHYSICAL, toDisplayLine(PHYSICAL, doc)), doc);
    }
  });

  it('keeps identity for document mode', () => {
    assert.equal(toDisplayLine(DOCUMENT_NUMBERING, 7), 7);
    assert.equal(toDocumentRow(DOCUMENT_NUMBERING, 7), 7);
  });

  it('treats a skipped line as its following record for lookups', () => {
    // 空行没有记录：按其后首条记录收敛（窗口锚点允许落空行）
    assert.equal(toDocumentRow(PHYSICAL, 0), 0, '物理 0 跳过 → 物理 1 即文档 0');
    assert.equal(toDocumentRow(PHYSICAL, 16), 14, '物理 16 跳过 → 物理 17 即文档 14');
  });

  it('reports the last external line', () => {
    assert.equal(lastDisplayLine(PHYSICAL, 3), 3, '文档 0..2 → 物理 1..3');
    assert.equal(lastDisplayLine(PHYSICAL, 0), null);
    assert.equal(lastDisplayLine(DOCUMENT_NUMBERING, 40), 39);
  });

  it('recognises skipped lines', () => {
    assert.equal(isSkippedLine(PHYSICAL, 0), true);
    assert.equal(isSkippedLine(PHYSICAL, 15), true);
    assert.equal(isSkippedLine(PHYSICAL, 16), true);
    assert.equal(isSkippedLine(PHYSICAL, 14), false);
    assert.equal(isSkippedLine(PHYSICAL, 17), false);
    assert.equal(isSkippedLine(DOCUMENT_NUMBERING, 0), false);
  });
});

describe('descriptor lineNumbering parsing', () => {
  it('reads physical ranges', () => {
    const parsed = parseLineNumbering({
      lineNumbering: { mode: 'physical', skippedRanges: [[0, 0], [15, 16]] },
    });
    assert.deepEqual(parsed, { physical: true, skipped: [[0, 0], [15, 16]] });
  });

  it('accepts physical without ranges', () => {
    assert.deepEqual(parseLineNumbering({ lineNumbering: { mode: 'physical' } }), {
      physical: true,
      skipped: [],
    });
  });

  it('falls back to document numbering', () => {
    assert.deepEqual(parseLineNumbering({}), DOCUMENT_NUMBERING, '缺键');
    assert.deepEqual(parseLineNumbering({ lineNumbering: { mode: 'document' } }), DOCUMENT_NUMBERING);
    assert.deepEqual(
      parseLineNumbering({ lineNumbering: { mode: 'physical', skippedRanges: [[5, 1]] } }),
      DOCUMENT_NUMBERING,
      '区间末项小于首项作废整组',
    );
    assert.deepEqual(
      parseLineNumbering({ lineNumbering: { mode: 'physical', skippedRanges: [[1]] } }),
      DOCUMENT_NUMBERING,
      '非二元数组作废整组',
    );
    assert.deepEqual(
      parseLineNumbering({ lineNumbering: { mode: 'physical', skippedRanges: 'x' } }),
      DOCUMENT_NUMBERING,
    );
  });
});

describe('presentRow line numbering', () => {
  it('presents physical line numbers', () => {
    const row = { engineRow: 2, level: 4, pid: 1, tid: 2, tag: 'T', text: 'a' };
    assert.equal(presentRow(row, 'Logcat', PHYSICAL).line, 3);
    assert.equal(presentRow(row, 'Logcat').line, 2, '缺省文档行号口径');
  });
});
