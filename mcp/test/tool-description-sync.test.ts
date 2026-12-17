/**
 * 工具描述与外参模式同步（change `dlt-columns-redefine` task 3.3）。
 *
 * 描述漂移是既有教训：schema 与描述必须同源可断言。本文件钉住三件事——
 * 行记录 schema 的 `timestamp`、`list` 列声明的 `defaultVisible`，以及
 * `rows` / `context` / `list` 描述中的时间戳与缺省可见说明。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { contextToolDescription } from '../src/tools/context.js';
import { listOutputSchema, listToolDescription } from '../src/tools/list.js';
import { rowSchema, rowsToolDescription } from '../src/tools/rows.js';

describe('行记录 schema：timestamp', () => {
  it('timestamp 为可选字符串（缺失即不下发）', () => {
    assert.ok('timestamp' in rowSchema.shape, 'rowSchema 应声明 timestamp');
    assert.equal(
      rowSchema.safeParse({ line: 1, level: 3, text: 'x', marked: false, timestamp: '1.000001' })
        .success,
      true,
    );
    assert.equal(
      rowSchema.safeParse({ line: 1, level: 3, text: 'x', marked: false }).success,
      true,
      '无时间戳的行照常通过校验',
    );
  });
});

describe('list 出参模式：defaultVisible', () => {
  it('每列声明含 defaultVisible 布尔', () => {
    const columnShape = listOutputSchema.shape.docs.element.shape.columns.element.shape;
    assert.ok('defaultVisible' in columnShape, 'columns 项应声明 defaultVisible');
    assert.ok('labelKey' in columnShape, 'columns 项应保留 labelKey 文案键');
  });
});

describe('工具描述：时间戳与缺省可见', () => {
  it('rows 描述披露 timestamp 形态与来源', () => {
    assert.match(rowsToolDescription, /"timestamp"/);
    assert.match(rowsToolDescription, /"minutes:seconds\.fraction"/);
    assert.match(rowsToolDescription, /four fraction digits/);
    assert.match(rowsToolDescription, /0\.1 ms counts/);
    assert.match(rowsToolDescription, /minutes are/);
    assert.match(rowsToolDescription, /unbounded/);
    assert.match(rowsToolDescription, /official DLT viewer/);
    assert.match(rowsToolDescription, /independent of the row's time text/);
    assert.match(rowsToolDescription, /absent when the row carries no relative timestamp/);
    // 旧形态已退役：不得再出现百分秒两位表述
    assert.doesNotMatch(rowsToolDescription, /centiseconds/);
    assert.doesNotMatch(rowsToolDescription, /floor\(\(counts % 10000\)\/100\)/);
  });

  it('rows 与 context 描述声明列显隐不影响字段形状', () => {
    for (const description of [rowsToolDescription, contextToolDescription]) {
      assert.match(description, /Column visibility is a host concern/);
    }
  });

  it('context 描述披露 timestamp 形态', () => {
    assert.match(contextToolDescription, /"timestamp"/);
    assert.match(contextToolDescription, /four fraction digits/);
    assert.match(contextToolDescription, /0\.1 ms counts/);
    assert.match(contextToolDescription, /minutes unbounded/);
    assert.match(contextToolDescription, /absent when the row carries no relative timestamp/);
    assert.doesNotMatch(contextToolDescription, /centiseconds/);
  });

  it('list 描述披露 defaultVisible 与列池口径', () => {
    assert.match(listToolDescription, /"defaultVisible"/);
    assert.match(listToolDescription, /column pool/);
    assert.match(listToolDescription, /default visible set/);
  });
});
