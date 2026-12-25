/**
 * 日志数据工具（list / search / rows）的契约测试与端到端。
 *
 * 契约部分（`list tool` / `search count tool` / `rows tool` /
 * `engine unavailable degradation` / `doc session lifecycle`）不依赖引擎：
 * 入参校验与拒绝路径必须先于任何引擎触碰，错误码即契约（spec「错误语义」）。
 * 端到端部分（`log access e2e`）需要真实 logcore.dll：找不到 dll 时跳过并
 * 计数——CI 的 mcp 作业先构建引擎并注入 LOGCAT_LOGCORE_DLL，本地开发树命中
 * 回退查找时自动启用。墙钟慢用例（`open progress cancel` / `open cancel e2e`
 * 与 500 万行大样本夹具）已拆至 `log-access-slow.test.ts`：文件级并行 +
 * 发现链回退 run 定点运行本文件时不再重跑慢用例（change `mcp-e2e-speedup`）。
 *
 * 过滤 JSON 语义以 `crates/core/src/filter.rs` 为准：`case: true` 为大小写
 * 敏感（原样比较），缺省 `false` 折叠不敏感；`exclude: true` 为列级取反。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, appendFileSync, statSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { request, startServer, type ServerProcess } from './helpers/server-process.js';
import { sidecarPathFor, writeMarksSidecar } from './helpers/marks-sidecar.js';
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

// ── 夹具 ──

const FIXTURE_ROW_COUNT = 40;
/** 命中 "ANR" 的行号（1 基序号，夹具生成用）：断言与夹具同步。 */
const ANR_LINES = [5, 12, 19, 26, 33, 37];
/** 同一批命中的对外行号（0 基物理行号 = 序号 − 1）。 */
const ANR_LINE_NUMBERS = ANR_LINES.map((seq) => seq - 1);
const FIXTURE_LONG_LINE = 21;
const FIXTURE_CHINESE_LINE = 8;

function logLine(n: number): string {
  const seq = n;
  const stamp = `10-08 00:00:${String(Math.floor(seq / 10)).padStart(2, '0')}.${String((seq % 10) * 111).padStart(3, '0')}`;
  const pid = 1000 + (seq % 7);
  const tid = 2000 + (seq % 5);
  const level = ['D', 'I', 'W', 'E', 'A'][seq % 5];
  const tag = ['ActivityManager', 'SurfaceFlinger', 'DownloadManager', 'BatteryService', 'VerboseTag'][seq % 5];
  if (seq === FIXTURE_LONG_LINE) {
    return `${stamp} ${pid} ${tid} I VerboseTag: ${'x'.repeat(3000)}`;
  }
  if (seq === FIXTURE_CHINESE_LINE) {
    return `${stamp} ${pid} ${tid} D SurfaceFlinger: 加载完成，用时 9994ms`;
  }
  const message = ANR_LINES.includes(n)
    ? `ANR in com.example.app${n} (event dispatch timed out)`
    : `routine event ${n} processed`;
  return `${stamp} ${pid} ${tid} ${level} ${tag}: ${message}`;
}

let fixtureDir: string;
let fixturePath: string;
/** 物理行号夹具：首行横幅 + 第 3 行空行，对外行号为 0 基物理行号。 */
let physicalPath: string;
/** GBK 夹具路径（编码判定与正文归一的端到端取证）。 */
let gbkPath: string;
/** 夹具逐行字节长度（侧车夹具的行偏移复验口径）。 */
let fixtureLineBytes: number[] = [];

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-test-'));
  fixturePath = path.join(fixtureDir, 'fixture.log');
  const lines: string[] = [];
  for (let n = 1; n <= FIXTURE_ROW_COUNT; n += 1) {
    lines.push(logLine(n));
  }
  appendFileSync(fixturePath, `${lines.join('\n')}\n`, 'utf8');
  fixtureLineBytes = lines.map((line) => Buffer.byteLength(line, 'utf8'));

  physicalPath = path.join(fixtureDir, 'physical.log');
  writeFileSync(
    physicalPath,
    [
      '--------- beginning of main',
      logLine(1),
      '',
      logLine(2),
      logLine(3),
    ].join('\n') + '\n',
    'utf8',
  );

  // GBK 夹具：GBK 字节字面量（固定字节，不用编码器生成，避免同库自证）。
  // 首行含 "中文" 的 GBK 字节（d6 d0 ce c4），落在引擎头部判定窗口内。
  gbkPath = path.join(fixtureDir, 'gbk.log');
  writeFileSync(
    gbkPath,
    Buffer.concat([
      Buffer.from('10-08 00:00:00.000 1000 2000 D SurfaceFlinger: ', 'utf8'),
      Buffer.from([0xd6, 0xd0, 0xce, 0xc4]),
      Buffer.from('\n', 'utf8'),
      Buffer.from('10-08 00:00:01.000 1000 2000 D SurfaceFlinger: routine event\n', 'utf8'),
    ]),
  );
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

/** 断言错误信封：错误标记置位且错误码匹配。 */
function assertFailure(result: ToolResult, code: string): void {
  assert.equal(result.isError, true, '失败必须以错误信封返回');
  const error = (result.structuredContent as { error?: { code?: string; message?: string } }).error;
  assert.equal(error?.code, code);
  assert.ok((error?.message ?? '').length > 0);
}

function assertSuccess(result: ToolResult): Record<string, unknown> {
  assert.notEqual(result.isError, true, `期望成功，实际：${JSON.stringify(result.structuredContent)}`);
  return result.structuredContent;
}

// ── list tool（契约 + 降级前置） ──

