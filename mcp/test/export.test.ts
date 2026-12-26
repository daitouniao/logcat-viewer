/**
 * export 工具的契约测试与端到端（design D11：独立测试文件）。
 *
 * 契约部分不依赖引擎：以 FakeEngine 喂入脚本化导出事件，覆盖 manager 编排
 * 的受理拒绝消息形状、终态映射、警示收集、进度转发、取消传播与句柄释放
 * 时序（design D12：警示回显走 mock 单测——真阈值 1GB 级 e2e 不可达）。
 * 端到端部分（export e2e）需要真实 logcore.dll：找不到 dll 时跳过并计数。
 */
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { ToolErrorCode } from '../src/contract.js';
import { ToolError } from '../src/tool-error.js';
import { DocumentManager } from '../src/docs/manager.js';
import type { LogcoreEngine } from '../src/logcore/engine.js';
import { exportInputSchema, exportOutputSchema, exportToolDescription } from '../src/tools/export.js';

// ── FakeEngine：脚本化引擎操作（只覆盖 manager.export 触碰的面） ──

type OpHandler = (args: Record<string, unknown>) => unknown;

class FakeEngine {
  calls: Array<{ op: string; args: Record<string, unknown> }> = [];
  private readonly handlers = new Map<string, OpHandler>();

  on(op: string, handler: OpHandler): void {
    this.handlers.set(op, handler);
  }

  async call<T>(op: string, args: Record<string, unknown> = {}): Promise<T> {
    this.calls.push({ op, args });
    const handler = this.handlers.get(op);
    if (handler === undefined) {
      throw new ToolError(ToolErrorCode.Failed, `FakeEngine: no handler for ${op}`);
    }
    return handler(args) as T;
  }
}

/** 装载面兜底：让 manager.open 建立「驻留文档」状态。 */
function installLoadHandlers(engine: FakeEngine, rowCount: number): void {
  engine.on('plan', () => ({ slot: 1, planJson: {} }));
  engine.on('commit', () => null);
  engine.on('getDescriptor', () => ({ encoding: 'Utf8', identity: { headHash: 'aa', tailHash: 'bb' } }));
  engine.on('markCount', () => 0);
  engine.on('rowCount', () => rowCount);
}

// ── 夹具 ──

let fixtureDir: string;
let fixturePath: string;

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-export-contract-'));
  fixturePath = path.join(fixtureDir, 'fixture.log');
  writeFileSync(fixturePath, Array.from({ length: 40 }, (_, i) => `line ${i + 1}`).join('\n') + '\n');
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

/** 构造带驻留文档的 manager + FakeEngine（导出事件按脚本逐次吐出）。 */
async function makeResident(
  exportScript: Array<Array<Record<string, unknown>>>,
  overrides: {
    queryExport?: (args: Record<string, unknown>) => never | number;
    queryExportWithOptions?: (args: Record<string, unknown>) => never | number;
    exportFormatsCapability?: () => 'supported' | 'unsupported' | 'unknown';
  } = {},
): Promise<{ manager: DocumentManager; engine: FakeEngine }> {
  const engine = new FakeEngine();
  installLoadHandlers(engine, 40);
  engine.on('pollEvents', (args) => {
    // 装载观察（slot）返回空数组（无引擎事件）。
    if (args['slot'] !== undefined) return [];
    return [];
  });
  engine.on('exportPollEvents', () => exportScript.shift() ?? []);
  engine.on('openQuery', () => 2);
  engine.on('queryExport', (args) => {
    if (overrides['queryExport'] !== undefined) return overrides['queryExport'](args);
    return 3;
  });
  engine.on('exportFormatsCapability', () => {
    if (overrides['exportFormatsCapability'] !== undefined) {
      return overrides['exportFormatsCapability']();
    }
    return 'supported';
  });
  engine.on('queryExportWithOptions', (args) => {
    if (overrides['queryExportWithOptions'] !== undefined) {
      return overrides['queryExportWithOptions'](args);
    }
    return 3;
  });
  engine.on('freeQuery', () => null);
  engine.on('exportCancel', () => null);
  engine.on('exportFree', () => null);
  const manager = new DocumentManager(
    engine as unknown as LogcoreEngine,
    path.join(fixtureDir, 'tmp'),
    path.join(fixtureDir, 'cache'),
  );
  await manager.open(fixturePath);
  return { manager, engine };
}

// ── 契约：schema ──

