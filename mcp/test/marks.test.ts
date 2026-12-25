/**
 * marks 工具与 search resolve 模式的契约测试与端到端。
 *
 * 契约部分（`marks tool contract` / `search resolve contract` / `marks
 * degradation`）不依赖引擎：入参校验与拒绝路径先于任何引擎触碰，错误码即
 * 契约。端到端部分（`marks write e2e` / `marks navigation e2e` /
 * `search resolve e2e` / `marks persistence e2e`）需要真实 logcore.dll，
 * 找不到时跳过并计数（与 log-access.test.ts 同一 dllGate 口径）。
 *
 * 导航与定位语义以引擎为准：marks.next/prev 严格排他（大于/小于锚点的
 * 最近标记行，负锚点取首个 / 非正锚点无结果）；query.resolve 为最近结果行
 * （距离平局取行号较小者，越界 clamp 首/末，空集 -1）。缺省锚点按方向归一
 * （design D7：next 传引擎 -1，prev 传引擎总行数）。
 */
import assert from 'node:assert/strict';
import { appendFileSync, existsSync, mkdtempSync, readFileSync, rmSync, statSync, writeFileSync, closeSync, openSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { request, startServer, type ServerProcess } from './helpers/server-process.js';
import { sidecarPathFor, writeMarksSidecar } from './helpers/marks-sidecar.js';

const here = path.dirname(fileURLToPath(import.meta.url));

function resolveDllForTests(): string | null {
  const fromEnv = process.env.LOGCAT_LOGCORE_DLL;
  if (fromEnv !== undefined && fromEnv !== '') {
    return existsSync(fromEnv) ? fromEnv : null;
  }
  let dir = path.resolve(here, '..', '..');
  for (let depth = 0; depth < 8; depth += 1) {
    for (const profile of ['release', 'debug']) {
      const candidate = path.join(dir, 'logcore', 'target', profile, 'logcore.dll');
      if (existsSync(candidate)) return candidate;
    }
    const parent = path.dirname(dir);
    if (parent === dir) return null;
    dir = parent;
  }
  return null;
}

const DLL_PATH = resolveDllForTests();
const dllGate = DLL_PATH === null ? { skip: 'logcore.dll not found; engine e2e requires the library' } : {};

// ── 夹具 ──

const FIXTURE_ROW_COUNT = 40;
/** 命中 "ANR" 的行号（1 基序号，夹具生成用）。 */
const ANR_LINES = [5, 12, 19, 26, 33, 37];
/** 同一批命中的对外行号（0 基物理行号 = 序号 − 1）。 */
const ANR_LINE_NUMBERS = ANR_LINES.map((seq) => seq - 1);
/** 导航夹具预置标记行（1 基序号）与对应的对外行号。 */
const MARKED_LINES = [3, 8, 21, 37];
const MARKED_LINE_NUMBERS = MARKED_LINES.map((seq) => seq - 1);

function logLine(n: number): string {
  const seq = n;
  const stamp = `10-08 00:00:${String(Math.floor(seq / 10)).padStart(2, '0')}.${String((seq % 10) * 111).padStart(3, '0')}`;
  const pid = 1000 + (seq % 7);
  const tid = 2000 + (seq % 5);
  const level = ['D', 'I', 'W', 'E', 'A'][seq % 5];
  const tag = ['ActivityManager', 'SurfaceFlinger', 'DownloadManager', 'BatteryService', 'VerboseTag'][seq % 5];
  const message = ANR_LINES.includes(n)
    ? `ANR in com.example.app${n} (event dispatch timed out)`
    : `routine event ${n} processed`;
  return `${stamp} ${pid} ${tid} ${level} ${tag}: ${message}`;
}

function makeFixture(dir: string, name: string, count = FIXTURE_ROW_COUNT): { path: string; lineBytes: number[] } {
  const filePath = path.join(dir, name);
  const lines: string[] = [];
  for (let n = 1; n <= count; n += 1) lines.push(logLine(n));
  writeFileSync(filePath, `${lines.join('\n')}\n`, 'utf8');
  return { path: filePath, lineBytes: lines.map((line) => Buffer.byteLength(line, 'utf8')) };
}

let fixtureDir: string;
let writePath: string;
let navPath: string;
let navLineBytes: number[];
let rebuildPath: string;
let writeCacheRoot: string;
let navCacheRoot: string;
let emptyRoot: string;

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-marks-test-'));
  writePath = makeFixture(fixtureDir, 'write-fixture.log').path;
  const nav = makeFixture(fixtureDir, 'nav-fixture.log');
  navPath = nav.path;
  navLineBytes = nav.lineBytes;
  rebuildPath = makeFixture(fixtureDir, 'rebuild-fixture.log', 2000).path;
  // 重建夹具必须大于 64KB：侧车头指纹采样文件首 64KB，小文件尾追加会改变
  // 指纹导致恢复按身份失配拒绝（引擎 load_into 语义）；大文件尾追加不影响。
  writeCacheRoot = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-marks-write-'));
  navCacheRoot = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-marks-nav-'));
  emptyRoot = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-marks-empty-'));
  // 导航夹具：预置恢复标记 [3,8,21,37]（与 log-access.test.ts 的 marks e2e 同源口径）。
  writeMarksSidecar(navPath, path.join(navCacheRoot, 'cache'), navLineBytes, [3, 8, 21, 37]);
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
  rmSync(writeCacheRoot, { recursive: true, force: true });
  rmSync(navCacheRoot, { recursive: true, force: true });
  rmSync(emptyRoot, { recursive: true, force: true });
});