describe('list tool', () => {
  it('描述披露失败口径：文件缺失、非日志格式与无驻留文档的错误码（mcp-blackbox-alignment）', async () => {
    const { listToolDescription } = await import('../src/tools/list.js');
    assert.match(listToolDescription, /TOOL_FILE_NOT_FOUND/);
    assert.match(listToolDescription, /TOOL_FORMAT_UNSUPPORTED/);
    assert.match(listToolDescription, /TOOL_DOC_NOT_FOUND/);
    assert.match(listToolDescription, /not a supported log format/);
  });

  it('缺少路径返回 TOOL_PATH_REQUIRED，不触碰引擎', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'list', { path: '' });
      assertFailure(result, 'TOOL_PATH_REQUIRED');
    } finally {
      server.kill();
    }
  });

  it('指向不存在的文件返回 TOOL_FILE_NOT_FOUND', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const missing = path.join(fixtureDir, 'missing.log');
      const result = await callTool(server, 2, 'list', { path: missing });
      assertFailure(result, 'TOOL_FILE_NOT_FOUND');
    } finally {
      server.kill();
    }
  });

  it('指向目录返回 TOOL_FORMAT_UNSUPPORTED', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'list', { path: fixtureDir });
      assertFailure(result, 'TOOL_FORMAT_UNSUPPORTED');
    } finally {
      server.kill();
    }
  });

  it('相对路径显式拒绝为 TOOL_FAILED（回显原路径，不做 cwd 归一化）', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'list', { path: 'logs/app.log' });
      assertFailure(result, 'TOOL_FAILED');
      const message = String(
        (result.structuredContent as { error?: { message?: string } }).error?.message ?? '',
      );
      assert.match(message, /logs\/app\.log/, '错误消息须回显调用方传入的相对路径');
      assert.match(message, /absolute path/i, '错误消息须指明必须使用绝对路径');
      assert.doesNotMatch(message, /InvalidArg/i, '不得泄漏引擎原始 InvalidArg');
    } finally {
      server.kill();
    }
  });

  it('无驻留文档时返回空数组', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = assertSuccess(await callTool(server, 2, 'list', {}));
      assert.deepEqual(result.docs, []);
    } finally {
      server.kill();
    }
  });
});

// ── search count tool（契约） ──

describe('search count tool', () => {
  it('空条件返回 TOOL_FAILED', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'search', { mode: 'count', query: {} });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('条件列 values 全空同样返回 TOOL_FAILED', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'search', {
        mode: 'count',
        query: { msg: { values: [] } },
      });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('数组列条件（levels）为有效条件：放行至文档校验（无文档时 TOOL_DOC_NOT_FOUND）', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'search', {
        mode: 'count',
        query: { levels: [3] },
      });
      assertFailure(result, 'TOOL_DOC_NOT_FOUND');
    } finally {
      server.kill();
    }
  });

  it('markedOnly 单传为有效条件：放行至文档校验（无文档时 TOOL_DOC_NOT_FOUND）', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'search', {
        mode: 'count',
        query: { markedOnly: true },
      });
      assertFailure(result, 'TOOL_DOC_NOT_FOUND');
    } finally {
      server.kill();
    }
  });

  it('markedOnly 为 false 不构成有效条件：返回 TOOL_FAILED', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'search', {
        mode: 'count',
        query: { markedOnly: false },
      });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('引用不存在的文档标识返回 TOOL_DOC_NOT_FOUND', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'search', {
        mode: 'count',
        doc: 'doc-999',
        query: { msg: { values: ['ANR'] } },
      });
      assertFailure(result, 'TOOL_DOC_NOT_FOUND');
    } finally {
      server.kill();
    }
  });
});

// ── rows tool（契约） ──

describe('rows tool', () => {
  it('start 为负数与非整数按倒数 / 参数错误处理（0 为合法首行）', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      // 0 已合法（0 基对外行号）：非整数仍被拒绝
      const result = await callTool(server, 2, 'rows', { start: 1.5, count: 10 });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('空 filter 对象返回 TOOL_FAILED（不等效为全量分页，design D4）', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rows', { count: 10, filter: {} });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('filter 各列全空返回 TOOL_FAILED', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rows', {
        count: 10,
        filter: { msg: { values: [] } },
      });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('数组列 filter（levels）为有效条件：放行至文档校验（无文档时 TOOL_DOC_NOT_FOUND）', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rows', { count: 10, filter: { levels: [3] } });
      assertFailure(result, 'TOOL_DOC_NOT_FOUND');
    } finally {
      server.kill();
    }
  });

  it('页大小超上限返回 TOOL_FAILED', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rows', { count: 2001 });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('引用不存在的文档标识返回 TOOL_DOC_NOT_FOUND', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rows', { doc: 'doc-999', count: 10 });
      assertFailure(result, 'TOOL_DOC_NOT_FOUND');
    } finally {
      server.kill();
    }
  });

  it('rows_backward_rejects_start_and_end: start 与 end 互斥，返回 TOOL_FAILED', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'rows', { start: 1, end: 5 });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('rows_backward_rejects_invalid_end: end 为负数或非整数返回 TOOL_FAILED（0 为合法空页）', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      let id = 2;
      for (const end of [-3, 2.5]) {
        const result = await callTool(server, id, 'rows', { end });
        assertFailure(result, 'TOOL_FAILED');
        id += 1;
      }
    } finally {
      server.kill();
    }
  });
});

// ── context tool（契约） ──

describe('context tool', () => {
  it('锚点缺失返回 TOOL_FAILED', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'context', {});
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('锚点非整数（小数）返回 TOOL_FAILED', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'context', { anchor: 2.5 });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('锚点为负数返回 TOOL_FAILED（0 为合法首行）', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const negative = await callTool(server, 2, 'context', { anchor: -5 });
      assertFailure(negative, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('前窗或后窗为负数返回 TOOL_FAILED（不静默换算）', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const before = await callTool(server, 2, 'context', { anchor: 1, before: -1 });
      assertFailure(before, 'TOOL_FAILED');
      const after = await callTool(server, 3, 'context', { anchor: 1, after: -3 });
      assertFailure(after, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('前窗或后窗超单侧上限返回 TOOL_FAILED', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const before = await callTool(server, 2, 'context', { anchor: 1, before: 2001 });
      assertFailure(before, 'TOOL_FAILED');
      const after = await callTool(server, 3, 'context', { anchor: 1, after: 2001 });
      assertFailure(after, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('无驻留文档时返回 TOOL_DOC_NOT_FOUND（校验先于引擎触碰的文档路径）', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'context', { anchor: 1 });
      assertFailure(result, 'TOOL_DOC_NOT_FOUND');
    } finally {
      server.kill();
    }
  });

  it('引用不存在的文档标识返回 TOOL_DOC_NOT_FOUND', async () => {
    const server = startServer();
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'context', { anchor: 1, doc: 'doc-999' });
      assertFailure(result, 'TOOL_DOC_NOT_FOUND');
    } finally {
      server.kill();
    }
  });
});

// ── engine unavailable degradation（降级） ──

describe('engine unavailable degradation', () => {
  it('引擎不可用时打开失败，会话存活、info 正常、无文档驻留', async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: path.join(fixtureDir, 'no-such-dll.dll') });
    try {
      await initialize(server, 1);
      const open = await callTool(server, 2, 'list', { path: fixturePath });
      assertFailure(open, 'TOOL_ENGINE_UNAVAILABLE');

      const info = assertSuccess(await callTool(server, 3, 'info', {}));
      assert.ok(Object.keys(info).length > 0);

      const resident = assertSuccess(await callTool(server, 4, 'list', {}));
      assert.deepEqual(resident.docs, []);
    } finally {
      server.kill();
    }
  });
});