describe('export tool description', () => {
  it('列出崩溃条件 crashKinds（防描述漂移）', () => {
    assert.match(exportToolDescription, /crashKinds/);
    assert.match(exportToolDescription, /0–3|0-3/);
    assert.match(exportToolDescription, /Java, Native, ANR, Tombstone/);
  });

  it('列出结构化导出格式、列选择来源与能力守卫（防描述漂移）', () => {
    assert.match(exportToolDescription, /"format" selects Text/);
    assert.match(exportToolDescription, /columns\[\]\.id returned by "list"/);
    assert.match(exportToolDescription, /Text does not accept column selection/);
    assert.match(exportToolDescription, /exportFormats/);
    assert.match(exportToolDescription, /TOOL_ENGINE_UNAVAILABLE/);
    assert.match(exportToolDescription, /"gzip"/);
    assert.match(exportToolDescription, /"format":"Csv"/);
  });

  it('超长行口径：导出恒写完整原文，与行读取截断口径分流（防漂移）', () => {
    assert.match(exportToolDescription, /no per-field truncation applied/);
    assert.match(exportToolDescription, /byte-identical to what "rows" returns/);
    assert.match(exportToolDescription, /longer messages are written here in full/);
    assert.match(exportToolDescription, /"truncated" with "originalLength"/);
  });
});

describe('export schema', () => {
  it('缺 path 拒绝', () => {
    assert.equal(exportInputSchema.safeParse({}).success, false);
  });

  it('path 非字符串拒绝', () => {
    assert.equal(exportInputSchema.safeParse({ path: 123 }).success, false);
  });

  it('filter 非对象拒绝', () => {
    assert.equal(exportInputSchema.safeParse({ path: 'C:/x.log', filter: 'bad' }).success, false);
  });

  it('overwrite 非布尔拒绝', () => {
    assert.equal(exportInputSchema.safeParse({ path: 'C:/x.log', overwrite: 'yes' }).success, false);
  });

  it('format 非枚举值拒绝', () => {
    assert.equal(
      exportInputSchema.safeParse({ path: 'C:/x.log', format: 'Xml' }).success,
      false,
    );
  });

  it('columns 非字符串数组拒绝；空数组合法（字段出现判据，由引擎拒绝）', () => {
    assert.equal(
      exportInputSchema.safeParse({ path: 'C:/x.log', columns: 'time' }).success,
      false,
    );
    assert.equal(
      exportInputSchema.safeParse({ path: 'C:/x.log', columns: [1] }).success,
      false,
    );
    assert.equal(exportInputSchema.safeParse({ path: 'C:/x.log', columns: [] }).success, true);
  });

  it('gzip 非布尔拒绝；全选项组合合法', () => {
    assert.equal(
      exportInputSchema.safeParse({ path: 'C:/x.log', gzip: 'yes' }).success,
      false,
    );
    assert.equal(
      exportInputSchema.safeParse({
        path: 'C:/x.log',
        format: 'Csv',
        columns: ['time', 'message'],
        gzip: true,
      }).success,
      true,
    );
  });

  it('最小合法入参（无 filter = 全量导出）', () => {
    const parsed = exportInputSchema.safeParse({ path: 'C:/x/out.log' });
    assert.equal(parsed.success, true);
  });

  it('空对象 filter 合法（全量导出口径，design D3）', () => {
    const parsed = exportInputSchema.safeParse({ path: 'C:/x/out.log', filter: {} });
    assert.equal(parsed.success, true);
  });

  it('输出 schema：成功形状（含 format/gzip）与可选 warnings', () => {
    assert.equal(
      exportOutputSchema.safeParse({
        path: 'C:/x/out.log',
        rows: 3,
        bytes: 120,
        format: 'Text',
        gzip: false,
        elapsedMs: 5,
      }).success,
      true,
    );
    assert.equal(
      exportOutputSchema.safeParse({
        path: 'C:/x/out.log',
        rows: 3,
        bytes: 120,
        format: 'Csv',
        gzip: true,
        warnings: [{ bytes: 2, thresholdBytes: 1 }],
        elapsedMs: 5,
      }).success,
      true,
    );
    assert.equal(
      exportOutputSchema.safeParse({
        path: 'C:/x/out.log',
        rows: 3,
        bytes: 120,
        format: 'Xml',
        gzip: false,
        elapsedMs: 5,
      }).success,
      false,
    );
    assert.equal(exportOutputSchema.safeParse({ rows: 3 }).success, false);
  });
});

// ── 契约：manager 编排 ──

