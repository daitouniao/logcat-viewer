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
import {
  dirscanToolDescription,
  dirscanToolTitle,
  MAX_FILES,
  MAX_PENDING,
} from '../src/tools/dirscan.js';
import { exportInputSchema, exportToolDescription } from '../src/tools/export.js';
import { infoToolDescription } from '../src/tools/info.js';
import { listOutputSchema, listToolDescription } from '../src/tools/list.js';
import { marksInputSchema, marksToolDescription } from '../src/tools/marks.js';
import { rgsearchInputSchema, rgsearchToolDescription } from '../src/tools/rgsearch.js';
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

describe('工具描述：行号为 0 基物理行号', () => {
  it('行号相关工具描述声明 0 基物理行号口径', () => {
    // physical-line-number：对外行号统一为 0 基物理行号（恒与编辑器差 1），
    // 无物理行源回退 0 基文档行号；描述漂移必须显式断言（不能只看进程能起）。
    for (const description of [
      rowsToolDescription,
      searchToolDescription,
      contextToolDescription,
      marksToolDescription,
      crashesToolDescription,
      rgsearchToolDescription,
    ]) {
      assert.match(description, /0-based (physical )?line number/i);
      assert.doesNotMatch(description, /1-based/i, '不得残留 1 基口径');
    }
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

  it('list 描述的无路径口径与实现一致：无驻留文档返回空数组而非错误', () => {
    assert.match(listToolDescription, /empty "docs" array/, '无驻留文档时返回空数组须披露');
    assert.doesNotMatch(
      listToolDescription,
      /omitting "path" with no open document fails/,
      '「无驻留文档报 TOOL_DOC_NOT_FOUND」的旧表述已退役（与 spec 与实现不符）',
    );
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
      dirscanToolDescription,
    ]) {
      assert.doesNotMatch(description, /currently open document/);
    }
  });
});

describe('工具描述：跨列联合过滤（mcp-query-surface-batch）', () => {
  // FILTER_SHAPE_HINT 为四个过滤工具共用的尾注——描述与校验同源，一处扩写四处生效。
  const filterTools: Array<[string, string]> = [
    ['search', searchToolDescription],
    ['rows', rowsToolDescription],
    ['summarize', summarizeToolDescription],
    ['export', exportToolDescription],
  ];

  it('四个过滤工具描述都带 COLUMNS INTERSECT 联合声明', () => {
    for (const [name, description] of filterTools) {
      assert.match(description, /COLUMNS INTERSECT/, `${name} 应声明列间取交集`);
      assert.match(description, /satisfies EVERY column condition/, `${name} 应写明同行全列满足`);
      assert.match(description, /both logcat and DLT documents/, `${name} 应写明两种源一致`);
    }
  });

  it('四个过滤工具描述都带 logcat 与 DLT 组合示例', () => {
    for (const [name, description] of filterTools) {
      assert.match(
        description,
        /"levels":\[4\],"tags":\{"values":\["ActivityManager"\]\},"msg":\{"values":\["ANR"\]\}/,
        `${name} 应带 logcat 三列组合示例`,
      );
      assert.match(
        description,
        /"ecus":\{"values":\["MGUL"\]\},"apids":\{"values":\["DAPP"\]\},"msg":\{"values":\["fail"\]\}/,
        `${name} 应带 DLT 三列组合示例`,
      );
    }
  });

  it('四个过滤工具描述都写明缺失语义与 DLT 复合标签口径', () => {
    for (const [name, description] of filterTools) {
      assert.match(
        description,
        /never match a positive condition on it and are kept when that condition is "exclude"/,
        `${name} 应写明缺失语义`,
      );
      assert.match(description, /empty result \(0 hits\), not an error/, `${name} 应写明跨格式组合不报错`);
      assert.match(
        description,
        /the tag column shows the composite "APID\/CTID" string/,
        `${name} 应写明 DLT 标签列为复合串`,
      );
      assert.match(description, /filter by application name with "apids"/, `${name} 应指路 apids`);
    }
  });
});