// ── doc session lifecycle（文档复用与失效） ──

describe('doc session lifecycle', () => {
  it('重复打开同一文件复用文档（docId 不变）', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const first = assertSuccess(await callTool(server, 2, 'list', { path: fixturePath }));
      const second = assertSuccess(await callTool(server, 3, 'list', { path: fixturePath }));
      const a = (first.docs as Array<Record<string, unknown>>)[0];
      const b = (second.docs as Array<Record<string, unknown>>)[0];
      assert.equal(a?.docId, b?.docId);
    } finally {
      server.kill();
    }
  });

  it('打开新路径失败保留驻留文档', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = assertSuccess(await callTool(server, 2, 'list', { path: fixturePath }));
      const docId = ((opened.docs as Array<Record<string, unknown>>)[0] as { docId: string }).docId;

      const missing = path.join(fixtureDir, 'missing.log');
      const failed = await callTool(server, 3, 'list', { path: missing });
      assertFailure(failed, 'TOOL_FILE_NOT_FOUND');

      const resident = assertSuccess(await callTool(server, 4, 'list', {}));
      const doc = (resident.docs as Array<Record<string, unknown>>)[0];
      assert.equal(doc?.docId, docId, '失败后原驻留文档必须保留');
    } finally {
      server.kill();
    }
  });

  it('源文件变化后查询触发重建：行数更新且文档标识保留', dllGate, async () => {
    // 重建用例在副本上进行，不污染其他用例共享的夹具。
    const copyPath = path.join(fixtureDir, 'freshness-copy.log');
    const lines: string[] = [];
    for (let n = 1; n <= FIXTURE_ROW_COUNT; n += 1) lines.push(logLine(n));
    writeFileSync(copyPath, `${lines.join('\n')}\n`, 'utf8');

    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const first = assertSuccess(await callTool(server, 2, 'list', { path: copyPath }));
      const docId = ((first.docs as Array<Record<string, unknown>>)[0] as { docId: string }).docId;

      appendFileSync(copyPath, '10-08 00:01:00.000 1000 1001 I ActivityManager: appended tail line\n', 'utf8');

      const page = assertSuccess(await callTool(server, 3, 'rows', { start: -1 }));
      assert.equal(page.returned, 1);
      const row = (page.rows as Array<Record<string, unknown>>)[0];
      assert.equal(row?.line, FIXTURE_ROW_COUNT, '新增尾行为第 41 条物理行 → 对外行号 40');
      assert.match(String(row?.text), /appended tail line/);

      const refreshed = assertSuccess(await callTool(server, 4, 'list', {}));
      const doc = (refreshed.docs as Array<Record<string, unknown>>)[0];
      assert.equal(doc?.docId, docId, '重建必须保留文档标识');
      assert.equal(doc?.rowCount, FIXTURE_ROW_COUNT + 1);
    } finally {
      server.kill();
    }
  });

  it('打开新路径保留既有驻留文档：两档按标识各取各的，关闭一档不影响另一档', dllGate, async () => {
    const secondPath = path.join(fixtureDir, 'second-doc.log');
    writeFileSync(
      secondPath,
      '10-08 00:00:00.000 1000 2000 I ActivityManager: second doc only line\n',
      'utf8',
    );
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const first = assertSuccess(await callTool(server, 2, 'list', { path: fixturePath }));
      const aId = ((first.docs as Array<Record<string, unknown>>)[0] as { docId: string }).docId;

      const second = assertSuccess(await callTool(server, 3, 'list', { path: secondPath }));
      const docs = second.docs as Array<Record<string, unknown>>;
      assert.equal(docs.length, 2, '打开新路径后两档同时驻留');
      assert.deepEqual(docs.map((doc) => doc.path), [secondPath, fixturePath], '最近打开在前');
      assert.deepEqual(docs.map((doc) => doc.active), [true, false], '活跃标记唯一');

      const onA = assertSuccess(await callTool(server, 4, 'rows', { doc: aId, count: 1 }));
      const rowA = (onA.rows as Array<Record<string, unknown>>)[0];
      assert.equal(rowA?.line, 0);
      assert.doesNotMatch(String(rowA?.text), /second doc only line/, 'A 的标识取到的是 A 的内容');

      // 按标识关闭 A：B 仍可用，A 的标识走既有文档不存在通道。
      assertSuccess(await callTool(server, 5, 'close', { doc: aId }));
      assertFailure(await callTool(server, 6, 'rows', { doc: aId, count: 1 }), 'TOOL_DOC_NOT_FOUND');
      const onB = assertSuccess(await callTool(server, 7, 'rows', { count: 1 }));
      assert.match(String((onB.rows as Array<Record<string, unknown>>)[0]?.text), /second doc only line/);
    } finally {
      server.kill();
      rmSync(secondPath, { force: true });
    }
  });

  it('会话退出先关文档再走既有退出路径（stdin 关闭后以 0 退出）', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      server.closeStdin();
      const outcome = await server.waitForExit(10000);
      assert.equal(outcome.code, 0);
    } finally {
      server.kill();
    }
  });
});

// ── log access e2e（真实引擎全链） ──