describe('export orchestration contract', () => {
  const TARGET = path.join(fixtureDir, 'out.log');

  it('受理守卫拒绝：消息指明目标路径字段并回显路径（spec R2 / design D4）', async () => {
    const { manager } = await makeResident([], {
      queryExport: () => {
        throw new ToolError(ToolErrorCode.Failed, 'Logcore operation failed (engine code 6 InvalidArg)');
      },
    });
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.code, ToolErrorCode.Failed);
        assert.equal(error.message, `Export target rejected: ${TARGET} (field: path)`);
        return true;
      },
    );
  });

  it('受理阶段非参数失败（如句柄失效）不套拒绝消息（design D4）', async () => {
    const { manager } = await makeResident([], {
      queryExport: () => {
        throw new ToolError(
          ToolErrorCode.EngineHandleInvalid,
          'Logcore handle is no longer usable (engine code 4 Closed)',
        );
      },
    });
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.code, ToolErrorCode.EngineHandleInvalid);
        return true;
      },
    );
  });

  it('done 终态：成功结果含路径回显、行数与字节数（spec R3 / D14）', async () => {
    const { manager, engine } = await makeResident([[{ type: 'done', rows: 3, bytes: 120 }]]);
    const result = await manager.export({ path: TARGET, overwrite: false });
    assert.deepEqual(result, {
      path: TARGET,
      rows: 3,
      bytes: 120,
      warnings: [],
      elapsedMs: result.elapsedMs,
      format: 'Text',
      gzip: false,
    });
    // 受理后查询句柄立即释放（D6）：freeQuery 先于首个 exportPollEvents。
    const ops = engine.calls.map((c) => c.op);
    const freeQueryIndex = ops.indexOf('freeQuery');
    const firstPollIndex = ops.indexOf('exportPollEvents');
    assert.ok(freeQueryIndex >= 0 && firstPollIndex > freeQueryIndex);
    // 收尾释放作业（D2）。
    assert.ok(ops.includes('exportFree'));
  });

  it('空结果集 done：零字节完成（spec R3）', async () => {
    const { manager } = await makeResident([[{ type: 'done', rows: 0, bytes: 0 }]]);
    const result = await manager.export({ path: TARGET, overwrite: false });
    assert.equal(result.rows, 0);
    assert.equal(result.bytes, 0);
  });

  it('警示事件收集进结果摘要（spec R5 / D5 / D12 mock 口径）', async () => {
    const { manager } = await makeResident([
      [
        {
          type: 'warning',
          kind: 'sizeThreshold',
          params: { bytes: 2_147_483_648, thresholdBytes: 1_073_741_824 },
        },
        { type: 'done', rows: 1, bytes: 2_147_483_650 },
      ],
    ]);
    const result = await manager.export({ path: TARGET, overwrite: false });
    assert.deepEqual(result.warnings, [{ bytes: 2_147_483_648, thresholdBytes: 1_073_741_824 }]);
  });

  it('error 终态（IO）：TOOL_FAILED 消息携带失败路径与系统错误（spec R3）', async () => {
    const { manager } = await makeResident([
      [{ type: 'error', code: 15, params: { path: 'C:/x/out.log', osError: 5 } }],
    ]);
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.code, ToolErrorCode.Failed);
        assert.equal(error.message, 'Export failed: C:/x/out.log (os error 5)');
        return true;
      },
    );
  });

  it('error 终态（内部异常）：TOOL_FAILED 兜底消息（spec R3）', async () => {
    const { manager } = await makeResident([[{ type: 'error', code: 7, params: {} }]]);
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.code, ToolErrorCode.Failed);
        assert.match(error.message, /Export failed \(engine code 7\)/);
        return true;
      },
    );
  });

  it('客户端取消传播：等待期间取消 → cancel 置位后观察到取消终态才返回（spec R4）', async () => {
    const controller = new AbortController();
    const { manager, engine } = await makeResident([
      [],
      [],
      [{ type: 'cancelled', writtenRows: 7 }],
    ]);
    // 等待期间中止（非预中止）：预中止在 ensureFresh 即被既有取消语义拦截，
    // 不会产生作业；本用例验证作业已受理后的取消传播。
    const timer = setTimeout(() => controller.abort(), 10);
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false }, undefined, { signal: controller.signal }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.code, ToolErrorCode.Cancelled);
        assert.match(error.message, /wrote 7 rows/);
        return true;
      },
    );
    clearTimeout(timer);
    // 取消被转发到引擎（置位即返），作业句柄仍被释放收口。
    assert.ok(engine.calls.some((c) => c.op === 'exportCancel'));
    assert.ok(engine.calls.some((c) => c.op === 'exportFree'));
  });

  it('进度事件转发为进度回调（spec 进度通知 / D14）', async () => {
    const { manager } = await makeResident([
      [
        { type: 'progress', writtenRows: 1, totalRows: 5 },
        { type: 'progress', writtenRows: 5, totalRows: 5 },
        { type: 'done', rows: 5, bytes: 500 },
      ],
    ]);
    const progress: Array<{ stage: string; value: number; total: number | null }> = [];
    await manager.export({ path: TARGET, overwrite: false }, undefined, {
      progress: (stage, value, total) => progress.push({ stage, value, total }),
    });
    assert.deepEqual(progress, [
      { stage: 'export', value: 1, total: 5 },
      { stage: 'export', value: 5, total: 5 },
    ]);
  });

  it('filter 缺省与空对象都传 `{}`（恒等查询 = 全量导出，design D3）', async () => {
    for (const filter of [undefined, {}]) {
      const { manager, engine } = await makeResident([[{ type: 'done', rows: 40, bytes: 400 }]]);
      await manager.export({ path: TARGET, overwrite: false, filter });
      const openQueryCall = engine.calls.find((c) => c.op === 'openQuery');
      assert.deepEqual(JSON.parse(openQueryCall?.args['filterJson'] as string), {});
    }
  });
});

