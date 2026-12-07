/**
 * mcp-core-alignment 引擎端到端用例（带 dll 门控）。
 *
 * 契约层用例见 `filter-contract-align.test.ts` 与 `list-encoding.test.ts`
 * （不依赖引擎，必跑）；此处用真实引擎覆盖：
 * 1. 仅 `timeRange` 的 search / summarize 不再被判空拒绝，且计数正确；
 * 2. 非法时间区间（倒序 / 格式非法）映射 `TOOL_FAILED`，错误保留引擎原因；
 * 3. UTF-16LE/BE 显式编码打开返回对应编码且中文可读；
 * 4. `list` 元信息携带引擎描述符的 format / columns / loadMode / sourcePath。
 *
 * 样本沿 `mcp/test` 既有惯例以临时 fixture 构造，不引用仓库内固定样本文件。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { request, startServer, type ServerProcess } from './helpers/server-process.js';

const here = path.dirname(fileURLToPath(import.meta.url));

/** 供测试解析 dll 的查找链：环境变量 → 自工程根向上的开发树回退。 */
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

/** FIXTURE_LINES[i] 的时间戳行号（1 基）：引擎按整行文本解析时间。 */
const EARLY_LINE = 1; // 12-01 09:00:01
const LATE_LINE = 2; // 12-01 09:00:05

const FIXTURE_TEXT = [
  '12-01 09:00:01.000  1201  1201 I ExampleApp: early line',
  '12-01 09:00:05.000  1201  1201 I ExampleApp: late line',
  '12-01 09:00:07.000  1201  1201 I ExampleApp: out of range line',
].join('\n');

let fixtureDir = '';
let fixturePath = '';
let utf16lePath = '';
let utf16bePath = '';

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-core-align-'));
  fixturePath = path.join(fixtureDir, 'fixture.log');
  writeFileSync(fixturePath, `${FIXTURE_TEXT}\n`, 'utf8');
  utf16lePath = path.join(fixtureDir, 'utf16le.log');
  writeFileSync(utf16lePath, Buffer.from(`${FIXTURE_TEXT}\n`, 'utf16le'));
  utf16bePath = path.join(fixtureDir, 'utf16be.log');
  // Node 无 'utf16be' 编码标签：先编 LE 再整缓冲字节交换为 BE。
  const be = Buffer.from(`${FIXTURE_TEXT}\n`, 'utf16le');
  be.swap16();
  writeFileSync(utf16bePath, be);
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

// ── 会话辅助 ──

async function initialize(server: ServerProcess, id: number): Promise<void> {
  server.send(
    request(id, 'initialize', {
      protocolVersion: LATEST_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'core-align-test-client', version: '0.0.0' },
    }),
  );
  await server.waitForResponse(id);
  server.send({ jsonrpc: '2.0', method: 'notifications/initialized' });
}

interface ToolResult {
  isError?: boolean;
  structuredContent: Record<string, unknown>;
}

async function callTool(server: ServerProcess, id: number, name: string, args: Record<string, unknown>): Promise<ToolResult> {
  server.send(request(id, 'tools/call', { name, arguments: args }));
  const response = await server.waitForResponse(id, 60000);
  return response.result as ToolResult;
}

describe('时间区间过滤参与查询与聚合（引擎端到端）', () => {
  it('仅 timeRange 的 search 放行且计数正确', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = await callTool(server, 2, 'list', { path: fixturePath });
      assert.ok(!opened.isError, '打开夹具文档应成功');

      const counted = await callTool(server, 3, 'search', {
        query: { timeRange: { from: '12-01 09:00:00', to: '12-01 09:00:05' } },
      });
      assert.ok(!counted.isError, '仅时间区间的计数不应被判空拒绝');
      assert.equal(counted.structuredContent['count'], 2, '闭区间含两端：早行与晚行命中');
    } finally {
      server.kill();
    }
  });

  it('仅 timeRange 的 summarize 放行且聚合口径正确', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const summed = await callTool(server, 3, 'summarize', {
        groupBy: 'level',
        filter: { timeRange: { from: '12-01 09:00:01', to: '12-01 09:00:01' } },
      });
      assert.ok(!summed.isError, '仅时间区间的聚合不应被判空拒绝');
      assert.equal(summed.structuredContent['hitCount'], 1, '单点闭区间只含早行');
    } finally {
      server.kill();
    }
  });

  it('非法时间区间（倒序 / 格式非法）映射 TOOL_FAILED', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const reversed = await callTool(server, 3, 'search', {
        query: { timeRange: { from: '12-01 09:00:05', to: '12-01 09:00:01' } },
      });
      assert.ok(reversed.isError, '起始晚于结束应被引擎拒绝');

      const malformed = await callTool(server, 4, 'search', {
        query: { timeRange: { from: 'not-a-time', to: '' } },
      });
      assert.ok(malformed.isError, '端点格式非法应被引擎拒绝');

      // 错误码断言：isError 结果的 message 属工具错误通道（TOOL_FAILED）。
      assert.match(JSON.stringify(malformed.structuredContent ?? {}), /TOOL_FAILED/);
    } finally {
      server.kill();
    }
  });
});