describe('log access e2e', () => {
  it('打开夹具并返回元信息（行数与编码）', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = assertSuccess(await callTool(server, 2, 'list', { path: fixturePath }));
      const doc = (opened.docs as Array<Record<string, unknown>>)[0];
      assert.equal(doc?.rowCount, FIXTURE_ROW_COUNT);
      assert.equal(doc?.encoding, 'Utf8');
      assert.match(String(doc?.docId), /^doc-\d+$/);
      const identity = doc?.identity as { size: number; mtimeMs: number };
      assert.ok(identity.size > 0);
    } finally {
      server.kill();
    }
  });

  it('按崩溃类别过滤只命中崩溃头行；全量级别条件按空条件拒绝（crashKinds e2e）', dllGate, async () => {
    const crashPath = path.join(fixtureDir, 'crash-kinds.log');
    writeFileSync(
      crashPath,
      [
        '10-08 00:00:00.000 1000 1001 E AndroidRuntime: FATAL EXCEPTION: main',
        '10-08 00:00:00.001 1000 1001 E AndroidRuntime: Process: com.example.demo, PID: 1000',
        '10-08 00:00:00.002 1000 1001 E AndroidRuntime: java.lang.RuntimeException: boom',
        '10-08 00:00:00.003 1000 1001 I ActivityManager: after crash',
      ].join('\n') + '\n',
      'utf8',
    );
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = assertSuccess(await callTool(server, 2, 'list', { path: crashPath }));
      const docId = ((opened.docs as Array<Record<string, unknown>>)[0] as { docId: string }).docId;
      const crashed = assertSuccess(
        await callTool(server, 3, 'search', { doc: docId, mode: 'count', query: { crashKinds: [0] } }),
      );
      assert.equal(crashed.count, 1, '只有 Java 崩溃头行命中');
      // 全量级别条件等价于空条件：按 spec「空条件 SHALL 拒绝、SHALL NOT 退化为
      // 全量行数统计」以参数错误拒绝，不再返回全部行数。
      assertFailure(
        await callTool(server, 4, 'search', {
          doc: docId,
          mode: 'count',
          query: { levels: [1, 2, 3, 4, 5, 6, 7] },
        }),
        'TOOL_FAILED',
      );
    } finally {
      server.kill();
      rmSync(crashPath, { force: true });
    }
  });

  it('崩溃类别不匹配时返回 0（普通行不计入）', dllGate, async () => {
    const crashPath = path.join(fixtureDir, 'crash-kinds-miss.log');
    writeFileSync(
      crashPath,
      [
        '10-08 00:00:00.000 1000 1001 E AndroidRuntime: FATAL EXCEPTION: main',
        '10-08 00:00:00.001 1000 1001 E AndroidRuntime: Process: com.example.demo, PID: 1000',
        '10-08 00:00:00.002 1000 1001 E AndroidRuntime: java.lang.RuntimeException: boom',
      ].join('\n') + '\n',
      'utf8',
    );
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = assertSuccess(await callTool(server, 2, 'list', { path: crashPath }));
      const docId = ((opened.docs as Array<Record<string, unknown>>)[0] as { docId: string }).docId;
      const native = assertSuccess(
        await callTool(server, 3, 'search', { doc: docId, mode: 'count', query: { crashKinds: [1] } }),
      );
      assert.equal(native.count, 0);
    } finally {
      server.kill();
      rmSync(crashPath, { force: true });
    }
  });

  it('相对路径在真实链路上被显式拒绝（引擎不参与，不泄漏 InvalidArg）', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const result = await callTool(server, 2, 'list', { path: 'relative/probe.log' });
      assertFailure(result, 'TOOL_FAILED');
      const message = String(
        (result.structuredContent as { error?: { message?: string } }).error?.message ?? '',
      );
      assert.match(message, /relative\/probe\.log/, '错误消息须回显调用方传入的相对路径');
      assert.doesNotMatch(message, /InvalidArg/i, '不得泄漏引擎原始 InvalidArg');
    } finally {
      server.kill();
    }
  });

  it('子串计数：大小写不敏感（缺省）、敏感与排除三口径', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const insensitive = assertSuccess(
        await callTool(server, 3, 'search', {
          mode: 'count',
          query: { msg: { values: ['anr'], mode: 'substring' } },
        }),
      );
      assert.equal(insensitive.count, ANR_LINES.length, '缺省 case=false 折叠大小写');
      assert.equal(insensitive.scannedRows, FIXTURE_ROW_COUNT);

      const sensitive = assertSuccess(
        await callTool(server, 4, 'search', {
          mode: 'count',
          query: { msg: { values: ['anr'], mode: 'substring', case: true } },
        }),
      );
      assert.equal(sensitive.count, 0, 'case=true 严格区分大小写');

      const excluded = assertSuccess(
        await callTool(server, 5, 'search', {
          mode: 'count',
          query: { msg: { values: ['ANR'], mode: 'substring', exclude: true } },
        }),
      );
      assert.equal(excluded.count, FIXTURE_ROW_COUNT - ANR_LINES.length, 'exclude 为列级取反');
    } finally {
      server.kill();
    }
  });

  it('正则计数：mode=regex 命中口径（夹具 ANR 行中仅 12 与 37 匹配）', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const result = assertSuccess(
        await callTool(server, 3, 'search', {
          mode: 'count',
          query: { msg: { values: ['ANR in com\\.example\\.app(12|37)\\b'], mode: 'regex' } },
        }),
      );
      assert.equal(result.count, 2, '正则交替只命中 app12 与 app37 两行');
    } finally {
      server.kill();
    }
  });

  it('列条件与正文条件相交计数：levels=[4] 与 ANR 子串只计同时满足行', dllGate, async () => {
    // 夹具 level 周期 ['D','I','W','E','A'][n%5] → D=2/I=3/W=4/E=5/A=7；
    // ANR 行 [5,12,19,26,33,37] 中 level=4（W）的只有 12 与 37。
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const result = assertSuccess(
        await callTool(server, 3, 'search', {
          mode: 'count',
          query: { levels: [4], msg: { values: ['ANR'], mode: 'substring' } },
        }),
      );
      assert.equal(result.count, 2, '条件相交：只计 levels=4 且正文含 ANR 的行');
    } finally {
      server.kill();
    }
  });

  it('无效正则返回 TOOL_FAILED 且描述为正则诊断专用形态', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const result = await callTool(server, 3, 'search', {
        mode: 'count',
        query: { msg: { values: ['(abc'], mode: 'regex' } },
      });
      assertFailure(result, 'TOOL_FAILED');
      const message = String(
        (result.structuredContent as { error?: { message?: string } }).error?.message ?? '',
      );
      // 正则拒绝走专用形态：pattern 原文 + 位置 + 带指示符的诊断原文。
      assert.match(message, /Invalid regex: \(abc/, '须指出出错 pattern 原文');
      assert.match(message, /byte offset 0/, '须给出字节偏移');
      assert.match(message, /line 1, column 1/, '须给出行列号');
      assert.match(message, /\^/, '须含带指示符的诊断原文');
      assert.doesNotMatch(message, /Logcore operation failed/, '不得套通用失败前缀');
    } finally {
      server.kill();
    }
  });

  it('分页读行：缺省页 / 正向偏移 / 负起始尾读', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const full = assertSuccess(await callTool(server, 3, 'rows', {}));
      assert.equal(full.returned, FIXTURE_ROW_COUNT);
      assert.equal(full.start, 0);
      assert.equal(full.hitCount, null);
      const rows = full.rows as Array<Record<string, unknown>>;
      assert.equal(rows.length, FIXTURE_ROW_COUNT);
      const first = rows[0];
      assert.equal(first?.line, 0);
      assert.ok(typeof first?.pid === 'number');
      assert.ok(typeof first?.tid === 'number');
      assert.ok(typeof first?.level === 'number');
      assert.match(String(first?.text), /routine event|ANR in|加载完成/);

      const tail = assertSuccess(await callTool(server, 4, 'rows', { start: 30, count: 20 }));
      assert.equal(tail.returned, 10);
      assert.equal(tail.start, 30);
      const tailRows = tail.rows as Array<Record<string, unknown>>;
      assert.equal((tailRows[0] as { line: number }).line, 30);
      assert.equal((tailRows[9] as { line: number }).line, 39);

      const last = assertSuccess(await callTool(server, 5, 'rows', { start: -10 }));
      assert.equal(last.returned, 10);
      assert.equal(last.start, FIXTURE_ROW_COUNT - 10);
      const lastRows = last.rows as Array<Record<string, unknown>>;
      assert.equal((lastRows[0] as { line: number }).line, 30);
    } finally {
      server.kill();
    }
  });

  it('命中集分页按行号锚点翻完，总行数与计数一致；查询前后文件不变', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const before = statSync(fixturePath);
      const count = assertSuccess(
        await callTool(server, 3, 'search', {
          mode: 'count',
          query: { msg: { values: ['ANR'], mode: 'substring' } },
        }),
      );

      // 按行号锚点翻页直至取完命中行。
      const collected: number[] = [];
      let anchor = 0;
      let callId = 4;
      for (;;) {
        const page = assertSuccess(
          await callTool(server, callId, 'rows', {
            start: anchor,
            count: 2,
            filter: { msg: { values: ['ANR'], mode: 'substring' } },
          }),
        );
        callId += 1;
        assert.equal(page.hitCount, count.count, 'hitCount 与 search 计数一致');
        const rows = page.rows as Array<Record<string, unknown>>;
        for (const row of rows) {
          collected.push(row.line as number);
          assert.match(String(row.text), /ANR in/);
        }
        assert.ok(rows.length <= 2);
        if (collected.length === count.count) {
          assert.equal(page.returned, rows.length, '最后一页恰好取完');
          break;
        }
        assert.ok(rows.length > 0, '翻页必须推进');
        anchor = (rows[rows.length - 1]!.line as number) + 1;
      }
      assert.deepEqual(collected, ANR_LINE_NUMBERS);

      const after = statSync(fixturePath);
      assert.equal(after.size, before.size, '查询只读：文件尺寸不变');
      assert.equal(after.mtimeMs, before.mtimeMs, '查询只读：文件修改时间不变');
    } finally {
      server.kill();
    }
  });

  it('超长行文本截断并携带显式标记', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const page = assertSuccess(await callTool(server, 3, 'rows', { start: FIXTURE_LONG_LINE - 1, count: 1 }));
      const row = (page.rows as Array<Record<string, unknown>>)[0];
      assert.equal(row?.truncated, true);
      assert.ok((row?.originalLength as number) > 3000);
      assert.equal(String(row?.text).length, 2000);
    } finally {
      server.kill();
    }
  });

  it('UTF-8 中文行原样返回（编码直通）', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const page = assertSuccess(await callTool(server, 3, 'rows', { start: FIXTURE_CHINESE_LINE - 1, count: 1 }));
      const row = (page.rows as Array<Record<string, unknown>>)[0];
      assert.match(String(row?.text), /加载完成，用时 9994ms/);
    } finally {
      server.kill();
    }
  });

  it('GBK 日志：编码如实上报且正文归一为可读中文（非乱码）', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = assertSuccess(await callTool(server, 2, 'list', { path: gbkPath }));
      const doc = (opened.docs as Array<Record<string, unknown>>)[0];
      assert.equal(doc?.encoding, 'Gbk', '编码标识取引擎判定结果');

      const page = assertSuccess(await callTool(server, 3, 'rows', { start: 0, count: 2 }));
      const rows = page.rows as Array<Record<string, unknown>>;
      assert.match(String(rows[0]?.text), /中文/, 'GBK 正文归一为可读中文');
      assert.doesNotMatch(String(rows[0]?.text), /\uFFFD/, '不得出现替换字符（乱码）');

      const count = assertSuccess(
        await callTool(server, 4, 'search', {
          mode: 'count',
          query: { msg: { values: ['中文'], mode: 'substring' } },
        }),
      );
      assert.equal(count.count, 1, '中文子串在 GBK 源上可命中');
    } finally {
      server.kill();
    }
  });

  it('list 显式指定 Gbk：编码轴取指定值（list_explicit_encoding_returns_gbk）', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      // 夹具为合法 UTF-8（自动判定为 Utf8）；显式指定 Gbk 必须覆盖自动判定。
      const opened = assertSuccess(
        await callTool(server, 2, 'list', { path: fixturePath, encoding: 'Gbk' }),
      );
      const doc = (opened.docs as Array<Record<string, unknown>>)[0];
      assert.equal(doc?.encoding, 'Gbk', '显式指定优先于自动判定');
    } finally {
      server.kill();
    }
  });
});