// ── 会话辅助 ──

async function initialize(server: ServerProcess, id: number): Promise<void> {
  server.send(
    request(id, 'initialize', {
      protocolVersion: LATEST_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'marks-test-client', version: '0.0.0' },
    }),
  );
  await server.waitForResponse(id);
  server.send({ jsonrpc: '2.0', method: 'notifications/initialized' });
}

interface ToolResult {
  isError?: boolean;
  structuredContent: Record<string, unknown>;
}

async function callTool(
  server: ServerProcess,
  id: number,
  name: string,
  args: Record<string, unknown>,
): Promise<ToolResult> {
  server.send(request(id, 'tools/call', { name, arguments: args }));
  const response = await server.waitForResponse(id);
  return (response.result ?? {}) as ToolResult;
}

function assertFailure(result: ToolResult, code: string): { message: string } {
  assert.equal(result.isError, true, '失败必须以错误信封返回');
  const error = (result.structuredContent as { error?: { code?: string; message?: string } }).error;
  assert.equal(error?.code, code);
  assert.ok((error?.message ?? '').length > 0);
  return { message: error?.message ?? '' };
}

function assertSuccess(result: ToolResult): Record<string, unknown> {
  assert.notEqual(result.isError, true, `期望成功，实际：${JSON.stringify(result.structuredContent)}`);
  return result.structuredContent;
}

// ── 契约（无 dll） ──