describe('工具描述：dirscan（mcp-query-surface-batch）', () => {
  it('标题与描述写明只读、无允许根限制与不装载语义', () => {
    assert.match(dirscanToolTitle, /directory/i);
    assert.match(dirscanToolDescription, /READ-ONLY/);
    assert.match(dirscanToolDescription, /without any allow-root restriction/);
    assert.match(dirscanToolDescription, /never loads files/);
    assert.match(dirscanToolDescription, /does not touch any resident document/);
    assert.match(dirscanToolDescription, /no timezone conversion/);
    assert.match(dirscanToolDescription, /never used as a substitute/);
  });

  it('描述写明超时部分结果、候选路径与上限数值', () => {
    assert.match(dirscanToolDescription, /default 15000, max 120000/);
    assert.match(dirscanToolDescription, /PARTIAL result instead of an error/);
    assert.match(dirscanToolDescription, /listed under "pending"/);
    assert.match(dirscanToolDescription, /path only, no category or time/);
    assert.match(dirscanToolDescription, new RegExp(`"files" is capped at ${MAX_FILES} items`));
    assert.match(dirscanToolDescription, new RegExp(`"pending" at ${MAX_PENDING}`));
    assert.match(dirscanToolDescription, /"truncated": true/);
    assert.match(dirscanToolDescription, /"timedOut" or "cancelled"/);
    assert.match(dirscanToolDescription, /"scannedFiles" \(the number of classified file items before any cap\)/);
  });

  it('描述写明容器 entry 展开与能力守卫', () => {
    assert.match(dirscanToolDescription, /expand to entries/);
    assert.match(dirscanToolDescription, /per-entry time ranges/);
    assert.match(dirscanToolDescription, /aggregate range/);
    assert.match(dirscanToolDescription, /TOOL_ENGINE_UNAVAILABLE/);
    assert.match(dirscanToolDescription, /no per-file fallback/);
    assert.match(dirscanToolDescription, /TOOL_FAILED/);
    assert.match(dirscanToolDescription, /TOOL_FILE_NOT_FOUND/);
    assert.match(dirscanToolDescription, /the top-level "errors" list for paths that are not/);
    assert.match(dirscanToolDescription, /are reported per item — the "error" /);
    assert.match(dirscanToolDescription, /do not fail the whole scan/);
  });
});

describe('工具描述：仅检索实例（mcp-toolset-split）', () => {
  it('rgsearch 描述披露可作为仅检索实例单独提供且行为不变', () => {
    assert.match(rgsearchToolDescription, /search-only server instance/);
    assert.match(rgsearchToolDescription, /log tools are then not registered/);
    assert.match(rgsearchToolDescription, /arguments, results and errors are identical/);
  });

  it('info 描述披露不列举已注册工具、清单以 tools\/list 为准', () => {
    assert.match(infoToolDescription, /does not enumerate the registered tools/);
    assert.match(infoToolDescription, /tools\/list/);
    assert.match(infoToolDescription, /search-only subset/);
  });
});

describe('工具描述：rgsearch 上下文行（before/after）', () => {
  it('描述披露 before/after 用法、不计入 maxHits 与模式限制', () => {
    assert.match(rgsearchToolDescription, /Context lines: "before" and "after"/);
    assert.match(rgsearchToolDescription, /never counts toward "maxHits"/);
    assert.match(rgsearchToolDescription, /ignored in "count"\/"files" modes/);
  });

  it('描述显式否掉 "context" 参数名（避免调用方猜键被 strict 校验拒绝）', () => {
    assert.match(rgsearchToolDescription, /no "context" parameter/);
    assert.match(rgsearchToolDescription, /read them back from each hit's "context" array/);
  });

  it('描述披露上下文硬帽 10 行且两侧独立计算（change invalid-arg-error-detail）', () => {
    assert.match(rgsearchToolDescription, /capped at 10 lines independently/);
    assert.match(rgsearchToolDescription, /not a line-number range/);
  });

  it('before / after 入参描述披露上限 10 与「上下文行数而非行号区间」', () => {
    const before = rgsearchInputSchema.shape.before.description ?? '';
    const after = rgsearchInputSchema.shape.after.description ?? '';
    assert.match(before, /Capped at 10/, 'before 入参描述须写明上限 10');
    assert.match(after, /cap of 10/, 'after 入参描述须写明上限 10');
    assert.match(before, /not a line-number range/, 'before 是上下文行数而非行号区间');
    assert.match(after, /not a line-number range/, 'after 是上下文行数而非行号区间');
    assert.match(after, /independent cap of 10/, '两侧独立计算须可读');
  });
});