// ── context e2e（窗口读取端到端，spec「上下文窗口读取」） ──

describe('marks e2e', () => {
  // 标记侧车夹具：缓存目录经 LOGCAT_MCP_CACHE_DIR 注入（resolveStorageRoots 口径）。
  // 夹具标记行覆盖中文行（8）、超长行（21）与 ANR 行（37）。
  const MARKED_LINES = [3, 8, 21, 37];
  /** 同一批标记的对外行号（0 基物理行号 = 序号 − 1）。 */
  const MARKED_LINE_NUMBERS = MARKED_LINES.map((seq) => seq - 1);
  let marksRoot: string;
  let emptyRoot: string;

  before(() => {
    marksRoot = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-marks-'));
    writeMarksSidecar(fixturePath, path.join(marksRoot, 'cache'), fixtureLineBytes, MARKED_LINES);
    emptyRoot = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-nomarks-'));
  });

  after(() => {
    rmSync(marksRoot, { recursive: true, force: true });
    rmSync(emptyRoot, { recursive: true, force: true });
  });

  /** 拉起带独立缓存目录的服务端；marks=false 时缓存目录为空（无侧车）。 */
  function startMarksServer(marks: boolean): ServerProcess {
    return startServer({
      LOGCAT_LOGCORE_DLL: DLL_PATH ?? '',
      LOGCAT_MCP_CACHE_DIR: path.join(marks ? marksRoot : emptyRoot, 'cache'),
    });
  }

  it('meta_info_reports_marked_count_with_sidecar: 元信息含恢复的标记行数', dllGate, async () => {
    const server = startMarksServer(true);
    try {
      await initialize(server, 1);
      const opened = assertSuccess(await callTool(server, 2, 'list', { path: fixturePath }));
      const doc = (opened.docs as Array<Record<string, unknown>>)[0];
      assert.equal(doc?.markedCount, MARKED_LINES.length, '打开返回的元信息携带恢复标记行数');
      const again = assertSuccess(await callTool(server, 3, 'list', {}));
      const resident = (again.docs as Array<Record<string, unknown>>)[0];
      assert.equal(resident?.markedCount, MARKED_LINES.length, '无路径元信息查询同样携带');
      assert.equal(resident?.docId, doc?.docId, '两次元信息同源');
    } finally {
      server.kill();
    }
  });

  it('meta_info_reports_zero_without_sidecar: 无侧车时标记行数为 0 且打开成功', dllGate, async () => {
    const server = startMarksServer(false);
    try {
      await initialize(server, 1);
      const opened = assertSuccess(await callTool(server, 2, 'list', { path: fixturePath }));
      const doc = (opened.docs as Array<Record<string, unknown>>)[0];
      assert.equal(doc?.rowCount, FIXTURE_ROW_COUNT);
      assert.equal(doc?.markedCount, 0, '无恢复标记时标记行数为 0，不构成打开失败');
    } finally {
      server.kill();
    }
  });

  it('e2e_marked_only_count_restores_sidecar_marks: markedOnly 计数命中恢复标记', dllGate, async () => {
    const server = startMarksServer(true);
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const result = assertSuccess(
        await callTool(server, 3, 'search', { mode: 'count', query: { markedOnly: true } }),
      );
      assert.equal(result.count, MARKED_LINES.length);
      assert.equal(result.scannedRows, FIXTURE_ROW_COUNT);
    } finally {
      server.kill();
    }
  });

  it('e2e_marked_only_count_without_sidecar_is_zero: 无侧车时 markedOnly 计数为 0（成功非错误）', dllGate, async () => {
    const server = startMarksServer(false);
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const result = assertSuccess(
        await callTool(server, 3, 'search', { mode: 'count', query: { markedOnly: true } }),
      );
      assert.equal(result.count, 0);
    } finally {
      server.kill();
    }
  });

  it('e2e_rows_marked_only_returns_marked_rows: markedOnly 分页只返回标记行', dllGate, async () => {
    const server = startMarksServer(true);
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const result = assertSuccess(
        await callTool(server, 3, 'rows', { filter: { markedOnly: true } }),
      );
      const rows = result.rows as Array<{ line: number; marked: boolean }>;
      assert.deepEqual(rows.map((r) => r.line), MARKED_LINE_NUMBERS, '恢复标记行按行号升序返回');
      for (const row of rows) assert.equal(row.marked, true, '标记行的行记录标记状态为已标记');
      assert.equal(result.hitCount, MARKED_LINES.length);
    } finally {
      server.kill();
    }
  });

  it('e2e_rows_mark_state_matches_sidecar: 行记录标记状态与侧车一致（含过滤页稀疏命中）', dllGate, async () => {
    const server = startMarksServer(true);
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const full = assertSuccess(await callTool(server, 3, 'rows', { count: FIXTURE_ROW_COUNT }));
      const rows = full.rows as Array<{ line: number; marked: boolean }>;
      assert.equal(rows.length, FIXTURE_ROW_COUNT);
      for (const row of rows) {
        assert.equal(row.marked, MARKED_LINE_NUMBERS.includes(row.line), `行 ${row.line} 标记状态`);
      }

      // 过滤页：命中 [4,11,18,25,32,36]，标记 [2,7,20,36] → 仅行 36 为已标记。
      const filtered = assertSuccess(
        await callTool(server, 4, 'rows', { filter: { msg: { values: ['ANR'], mode: 'substring' } } }),
      );
      const hits = filtered.rows as Array<{ line: number; marked: boolean }>;
      assert.deepEqual(hits.map((r) => r.line), ANR_LINE_NUMBERS);
      for (const row of hits) {
        assert.equal(row.marked, MARKED_LINE_NUMBERS.includes(row.line), `命中行 ${row.line} 标记状态`);
      }
    } finally {
      server.kill();
    }
  });

  it('e2e_rows_unmarked_document_all_false: 无侧车文档所有行标记为 false', dllGate, async () => {
    const server = startMarksServer(false);
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const result = assertSuccess(await callTool(server, 3, 'rows', { count: FIXTURE_ROW_COUNT }));
      const rows = result.rows as Array<{ marked: boolean }>;
      assert.equal(rows.length, FIXTURE_ROW_COUNT);
      for (const row of rows) assert.equal(row.marked, false);
    } finally {
      server.kill();
    }
  });

  it('e2e_rows_backward_paging_full_document: 反向取页（全量行）终点排他 / 空页 / 越界末段', dllGate, async () => {
    const server = startMarksServer(true);
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const page = assertSuccess(await callTool(server, 3, 'rows', { end: 20, count: 10 }));
      const rows = page.rows as Array<{ line: number }>;
      assert.deepEqual(rows.map((r) => r.line), [10, 11, 12, 13, 14, 15, 16, 17, 18, 19], '终点排他且页内升序');
      assert.equal(page.start, 10);

      const empty = assertSuccess(await callTool(server, 4, 'rows', { end: 0 }));
      assert.deepEqual(empty.rows, [], '终点行 0 返回空页而非错误');
      assert.equal(empty.returned, 0);

      const tail = assertSuccess(await callTool(server, 5, 'rows', { end: 100, count: 10 }));
      assert.deepEqual(
        (tail.rows as Array<{ line: number }>).map((r) => r.line),
        [30, 31, 32, 33, 34, 35, 36, 37, 38, 39],
        '终点越界返回行集末段',
      );
    } finally {
      server.kill();
    }
  });

  it('e2e_rows_backward_paging_over_hits: 过滤命中集反向连续翻页至起点', dllGate, async () => {
    const server = startMarksServer(true);
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      // 命中 [4,11,18,25,32,36]：end=36 → [25,32]；end=25 → [11,18]；end=11 → [4]；end=4 → 空页。
      const steps: Array<{ end: number; expected: number[] }> = [
        { end: 36, expected: [25, 32] },
        { end: 25, expected: [11, 18] },
        { end: 11, expected: [4] },
        { end: 4, expected: [] },
      ];
      let id = 3;
      for (const step of steps) {
        const result = assertSuccess(
          await callTool(server, id, 'rows', { end: step.end, count: 2, filter: { msg: { values: ['ANR'], mode: 'substring' } } }),
        );
        const rows = result.rows as Array<{ line: number }>;
        assert.deepEqual(rows.map((r) => r.line), step.expected, `end=${step.end} 反向页`);
        assert.equal(result.hitCount, ANR_LINES.length, '命中总数不受反向翻页影响');
        id += 1;
      }
    } finally {
      server.kill();
    }
  });

  it('e2e_open_with_sidecar_leaves_files_unchanged: 打开与查询不改动源文件与侧车（只读边界）', dllGate, async () => {
    const server = startMarksServer(true);
    try {
      const cacheDir = path.join(marksRoot, 'cache');
      const sidecar = sidecarPathFor(fixturePath, cacheDir);
      const logBefore = statSync(fixturePath);
      const sideBefore = statSync(sidecar);

      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      await callTool(server, 3, 'search', { mode: 'count', query: { markedOnly: true } });
      await callTool(server, 4, 'rows', { count: FIXTURE_ROW_COUNT });

      const logAfter = statSync(fixturePath);
      const sideAfter = statSync(sidecar);
      assert.equal(logAfter.size, logBefore.size, '源文件大小不变');
      assert.equal(logAfter.mtimeMs, logBefore.mtimeMs, '源文件修改时间不变');
      assert.equal(sideAfter.size, sideBefore.size, '侧车文件大小不变');
      assert.equal(sideAfter.mtimeMs, sideBefore.mtimeMs, '侧车文件修改时间不变');
    } finally {
      server.kill();
    }
  });
});