describe('marks tool contract', () => {
  it('action 缺失或非法返回 TOOL_FAILED（zod 输入校验）', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      const noAction = await callTool(server, 2, 'marks', {});
      assertFailure(noAction, 'TOOL_FAILED');
      const badAction = await callTool(server, 3, 'marks', { action: 'toggle' });
      assertFailure(badAction, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('mark / unmark 缺 row、row 为负数或非整数返回 TOOL_FAILED（先于引擎触碰）', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      const missing = await callTool(server, 2, 'marks', { action: 'mark' });
      assertFailure(missing, 'TOOL_FAILED');
      // 0 已合法（0 基对外行号），负数仍被拒绝
      const negative = await callTool(server, 3, 'marks', { action: 'unmark', row: -3 });
      assertFailure(negative, 'TOOL_FAILED');
      const fractional = await callTool(server, 4, 'marks', { action: 'mark', row: 2.5 });
      assertFailure(fractional, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('参数组合守卫：row/range 互斥、byFilter 缺 filter 或空条件、非目标动作拒收 row/filter（先于引擎触碰）', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      // row 与 range 同时携带。
      const both = await callTool(server, 2, 'marks', {
        action: 'mark',
        row: 1,
        range: { from: 1, to: 2 },
      });
      assertFailure(both, 'TOOL_FAILED');
      // mark / unmark 缺 row 也缺 range。
      const missing = await callTool(server, 3, 'marks', { action: 'unmark' });
      assertFailure(missing, 'TOOL_FAILED');
      // byFilter 缺 filter。
      const noFilter = await callTool(server, 4, 'marks', { action: 'markByFilter' });
      assertFailure(noFilter, 'TOOL_FAILED');
      // byFilter 空条件（含 markedOnly 缺省的空对象）。
      const emptyFilter = await callTool(server, 5, 'marks', { action: 'markByFilter', filter: {} });
      assertFailure(emptyFilter, 'TOOL_FAILED');
      // 非目标动作拒收 row / filter。
      const clearWithRow = await callTool(server, 6, 'marks', { action: 'clear', row: 1 });
      assertFailure(clearWithRow, 'TOOL_FAILED');
      const listWithFilter = await callTool(server, 7, 'marks', {
        action: 'listMarks',
        filter: { markedOnly: true },
      });
      assertFailure(listWithFilter, 'TOOL_FAILED');
      const navWithFilter = await callTool(server, 8, 'marks', {
        action: 'next',
        filter: { markedOnly: true },
      });
      assertFailure(navWithFilter, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('导航锚点非整数返回 TOOL_FAILED', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      const bad = await callTool(server, 2, 'marks', { action: 'next', anchor: 1.5 });
      assertFailure(bad, 'TOOL_FAILED');
      const str = await callTool(server, 3, 'marks', { action: 'prev', anchor: 'x' });
      assertFailure(str, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('引用不存在的文档标识返回 TOOL_DOC_NOT_FOUND（不触碰引擎）', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'marks', { action: 'mark', row: 1, doc: 'doc-404' });
      assertFailure(result, 'TOOL_DOC_NOT_FOUND');
      const nav = await callTool(server, 3, 'marks', { action: 'next', doc: 'doc-404' });
      assertFailure(nav, 'TOOL_DOC_NOT_FOUND');
    } finally {
      server.kill();
    }
  });

  it('引擎不可用且无驻留文档时，标记操作以无驻留文档口径拒绝（校验先于引擎触碰），会话存活', async () => {
    const server = startServer({
      LOGCAT_LOGCORE_DLL: path.join(fixtureDir, 'no-such-dll.dll'),
    });
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'marks', { action: 'mark', row: 1 });
      assertFailure(result, 'TOOL_DOC_NOT_FOUND');
      const nav = await callTool(server, 3, 'marks', { action: 'next' });
      assertFailure(nav, 'TOOL_DOC_NOT_FOUND');
      // 会话存活：列举工具照常。
      const listed = assertSuccess(await callTool(server, 4, 'list', {}));
      assert.ok(Array.isArray(listed.docs));
    } finally {
      server.kill();
    }
  });

  it('工具列举含 marks，描述声明当前标记集与不改日志文件', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      server.send(request(2, 'tools/list', {}));
      const response = await server.waitForResponse(2);
      const tools = ((response.result ?? {}) as {
        tools?: Array<{ name: string; title?: string; description: string }>;
      }).tools ?? [];
      const marks = tools.find((tool) => tool.name === 'marks');
      assert.ok(marks, 'marks 工具必须已注册');
      assert.match(marks.description, /CURRENT mark set/i);
      assert.match(marks.description, /never modified/);
      // 持久化事实（mcp-tool-docs-sync D3）：异步落盘、尽力而为、失败不作为写入错误上报。
      assert.match(marks.description, /asynchronously/i);
      assert.match(marks.description, /best-effort/i);
      assert.match(marks.description, /not reported as errors/i);
      const search = tools.find((tool) => tool.name === 'search');
      assert.ok(search, 'search 工具必须已注册');
      assert.match(search.description, /"resolve"/);
      assert.match(search.description, /marks/);
      assert.match(search.description, /message body/i);
      assert.match(search.description, /case-insensitive by default/i);
      // 崩溃条件（logcore-crash-filter）：描述必须列出 crashKinds 与其取值口径。
      assert.match(search.description, /"crashKinds"/);
      assert.match(search.description, /0 \(Java\)/);
      assert.match(search.description, /Tombstone/);
      // 标题与能力一致：查询 + 定位，不再只说计数（mcp-tool-docs-sync）。
      assert.ok(search.title, 'search 工具必须携带标题');
      assert.doesNotMatch(search.title, /Count matching/);
      assert.doesNotMatch(search.description, /never writes marks/);
      // list / rows 旧口径反向断言：标记来源已含会话内写入，不得再宣称只读（D5 防漂移）。
      const list = tools.find((tool) => tool.name === 'list');
      assert.ok(list, 'list 工具必须已注册');
      assert.match(list.description, /marks written via the "marks" tool/i);
      assert.match(list.description, /current total/i);
      assert.doesNotMatch(list.description, /read-only here/);
      assert.doesNotMatch(list.description, /never writes marks/);
      // 编码口径（mcp/log-access「正文按引擎归一后的文本返回」）：UTF-8 与 GBK 均受支持，
      // GBK 源由引擎判定并转码为 UTF-8 返回；不得再宣称「仅支持 UTF-8」或「GBK 乱码」。
      assert.match(list.description, /UTF-8, GBK and UTF-16 \(both byte orders\) text logs are supported/i);
      assert.match(list.description, /"Utf8", "Gbk", "Utf16Le" or "Utf16Be"/i);
      assert.match(list.description, /transcoded to UTF-8/i);
      assert.doesNotMatch(list.description, /Only UTF-8/i);
      assert.doesNotMatch(list.description, /mojibake/i);
      // 显式编码口径：可显式指定；省略时自动判定。
      assert.match(list.description, /pass "encoding"/i);
      assert.match(list.description, /when omitted the engine detects the encoding automatically/i);
      assert.match(list.description, /explicit encoding requires an engine that supports it/i);
      assert.match(list.description, /only when one is explicitly configured/i);
      assert.match(list.description, /otherwise the proxy stays off/i);
      assert.doesNotMatch(list.description, /shared with the desktop host/i);
      assert.match(list.description, /TOOL_PROXY_UNAVAILABLE/);
      assert.match(list.description, /Auto falls back to the proxy only when a direct open fails/i);
      assert.match(list.description, /never reported as an unreadable file/i);
      const rows = tools.find((tool) => tool.name === 'rows');
      assert.ok(rows, 'rows 工具必须已注册');
      assert.match(rows.description, /marks written via the "marks" tool/i);
      assert.doesNotMatch(rows.description, /never writes marks/);
      // export 披露空结果集行为（D4）：0 字节文件照常完成 + 先计数引导。
      const exportTool = tools.find((tool) => tool.name === 'export');
      assert.ok(exportTool, 'export 工具必须已注册');
      assert.match(exportTool.description, /0 bytes/i);
      assert.match(exportTool.description, /"markedCount"/);
      // 批量口径（mcp-hygiene-a-batch）：批量动作、单次上限、written 语义、幂等重试。
      assert.match(marks.description, /"markByFilter"/);
      assert.match(marks.description, /"unmarkByFilter"/);
      assert.match(marks.description, /"listMarks"/);
      assert.match(marks.description, /"range"/);
      assert.match(marks.description, /single-call limit/i);
      assert.match(marks.description, /10000/);
      assert.match(marks.description, /"written"/);
      assert.match(marks.description, /safe to retry/i);
      assert.match(marks.description, /ascending/i);
    } finally {
      server.kill();
    }
  });
});

describe('search resolve contract', () => {
  it('空条件的定位请求返回 TOOL_FAILED（先于引擎触碰）', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'search', { mode: 'resolve', query: {} });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('锚点非整数返回 TOOL_FAILED（zod 输入校验）', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'search', {
        mode: 'resolve',
        query: { markedOnly: true },
        anchor: 2.5,
      });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('引用不存在的文档标识返回 TOOL_DOC_NOT_FOUND', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'search', {
        mode: 'resolve',
        query: { markedOnly: true },
        doc: 'doc-404',
      });
      assertFailure(result, 'TOOL_DOC_NOT_FOUND');
    } finally {
      server.kill();
    }
  });
});