// ── 契约：结构化导出编排（design D1/D2/D3） ──

describe('structured export orchestration contract', () => {
  const TARGET = path.join(fixtureDir, 'structured-out.log');

  function acceptOptions(args: Record<string, unknown>): Record<string, unknown> {
    return JSON.parse(args['requestJson'] as string);
  }

  it('默认路径不查能力、不调新入口（D1：逐字节一致）', async () => {
    const { manager, engine } = await makeResident([[{ type: 'done', rows: 1, bytes: 10 }]]);
    await manager.export({ path: TARGET, overwrite: false });
    const ops = engine.calls.map((c) => c.op);
    assert.ok(!ops.includes('exportFormatsCapability'));
    assert.ok(!ops.includes('queryExportWithOptions'));
    assert.ok(ops.includes('queryExport'));
  });

  it('format:"Text" 显式携带且无其它选项时仍走旧入口（D1）', async () => {
    const { manager, engine } = await makeResident([[{ type: 'done', rows: 1, bytes: 10 }]]);
    const result = await manager.export({
      path: TARGET,
      overwrite: false,
      format: 'Text',
    });
    assert.equal(result.format, 'Text');
    assert.equal(result.gzip, false);
    const ops = engine.calls.map((c) => c.op);
    assert.ok(!ops.includes('queryExportWithOptions'));
  });

  it('gzip:true 走新入口，请求 JSON 透传 path/overwrite/gzip（D1/D3）', async () => {
    const { manager, engine } = await makeResident([[{ type: 'done', rows: 2, bytes: 30 }]]);
    const result = await manager.export({ path: TARGET, overwrite: true, gzip: true });
    assert.equal(result.format, 'Text');
    assert.equal(result.gzip, true);
    const call = engine.calls.find((c) => c.op === 'queryExportWithOptions');
    assert.notEqual(call, undefined);
    assert.deepEqual(acceptOptions(call!.args), {
      path: TARGET,
      overwrite: true,
      gzip: true,
    });
    assert.ok(engine.calls.some((c) => c.op === 'exportFormatsCapability'));
  });

  it('columns 空数组也走新入口（字段出现判据，D1：交由引擎按空集合拒绝）', async () => {
    const { manager, engine } = await makeResident([[{ type: 'done', rows: 1, bytes: 10 }]]);
    await manager.export({ path: TARGET, overwrite: false, columns: [] });
    const call = engine.calls.find((c) => c.op === 'queryExportWithOptions');
    assert.notEqual(call, undefined);
    assert.deepEqual(acceptOptions(call!.args), { path: TARGET, overwrite: false, columns: [] });
  });

  it('format Csv + columns + gzip：请求 JSON 透传全部显式选项（D3）', async () => {
    const { manager, engine } = await makeResident([[{ type: 'done', rows: 40, bytes: 300 }]]);
    const result = await manager.export({
      path: TARGET,
      overwrite: false,
      format: 'Csv',
      columns: ['time', 'message'],
      gzip: true,
    });
    assert.equal(result.format, 'Csv');
    assert.equal(result.gzip, true);
    const call = engine.calls.find((c) => c.op === 'queryExportWithOptions');
    assert.deepEqual(acceptOptions(call!.args), {
      path: TARGET,
      overwrite: false,
      format: 'Csv',
      columns: ['time', 'message'],
      gzip: true,
    });
  });

  it('能力 unsupported：TOOL_ENGINE_UNAVAILABLE，不产生作业（D2）', async () => {
    const { manager, engine } = await makeResident([], {
      exportFormatsCapability: () => 'unsupported',
    });
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false, format: 'Csv' }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.code, ToolErrorCode.EngineUnavailable);
        assert.match(error.message, /does not support structured export/);
        return true;
      },
    );
    const ops = engine.calls.map((c) => c.op);
    assert.ok(!ops.includes('queryExportWithOptions'));
    assert.ok(ops.includes('freeQuery'), '查询句柄仍被释放');
  });

  it('能力 unknown（自省不可用）：TOOL_ENGINE_UNAVAILABLE（D2）', async () => {
    const { manager } = await makeResident([], {
      exportFormatsCapability: () => 'unknown',
    });
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false, gzip: true }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.code, ToolErrorCode.EngineUnavailable);
        assert.match(error.message, /Unable to confirm logcore engine support/);
        return true;
      },
    );
  });

  it('能力缺失时默认路径不受影响（D2）', async () => {
    const { manager } = await makeResident([[{ type: 'done', rows: 5, bytes: 50 }]], {
      exportFormatsCapability: () => 'unsupported',
    });
    const result = await manager.export({ path: TARGET, overwrite: false });
    assert.equal(result.rows, 5);
    assert.equal(result.format, 'Text');
  });

  it('引擎拒绝 field=columns：选项拒绝消息保留字段归属（D3）', async () => {
    const { manager } = await makeResident([], {
      queryExportWithOptions: () => {
        throw new ToolError(
          ToolErrorCode.Failed,
          'Invalid argument: columns (not a known column: bogus)',
          'columns',
        );
      },
    });
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false, columns: ['bogus'] }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.code, ToolErrorCode.Failed);
        assert.equal(error.message, `Export options rejected: ${TARGET} (field: columns)`);
        return true;
      },
    );
  });

  it('引擎拒绝 field=format：选项拒绝消息保留字段归属（D3）', async () => {
    const { manager } = await makeResident([], {
      queryExportWithOptions: () => {
        throw new ToolError(
          ToolErrorCode.Failed,
          'Invalid argument: format (unsupported format: Csv)',
          'format',
        );
      },
    });
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false, format: 'Csv' }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.code, ToolErrorCode.Failed);
        assert.equal(error.message, `Export options rejected: ${TARGET} (field: format)`);
        return true;
      },
    );
  });

  it('新入口受理守卫 field=path：仍归目标路径拒绝口径（D3/D4）', async () => {
    const { manager } = await makeResident([], {
      queryExportWithOptions: () => {
        throw new ToolError(ToolErrorCode.Failed, 'Invalid argument: path (not writable)', 'path');
      },
    });
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false, format: 'Csv' }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.code, ToolErrorCode.Failed);
        assert.equal(error.message, `Export target rejected: ${TARGET} (field: path)`);
        return true;
      },
    );
  });

  it('分流读结构化字段，不依赖描述文案前缀（D4）', async () => {
    // 描述文案可自由演进：只要错误对象带字段归属，分流结果不变。
    const { manager } = await makeResident([], {
      queryExportWithOptions: () => {
        throw new ToolError(ToolErrorCode.Failed, 'Columns were rejected by the engine', 'columns');
      },
    });
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false, columns: ['bogus'] }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.message, `Export options rejected: ${TARGET} (field: columns)`);
        return true;
      },
    );
  });

  it('无结构化字段归属时按目标路径拒绝兜底（不反解描述文本）', async () => {
    // 描述里带「Invalid argument: format」但没有结构化字段时不再误判为选项拒绝：
    // 这正是变更前从文案切片分流的隐患。
    const { manager } = await makeResident([], {
      queryExportWithOptions: () => {
        throw new ToolError(ToolErrorCode.Failed, 'Invalid argument: format (legacy text only)');
      },
    });
    await assert.rejects(
      () => manager.export({ path: TARGET, overwrite: false, format: 'Csv' }),
      (error: unknown) => {
        assert.ok(error instanceof ToolError);
        assert.equal(error.message, `Export target rejected: ${TARGET} (field: path)`);
        return true;
      },
    );
  });

  it('结构化 done：结果回显实际 format 与 gzip（spec）', async () => {
    const { manager } = await makeResident([[{ type: 'done', rows: 40, bytes: 300 }]]);
    const result = await manager.export({
      path: TARGET,
      overwrite: false,
      format: 'Json',
      columns: ['time', 'level'],
    });
    assert.equal(result.format, 'Json');
    assert.equal(result.gzip, false);
  });
});