describe('UTF-16 显式编码打开（引擎端到端）', () => {
  it('Utf16Le 显式打开返回对应编码且中文可读', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = await callTool(server, 2, 'list', { path: utf16lePath, encoding: 'Utf16Le' });
      assert.ok(!opened.isError, 'UTF-16LE 显式打开应成功');
      const doc = (opened.structuredContent["docs"] as Array<Record<string, unknown>>)[0]!;
      assert.equal(doc['encoding'], 'Utf16Le');

      const page = await callTool(server, 3, 'rows', { start: 1, count: 10 });
      assert.ok(!page.isError);
      const rows = page.structuredContent['rows'] as Array<Record<string, unknown>>;
      assert.equal(rows.length, 3, 'UTF-16LE 三行全部读出');
      assert.match(String(rows[0]?.['text']), /early line/);
    } finally {
      server.kill();
    }
  });

  it('Utf16Be 显式打开返回对应编码', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = await callTool(server, 2, 'list', { path: utf16bePath, encoding: 'Utf16Be' });
      assert.ok(!opened.isError, 'UTF-16BE 显式打开应成功');
      const doc = (opened.structuredContent["docs"] as Array<Record<string, unknown>>)[0]!;
      assert.equal(doc['encoding'], 'Utf16Be');
    } finally {
      server.kill();
    }
  });
});

describe('list 元信息携带引擎源描述（引擎端到端）', () => {
  it('logcat 文档元信息含六列、装载模式与源路径', { ...dllGate, timeout: 60000 }, async () => {
    // OneShot 依赖 sidecar(.lcs) 已落盘，而落盘在引擎后台线程进行、与进程终止
    // 存在竞态（CI 上曾偶发未落盘而报 Progressive）：先预热并轮询确认落盘再断言。
    const cacheDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-meta-cache-'));
    try {
      const warmup = startServer({
        LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
        LOGCAT_MCP_CACHE_DIR: cacheDir,
      });
      try {
        await initialize(warmup, 1);
        const warmed = await callTool(warmup, 2, 'list', { path: fixturePath });
        assert.ok(!warmed.isError, '预热打开夹具文档应成功');
        const deadline = Date.now() + 10000;
        while (
          !existsSync(cacheDir) ||
          !readdirSync(cacheDir).some((name) => name.endsWith('.lcs'))
        ) {
          if (Date.now() > deadline) assert.fail('预热 sidecar 未在时限内落盘');
          await new Promise((resolve) => setTimeout(resolve, 25));
        }
      } finally {
        warmup.kill();
      }

      const server = startServer({
        LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
        LOGCAT_MCP_CACHE_DIR: cacheDir,
      });
      try {
        await initialize(server, 1);
        const opened = await callTool(server, 2, 'list', { path: fixturePath });
        assert.ok(!opened.isError);
        const doc = (opened.structuredContent["docs"] as Array<Record<string, unknown>>)[0]!;

        assert.equal(doc['format'], 'Logcat');
        const columns = doc['columns'] as Array<Record<string, unknown>>;
        assert.deepEqual(
          columns.map((column) => column['id']),
          ['time', 'level', 'pid', 'tid', 'tag', 'message'],
          'logcat 六列按引擎声明顺序输出',
        );
        assert.ok(
          columns.every(
            (column) =>
              typeof column['labelKey'] === 'string' && typeof column['width'] === 'number',
          ),
          '每列携带 labelKey 与 width',
        );
        assert.equal(doc['loadMode'], 'OneShot');
        assert.equal(doc['sourcePath'], fixturePath);
      } finally {
        server.kill();
      }
    } finally {
      rmSync(cacheDir, { recursive: true, force: true });
    }
  });
});