// ── 端到端（需真实引擎） ──

describe('marks write e2e', () => {
  it('标记/取消/清空全链路：幂等、可见性、越界拒绝与文件不变', dllGate, async () => {
    const server = startServer({
      LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
      LOGCAT_MCP_CACHE_DIR: path.join(writeCacheRoot, 'cache'),
    });
    try {
      await initialize(server, 1);
      const opened = assertSuccess(await callTool(server, 2, 'list', { path: writePath }));
      const openedDoc = (opened.docs as Array<Record<string, unknown>>)[0];
      assert.equal(openedDoc?.markedCount, 0, '无侧车时打开标记数为 0');

      const beforeStat = statSync(writePath);
      const marked = assertSuccess(await callTool(server, 3, 'marks', { action: 'mark', row: 9 }));
      assert.equal(marked.markedCount, 1, '标记后当前标记总数为 1');
      assert.equal(marked.row, null, '写入动作不携带导航行号');
      const again = assertSuccess(await callTool(server, 4, 'marks', { action: 'mark', row: 9 }));
      assert.equal(again.markedCount, 1, '重复标记幂等，标记总数不变');

      const afterStat = statSync(writePath);
      assert.equal(afterStat.size, beforeStat.size, '标记写入不改动日志文件大小');
      assert.equal(afterStat.mtimeMs, beforeStat.mtimeMs, '标记写入不改动日志文件修改时间');

      const invalidRow = assertFailure(
        await callTool(server, 5, 'marks', { action: 'mark', row: FIXTURE_ROW_COUNT }),
        'TOOL_FAILED',
      );
      assert.match(invalidRow.message, /row/i, '行号非法的错误描述须指明出错的行号字段');
      const outOfRange = assertFailure(
        await callTool(server, 6, 'marks', { action: 'mark', row: FIXTURE_ROW_COUNT + 1 }),
        'TOOL_FAILED',
      );
      assert.match(outOfRange.message, /row/, '越界拒绝的错误描述须指明出错的行号字段');
      assert.doesNotMatch(outOfRange.message, /InvalidArg/i, '不得泄漏引擎原始错误码');

      // 会话内标记对查询即时可见。
      const rows = assertSuccess(await callTool(server, 7, 'rows', { filter: { markedOnly: true } }));
      assert.deepEqual((rows.rows as Array<{ line: number }>).map((r) => r.line), [9]);
      const counted = assertSuccess(
        await callTool(server, 8, 'search', { mode: 'count', query: { markedOnly: true } }),
      );
      assert.equal(counted.count, 1);

      const unmarked = assertSuccess(await callTool(server, 9, 'marks', { action: 'unmark', row: 9 }));
      assert.equal(unmarked.markedCount, 0, '取消标记后总数归零');
      const unmarkAgain = assertSuccess(await callTool(server, 10, 'marks', { action: 'unmark', row: 9 }));
      assert.equal(unmarkAgain.markedCount, 0, '取消未标记行幂等');

      const cleared = assertSuccess(await callTool(server, 11, 'marks', { action: 'clear' }));
      assert.equal(cleared.markedCount, 0, '空集清空返回成功');
      assert.equal(cleared.written, null, '清空动作 written 为 null');
    } finally {
      server.kill();
    }
  });
});