// ── 端到端（真实 logcore.dll） ──

import { existsSync, statSync, readFileSync, appendFileSync, closeSync, openSync } from 'node:fs';
import { gunzipSync } from 'node:zlib';
import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';
import { request, startServer, type ServerProcess } from './helpers/server-process.js';

/** 供测试解析 dll 的查找链：环境变量 → 自工程根向上的开发树回退。 */
function resolveDllForTests(): string | null {
  const fromEnv = process.env.LOGCAT_LOGCORE_DLL;
  if (fromEnv !== undefined && fromEnv !== '') {
    return existsSync(fromEnv) ? fromEnv : null;
  }
  let dir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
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

interface ToolResult {
  isError?: boolean;
  content?: Array<{ type: string; text: string }>;
  structuredContent: Record<string, unknown>;
}

async function initialize(server: ServerProcess, id: number): Promise<void> {
  server.send(
    request(id, 'initialize', {
      protocolVersion: LATEST_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'export-test-client', version: '0.0.0' },
    }),
  );
  await server.waitForResponse(id);
  server.send({ jsonrpc: '2.0', method: 'notifications/initialized' });
}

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

// e2e 夹具：40 行 logcat 格式（ANR 在 5/12/19/26/33/37）+ 200 万行取消用大样本。

const E2E_ROW_COUNT = 40;
const E2E_ANR_LINES = [5, 12, 19, 26, 33, 37];
// 取消用样本行数（change `ci-precheck-speedup` D4）：实测装载约 12µs/行、
// 全量导出 200 万行约 0.9s，取消往返以毫秒计——窗口充裕；不再下调，100 万行
// 曾实测抢在取消前完成（见取消用例内注释）。
const CANCEL_LINE_COUNT = 2_000_000;

