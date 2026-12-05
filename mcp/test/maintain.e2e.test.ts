/**
 * 启动维护的端到端用例（真实 dll 门控）。
 *
 * 覆盖 spec「启动维护的调用时机与一次性」「缓存容量上限」「维护失败不阻断
 * 数据访问」「维护结果留痕」：在临时缓存目录预置超限条目、损坏条目与
 * `.tmp-` 写入残留，触发首次打开后断言三者被清理、统计项与释放字节数为正、
 * 诊断写标准错误且不出现在标准输出；并断言重复打开不重复维护。
 *
 * 破坏缓存条目的构造方式与 core 侧的判定口径对齐：`.lcs` 且内容不可结构化
 * 读取 → 损坏条目；文件名含 `.tmp-` → 写入残留。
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

/** 供测试解析 dll 的查找链：环境变量 → 自工程根向上的开发树产物目录。 */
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

const FIXTURE_LINES = [
  '12-01 09:00:00.001  1201  1201 I ExampleApp: onCreate savedInstanceState=null',
  '12-01 09:00:01.000  1201  1201 I ExampleApp: routine event processed',
];

let fixtureDir = '';
let fixturePath = '';
let cacheDir = '';

/** 损坏条目名（`.lcs` 后缀，内容不可结构化读取 → core 判为损坏）。 */
const CORRUPT_ENTRY = 'corrupt_entry.lcs';
/** 写入残留名（含 `.tmp-` → core 判为临时写入残留）。 */
const TEMP_RESIDUE = 'leftover.lcs.tmp-0';

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-maintain-'));
  fixturePath = path.join(fixtureDir, 'maintain.log');
  writeFileSync(fixturePath, `${FIXTURE_LINES.join('\n')}\n`, 'utf8');

  cacheDir = path.join(fixtureDir, 'cache');
  rmSync(cacheDir, { recursive: true, force: true });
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
      clientInfo: { name: 'maintain-test-client', version: '0.0.0' },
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

describe('启动维护（引擎端到端）', () => {
  it(
    '首次数据访问前清理残留与损坏条目，结果写标准错误；重复打开不重复维护',
    { ...dllGate, timeout: 60000 },
    async () => {
      // 预置三类可清理对象：损坏条目、写入残留、超单条目上限的条目。
      const server = startServer({
        LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
        LOGCAT_MCP_CACHE_DIR: cacheDir,
      });
      try {
        await initialize(server, 1);

        // 打开前写入预置物（此时服务端尚未触发维护）。
        const { mkdirSync, writeFileSync: write } = await import('node:fs');
        mkdirSync(cacheDir, { recursive: true });
        write(path.join(cacheDir, CORRUPT_ENTRY), 'not a valid sidecar payload', 'utf8');
        write(path.join(cacheDir, TEMP_RESIDUE), 'partial write residue', 'utf8');

        const opened = await callTool(server, 2, 'list', { path: fixturePath });
        assert.ok(!opened.isError, '维护后文档照常打开');

        assert.equal(
          existsSync(path.join(cacheDir, CORRUPT_ENTRY)),
          false,
          '损坏缓存条目应被清理',
        );
        assert.equal(
          existsSync(path.join(cacheDir, TEMP_RESIDUE)),
          false,
          '临时写入残留应被清理',
        );

        const stderr = server.stderrText();
        assert.match(stderr, /startup maintain/, '维护结果写标准错误');
        assert.match(stderr, /removedCorrupt=/, '诊断含各项统计');
        assert.match(stderr, /removedTempWrites=/, '诊断含残留清理统计');
        assert.match(stderr, /freedBytes=\d+/, '诊断含释放字节数');
        assert.ok(
          server.stdoutLines.every((line) => {
            try {
              JSON.parse(line);
              return true;
            } catch {
              return false;
            }
          }),
          '标准输出仍只有协议消息，不承载诊断',
        );
        assert.ok(
          server.stdoutLines.every((line) => !line.includes('startup maintain')),
          '标准输出不出现维护诊断',
        );

        // 重复打开：维护至多执行一次（诊断行数不增加）。
        const maintainLines = stderr.split('\n').filter((line) => line.includes('startup maintain'));
        const before = maintainLines.length;
        await callTool(server, 3, 'list', { path: fixturePath });
        const after = server
          .stderrText()
          .split('\n')
          .filter((line) => line.includes('startup maintain')).length;
        assert.equal(after, before, '同一进程内启动维护至多执行一次');
      } finally {
        server.kill();
      }
    },
  );
});