describe('marks batch e2e', () => {
  /** 超限守卫夹具行数：> MAX_BATCH_MARKS(10000) 的最小实用规模。 */
  const CAP_ROW_COUNT = 10_005;
  const cacheRoots: string[] = [];

  /** 每用例独立缓存根：标记经侧车跨会话恢复，共用缓存会跨用例污染标记集。 */
  function freshCacheRoot(): string {
    const root = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-marks-batch-'));
    cacheRoots.push(root);
    return root;
  }

  after(() => {
    for (const root of cacheRoots) rmSync(root, { recursive: true, force: true });
  });

  it('区间批量：含端点、幂等、非法区间拒绝与清单', dllGate, async () => {
    const path_ = makeFixture(fixtureDir, `batch-range-${Date.now()}.log`).path;
    const server = startServer({
      LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
      LOGCAT_MCP_CACHE_DIR: path.join(freshCacheRoot(), 'cache'),
    });
    try {
      await initialize(server, 1);
      assertSuccess(await callTool(server, 2, 'list', { path: path_ }));

      const batch = assertSuccess(
        await callTool(server, 3, 'marks', { action: 'mark', range: { from: 4, to: 7 } }),
      );
      assert.equal(batch.written, 4, '区间含两端端点，written 为实际变更行数');
      assert.equal(batch.markedCount, 4);

      const again = assertSuccess(
        await callTool(server, 4, 'marks', { action: 'mark', range: { from: 4, to: 7 } }),
      );
      assert.equal(again.written, 0, '重复批量标记幂等，变更行数为 0');
      assert.equal(again.markedCount, 4, '重复批量标记幂等，总数不变');

      const single = assertSuccess(await callTool(server, 5, 'marks', { action: 'mark', row: 19 }));
      assert.equal(single.written, 1, '单行写入 written 为 1');
      assert.equal(single.markedCount, 5);

      const singleAgain = assertSuccess(
        await callTool(server, 51, 'marks', { action: 'mark', row: 19 }),
      );
      assert.equal(singleAgain.written, 0, '重复标记已标记行，变更行数为 0');
      assert.equal(singleAgain.markedCount, 5, '重复标记已标记行，总数不变');

      const partialRange = assertSuccess(
        await callTool(server, 52, 'marks', { action: 'mark', range: { from: 6, to: 9 } }),
      );
      assert.equal(partialRange.written, 2, '区间内部分行已标记时只计新增');
      assert.equal(partialRange.markedCount, 7);

      const partialUnmark = assertSuccess(
        await callTool(server, 53, 'marks', { action: 'unmark', range: { from: 8, to: 9 } }),
      );
      assert.equal(partialUnmark.written, 2, '区间内部分行未标记时只计移除');
      assert.equal(partialUnmark.markedCount, 5);

      const reversed = assertFailure(
        await callTool(server, 6, 'marks', { action: 'mark', range: { from: 7, to: 4 } }),
        'TOOL_FAILED',
      );
      assert.match(reversed.message, /range/i);
      const outOfDoc = assertFailure(
        await callTool(server, 7, 'marks', { action: 'unmark', range: { from: 0, to: FIXTURE_ROW_COUNT } }),
        'TOOL_FAILED',
      );
      assert.match(outOfDoc.message, /last line|row count|range/i);

      const list = assertSuccess(await callTool(server, 8, 'marks', { action: 'listMarks' }));
      assert.deepEqual(list.rows, [4, 5, 6, 7, 19], '清单按行号升序返回');
    } finally {
      server.kill();
    }
  });

  it('按条件批量标记/取消：命中行集、幂等、空命中成功、清单与总数一致', dllGate, async () => {
    const path_ = makeFixture(fixtureDir, `batch-filter-${Date.now()}.log`).path;
    const server = startServer({
      LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
      LOGCAT_MCP_CACHE_DIR: path.join(freshCacheRoot(), 'cache'),
    });
    try {
      await initialize(server, 1);
      assertSuccess(await callTool(server, 2, 'list', { path: path_ }));

      const marked = assertSuccess(
        await callTool(server, 3, 'marks', {
          action: 'markByFilter',
          filter: { msg: { values: ['ANR in'], mode: 'substring' } },
        }),
      );
      assert.equal(marked.written, ANR_LINES.length, '按条件批量写入命中行数');
      assert.equal(marked.markedCount, ANR_LINES.length);

      const again = assertSuccess(
        await callTool(server, 4, 'marks', {
          action: 'markByFilter',
          filter: { msg: { values: ['ANR in'], mode: 'substring' } },
        }),
      );
      assert.equal(again.written, 0, '重复按条件批量幂等，变更行数为 0');
      assert.equal(again.markedCount, ANR_LINES.length, '标记总数不变');

      const unmarkOne = assertSuccess(
        await callTool(server, 41, 'marks', { action: 'unmark', row: ANR_LINE_NUMBERS[0] }),
      );
      assert.equal(unmarkOne.written, 1, '取消单行标记 written 为 1');
      const partial = assertSuccess(
        await callTool(server, 42, 'marks', {
          action: 'markByFilter',
          filter: { msg: { values: ['ANR in'], mode: 'substring' } },
        }),
      );
      assert.equal(partial.written, 1, '按条件批量部分已标记只计新增');
      assert.equal(partial.markedCount, ANR_LINES.length);

      const list = assertSuccess(await callTool(server, 5, 'marks', { action: 'listMarks' }));
      assert.deepEqual(list.rows, ANR_LINE_NUMBERS, '清单与条件命中集一致（升序）');
      const meta = assertSuccess(await callTool(server, 6, 'list', {}));
      const metaDoc = (meta.docs as Array<{ docId: string; markedCount: number }>)[0];
      assert.equal(metaDoc?.markedCount, list.markedCount, '清单与元信息总数一致');

      const noHit = assertSuccess(
        await callTool(server, 7, 'marks', {
          action: 'markByFilter',
          filter: { msg: { values: ['no-such-substring-xyz'], mode: 'substring' } },
        }),
      );
      assert.equal(noHit.written, 0, '条件无命中 written 为 0');
      assert.equal(noHit.markedCount, ANR_LINES.length, '标记总数不变');

      const unmarked = assertSuccess(
        await callTool(server, 8, 'marks', {
          action: 'unmarkByFilter',
          filter: { msg: { values: ['ANR in'], mode: 'substring' } },
        }),
      );
      assert.equal(unmarked.written, ANR_LINES.length, '按条件批量取消命中行数');
      assert.equal(unmarked.markedCount, 0, '取消后总数归零');
    } finally {
      server.kill();
    }
  });

  it('超限守卫：区间超上限拒绝且不部分写入', dllGate, async () => {
    const capPath = makeFixture(fixtureDir, 'cap-fixture.log', CAP_ROW_COUNT).path;
    const server = startServer({
      LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
      LOGCAT_MCP_CACHE_DIR: path.join(freshCacheRoot(), 'cache'),
    });
    try {
      await initialize(server, 1);
      assertSuccess(await callTool(server, 2, 'list', { path: capPath }));

      const rejected = assertFailure(
        await callTool(server, 3, 'marks', { action: 'mark', range: { from: 0, to: CAP_ROW_COUNT - 1 } }),
        'TOOL_FAILED',
      );
      assert.match(rejected.message, /limit/, '超限拒绝须提示上限');
      assert.match(rejected.message, /search/i, '超限拒绝须提示先计数');

      const list = assertSuccess(await callTool(server, 4, 'marks', { action: 'listMarks' }));
      assert.deepEqual(list.rows, [], '超限拒绝后标记集不发生变化（不部分写入）');
    } finally {
      server.kill();
    }
  });
});

