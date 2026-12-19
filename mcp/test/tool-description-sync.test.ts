/**
 * 工具描述与外参模式同步（change `dlt-columns-redefine` task 3.3）。
 *
 * 描述漂移是既有教训：schema 与描述必须同源可断言。本文件钉住三件事——
 * 行记录 schema 的 `timestamp`、`list` 列声明的 `defaultVisible`，以及
 * `rows` / `context` / `list` 描述中的时间戳与缺省可见说明。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import type { ZodType } from 'zod';

import { closeToolDescription } from '../src/tools/close.js';
import { contextInputSchema, contextToolDescription } from '../src/tools/context.js';
import { crashesInputSchema, crashesToolDescription } from '../src/tools/crashes.js';
import { exportInputSchema, exportToolDescription } from '../src/tools/export.js';
import { listOutputSchema, listToolDescription } from '../src/tools/list.js';
import { marksInputSchema, marksToolDescription } from '../src/tools/marks.js';
import { rowSchema, rowsInputSchema, rowsToolDescription } from '../src/tools/rows.js';
import { searchInputSchema, searchToolDescription } from '../src/tools/search.js';
import { summarizeInputSchema, summarizeToolDescription } from '../src/tools/summarize.js';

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

describe('多文档会话的描述面（mcp-multi-doc-session）', () => {
  /** 八个带 doc 的入参模式（字段级说明的断言来源）。 */
  const DOC_SCHEMAS: Array<[string, ZodType]> = [
    ['search', searchInputSchema],
    ['rows', rowsInputSchema],
    ['context', contextInputSchema],
    ['marks', marksInputSchema],
    ['export', exportInputSchema],
    ['crashes', crashesInputSchema],
    ['summarize', summarizeInputSchema],
  ];

  it('带 doc 的工具字段说明改为「活跃文档」口径', () => {
    for (const [name, schema] of DOC_SCHEMAS) {
      const shape = (schema as unknown as { shape: Record<string, { description?: string }> }).shape;
      const description = shape['doc']?.description ?? '';
      assert.match(description, /活跃文档/, `${name}.doc 应说明作用于活跃文档`);
      assert.match(description, /最近打开的文档/, `${name}.doc 应说明活跃文档的口径`);
      assert.doesNotMatch(description, /当前驻留文档/, `${name}.doc 旧表述已退役`);
    }
  });

  it('list 描述披露全景、活跃标记、驻留上限与淘汰口径', () => {
    assert.match(listToolDescription, /active document/);
    assert.match(listToolDescription, /most recently opened document comes first/);
    assert.match(listToolDescription, /"active": true/);
    assert.match(listToolDescription, /maxResidentDocs/, '容量配置项披露');
    assert.match(listToolDescription, /evicted/, '淘汰口径披露');
    assert.match(listToolDescription, /TOOL_DOC_NOT_FOUND/, '失效标识口径披露');
  });

  it('close 描述披露按标识关闭与其余文档保留', () => {
    assert.match(closeToolDescription, /optional "doc"/);
    assert.match(closeToolDescription, /other resident documents stay resident/);
    assert.match(closeToolDescription, /active document/);
  });

  it('全部工具描述不再出现「当前打开的文档」单文档表述', () => {
    for (const description of [
      listToolDescription,
      closeToolDescription,
      searchToolDescription,
      rowsToolDescription,
      contextToolDescription,
      marksToolDescription,
      exportToolDescription,
      crashesToolDescription,
      summarizeToolDescription,
    ]) {
      assert.doesNotMatch(description, /currently open document/);
    }
  });
});