describe('context e2e', () => {
  it('对称窗口含锚点行，行号升序连续，起止为收缩前真值', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const result = assertSuccess(await callTool(server, 3, 'context', { anchor: 19, before: 3, after: 4 }));
      assert.equal(result.anchor, 19);
      assert.equal(result.windowStart, 16);
      assert.equal(result.windowEnd, 23);
      assert.equal(result.returned, 8);
      const lines = (result.rows as Array<Record<string, unknown>>).map((row) => row.line);
      assert.deepEqual(lines, [16, 17, 18, 19, 20, 21, 22, 23]);
    } finally {
      server.kill();
    }
  });

  it('缺省 before/after 各 50：两侧同时收缩到文档边界', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const result = assertSuccess(await callTool(server, 3, 'context', { anchor: 29 }));
      assert.equal(result.windowStart, 0, '前界收缩为 0');
      assert.equal(result.windowEnd, FIXTURE_ROW_COUNT - 1, '后界收缩为末条行号');
      assert.equal(result.returned, FIXTURE_ROW_COUNT);
    } finally {
      server.kill();
    }
  });

  it('窗口在文档头部收缩（前界 = 1，不报错）', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const result = assertSuccess(await callTool(server, 3, 'context', { anchor: 1, before: 5, after: 3 }));
      assert.equal(result.windowStart, 0);
      assert.equal(result.windowEnd, 4);
      const lines = (result.rows as Array<Record<string, unknown>>).map((row) => row.line);
      assert.deepEqual(lines, [0, 1, 2, 3, 4]);
    } finally {
      server.kill();
    }
  });

  it('窗口在文档尾部收缩（后界 = 总行数，不报错）', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const result = assertSuccess(await callTool(server, 3, 'context', { anchor: 37, before: 3, after: 10 }));
      assert.equal(result.windowStart, 34);
      assert.equal(result.windowEnd, FIXTURE_ROW_COUNT - 1);
      const lines = (result.rows as Array<Record<string, unknown>>).map((row) => row.line);
      assert.deepEqual(lines, [34, 35, 36, 37, 38, 39]);
    } finally {
      server.kill();
    }
  });

  it('before=0 / after=0 单侧不取行；两侧均 0 只返回锚点行', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const backwardOnly = assertSuccess(await callTool(server, 3, 'context', { anchor: 9, before: 2, after: 0 }));
      const backLines = (backwardOnly.rows as Array<Record<string, unknown>>).map((row) => row.line);
      assert.deepEqual(backLines, [7, 8, 9]);
      assert.equal(backwardOnly.windowStart, 7);
      assert.equal(backwardOnly.windowEnd, 9);

      const anchorOnly = assertSuccess(await callTool(server, 4, 'context', { anchor: 9, before: 0, after: 0 }));
      assert.equal(anchorOnly.returned, 1);
      assert.equal(anchorOnly.windowStart, 9);
      assert.equal(anchorOnly.windowEnd, 9);
      const onlyLine = (anchorOnly.rows as Array<Record<string, unknown>>)[0];
      assert.equal(onlyLine?.line, 9);
    } finally {
      server.kill();
    }
  });

  it('窗口内超长行截断并带标记，其余行不受影响', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const result = assertSuccess(await callTool(server, 3, 'context', { anchor: 20, before: 1, after: 1 }));
      const rows = result.rows as Array<Record<string, unknown>>;
      assert.equal(rows.length, 3);
      const longRow = rows[1];
      assert.equal(longRow?.truncated, true, '超长行带显式截断标记');
      assert.ok(Number(longRow?.originalLength) > 2000, '行记录含原始长度');
      assert.ok(String(longRow?.text).length <= 2000, '文本按上限截断');
      assert.equal(rows[0]?.truncated, undefined, '邻行不受影响');
      assert.equal(result.windowStart, 19);
      assert.equal(result.windowEnd, 21, '窗口起止不受截断影响');
    } finally {
      server.kill();
    }
  });

  it('锚点越界（超总行数）在真实链路上返回 TOOL_FAILED', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });
      const result = await callTool(server, 3, 'context', { anchor: FIXTURE_ROW_COUNT + 1 });
      assertFailure(result, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });
});