describe('marks navigation e2e', () => {
  const RESTORED = MARKED_LINE_NUMBERS;

  it('导航语义：缺省锚点、严格排他、负锚点与越界锚点', dllGate, async () => {
    const server = startServer({
      LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
      LOGCAT_MCP_CACHE_DIR: path.join(navCacheRoot, 'cache'),
    });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: navPath });

      const first = assertSuccess(await callTool(server, 3, 'marks', { action: 'next' }));
      assert.equal(first.row, 2, '缺省锚点向前导航取首个标记行');
      const last = assertSuccess(await callTool(server, 4, 'marks', { action: 'prev' }));
      assert.equal(last.row, 36, '缺省锚点向后导航取末个标记行');

      const step = assertSuccess(await callTool(server, 5, 'marks', { action: 'next', anchor: 2 }));
      assert.equal(step.row, 7, '严格排他：锚点行本身不返回');
      const back = assertSuccess(await callTool(server, 6, 'marks', { action: 'prev', anchor: 7 }));
      assert.equal(back.row, 2, '向后导航取小于锚点的最大标记行');

      const missNext = assertSuccess(await callTool(server, 7, 'marks', { action: 'next', anchor: 36 }));
      assert.equal(missNext.row, null, '末标记行之后向前导航返回无结果');
      const missPrev = assertSuccess(await callTool(server, 8, 'marks', { action: 'prev', anchor: 2 }));
      assert.equal(missPrev.row, null, '首标记行之前向后导航返回无结果');

      const negAnchor = assertSuccess(await callTool(server, 9, 'marks', { action: 'next', anchor: -5 }));
      assert.equal(negAnchor.row, 2, '负数整数锚点不被拒绝，按语义取首个');
      const beyond = assertSuccess(await callTool(server, 10, 'marks', { action: 'next', anchor: 100 }));
      assert.equal(beyond.row, null, '越界锚点按语义返回无结果');
      const beyondPrev = assertSuccess(await callTool(server, 11, 'marks', { action: 'prev', anchor: 100 }));
      assert.equal(beyondPrev.row, 36, '越界锚点向后导航取末个标记行');

      assertFailure(await callTool(server, 12, 'marks', { action: 'next', anchor: 1.5 }), 'TOOL_FAILED');

      // 导航基于当前标记集：会话内新标记立即参与导航。
      const marked = assertSuccess(await callTool(server, 13, 'marks', { action: 'mark', row: 9 }));
      assert.equal(marked.markedCount, RESTORED.length + 1, '写入结果返回当前标记总数');
      const across = assertSuccess(await callTool(server, 14, 'marks', { action: 'next', anchor: 7 }));
      assert.equal(across.row, 9, '导航反映会话内标记变更');
      const counted = assertSuccess(
        await callTool(server, 15, 'search', { mode: 'count', query: { markedOnly: true } }),
      );
      assert.equal(counted.count, RESTORED.length + 1, 'markedOnly 计数反映会话内变更');

      const cleared = assertSuccess(await callTool(server, 16, 'marks', { action: 'clear' }));
      assert.equal(cleared.markedCount, 0, '清空含恢复标记在内的全部标记');
      const emptyNav = assertSuccess(await callTool(server, 17, 'marks', { action: 'next' }));
      assert.equal(emptyNav.row, null, '空标记集导航返回无结果');
    } finally {
      server.kill();
    }
  });
});

