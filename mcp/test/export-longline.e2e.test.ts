/**
 * export 与 rows 的超长行对照 e2e（mcp-hygiene-a-batch：spec delta
 * mcp/export「导出内容与查询口径一致」的直接验证）。
 *
 * 需要真实 logcore.dll：找不到时整个套件跳过并计数（与 marks.test.ts 同一
 * dllGate 口径）。断言口径：消息超过行读取单字段上限（2000 字符）的行，
 * 行读取返回截断文本并显式标记截断（truncated + originalLength），而文本
 * 导出（缺省 Text）写入完整原文——未截断行两侧逐字节一致。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { request, startServer, type ServerProcess } from './helpers/server-process.js';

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
    dir = path.dirname(dir);
  }
  return null;
}

const DLL_PATH = resolveDllForTests();
const dllGate = DLL_PATH === null ? { skip: 'logcore.dll not found; engine e2e requires the library' } : {};

/** 行读取单字段上限（rows MAX_TEXT_CHARS 口径；超限即触发截断分支）。 */
const LIMIT = 2000;
const LONG_MESSAGE = 'x'.repeat(LIMIT + 500);

function logLine(n: number, message: string): string {
  const stamp = `10-08 00:00:${String(n).padStart(2, '0')}.000`;
  return `${stamp} 1000 2000 I LongLineTag: ${message}`;
}

let fixtureDir: string;
let cacheRoot: string;
let logPath: string;
let exportTarget: string;

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-longline-'));
  cacheRoot = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-longline-cache-'));
  logPath = path.join(fixtureDir, 'longline-fixture.log');
  const lines = [
    logLine(1, 'before long line'),
    logLine(2, LONG_MESSAGE),
    logLine(3, 'after long line'),
  ];
  writeFileSync(logPath, `${lines.join('\n')}\n`, 'utf8');
  exportTarget = path.join(fixtureDir, 'out.txt');
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
  rmSync(cacheRoot, { recursive: true, force: true });
});

// ── 会话辅助（与 marks.test.ts 同一口径） ──

async function initialize(server: ServerProcess, id: number): Promise<void> {
  server.send(
    request(id, 'initialize', {
      protocolVersion: LATEST_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'longline-test-client', version: '0.0.0' },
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

function assertSuccess(result: ToolResult): Record<string, unknown> {
  assert.notEqual(result.isError, true, `期望成功，实际：${JSON.stringify(result.structuredContent)}`);
  return result.structuredContent;
}

describe('export long line e2e', () => {
  it('超长行：行读取截断标记，导出文件完整原文，未截断行两侧一致', dllGate, async () => {
    const server = startServer({
      LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
      LOGCAT_MCP_CACHE_DIR: path.join(cacheRoot, 'cache'),
    });
    try {
      await initialize(server, 1);
      assertSuccess(await callTool(server, 2, 'list', { path: logPath }));

      // 行读取：第 2 行（对外行号 1）截断并显式标记；第 1/3 行原文完整。
      const rows = assertSuccess(await callTool(server, 3, 'rows', { start: 0, count: 10 }));
      const records = rows.rows as Array<{ line: number; text: string; truncated?: boolean; originalLength?: number }>;
      assert.equal(records.length, 3);
      const fullLongLine = logLine(2, LONG_MESSAGE);
      const longRow = records.find((row) => row.line === 1);
      assert.ok(longRow, '第 2 行必须返回');
      assert.equal(longRow.truncated, true, '超长行须显式标记截断');
      assert.equal(longRow.originalLength, fullLongLine.length, 'originalLength 为截断前原始长度');
      assert.equal(longRow.text, fullLongLine.slice(0, LIMIT), '行读取返回截断文本');

      // 文本导出（缺省）：目标文件按行序写入完整原文。
      const exported = assertSuccess(
        await callTool(server, 4, 'export', { path: exportTarget, overwrite: true }),
      );
      assert.equal(exported.rows, 3);
      const fileLines = readFileSync(exportTarget, 'utf8').split('\n').filter((line) => line !== '');
      assert.equal(fileLines.length, 3);
      assert.equal(fileLines[1], fullLongLine, '导出文件第 2 行为完整超长原文');

      // 未截断行逐字节一致（spec 一致性口径的前半段）。
      assert.equal(records[0]?.text, fileLines[0]);
      assert.equal(records[2]?.text, fileLines[2]);
    } finally {
      server.kill();
    }
  });
});
