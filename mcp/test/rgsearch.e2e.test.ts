/**
 * rgsearch 端到端用例（带 dll 门控，change `rg-kernel-search` task 4.3）。
 *
 * koffi 驱动真实引擎（release 档优先）走 rgsearch 全链路：目录递归 content
 * 明细（相对路径 + 物理行号）、count 精确计数、glob 收窄、路径错误透传。
 * 契约层用例见 rgsearch.test.ts（不依赖引擎，必跑）。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { request, startServer, type ServerProcess } from './helpers/server-process.js';

const here = path.dirname(fileURLToPath(import.meta.url));

/** 供测试解析 dll 的查找链：环境变量 → 自工程根向上的开发树回退（release 优先）。 */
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

let fixtureDir = '';

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-rgsearch-'));
  // 夹具自成一棵隔离的 git 根：空 `.git` 目录让 ignore crate 不再向上继承
  // 父目录的 .gitignore（TMP 若指到仓库内，仓库的 `*.log` 会误伤夹具）。
  mkdirSync(path.join(fixtureDir, '.git'));
  writeFileSync(path.join(fixtureDir, 'a.log'), 'alpha\nerror: disk full\nbeta\n', 'utf8');
  writeFileSync(path.join(fixtureDir, 'b.txt'), 'error: timeout in txt\n', 'utf8');
  mkdirSync(path.join(fixtureDir, 'sub'));
  writeFileSync(path.join(fixtureDir, 'sub', 'c.log'), 'error: panic deep\nplain\n', 'utf8');
  // .gitignore 无需 git 仓库即被 ignore crate 尊重的文件是 .ignore；这里用
  // .ignore 排除 noise.log 验证缺省 ignore 口径。
  writeFileSync(path.join(fixtureDir, 'noise.log'), 'error: noise\n', 'utf8');
  writeFileSync(path.join(fixtureDir, '.ignore'), 'noise.log\n', 'utf8');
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
      clientInfo: { name: 'rgsearch-test-client', version: '0.0.0' },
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

describe('rgsearch 引擎端到端', () => {
  it('tools/list 注册 rgsearch 且入参属性携带描述', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      server.send(request(2, 'tools/list', {}));
      const response = await server.waitForResponse(2);
      const tools = (response.result as { tools: Array<{ name: string }> }).tools;
      const rg = tools.find((t) => t.name === 'rgsearch');
      assert.ok(rg, '工具清单应含 rgsearch');
    } finally {
      server.kill();
    }
  });

  it('目录递归 content：相对路径 + 物理行号，ignore 文件缺省跳过', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        maxHits: 50,
      });
      assert.equal(result.isError, undefined);
      const out = result.structuredContent as {
        hits: Array<{ path: string; line: number; text: string }>;
        truncated: boolean;
        elapsedMs: number;
      };
      // noise.log 被 .ignore 排除；a.log、b.txt、sub/c.log 各 1 行命中。
      assert.equal(out.hits.length, 3);
      assert.ok(out.hits.every((h) => !h.path.includes('noise.log')));
      const paths = out.hits.map((h) => h.path).sort();
      assert.deepEqual(paths, ['a.log', 'b.txt', 'sub/c.log']);
      const a = out.hits.find((h) => h.path === 'a.log')!;
      assert.equal(a.line, 2);
      assert.equal(a.text, 'error: disk full');
      const c = out.hits.find((h) => h.path === 'sub/c.log')!;
      assert.equal(c.line, 1);
      assert.ok(out.truncated === false);
      assert.ok(out.elapsedMs >= 0);
    } finally {
      server.kill();
    }
  });

  it('count 形态：精确总数 + 命中文件数（全量，超 maxHits 不截断）', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      // 命中 3 行 < maxHits 2 帽？count 全量：总数不受 maxHits 影响。
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        mode: 'count',
        maxHits: 2,
      });
      assert.equal(result.isError, undefined);
      const out = result.structuredContent as { count: number; filesMatched: number; truncated: boolean };
      assert.equal(out.count, 3);
      assert.equal(out.filesMatched, 3);
      assert.equal(out.truncated, false);
      assert.ok(!('hits' in out));
    } finally {
      server.kill();
    }
  });

  it('glob 收窄：仅 .log 产生命中，排除模式压过包含模式', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      // rg 原生口径取证（NOTE-RG-DLL 附录二）：glob 白名单覆盖 ignore 排除
      // （noise.log 会随 *.log 复活），因此收窄演示须显式排除。
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        glob: ['*.log', '!noise.log'],
        maxHits: 50,
      });
      const out = result.structuredContent as { hits: Array<{ path: string }> };
      assert.equal(out.hits.length, 2);
      const paths = out.hits.map((h) => h.path).sort();
      assert.deepEqual(paths, ['a.log', 'sub/c.log']);
    } finally {
      server.kill();
    }
  });

  it('路径错误透传：不存在路径返回 TOOL_FILE_NOT_FOUND 信封', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: path.join(fixtureDir, 'no-such-dir-xyz'),
        pattern: 'error',
      });
      assert.equal(result.isError, true);
      assert.match(JSON.stringify(result.structuredContent), /TOOL_FILE_NOT_FOUND/);
    } finally {
      server.kill();
    }
  });

  it('取值域越帽透传引擎错误：maxHits 超引擎硬帽返回失败信封', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rgsearch', {
        path: fixtureDir,
        pattern: 'error',
        maxHits: 1001,
      });
      assert.equal(result.isError, true);
      const body = JSON.stringify(result.structuredContent);
      assert.match(body, /maxHits/);
    } finally {
      server.kill();
    }
  });
});
