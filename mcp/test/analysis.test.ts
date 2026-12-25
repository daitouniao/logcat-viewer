/**
 * 分析面工具（`crashes` / `summarize`）的契约用例。
 *
 * 覆盖两层：
 * - 纯契约层（不依赖引擎 dll）：参数校验、描述面关键句、降级错误形态。
 * - 引擎端到端层（带 dll 门控）：崩溃清单与分组计数、四维分布、过滤后聚合、
 *   恒等式自检（各维度计数之和 = 命中总数 = search 同条件计数）。
 *
 * 样本沿既有惯例以临时 fixture 构造，不引用仓库内固定样本文件。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { crashesToolDescription, crashesToolTitle } from '../src/tools/crashes.js';
import { summarizeInputSchema, summarizeToolDescription, summarizeToolTitle } from '../src/tools/summarize.js';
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

/**
 * 夹具内容（6 行）：
 * - 第 1 行：普通行（tag Alpha）
 * - 第 2 行：Java 崩溃头（其后第 3 行为 Process: 行，异常类型与包名可提取）
 * - 第 3 行：Process: com.example.app, PID: 1201
 * - 第 4 行：java.lang.RuntimeException: boom
 * - 第 5 行：普通行（tag Beta）
 * - 第 6 行：ANR 崩溃头（包名可提取，异常类型缺失）
 */
const FIXTURE_LINES = [
  '12-01 09:00:00.001  1201  1201 I Alpha: routine event',
  '12-01 09:00:01.000  1201  1201 E AndroidRuntime: FATAL EXCEPTION: main',
  '12-01 09:00:01.000  1201  1201 E AndroidRuntime: Process: com.example.app, PID: 1201',
  '12-01 09:00:01.001  1201  1201 E AndroidRuntime: java.lang.RuntimeException: boom from fixture',
  '12-01 09:00:02.000  1201  1201 I Beta: routine event',
  '12-01 09:00:03.000  1201  1201 E AndroidRuntime: ANR in com.example.anr',
];

let fixtureDir = '';
let fixturePath = '';
let dltFixturePath = '';

/**
 * 合成 DLT 记录（非 verbose、MSBF=0）：存储头（magic + 秒/微秒 LE + ECU 4 字节）
 * + 标准头（HTYP=v1|UEH、MCNT、LEN BE）+ UEH（MSIN、NOAR、APID、CTID）+ payload。
 */
function dltRecord(options: {
  seconds: number;
  ecu: string;
  mcnt: number;
  mstp: number;
  mtin: number;
  apid: string;
  ctid: string;
  payload: Buffer;
}): Buffer {
  const msin = (options.mstp << 1) | (options.mtin << 4); // VERB=0（非 verbose）；MSTP bits1–3、MTIN bits4–7
  const ueh = Buffer.from([
    msin,
    0,
    ...Buffer.from(options.apid.padEnd(4, '\0').slice(0, 4), 'latin1'),
    ...Buffer.from(options.ctid.padEnd(4, '\0').slice(0, 4), 'latin1'),
  ]);
  const len = 4 + ueh.length + options.payload.length;
  const lenBuf = Buffer.alloc(2);
  lenBuf.writeUInt16BE(len);
  const storage = Buffer.alloc(16);
  storage.write('DLT\x01', 0, 'latin1');
  storage.writeUInt32LE(options.seconds, 4);
  storage.writeUInt32LE(0, 8);
  Buffer.from(options.ecu.padEnd(4, '\0').slice(0, 4), 'latin1').copy(storage, 12);
  return Buffer.concat([storage, Buffer.from([0x21, options.mcnt]), lenBuf, ueh, options.payload]);
}