describe('search resolve e2e', () => {
  it('定位语义：缺省锚点、最近结果行、平局取小、越界 clamp、空集', dllGate, async () => {
    const server = startServer({
      LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
      LOGCAT_MCP_CACHE_DIR: path.join(emptyRoot, 'cache'),
    });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: writePath });
      const query = { msg: { values: ['ANR'], mode: 'substring' } };

      const first = assertSuccess(await callTool(server, 3, 'search', { mode: 'resolve', query }));
      assert.equal(first.row, ANR_LINE_NUMBERS[0], '缺省锚点返回首个结果行');
      assert.equal(first.count, ANR_LINE_NUMBERS.length, 'resolve 结果携带命中总数');
      assert.ok(!('rows' in first), '定位不返回行文本');

      const nearest = assertSuccess(
        await callTool(server, 4, 'search', { mode: 'resolve', query, anchor: 8 }),
      );
      assert.equal(nearest.row, 11, '锚点居间取距离最近者（8 距 11 为 3，距 4 为 4）');

      const backward = assertSuccess(
        await callTool(server, 5, 'search', { mode: 'resolve', query, anchor: 5 }),
      );
      assert.equal(backward.row, 4, '锚点居间取距离最近者（5 距 4 为 1，距 11 为 6）');

      const tie = assertSuccess(
        await callTool(server, 6, 'search', { mode: 'resolve', query, anchor: 34 }),
      );
      assert.equal(tie.row, 32, '距离平局取行号较小者（34 距 32 与 36 均为 2）');

      const clampLast = assertSuccess(
        await callTool(server, 7, 'search', { mode: 'resolve', query, anchor: FIXTURE_ROW_COUNT + 10 }),
      );
      assert.equal(clampLast.row, ANR_LINE_NUMBERS[ANR_LINE_NUMBERS.length - 1], '锚点大于末结果行取末个');

      const clampFirst = assertSuccess(
        await callTool(server, 8, 'search', { mode: 'resolve', query, anchor: -5 }),
      );
      assert.equal(clampFirst.row, ANR_LINE_NUMBERS[0], '负数整数锚点不被拒绝，取首个结果行');

      const empty = assertSuccess(
        await callTool(server, 9, 'search', {
          mode: 'resolve',
          query: { msg: { values: ['ZZZZNOMATCH'], mode: 'substring' } },
        }),
      );
      assert.equal(empty.row, null, '空结果集返回无定位结果');
      assert.equal(empty.count, 0, '空结果集命中总数为 0');
    } finally {
      server.kill();
    }
  });
});

