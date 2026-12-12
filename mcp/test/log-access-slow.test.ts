/**
 * log-access 的墙钟慢用例（大样本打开取消 / 进度通知节流），独立成文件。
 *
 * 拆分原因（change `mcp-e2e-speedup` design D1）：node --test 的并行发生在
 * 文件级、文件内用例恒串行——两条大样本用例（200 万行夹具 + 打开取消 50s 级
 * + 进度 25s 级）留在 log-access 文件内会把该文件钉成主 run 关键路径，且
 * CI 与 ci-check.sh 的发现链回退验证按文件名定点运行 log-access 测试文件，
 * 会把这些与回退目的无关的墙钟用例完整重跑。独立成文件后：
 * 主 run 借文件级并行与 export e2e 等重叠，回退 run 自然不含本文件。
 *
 * 大样本夹具（200 万行，约 140MB）仅被本文件用例引用，生成逻辑随用例迁移。
 * 断言口径与拆分前完全一致（用例原文迁移，不改变任何验证语义）。
 * 行数口径（change `ci-precheck-speedup` D4）：实测装载约 12µs/行——200 万行
 * 仍约 24s，远超 150ms 的进度通知节流窗与毫秒级取消往返，验证窗口不受影响。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, appendFileSync, rmSync, closeSync, openSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { request, startServer, type ServerProcess } from './helpers/server-process.js';
import { findDevtreeDll } from '../src/logcore/discovery.js';

const here = path.dirname(fileURLToPath(import.meta.url));

/**
 * 供测试解析 dll 的查找链：环境变量 → 自工程根向上的开发树回退。
 *
 * 回退一段直接复用生产实现（`findDevtreeDll`），不另写一份档位顺序——
 * 否则用例里的回退次序会与实现漂移，CI 的发现链验证也就失去意义。
 */
function resolveDllForTests(): string | null {
  const fromEnv = process.env.LOGCAT_LOGCORE_DLL;
  if (fromEnv !== undefined && fromEnv !== '') {
    return existsSync(fromEnv) ? fromEnv : null;
  }
  return findDevtreeDll([path.resolve(here, '..', '..')]);
}

const DLL_PATH = resolveDllForTests();
const dllGate = DLL_PATH === null ? { skip: 'logcore.dll not found; engine e2e requires the library' } : {};

// ── 大样本夹具 ──

let fixtureDir: string;
let bigPath: string;
/** 大样本行数：装载耗时以秒计（本机实测约 24s，见文件头），给取消与进度通知留窗口。 */
const bigLineCount = 2_000_000;

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-test-slow-'));
  bigPath = path.join(fixtureDir, 'big.log');
  const handle = openSync(bigPath, 'w');
  const chunk: string[] = [];
  for (let n = 1; n <= bigLineCount; n += 1) {
    chunk.push(
      `10-08 ${String(Math.floor(n / 60000) % 24).padStart(2, '0')}:${String(Math.floor(n / 1000) % 60).padStart(2, '0')}.${String(n % 1000).padStart(3, '0')} ${1000 + (n % 7)} ${2000 + (n % 5)} D ChunkTag: fill line ${n} padding padding padding`,
    );
    if (chunk.length >= 50_000) {
      appendFileSync(handle, `${chunk.join('\n')}\n`, 'utf8');
      chunk.length = 0;
    }
  }
  if (chunk.length > 0) appendFileSync(handle, `${chunk.join('\n')}\n`, 'utf8');
  closeSync(handle);
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

// ── 会话辅助（与 log-access.test.ts 同源的自持副本，项目「每 e2e 文件自带 helper」模式） ──

async function initialize(server: ServerProcess, id: number): Promise<void> {
  server.send(
    request(id, 'initialize', {
      protocolVersion: LATEST_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'log-access-test-client', version: '0.0.0' },
    }),
  );
  await server.waitForResponse(id);
  server.send({ jsonrpc: '2.0', method: 'notifications/initialized' });
}

interface ToolResult {
  isError?: boolean;
  content?: Array<{ type: string; text: string }>;
  structuredContent: Record<string, unknown>;
}