function nonVerbosePayload(id: number): Buffer {
  return Buffer.concat([Buffer.from([id, 0, 0, 0]), Buffer.from([0xaa, 0xbb])]);
}

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-analysis-'));
  fixturePath = path.join(fixtureDir, 'analysis.log');
  writeFileSync(fixturePath, `${FIXTURE_LINES.join('\n')}\n`, 'utf8');
  // DLT 夹具：3 行 log（info×2、warn×1）+ 1 行 app-trace（级别为空）。
  const records = Buffer.concat([
    dltRecord({ seconds: 1_700_000_000, ecu: 'MOBI', mcnt: 1, mstp: 0, mtin: 4, apid: 'SENS', ctid: 'AJP8', payload: nonVerbosePayload(1) }),
    dltRecord({ seconds: 1_700_000_000, ecu: 'MOBI', mcnt: 2, mstp: 0, mtin: 4, apid: 'SENS', ctid: 'AJP8', payload: nonVerbosePayload(2) }),
    dltRecord({ seconds: 1_700_000_000, ecu: 'MOBI', mcnt: 3, mstp: 0, mtin: 3, apid: 'OTHR', ctid: 'CTX2', payload: nonVerbosePayload(3) }),
    dltRecord({ seconds: 1_700_000_000, ecu: 'MOBI', mcnt: 4, mstp: 1, mtin: 3, apid: 'SENS', ctid: 'AJP8', payload: nonVerbosePayload(4) }),
  ]);
  dltFixturePath = path.join(fixtureDir, 'analysis.dlt');
  writeFileSync(dltFixturePath, records);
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
      clientInfo: { name: 'analysis-test-client', version: '0.0.0' },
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
  return (response.result ?? {}) as ToolResult;
}

function errorOf(result: ToolResult): { code?: string; message?: string } {
  const payload = result.structuredContent['error'];
  return typeof payload === 'object' && payload !== null
    ? (payload as { code?: string; message?: string })
    : {};
}

// ── 描述面（纯契约，必跑） ──

describe('分析工具的描述面', () => {
  it('crashes 的标题与描述写明用途、类别命名枚举与代价', () => {
    assert.ok(crashesToolTitle.length > 0);
    assert.match(crashesToolDescription, /crash/i);
    assert.match(crashesToolDescription, /java/);
    assert.match(crashesToolDescription, /tombstone/);
    assert.match(crashesToolDescription, /unknown/);
    // 代价披露：分析在引擎内一次完成、耗时随文档规模增长。
    assert.match(crashesToolDescription, /engine/i);
    assert.match(crashesToolDescription, /document size/i);
    assert.match(crashesToolDescription, /"truncated"/);
  });

  it('summarize 的标题与描述写明维度、缺失项与代价', () => {
    assert.ok(summarizeToolTitle.length > 0);
    assert.match(summarizeToolDescription, /"groupBy"/);
    assert.match(summarizeToolDescription, /level/);
    assert.match(summarizeToolDescription, /tag/);
    assert.match(summarizeToolDescription, /pid/);
    assert.match(summarizeToolDescription, /minute/);
    // DLT 三维度（mcp-blackbox-alignment）：ecu / apid / type 与缺失项口径。
    assert.match(summarizeToolDescription, /"ecu"/);
    assert.match(summarizeToolDescription, /"apid"/);
    assert.match(summarizeToolDescription, /"type"/);
    assert.match(summarizeToolDescription, /non-DLT/);
    // DLT 时间基准口径：timeRange 按存储时间填写、不做时区换算。
    assert.match(summarizeToolDescription, /no timezone conversion/);
    assert.match(summarizeToolDescription, /"missing"/);
    assert.match(summarizeToolDescription, /engine/i);
    assert.match(summarizeToolDescription, /document size/i);
  });

  it('summarize 的 groupBy 描述列明七个维度并说明非 DLT 文档归缺失项', () => {
    const groupBy = summarizeInputSchema.shape['groupBy'];
    const text = groupBy?.description ?? '';
    for (const dimension of ['level', 'tag', 'pid', 'minute', 'ecu', 'apid', 'type']) {
      assert.match(text, new RegExp(`\\b${dimension}\\b`), `groupBy 描述缺维度 ${dimension}`);
    }
    assert.match(text, /缺失项/);
  });
});

// ── 参数校验（纯契约，不依赖引擎） ──

describe('分析工具的参数校验', () => {
  it('未打开文档时两个工具都以 TOOL_DOC_NOT_FOUND 拒绝', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      const crashes = await callTool(server, 2, 'crashes', {});
      assert.ok(crashes.isError, '未打开文档时应失败');
      assert.equal(errorOf(crashes).code, 'TOOL_DOC_NOT_FOUND');

      const summarize = await callTool(server, 3, 'summarize', { groupBy: 'level' });
      assert.ok(summarize.isError, '未打开文档时应失败');
      assert.equal(errorOf(summarize).code, 'TOOL_DOC_NOT_FOUND');
    } finally {
      server.kill();
    }
  });

  it('非法崩溃类别与未声明入参键均被拒绝', async () => {
    const server = startServer({});
    try {
      await initialize(server, 1);
      const badKind = await callTool(server, 2, 'crashes', { kind: 'segmentation' });
      assert.ok(badKind.isError, '不支持的类别应被拒绝');
      assert.equal(errorOf(badKind).code, 'TOOL_FAILED');

      const unknownKey = await callTool(server, 3, 'summarize', { groupBy: 'level', bogus: 1 });
      assert.ok(unknownKey.isError, '未声明入参键应被拒绝');
      assert.equal(errorOf(unknownKey).code, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });
});

