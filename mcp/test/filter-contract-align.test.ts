/**
 * 过滤条件契约对齐（change `mcp-filter-contract-align`）。
 *
 * 覆盖三件事：
 * 1. 有效条件判定与服务端口径一致——级别条件覆盖全部合法级别（1..=7）时
 *    视为该列不生效（与引擎 `crates/core/src/filter.rs` 的
 *    `FilterExpr::normalized_is_empty` 逐键一致）。
 * 2. `search` 与 `rows` 复用同一判定入口，同一条件给出相同的空/非空判定。
 * 3. 描述面对外披露过滤条件的取值域与文档标识入参的语义（防描述漂移）。
 *
 * 判定部分不触碰引擎：判定发生在任何引擎触碰之前，工具在此路径上直接以
 * 参数错误拒绝（spec「空条件 SHALL 拒绝」）。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { ToolErrorCode } from '../src/contract.js';
import { ToolError } from '../src/tool-error.js';
import { CRASH_KIND_NAMES } from '../src/logcore/crash-kind.js';
import {
  FILTER_SHAPE_HINT,
  hasValidCondition,
  isEmptyCondition,
  validateFilter,
} from '../src/tools/filter-condition.js';
import { createExportTool } from '../src/tools/export.js';
import { createMarksTool } from '../src/tools/marks.js';
import { searchToolDescription } from '../src/tools/search.js';
import { rowsToolDescription } from '../src/tools/rows.js';
import { summarizeToolDescription } from '../src/tools/summarize.js';
import { contextToolDescription } from '../src/tools/context.js';
import { exportToolDescription } from '../src/tools/export.js';
import { marksToolDescription } from '../src/tools/marks.js';
import { createSearchTool } from '../src/tools/search.js';
import { createRowsTool } from '../src/tools/rows.js';
import { createSummarizeTool } from '../src/tools/summarize.js';
import type { DocumentManager } from '../src/docs/manager.js';
import type { ToolContext } from '../src/tool-context.js';

/** 级别列的全部合法取值（引擎口径 1..=7）。 */
const ALL_LEVELS = [1, 2, 3, 4, 5, 6, 7];

const ctx: ToolContext = { signal: new AbortController().signal };

/** 记录引擎侧触碰的桩 manager：判定路径上不应有任何一次触碰。 */
function stubManager(calls: string[]): DocumentManager {
  return {
    current: () => {
      calls.push('current');
      return null;
    },
    count: async () => {
      calls.push('count');
      return { count: 0, scannedRows: 0, elapsedMs: 0 };
    },
    rows: async () => {
      calls.push('rows');
      return { rows: [], start: 1, returned: 0, hitCount: 0, elapsedMs: 0 };
    },
    aggregate: async () => {
      calls.push('aggregate');
      return { items: [], totalDistinct: 0, truncated: false, hitCount: 0, elapsedMs: 0 };
    },
  } as unknown as DocumentManager;
}

describe('有效条件判定（与服务端口径一致）', () => {
  it('空对象与全空列判为空条件', () => {
    assert.equal(isEmptyCondition({}), true);
    assert.equal(isEmptyCondition({ levels: [], minutes: [], crashKinds: [] }), true);
    assert.equal(isEmptyCondition({ msg: { values: [] }, tags: { values: [] } }), true);
    assert.equal(isEmptyCondition({ markedOnly: false }), true);
  });

  it('级别条件覆盖全部合法级别时判为空条件（引擎同款特判）', () => {
    assert.equal(isEmptyCondition({ levels: ALL_LEVELS }), true);
    // 顺序与重复不影响判定口径。
    assert.equal(isEmptyCondition({ levels: [7, 6, 5, 4, 3, 2, 1, 1] }), true);
  });

  it('非全选的级别条件仍判为有效', () => {
    assert.equal(hasValidCondition({ levels: [3] }), true);
    assert.equal(hasValidCondition({ levels: [1, 2, 3, 4, 5, 6] }), true);
    assert.equal(hasValidCondition({ levels: [0] }), true);
  });

  it('其余列的判定口径不变', () => {
    assert.equal(hasValidCondition({ minutes: [0] }), true);
    assert.equal(hasValidCondition({ crashKinds: [0] }), true);
    assert.equal(hasValidCondition({ crashKinds: [0, 1, 2, 3] }), true);
    assert.equal(hasValidCondition({ pids: { values: [100] } }), true);
    assert.equal(hasValidCondition({ tids: { values: [200] } }), true);
    assert.equal(hasValidCondition({ tags: { values: ['Activity'] } }), true);
    assert.equal(hasValidCondition({ msg: { values: ['ANR'] } }), true);
    assert.equal(hasValidCondition({ markedOnly: true }), true);
  });

  it('未知列（值非对象）不构成有效条件', () => {
    assert.equal(isEmptyCondition({ foo: 1 }), true);
  });
});