/** 调用工具并返回结果信封（断言 content 与 structuredContent 同源）。
 *  timeoutMs：等待响应的上限，默认 5s；涉及大样本装载的调用必须显式放宽
 *  （CI runner 装载 500 万行实测 ~18s，默认值必超时——本地快机器压得进 5s，
 *  会呈现「本地绿、CI 红」）。 */
async function callTool(
  server: ServerProcess,
  id: number,
  name: string,
  args: Record<string, unknown>,
  timeoutMs = 5000,
): Promise<ToolResult> {
  server.send(request(id, 'tools/call', { name, arguments: args }));
  const response = await server.waitForResponse(id, timeoutMs);
  const result = (response.result ?? {}) as ToolResult;
  const text = result.content?.[0]?.text ?? '';
  if (text !== '') {
    assert.deepEqual(JSON.parse(text), result.structuredContent, '两个载体的内容必须同源');
  }
  return result;
}

/** 断言成功信封并返回结构化内容。 */
function assertSuccess(result: ToolResult): Record<string, unknown> {
  assert.notEqual(result.isError, true, `期望成功，实际：${JSON.stringify(result.structuredContent)}`);
  return result.structuredContent;
}

/** 等待携带指定进度令牌的进度通知。 */
async function waitForProgress(server: ServerProcess, token: string, timeoutMs = 30000): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  for (;;) {
    const found = server.stdoutLines.some((line) => {
      try {
        const parsed = JSON.parse(line) as { method?: string; params?: { progressToken?: unknown } };
        return parsed.method === 'notifications/progress' && parsed.params?.progressToken === token;
      } catch {
        return false;
      }
    });
    if (found) return;
    if (Date.now() > deadline) {
      throw new Error('Timed out waiting for progress notification');
    }
    await new Promise((resolve) => setTimeout(resolve, 25));
  }
}

// ── open progress cancel（打开过程可干预） ──

describe('open progress cancel', () => {
  it('携带进度令牌时收到节流后的进度通知', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      server.send(
        request(2, 'tools/call', {
          name: 'list',
          arguments: { path: bigPath },
          _meta: { progressToken: 'tok-progress' },
        }),
      );
      await waitForProgress(server, 'tok-progress');
      await server.waitForResponse(2, 120000);
    } finally {
      server.kill();
    }
  });
});

// ── open cancel e2e（打开中途取消） ──

describe('open cancel e2e', () => {
  it('大样本打开中途取消：TOOL_CANCELLED、无驻留、会话存活、同路径重开正常', { ...dllGate, timeout: 180000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      server.send(
        request(2, 'tools/call', {
          name: 'list',
          arguments: { path: bigPath },
          _meta: { progressToken: 'tok-cancel' },
        }),
      );
      // 装载确已开动（收到进度）再取消，避免装载已完成导致竞态。
      await waitForProgress(server, 'tok-cancel');
      server.send({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: 2 } });

      // 协议规定（SDK 依此实现）：取消的请求不发送响应——成功与错误载体
      // 一律省略。因此这里的可观察契约是「无响应 + 会话不受影响」。
      await new Promise((resolve) => setTimeout(resolve, 4000));
      const responded = server.stdoutLines.some((line) => line.includes('"id":2'));
      assert.equal(responded, false, '取消后不应有 id 2 的响应');

      const resident = assertSuccess(await callTool(server, 3, 'list', {}));
      assert.deepEqual(resident.docs, [], '取消后不得驻留任何文档');

      // 重开 = 取消后从头再装载大样本，耗时以十秒计（CI runner 实测 ~18s），
      // 必须显式放宽，与上方「open progress cancel」的 120s 口径一致。
      const reopen = assertSuccess(await callTool(server, 4, 'list', { path: bigPath }, 120000));
      const doc = (reopen.docs as Array<Record<string, unknown>>)[0];
      assert.equal(doc?.rowCount, bigLineCount, '取消后同路径重开必须正常');
    } finally {
      server.kill();
    }
  });
});