// ── 分析原语缺失的降级（绑定层） ──

describe('分析原语缺失时的降级', () => {
  it('符号缺失时绑定照常构造，两个分析调用给出明确错误', { ...dllGate, timeout: 60000 }, async () => {
    const { LogcoreBinding } = await import('../src/logcore/binding.js');
    const { resolveDllPath } = await import('../src/logcore/discovery.js');
    const dll = resolveDllPath().path;
    assert.ok(dll !== null, '未找到引擎 dll');

    const binding = LogcoreBinding.load(dll);
    try {
      const optionalFns = (binding as unknown as {
        optionalFns: Record<string, ((...args: unknown[]) => unknown) | undefined>;
      }).optionalFns;
      optionalFns['queryAggregate'] = undefined;
      optionalFns['queryCrashes'] = undefined;

      assert.throws(
        () => binding.queryAggregate(1, '{}'),
        (error: unknown) => {
          const mapped = (error as { mapped?: { code?: string; message?: string } }).mapped;
          assert.equal(mapped?.code, 'TOOL_FAILED');
          assert.match(mapped?.message ?? '', /analysis primitives/i);
          return true;
        },
      );
      assert.throws(
        () => binding.queryCrashes(1, '{}'),
        (error: unknown) => {
          const mapped = (error as { mapped?: { code?: string; message?: string } }).mapped;
          assert.equal(mapped?.code, 'TOOL_FAILED');
          assert.match(mapped?.message ?? '', /analysis primitives/i);
          return true;
        },
      );
    } finally {
      binding.shutdown();
    }
  });
});

describe('分析前取消', () => {
  it(
    '发起前已取消的请求以 TOOL_CANCELLED 拒绝，且不发起引擎分析调用',
    { ...dllGate, timeout: 60000 },
    async () => {
      const { LogcoreEngine } = await import('../src/logcore/engine.js');
      const { DocumentManager } = await import('../src/docs/manager.js');
      const { createSummarizeTool } = await import('../src/tools/summarize.js');
      const { createCrashesTool } = await import('../src/tools/crashes.js');

      const cacheDir = path.join(fixtureDir, 'cache');
      const engine = new LogcoreEngine();
      const manager = new DocumentManager(engine, cacheDir, cacheDir);
      try {
        await manager.open(fixturePath, {});

        const summarize = createSummarizeTool(manager);
        await assert.rejects(
          () => summarize.handle({ groupBy: 'level' }, { signal: AbortSignal.abort() }),
          (error: unknown) => {
            assert.equal((error as { code?: string }).code, 'TOOL_CANCELLED');
            return true;
          },
        );

        const crashes = createCrashesTool(manager);
        await assert.rejects(
          () => crashes.handle({}, { signal: AbortSignal.abort() }),
          (error: unknown) => {
            assert.equal((error as { code?: string }).code, 'TOOL_CANCELLED');
            return true;
          },
        );
      } finally {
        await manager.dispose();
      }
    },
  );
});

// ── 引擎端到端 ──