describe('时间区间条件（mcp-core-alignment：至少一端非空即有效）', () => {
  it('任一端点非空字符串即判为有效条件', () => {
    assert.equal(hasValidCondition({ timeRange: { from: '12-06 10:00:00', to: '12-06 10:00:01' } }), true);
    assert.equal(hasValidCondition({ timeRange: { from: '12-06 10:00:00' } }), true);
    assert.equal(hasValidCondition({ timeRange: { to: '12-06 10:00:01' } }), true);
  });

  it('两端都空或都缺省判为空条件（单独提交会被拒绝）', () => {
    assert.equal(isEmptyCondition({ timeRange: {} }), true);
    assert.equal(isEmptyCondition({ timeRange: { from: '', to: '' } }), true);
    assert.equal(isEmptyCondition({ timeRange: { from: '' } }), true);
    assert.equal(isEmptyCondition({ timeRange: { to: null } }), true);
    assert.equal(isEmptyCondition({ timeRange: 'bad' }), true);
    assert.equal(isEmptyCondition({ timeRange: ['12-06 10:00:00'] }), true);
  });

  it('时间区间与列条件相交仍判为有效', () => {
    assert.equal(hasValidCondition({ timeRange: {}, msg: { values: ['ANR'] } }), true);
    assert.equal(hasValidCondition({ timeRange: { from: '12-06 10:00:00' }, levels: [3] }), true);
  });
});

describe('仅时间区间在三个工具上放行（不触碰判定拒绝路径）', () => {
  it('search / rows / summarize 均进入数据面', async () => {
    const searchCalls: string[] = [];
    const rowsCalls: string[] = [];
    const summarizeCalls: string[] = [];
    const search = createSearchTool(stubManager(searchCalls));
    const rows = createRowsTool(stubManager(rowsCalls));
    const summarize = createSummarizeTool(stubManager(summarizeCalls));

    const range = { timeRange: { from: '12-06 10:00:00', to: '12-06 10:00:01' } };
    await search.handle({ query: range }, ctx);
    await rows.handle({ filter: range }, ctx);
    await summarize.handle({ groupBy: 'level', filter: range }, ctx);
    assert.ok(searchCalls.includes('count'), 'search 应进入计数路径');
    assert.ok(rowsCalls.includes('rows'), 'rows 应进入分页路径');
    assert.ok(summarizeCalls.includes('aggregate'), 'summarize 应进入聚合路径');
  });

  it('两端全空的 timeRange 单独提交仍按空条件以 TOOL_FAILED 拒绝', async () => {
    const calls: string[] = [];
    const search = createSearchTool(stubManager(calls));
    await assert.rejects(
      () => search.handle({ query: { timeRange: {} } }, ctx),
      (error: unknown) => error instanceof ToolError && error.code === ToolErrorCode.Failed,
    );
    assert.deepEqual(calls, [], '空条件路径不得触碰引擎');
  });
});

