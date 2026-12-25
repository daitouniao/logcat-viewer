/**
 * 行记录携带崩溃字段的端到端用例（带 dll 门控）。
 *
 * 契约层用例见 `crash-kinds.test.ts`（不依赖引擎，必跑）；此处验证真实引擎
 * 下发后，行记录确实按契约携带命名类别与数字编码，非崩溃行不携带。
 *
 * 样本沿 `mcp/test` 既有惯例以临时 fixture 构造，不引用仓库内固定样本文件。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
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

/** 崩溃头所在行号（0 基对外行号）：引擎把崩溃类别挂在崩溃头行上。 */
const CRASH_HEAD_LINE = 1;
/** 普通行号（0 基对外行号）：断言其不携带任何崩溃字段。 */
const PLAIN_LINE = 0;

const FIXTURE_LINES = [
  '12-01 09:00:00.001  1201  1201 I ExampleApp: onCreate savedInstanceState=null',
  '12-01 09:00:01.000  1201  1201 E AndroidRuntime: FATAL EXCEPTION: main',
  '12-01 09:00:01.000  1201  1201 E AndroidRuntime: Process: com.example.app, PID: 1201',
  '12-01 09:00:01.001  1201  1201 E AndroidRuntime: java.lang.RuntimeException: boom from fixture',
  '12-01 09:00:01.002  1201  1201 E AndroidRuntime:     at com.example.app.MainActivity.onCreate(MainActivity.kt:42)',
];

let fixtureDir = '';
let fixturePath = '';

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-crash-rows-'));
  fixturePath = path.join(fixtureDir, 'crash.log');
  writeFileSync(fixturePath, `${FIXTURE_LINES.join('\n')}\n`, 'utf8');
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
      clientInfo: { name: 'crash-rows-test-client', version: '0.0.0' },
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

describe('行记录携带崩溃字段（引擎端到端）', () => {
  it('崩溃行携带命名类别与数字编码，普通行不携带', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);

      const opened = await callTool(server, 2, 'list', { path: fixturePath });
      assert.ok(!opened.isError, '打开夹具文档应成功');

      const crashPage = await callTool(server, 3, 'rows', { start: CRASH_HEAD_LINE, count: 1 });
      assert.ok(!crashPage.isError, '读取崩溃头行应成功');
      const crashRows = crashPage.structuredContent['rows'] as Array<Record<string, unknown>>;
      const crashRow = crashRows[0];
      assert.ok(crashRow !== undefined, '应返回崩溃头行');
      assert.equal(crashRow['line'], CRASH_HEAD_LINE);
      assert.equal(crashRow['crash'], 'java');
      assert.equal(crashRow['crashKind'], 0);
      assert.equal(crashRow['pkg'], 'com.example.app');
      assert.equal(crashRow['exception'], 'java.lang.RuntimeException');

      const plainPage = await callTool(server, 4, 'rows', { start: PLAIN_LINE, count: 1 });
      assert.ok(!plainPage.isError, '读取普通行应成功');
      const plainRows = plainPage.structuredContent['rows'] as Array<Record<string, unknown>>;
      const plainRow = plainRows[0];
      assert.ok(plainRow !== undefined, '应返回普通行');
      assert.ok(!('crash' in plainRow), '非崩溃行不应携带 crash 字段');
      assert.ok(!('crashKind' in plainRow), '非崩溃行不应携带 crashKind 字段');
      assert.ok(!('exception' in plainRow), '非崩溃行不应携带 exception 字段');
      assert.ok(!('pkg' in plainRow), '非崩溃行不应携带 pkg 字段');
    } finally {
      server.kill();
    }
  });
});
