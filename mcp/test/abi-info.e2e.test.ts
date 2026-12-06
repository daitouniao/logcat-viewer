/**
 * ABI 自省诊断端到端用例（真实 dll 门控）。
 *
 * 首次打开文档触发引擎加载后，标准错误应出现自省诊断（dll 路径、ABI 版本、
 * 引擎版本与能力列表），标准输出仍只承载协议消息。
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
const DLL_PATH = path.resolve(here, '..', '..', '..', 'logcore', 'target', 'debug', 'logcore.dll');
const dllGate = existsSync(DLL_PATH)
  ? false
  : `${DLL_PATH} not found; ABI introspection e2e requires the library`;

let fixtureDir = '';
let fixturePath = '';

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-abi-'));
  fixturePath = path.join(fixtureDir, 'abi.log');
  writeFileSync(fixturePath, '12-01 09:00:00.001  1201  1201 I ExampleApp: hello\n', 'utf8');
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

async function initialize(server: ServerProcess, id: number): Promise<void> {
  server.send(
    request(id, 'initialize', {
      protocolVersion: LATEST_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'abi-info-test-client', version: '0.0.0' },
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
  const response = await server.waitForResponse(id, 60000);
  return response.result as ToolResult;
}

describe('ABI 自省诊断（引擎端到端）', { skip: dllGate }, () => {
  it('abi_info_diagnostic_on_stderr', { timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH });
    try {
      await initialize(server, 1);

      const opened = await callTool(server, 2, 'list', { path: fixturePath });
      assert.ok(!opened.isError, '文档打开成功');

      const stderr = server.stderrText();
      assert.ok(stderr.includes(DLL_PATH), '诊断含 dll 路径');
      assert.match(stderr, /engine abi introspection:/, '诊断含自省标识');
      assert.match(stderr, /abiVersion=1/, '诊断含 ABI 版本');
      assert.match(stderr, /engineVersion=/, '诊断含引擎版本');
      assert.match(stderr, /capabilities=.*crashKinds/, '诊断含能力列表');

      assert.ok(
        server.stdoutLines.every((line) => {
          try {
            JSON.parse(line);
            return true;
          } catch {
            return false;
          }
        }),
        '标准输出仍只有协议消息',
      );
      assert.ok(
        server.stdoutLines.every((line) => !line.includes('abi introspection')),
        '标准输出不出现自省诊断',
      );
    } finally {
      server.kill();
    }
  });
});