describe('marks persistence e2e', () => {
  it('标记变更经引擎落盘侧车；重建后标记集以恢复结果为准', dllGate, async () => {
    const server = startServer({
      LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
      LOGCAT_MCP_CACHE_DIR: path.join(writeCacheRoot, 'cache'),
    });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: rebuildPath });
      assertSuccess(await callTool(server, 3, 'marks', { action: 'mark', row: 2 }));
      assertSuccess(await callTool(server, 4, 'marks', { action: 'mark', row: 7 }));

      // 落盘为异步尽力而为：轮询等待侧车出现两条目（design Risks 时序口径）。
      const sidecar = sidecarPathFor(rebuildPath, path.join(writeCacheRoot, 'cache'));
      const deadline = Date.now() + 10000;
      let entryCount = 0;
      for (;;) {
        if (existsSync(sidecar)) {
          const bytes = readFileSync(sidecar);
          entryCount = bytes.length >= 32 ? bytes.readUInt32LE(24) : 0;
          if (entryCount >= 2) break;
        }
        if (Date.now() > deadline) {
          throw new Error(`Timed out waiting for marks sidecar persistence (entries: ${entryCount})`);
        }
        await new Promise((resolve) => setTimeout(resolve, 50));
      }

      // 追加一行触发源文件变化 → 下次查询重建 → 标记集以恢复结果为准。
      const handle = openSync(rebuildPath, 'a');
      appendFileSync(handle, `10-08 00:01:00.000 1000 2000 D ChunkTag: appended line\n`, 'utf8');
      closeSync(handle);
      const counted = assertSuccess(
        await callTool(server, 6, 'search', { mode: 'count', query: { markedOnly: true } }),
      );
      assert.equal(counted.count, 2, '重建后标记集以侧车恢复结果为准');
      const nav = assertSuccess(await callTool(server, 7, 'marks', { action: 'next' }));
      assert.equal(nav.row, 2, '重建后导航基于恢复的标记集');
    } finally {
      server.kill();
    }
  });
});