describe('崩溃清单与分组计数（引擎端到端）', () => {
  it('返回崩溃事件清单、总数与分组计数', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = await callTool(server, 2, 'list', { path: fixturePath });
      assert.ok(!opened.isError, '打开夹具文档应成功');

      const result = await callTool(server, 3, 'crashes', {});
      assert.ok(!result.isError, '崩溃清单应成功');
      const content = result.structuredContent;
      assert.equal(content['total'], 2, '夹具含 Java 与 ANR 两次崩溃');
      assert.equal(content['truncated'], false);
      assert.equal(content['hitCount'], FIXTURE_LINES.length);

      const items = content['crashes'] as Array<Record<string, unknown>>;
      assert.equal(items.length, 2);
      assert.equal(items[0]?.['line'], 1, 'Java 崩溃头在物理第 2 行 → 对外行号 1（0 基）');
      assert.equal(items[0]?.['crash'], 'java');
      assert.equal(items[0]?.['pkg'], 'com.example.app');
      assert.equal(items[0]?.['exception'], 'java.lang.RuntimeException');
      assert.equal(items[1]?.['line'], 5, 'ANR 崩溃头在物理第 6 行 → 对外行号 5（0 基）');
      assert.equal(items[1]?.['crash'], 'anr');
      assert.equal(items[1]?.['pkg'], 'com.example.anr');
      assert.ok(!('exception' in (items[1] ?? {})), '缺失异常类型不应以空值占位');

      const groups = content['groups'] as Array<Record<string, unknown>>;
      assert.equal(groups.length, 2, '两次崩溃分属两个分组');
      for (const group of groups) {
        assert.equal(group['count'], 1);
      }
    } finally {
      server.kill();
    }
  });

  it('按类别筛选只返回该类别的崩溃，筛选无命中返回成功且计数为 0', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const java = await callTool(server, 3, 'crashes', { kind: 'java' });
      assert.ok(!java.isError, '按类别筛选应成功');
      assert.equal(java.structuredContent['total'], 1);
      const javaItems = java.structuredContent['crashes'] as Array<Record<string, unknown>>;
      assert.equal(javaItems.length, 1);
      assert.equal(javaItems[0]?.['crash'], 'java');

      const none = await callTool(server, 4, 'crashes', { kind: 'tombstone' });
      assert.ok(!none.isError, '筛选无命中应返回成功');
      assert.equal(none.structuredContent['total'], 0);
      assert.deepEqual(none.structuredContent['crashes'], []);
      assert.deepEqual(none.structuredContent['groups'], []);
    } finally {
      server.kill();
    }
  });

  it('清单条数上限截断时显式标记，总数与分组仍按实际崩溃数统计', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const result = await callTool(server, 3, 'crashes', { limit: 1 });
      assert.ok(!result.isError, '截断场景应成功');
      assert.equal(result.structuredContent['truncated'], true);
      assert.equal(result.structuredContent['total'], 2, '总数不受清单上限影响');
      const items = result.structuredContent['crashes'] as Array<Record<string, unknown>>;
      assert.equal(items.length, 1, '清单项数不超过上限');
      const groups = result.structuredContent['groups'] as Array<Record<string, unknown>>;
      assert.equal(groups.length, 2, '分组计数按全量崩溃事件统计');
    } finally {
      server.kill();
    }
  });
});