/**
 * 0 基物理行号（physical-line-number）：源文件为「物理 0 横幅、1 记录A、2 空行、
 * 3 记录B、4 记录C」，对外行号恒等于物理行号：记录落在 1 / 3 / 4，文档行号 0 / 1 / 2。
 */
describe('physical line numbering e2e', () => {
  it('rows 的 start / end / 反向取页按对外行号解释', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = assertSuccess(await callTool(server, 2, 'list', { path: physicalPath }));
      assert.equal((opened.docs as Array<Record<string, unknown>>)[0]?.rowCount, 3, '记录数不含横幅与空行');

      const page = assertSuccess(await callTool(server, 3, 'rows', { count: 10 }));
      assert.equal(page.start, 0);
      assert.equal(page.returned, 3);
      assert.deepEqual(
        (page.rows as Array<{ line: number }>).map((row) => row.line),
        [1, 3, 4],
        '空行与横幅行占号，记录不连续',
      );

      const fromThree = assertSuccess(await callTool(server, 4, 'rows', { start: 3 }));
      assert.deepEqual(
        (fromThree.rows as Array<{ line: number }>).map((row) => row.line),
        [3, 4],
      );

      // 终点行 0：行集中无对外行号小于 0 的行 → 空页（不报错）
      const empty = assertSuccess(await callTool(server, 5, 'rows', { end: 0 }));
      assert.equal(empty.returned, 0);
      assert.deepEqual(empty.rows, []);

      // 终点 4：对外行号 < 4 的记录自后向前 2 条 → 1 与 3
      const backward = assertSuccess(await callTool(server, 6, 'rows', { end: 4, count: 2 }));
      assert.deepEqual(
        (backward.rows as Array<{ line: number }>).map((row) => row.line),
        [1, 3],
      );
      assert.equal(backward.start, 1);
    } finally {
      server.kill();
    }
  });

  it('context 允许锚点落空行，窗口起止按对外行号收缩', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: physicalPath });

      // 锚点 2 是空行：窗口 [0, 4] 内的记录为 1 / 3 / 4
      const blank = assertSuccess(await callTool(server, 3, 'context', { anchor: 2, before: 2, after: 2 }));
      assert.equal(blank.windowStart, 0, '前界收缩为 0');
      assert.equal(blank.windowEnd, 4, '后界为末条记录行');
      assert.deepEqual(
        (blank.rows as Array<Record<string, unknown>>).map((row) => row.line),
        [1, 3, 4],
      );

      // 锚点 0 是横幅：before 0 → 窗口 [0, 2]，只有行 1 一条记录
      const banner = assertSuccess(await callTool(server, 4, 'context', { anchor: 0, before: 0, after: 2 }));
      assert.deepEqual(
        (banner.rows as Array<Record<string, unknown>>).map((row) => row.line),
        [1],
      );

      // 锚点越界：末条对外行号为 4
      assertFailure(await callTool(server, 5, 'context', { anchor: 5 }), 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('marks 按对外行号写入 / 导航，空行不可标记', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: physicalPath });

      assertFailure(await callTool(server, 3, 'marks', { action: 'mark', row: 2 }), 'TOOL_FAILED');

      const marked = assertSuccess(await callTool(server, 4, 'marks', { action: 'mark', row: 3 }));
      assert.equal(marked.written, 1);

      const list = assertSuccess(await callTool(server, 5, 'marks', { action: 'listMarks' }));
      assert.deepEqual(list.rows, [3], '清单为对外行号');

      const next = assertSuccess(await callTool(server, 6, 'marks', { action: 'next', anchor: 0 }));
      assert.equal(next.row, 3);
      const prev = assertSuccess(await callTool(server, 7, 'marks', { action: 'prev', anchor: 4 }));
      assert.equal(prev.row, 3);

      // 区间批量：0 合法，区间内的空行不产生写入
      const batch = assertSuccess(await callTool(server, 8, 'marks', { action: 'mark', range: { from: 0, to: 4 } }));
      assert.equal(batch.written, 2, '仅 1 与 4 两条记录新增（3 已标记）');
    } finally {
      server.kill();
    }
  });

  it('search resolve 的距离按对外行号计算', dllGate, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: physicalPath });
      const query = { msg: { values: ['routine event 2'], mode: 'substring' } };
      // 命中在文档行 1（对外行号 3）：锚点 2 只在物理意义上贴近它
      const resolved = assertSuccess(await callTool(server, 3, 'search', { mode: 'resolve', query, anchor: 2 }));
      assert.equal(resolved.row, 3);
      assert.equal(resolved.count, 1);
    } finally {
      server.kill();
    }
  });
});