describe('search 与 rows 的判定口径一致', () => {
  it('全选级别条件在两个工具上均以 TOOL_FAILED 拒绝，且不触碰引擎', async () => {
    const searchCalls: string[] = [];
    const rowsCalls: string[] = [];
    const search = createSearchTool(stubManager(searchCalls));
    const rows = createRowsTool(stubManager(rowsCalls));

    await assert.rejects(
      () => search.handle({ query: { levels: ALL_LEVELS } }, ctx),
      (error: unknown) =>
        error instanceof ToolError && error.code === ToolErrorCode.Failed,
    );
    await assert.rejects(
      () => rows.handle({ filter: { levels: ALL_LEVELS } }, ctx),
      (error: unknown) =>
        error instanceof ToolError && error.code === ToolErrorCode.Failed,
    );

    assert.deepEqual(searchCalls, [], 'search 在空条件路径上不得触碰引擎');
    assert.deepEqual(rowsCalls, [], 'rows 在空条件路径上不得触碰引擎');
  });

  it('同一条件在两个工具上给出相同的空/非空判定', async () => {
    const searchCalls: string[] = [];
    const rowsCalls: string[] = [];
    const search = createSearchTool(stubManager(searchCalls));
    const rows = createRowsTool(stubManager(rowsCalls));

    // 有效条件：两个工具都应越过判定进入数据面。
    await search.handle({ query: { levels: [3] } }, ctx);
    await rows.handle({ filter: { levels: [3] } }, ctx);
    assert.ok(searchCalls.includes('count'), 'search 应进入计数路径');
    assert.ok(rowsCalls.includes('rows'), 'rows 应进入分页路径');

    // 空条件：两个工具都应被拒绝。
    const emptyCalls: string[] = [];
    const emptySearch = createSearchTool(stubManager(emptyCalls));
    const emptyRows = createRowsTool(stubManager(emptyCalls));
    await assert.rejects(() => emptySearch.handle({ query: {} }, ctx));
    await assert.rejects(() => emptyRows.handle({ filter: {} }, ctx));
    assert.deepEqual(emptyCalls, [], '空条件路径不得触碰引擎');
  });
});