describe('统计分布聚合（引擎端到端）', () => {
  it('按级别聚合，各维度计数之和等于命中总数', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const result = await callTool(server, 3, 'summarize', { groupBy: 'level' });
      assert.ok(!result.isError, '级别聚合应成功');
      const content = result.structuredContent;
      assert.equal(content['hitCount'], FIXTURE_LINES.length);

      const items = content['items'] as Array<Record<string, unknown>>;
      const sum = items.reduce((total, item) => total + (item['count'] as number), 0);
      assert.equal(sum, FIXTURE_LINES.length, '各维度计数之和（含缺失项）等于命中总数');
      assert.equal(content['truncated'], false);
    } finally {
      server.kill();
    }
  });

  it('四个维度均可聚合，取值项按计数降序', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      for (const [index, dimension] of ['level', 'tag', 'pid', 'minute'].entries()) {
        const result = await callTool(server, 3 + index, 'summarize', { groupBy: dimension });
        assert.ok(!result.isError, `${dimension} 维度聚合应成功`);
        const items = result.structuredContent['items'] as Array<Record<string, unknown>>;
        const counts = items.map((item) => item['count'] as number);
        const sorted = [...counts].sort((left, right) => right - left);
        assert.deepEqual(counts, sorted, `${dimension} 维度按计数降序`);
      }
    } finally {
      server.kill();
    }
  });

  it('非 DLT 文档的 DLT 三维度整体归缺失项', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      for (const [index, dimension] of ['ecu', 'apid', 'type'].entries()) {
        const result = await callTool(server, 3 + index, 'summarize', { groupBy: dimension });
        assert.ok(!result.isError, `${dimension} 维度聚合应成功`);
        const items = result.structuredContent['items'] as Array<Record<string, unknown>>;
        assert.equal(items.length, 1, `${dimension} 维度只含缺失项`);
        assert.equal(items[0]?.['missing'], true);
        assert.equal(items[0]?.['count'], FIXTURE_LINES.length);
      }
    } finally {
      server.kill();
    }
  });

  it('DLT 文档的 DLT 三维度按元数据计数，缺失行独立成项', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = await callTool(server, 2, 'list', { path: dltFixturePath });
      assert.ok(!opened.isError, 'DLT 夹具应成功打开');

      const ecu = await callTool(server, 3, 'summarize', { groupBy: 'ecu' });
      const apid = await callTool(server, 4, 'summarize', { groupBy: 'apid' });
      const type = await callTool(server, 5, 'summarize', { groupBy: 'type' });
      const level = await callTool(server, 6, 'summarize', { groupBy: 'level' });

      const valuesOf = (result: Record<string, unknown>): Array<[unknown, number, boolean]> =>
        (result['items'] as Array<Record<string, unknown>>).map((item) => [
          item['value'],
          item['count'] as number,
          item['missing'] === true,
        ]);

      // ecu：全部行取 ECU 现值「MOBI」（夹具未置 WEID 位，回退存储头 ECU）。
      assert.deepEqual(valuesOf(ecu.structuredContent), [['MOBI', 4, false]]);
      // apid：SENS 3 行 + OTHER 1 行，无缺失。
      assert.deepEqual(valuesOf(apid.structuredContent), [
        ['SENS', 3, false],
        ['OTHR', 1, false],
      ]);
      // type：log 3 行 + app-trace 1 行。
      assert.deepEqual(valuesOf(type.structuredContent), [
        ['log', 3, false],
        ['app-trace', 1, false],
      ]);
      // level：info 2 行 + warn 1 行 + app-trace 行缺失 1（非日志类级别为空）。
      assert.deepEqual(valuesOf(level.structuredContent), [
        [3, 2, false],
        [4, 1, false],
        [null, 1, true],
      ]);
    } finally {
      server.kill();
    }
  });

  it('过滤后聚合：各维度计数之和等于该条件的命中总数，且与 search 计数一致', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const filter = { tags: { values: ['Alpha'], match: 'exact' } };
      const summarized = await callTool(server, 3, 'summarize', { groupBy: 'level', filter });
      assert.ok(!summarized.isError, '过滤后聚合应成功');
      const items = summarized.structuredContent['items'] as Array<Record<string, unknown>>;
      const sum = items.reduce((total, item) => total + (item['count'] as number), 0);
      assert.equal(sum, 1, '过滤后各维度计数之和等于命中总数');
      assert.equal(summarized.structuredContent['hitCount'], 1);

      const counted = await callTool(server, 4, 'search', { mode: 'count', query: filter });
      assert.ok(!counted.isError, '同条件计数应成功');
      assert.equal(counted.structuredContent['count'], 1, '与 search 同条件计数一致');
    } finally {
      server.kill();
    }
  });

  it('空过滤条件与不支持的维度均被拒绝', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: fixturePath });

      const emptyFilter = await callTool(server, 3, 'summarize', { groupBy: 'level', filter: {} });
      assert.ok(emptyFilter.isError, '空过滤条件应被拒绝');
      assert.equal(errorOf(emptyFilter).code, 'TOOL_FAILED');

      const badDimension = await callTool(server, 4, 'summarize', { groupBy: 'hour' });
      assert.ok(badDimension.isError, '不支持的维度应被拒绝');
      assert.equal(errorOf(badDimension).code, 'TOOL_FAILED');
    } finally {
      server.kill();
    }
  });

  it('分析不改变文档的标记状态', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = await callTool(server, 2, 'list', { path: fixturePath });
      assert.ok(!opened.isError, '打开夹具文档应成功');
      const docId = (opened.structuredContent['docs'] as Array<Record<string, unknown>>)[0]?.['docId'];

      const before = await callTool(server, 3, 'list', {});
      const markedBefore = (before.structuredContent['docs'] as Array<Record<string, unknown>>)[0]?.['markedCount'];

      await callTool(server, 4, 'summarize', { groupBy: 'level' });
      await callTool(server, 5, 'crashes', {});

      const after = await callTool(server, 6, 'list', {});
      const markedAfter = (after.structuredContent['docs'] as Array<Record<string, unknown>>)[0]?.['markedCount'];
      assert.equal(markedAfter, markedBefore, '分析不改变标记总数');
      assert.ok(docId !== undefined);
    } finally {
      server.kill();
    }
  });
});