function e2eLine(n: number): string {
  const stamp = `10-08 00:00:${String(Math.floor(n / 10)).padStart(2, '0')}.${String((n % 10) * 111).padStart(3, '0')}`;
  const pid = 1000 + (n % 7);
  const tid = 2000 + (n % 5);
  const level = ['D', 'I', 'W', 'E', 'A'][n % 5];
  const tag = ['ActivityManager', 'SurfaceFlinger', 'DownloadManager', 'BatteryService', 'VerboseTag'][n % 5];
  const message = E2E_ANR_LINES.includes(n)
    ? `ANR in com.example.app${n} (event dispatch timed out)`
    : `routine event ${n} processed`;
  return `${stamp} ${pid} ${tid} ${level} ${tag}: ${message}`;
}

let e2eDir: string;
let e2ePath: string;
let cancelBigPath: string;

before(() => {
  e2eDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-export-e2e-'));
  e2ePath = path.join(e2eDir, 'fixture.log');
  const lines: string[] = [];
  for (let n = 1; n <= E2E_ROW_COUNT; n += 1) {
    lines.push(e2eLine(n));
  }
  writeFileSync(e2ePath, `${lines.join('\n')}\n`, 'utf8');

  cancelBigPath = path.join(e2eDir, 'cancel-big.log');
  const handle = openSync(cancelBigPath, 'w');
  const chunk: string[] = [];
  for (let n = 1; n <= CANCEL_LINE_COUNT; n += 1) {
    chunk.push(
      `10-08 00:00:${String(Math.floor(n / 60000) % 24).padStart(2, '0')}:${String(Math.floor(n / 1000) % 60).padStart(2, '0')}.${String(n % 1000).padStart(3, '0')} ${1000 + (n % 7)} ${2000 + (n % 5)} D ChunkTag: fill line ${n} padding padding padding`,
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
  rmSync(e2eDir, { recursive: true, force: true });
});

describe('export e2e', () => {
  it('全量导出与分页逐字节一致，源文件不变（spec R6/R7）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const beforeStat = statSync(e2ePath);

      const target = path.join(e2eDir, 'all-rows.txt');
      const exported = assertSuccess(await callTool(server, 3, 'export', { path: target }));
      assert.equal(exported['path'], target);
      assert.equal(exported['rows'], E2E_ROW_COUNT);
      assert.equal(exported['bytes'], statSync(target).size);

      // 逐字节一致：文件第 i 行 == rows 第 i 行的原文。
      const paged = assertSuccess(await callTool(server, 4, 'rows', { start: 0, count: 2000 }));
      const rowTexts = (paged['rows'] as Array<{ text: string }>).map((r) => r.text);
      const fileLines = readFileSync(target, 'utf8').split('\n');
      assert.equal(fileLines[fileLines.length - 1], '', '文件以换行结尾');
      fileLines.pop();
      assert.deepEqual(fileLines, rowTexts);

      // 源文件不变（spec R6）。
      const afterStat = statSync(e2ePath);
      assert.equal(afterStat.size, beforeStat.size);
      assert.equal(afterStat.mtimeMs, beforeStat.mtimeMs);

      // 导出后查询照常（spec R6）。
      const again = assertSuccess(await callTool(server, 5, 'rows', { start: 0, count: 1 }));
      assert.equal(((again['rows'] as Array<Record<string, unknown>>)[0])?.['line'], 0);
    } finally {
      server.kill();
    }
  });

  it('过滤导出仅含命中行（spec R1）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const counted = assertSuccess(
        await callTool(server, 3, 'search', { mode: 'count', query: { msg: { values: ['ANR'] } } }),
      );
      const target = path.join(e2eDir, 'anr-rows.txt');
      const exported = assertSuccess(
        await callTool(server, 4, 'export', {
          path: target,
          filter: { msg: { values: ['ANR'] } },
        }),
      );
      assert.equal(exported['rows'], counted['count']);
      assert.equal(exported['rows'], E2E_ANR_LINES.length);
      const fileLines = readFileSync(target, 'utf8').split('\n');
      fileLines.pop();
      assert.equal(fileLines.length, E2E_ANR_LINES.length);
      assert.ok(fileLines.every((line) => line.includes('ANR')));
    } finally {
      server.kill();
    }
  });

  it('空结果集零字节完成（spec R3）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const target = path.join(e2eDir, 'empty.txt');
      const exported = assertSuccess(
        await callTool(server, 3, 'export', {
          path: target,
          filter: { msg: { values: ['TOTALLY-ABSENT-MARKER'] } },
        }),
      );
      assert.equal(exported['rows'], 0);
      assert.equal(exported['bytes'], 0);
      assert.equal(statSync(target).size, 0);
    } finally {
      server.kill();
    }
  });

  it('无打开文档拒绝（spec R1）', { ...dllGate }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const failure = assertFailure(
        await callTool(server, 2, 'export', { path: path.join(e2eDir, 'no-doc.txt') }),
        'TOOL_DOC_NOT_FOUND',
      );
      assert.ok(failure.message.length > 0);
    } finally {
      server.kill();
    }
  });

  it('无效过滤条件（坏正则）拒绝并保留引擎原因（spec R1）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const failure = assertFailure(
        await callTool(server, 3, 'export', {
          path: path.join(e2eDir, 'bad-regex.txt'),
          filter: { msg: { values: ['(abc'], mode: 'regex' } },
        }),
        'TOOL_FAILED',
      );
      assert.ok(!failure.message.includes('Export target rejected'), '正则拒绝不是受理守卫拒绝');
    } finally {
      server.kill();
    }
  });

  it('受理守卫：相对路径回显拒绝（spec R2）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const failure = assertFailure(
        await callTool(server, 3, 'export', { path: 'relative-out.log' }),
        'TOOL_FAILED',
      );
      assert.ok(failure.message.includes('field: path'), '消息须指明目标路径字段');
      assert.ok(failure.message.includes('relative-out.log'), '消息须回显目标路径');
      assert.equal(existsSync(path.join(process.cwd(), 'relative-out.log')), false);
    } finally {
      server.kill();
    }
  });

  it('受理守卫：已存在目标未覆盖拒绝且保留原文件，声明覆盖后替换（spec R2/R3）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const target = path.join(e2eDir, 'existing.txt');
      writeFileSync(target, 'OLD-CONTENT', 'utf8');

      const failure = assertFailure(await callTool(server, 3, 'export', { path: target }), 'TOOL_FAILED');
      assert.ok(failure.message.includes('field: path'));
      assert.equal(readFileSync(target, 'utf8'), 'OLD-CONTENT', '拒绝后原文件内容不变');

      const exported = assertSuccess(
        await callTool(server, 4, 'export', { path: target, overwrite: true }),
      );
      assert.equal(exported['rows'], E2E_ROW_COUNT);
      assert.ok(!readFileSync(target, 'utf8').includes('OLD-CONTENT'), '覆盖后完整替换');
    } finally {
      server.kill();
    }
  });

  it('受理守卫：目标指向源文件拒绝（spec R2）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const failure = assertFailure(await callTool(server, 3, 'export', { path: e2ePath }), 'TOOL_FAILED');
      assert.ok(failure.message.includes('field: path'));
      assert.equal(statSync(e2ePath).size > 0, true, '源文件保持完整');
    } finally {
      server.kill();
    }
  });

  it('受理守卫：父目录不存在拒绝且不创建目录（spec R2）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const missing = path.join(e2eDir, 'no-such-dir', 'out.txt');
      const failure = assertFailure(await callTool(server, 3, 'export', { path: missing }), 'TOOL_FAILED');
      assert.ok(failure.message.includes('field: path'));
      assert.equal(existsSync(path.join(e2eDir, 'no-such-dir')), false);
    } finally {
      server.kill();
    }
  });

  it('重复导出字节一致（spec R7）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const t1 = path.join(e2eDir, 'repeat-1.txt');
      const t2 = path.join(e2eDir, 'repeat-2.txt');
      await callTool(server, 3, 'export', { path: t1 });
      await callTool(server, 4, 'export', { path: t2 });
      assert.deepEqual(readFileSync(t1), readFileSync(t2));
    } finally {
      server.kill();
    }
  });

  it('CSV 列选择 + gzip：表头列序、解压行数、bytes 为压缩后大小（spec 结构化）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const target = path.join(e2eDir, 'sel.csv.gz');
      const exported = assertSuccess(
        await callTool(server, 3, 'export', {
          path: target,
          format: 'Csv',
          columns: ['time', 'message'],
          gzip: true,
        }),
      );
      assert.equal(exported['format'], 'Csv');
      assert.equal(exported['gzip'], true);
      assert.equal(exported['rows'], E2E_ROW_COUNT);
      assert.equal(exported['bytes'], statSync(target).size, 'bytes 为压缩后实际大小');

      const text = gunzipSync(readFileSync(target)).toString('utf8');
      const lines = text.split('\n');
      assert.equal(lines[lines.length - 1], '');
      lines.pop();
      assert.equal(lines[0], 'time,message', '首行为列标识表头且与选择顺序一致');
      assert.equal(lines.length, E2E_ROW_COUNT + 1);
      const fields = lines[1]?.split(',') ?? [];
      assert.match(fields[0] ?? '', /^\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}$/);
      assert.match(fields[1] ?? '', /routine event 1 processed|ANR/);
    } finally {
      server.kill();
    }
  });

  it('JSON Lines：键与列选择一致、级别列为 JSON 数值（spec 结构化）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const target = path.join(e2eDir, 'sel.jsonl');
      const exported = assertSuccess(
        await callTool(server, 3, 'export', {
          path: target,
          format: 'Json',
          columns: ['time', 'level'],
        }),
      );
      assert.equal(exported['format'], 'Json');
      assert.equal(exported['gzip'], false);

      const lines = readFileSync(target, 'utf8').split('\n');
      lines.pop();
      assert.equal(lines.length, E2E_ROW_COUNT);
      const first = JSON.parse(lines[0] ?? '{}') as Record<string, unknown>;
      assert.deepEqual(Object.keys(first), ['time', 'level']);
      assert.equal(typeof first['level'], 'number', '级别列写 JSON 数值');
    } finally {
      server.kill();
    }
  });

  it('gzip 解压后与同选项未压缩导出逐字节一致（spec 结构化）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const plain = path.join(e2eDir, 'plain.csv');
      const packed = path.join(e2eDir, 'packed.csv.gz');
      const p1 = assertSuccess(
        await callTool(server, 3, 'export', {
          path: plain,
          format: 'Csv',
          columns: ['time', 'tag'],
        }),
      );
      assert.equal(p1['gzip'], false);
      const p2 = assertSuccess(
        await callTool(server, 4, 'export', {
          path: packed,
          format: 'Csv',
          columns: ['time', 'tag'],
          gzip: true,
        }),
      );
      assert.equal(p2['gzip'], true);
      assert.deepEqual(gunzipSync(readFileSync(packed)), readFileSync(plain));
    } finally {
      server.kill();
    }
  });

  it('Text 携带列选择被拒且保留字段归属（spec 结构化）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const target = path.join(e2eDir, 'text-with-columns.log');
      const failure = assertFailure(
        await callTool(server, 3, 'export', { path: target, format: 'Text', columns: ['time'] }),
        'TOOL_FAILED',
      );
      assert.ok(failure.message.includes('field: columns'), '消息保留列选择字段归属');
      assert.equal(existsSync(target), false, '不产生目标文件');
    } finally {
      server.kill();
    }
  });

  it('未知/重复/空列选择被拒且保留字段归属（spec 结构化）', { ...dllGate, timeout: 30000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: e2ePath });
      const cases: Array<{ columns: string[]; label: string }> = [
        { columns: ['time', 'bogus-col'], label: '未知列' },
        { columns: ['time', 'time'], label: '重复列' },
        { columns: [], label: '空列' },
      ];
      let id = 3;
      for (const item of cases) {
        const target = path.join(e2eDir, `bad-cols-${item.label}.csv`);
        const failure = assertFailure(
          await callTool(server, id, 'export', {
            path: target,
            format: 'Csv',
            columns: item.columns,
          }),
          'TOOL_FAILED',
        );
        id += 1;
        assert.ok(failure.message.includes('field: columns'), `${item.label}：消息保留列选择字段`);
        assert.equal(existsSync(target), false, `${item.label}：不产生目标文件`);
      }
    } finally {
      server.kill();
    }
  });

  it('大样本导出中途取消：无响应、无产物、会话存活（spec R4；SDK 取消语义）', { ...dllGate, timeout: 180000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      const opened = assertSuccess(await callTool(server, 2, 'list', { path: cancelBigPath }, 120000));
      assert.equal((opened.docs as Array<Record<string, unknown>>)[0]?.rowCount, CANCEL_LINE_COUNT);

      const target = path.join(e2eDir, 'cancelled-out.txt');
      server.send(request(3, 'tools/call', { name: 'export', arguments: { path: target } }));
      // 立即取消：200 万行 ~160MB 写盘实测约 0.9s，取消往返以毫秒计（余量约百倍），
      // 作业必然被截停——100 万行曾实测过 NVMe 写太快（<20ms）抢在取消前完成，
      // 故样本行数不再下调。
      server.send({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: 3 } });

      // 协议规定（SDK 依此实现）：取消的请求不发送响应。
      await new Promise((resolve) => setTimeout(resolve, 8000));
      const responded = server.stdoutLines.some((line) => line.includes('"id":3'));
      assert.equal(responded, false, '取消后不应有 id 3 的响应');
      assert.equal(existsSync(target), false, '取消不留目标产物');

      // 会话存活，源文档不受影响（spec R6）。
      const resident = assertSuccess(await callTool(server, 4, 'list', {}));
      assert.equal((resident.docs as Array<Record<string, unknown>>)[0]?.rowCount, CANCEL_LINE_COUNT);
      const again = assertSuccess(
        await callTool(server, 5, 'export', { path: path.join(e2eDir, 'after-cancel.txt') }),
      );
      assert.equal(again['rows'], CANCEL_LINE_COUNT);
    } finally {
      server.kill();
    }
  });
});