describe('描述披露：取值域与文档标识语义', () => {
  it('search 披露取值域、文档标识语义与全选级别的空条件口径', () => {
    assert.match(searchToolDescription, /levels 1–7/);
    assert.match(searchToolDescription, /minutes 0–59/);
    assert.match(searchToolDescription, /crash kinds 0–3/);
    assert.match(searchToolDescription, /"doc"/);
    assert.match(searchToolDescription, /TOOL_DOC_NOT_FOUND/);
    assert.match(searchToolDescription, /every valid level \(1–7\) is likewise treated as no condition/);
  });

  it('search 首句即披露 msg 只扫消息体、搜 tag 用 tags（mcp-blackbox-alignment）', () => {
    // 首句醒目位置：IMPORTANT 前置，两轮黑盒均在此踩坑。
    assert.match(
      searchToolDescription,
      /^Query log rows matching a filter in the open document\. IMPORTANT: "msg" matches the /,
    );
    assert.match(searchToolDescription, /yields 0 hits/);
    assert.match(searchToolDescription, /"tags"[\s\S]*?instead\./);
  });

  it('search 披露 ecus 为 ECU 列现值（WEID 优先）、tag 列为 APID/CTID 复合（ecus 与 apids 语义区分）', () => {
    assert.match(searchToolDescription, /the ECU id shown in the ECU column/);
    assert.match(
      searchToolDescription,
      /extended-header WEID takes precedence over the storage-header ECU id/,
    );
    assert.match(searchToolDescription, /"apids"\/"ctids"/);
    assert.match(searchToolDescription, /composite "APID\/CTID"/);
  });

  it('rows 披露 CTID 列的上下文注册映射语义（dlt-ctxt-longname-cache）', () => {
    assert.match(rowsToolDescription, /Context registration mapping applies to "ctid"/);
    assert.match(rowsToolDescription, /context id "CTXT"/);
    assert.match(rowsToolDescription, /\(ecu, apid, short name\) to the long name/);
    assert.match(rowsToolDescription, /persisted mapping from earlier sessions/);
  });

  it('search 披露 timeRange 按存储时间填写、不做时区换算（DLT 与文件名时区差异）', () => {
    assert.match(searchToolDescription, /no timezone conversion/);
    assert.match(searchToolDescription, /stored-time form/);
    assert.match(searchToolDescription, /differ from the/);
    assert.match(searchToolDescription, /file name's local time/);
  });

  it('四个工具的描述均披露 timeRange 口径（端点格式、闭区间与至少一端）', () => {
    for (const description of [
      searchToolDescription,
      rowsToolDescription,
      summarizeToolDescription,
      exportToolDescription,
    ]) {
      assert.match(description, /"timeRange"/);
      assert.match(description, /MM-DD HH:MM:SS/);
      assert.match(description, /closed interval/);
      assert.match(description, /at least one (non-empty|required)/);
    }
    // search 需额外声明 timeRange 单独即有效条件。
    assert.match(
      searchToolDescription,
      /a time range with at least one non-empty endpoint counts as a valid condition on its own/,
    );
  });

  it('rows 披露取值域与文档标识语义', () => {
    assert.match(rowsToolDescription, /levels 1–7/);
    assert.match(rowsToolDescription, /minutes 0–59/);
    assert.match(rowsToolDescription, /"doc"/);
    assert.match(rowsToolDescription, /TOOL_DOC_NOT_FOUND/);
    assert.match(rowsToolDescription, /every valid level \(1–7\) counts as no valid condition/);
  });

  it('context 披露文档标识语义', () => {
    assert.match(contextToolDescription, /"doc"/);
    assert.match(contextToolDescription, /TOOL_DOC_NOT_FOUND/);
  });

  it('export 披露取值域与文档标识语义', () => {
    assert.match(exportToolDescription, /levels 1–7/);
    assert.match(exportToolDescription, /minutes 0–59/);
    assert.match(exportToolDescription, /"doc"/);
    assert.match(exportToolDescription, /TOOL_DOC_NOT_FOUND/);
  });

  it('marks 披露文档标识语义', () => {
    assert.match(marksToolDescription, /"doc"/);
    assert.match(marksToolDescription, /TOOL_DOC_NOT_FOUND/);
  });

  it('崩溃类别的取值集合描述与行记录取值集合同源', () => {
    // 描述中出现的类别名集合必须等于对外命名枚举集合（大小写不敏感）。
    for (const description of [searchToolDescription, exportToolDescription]) {
      const mentioned = CRASH_KIND_NAMES.filter((name) =>
        new RegExp(name, 'i').test(description),
      );
      assert.deepEqual(
        [...mentioned].sort(),
        [...CRASH_KIND_NAMES].sort(),
        '描述中的崩溃类别集合必须与对外命名枚举一致',
      );
    }
    // 编码与名称的对应：0/1/2/3 依次对应 Java/Native/ANR/Tombstone。
    assert.match(searchToolDescription, /0 \(Java\)/);
    assert.match(searchToolDescription, /1 \(Native\)/);
    assert.match(searchToolDescription, /2 \(ANR\)/);
    assert.match(searchToolDescription, /3 \(Tombstone\)/);
    assert.equal(CRASH_KIND_NAMES.length, 4, '对外命名枚举的类别数与引擎编码数一致');
  });
});

describe('过滤条件容器形状与列名校验（mcp-hygiene-b-batch）', () => {
  const isShapeError = (error: unknown): boolean =>
    error instanceof ToolError && error.code === ToolErrorCode.Failed;

  it('对象列传裸数组被拒并含列名与示例', () => {
    assert.throws(() => validateFilter({ pids: [123] }), (error: unknown) => {
      assert.ok(isShapeError(error));
      const message = (error as ToolError).message;
      assert.match(message, /"pids"/);
      assert.match(message, /\{"values":\[123\]\}/);
      return true;
    });
  });

  it('文本对象列示例按文本列给出', () => {
    assert.throws(
      () => validateFilter({ tags: 'Activity' }),
      /"tags" must be an object such as \{"values":\["example"\]\}/,
    );
  });

  it('数组列传对象形态被拒', () => {
    assert.throws(
      () => validateFilter({ levels: { values: [3] } }),
      /"levels" must be an array such as \[3\]/,
    );
  });

  it('timeRange 传字符串被拒且不报空条件', () => {
    assert.throws(
      () => validateFilter({ timeRange: '12-21 10:00:00' }),
      /"timeRange" must be an object/,
    );
  });

  it('markedOnly 传非布尔被拒', () => {
    assert.throws(() => validateFilter({ markedOnly: 1 }), /"markedOnly" must be a boolean/);
  });

  it('多列形状不合规时点明首个不合规列', () => {
    assert.throws(() => validateFilter({ levels: {}, pids: [1] }), /"pids"/);
  });

  it('未知列名被拒并列出可用列', () => {
    assert.throws(() => validateFilter({ pid: [123] }), (error: unknown) => {
      const message = (error as ToolError).message;
      assert.match(message, /"pid" is not a known filter column/);
      assert.match(message, /"pids"/);
      assert.match(message, /"timeRange"/);
      return true;
    });
  });

  it('形状合规的条件不被拒', () => {
    assert.doesNotThrow(() => validateFilter({ pids: { values: [123] } }));
    assert.doesNotThrow(() =>
      validateFilter({ levels: [3], timeRange: { from: '12-21 10:00:00' }, markedOnly: true }),
    );
  });

  it('五个入口在触碰引擎之前拒绝形状错误', async () => {
    const searchCalls: string[] = [];
    const rowsCalls: string[] = [];
    const summarizeCalls: string[] = [];
    const marksCalls: string[] = [];
    const exportCalls: string[] = [];
    const search = createSearchTool(stubManager(searchCalls));
    const rows = createRowsTool(stubManager(rowsCalls));
    const summarize = createSummarizeTool(stubManager(summarizeCalls));
    const marks = createMarksTool(stubManager(marksCalls));
    const exportTool = createExportTool(stubManager(exportCalls));

    await assert.rejects(() => search.handle({ query: { pids: [123] } }, ctx), isShapeError);
    await assert.rejects(() => rows.handle({ filter: { pids: [123] } }, ctx), isShapeError);
    await assert.rejects(
      () => summarize.handle({ groupBy: 'level', filter: { pids: [123] } }, ctx),
      isShapeError,
    );
    await assert.rejects(
      () => marks.handle({ action: 'markByFilter', filter: { pids: [123] } }, ctx),
      isShapeError,
    );
    await assert.rejects(
      () => exportTool.handle({ path: 'D:/tmp/out.txt', filter: { pids: [123] } }, ctx),
      isShapeError,
    );

    assert.deepEqual(searchCalls, [], 'search 不得触碰引擎');
    assert.deepEqual(rowsCalls, [], 'rows 不得触碰引擎');
    assert.deepEqual(summarizeCalls, [], 'summarize 不得触碰引擎');
    assert.deepEqual(marksCalls, [], 'marks 不得触碰引擎');
    assert.deepEqual(exportCalls, [], 'export 不得触碰引擎');
  });
});

describe('描述披露：形状校验与 written 口径（mcp-hygiene-b-batch）', () => {
  it('五个入口的描述均含共享形状提示', () => {
    for (const description of [
      searchToolDescription,
      rowsToolDescription,
      summarizeToolDescription,
      marksToolDescription,
      exportToolDescription,
    ]) {
      assert.ok(description.includes(FILTER_SHAPE_HINT), '描述须与校验同源');
    }
  });

  it('marks 描述披露重复标记的 written 为 0', () => {
    assert.match(
      marksToolDescription,
      /re-marking an already-marked row or unmarking an unmarked row succeeds but reports 0/,
    );
  });
});
