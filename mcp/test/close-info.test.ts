/**
 * close 工具与 info 自述扩展的契约测试（mcp-hygiene-close-schema-info）。
 *
 * close 编排（`close tool contract`）不依赖引擎：FakeEngine 脚本化 plan/commit
 * 与 closeAndFree，覆盖幂等空态、互斥排队（装载进行中调用不取消打开）、导出
 * 作业不被关闭中断。info 自述（`info runtime contract`）覆盖缓存目录统计、
 * 引擎运行时信息不触发加载与降级形态。声明面（`truncation declaration`）覆盖
 * rows/context 出参模式与 truncateRow 运行时的一致性。描述面（`description
 * surface`）对 close/info 描述关键句显式断言（部署冒烟同口径）。
 */
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';

import { z } from 'zod';

import { ToolErrorCode } from '../src/contract.js';
import { ToolError } from '../src/tool-error.js';
import { DocumentManager } from '../src/docs/manager.js';
import type { LogcoreEngine } from '../src/logcore/engine.js';
import { closeInputSchema, closeOutputSchema, closeToolDescription, createCloseTool } from '../src/tools/close.js';
import {
  cacheDirUsage,
  buildInfoOutput,
  infoOutputSchema,
  infoToolDescription,
  UNAVAILABLE_ENGINE_INFO,
} from '../src/tools/info.js';
import { contextOutputSchema } from '../src/tools/context.js';
import { rowsOutputSchema, rowSchema, truncateRow } from '../src/tools/rows.js';

// ── FakeEngine：脚本化引擎操作（沿 export.test.ts 既有模式） ──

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

function installLoadHandlers(engine: FakeEngine, rowCount = 40, planDelayMs = 0): void {
  // 每次 plan 递增分配 slot（多档并存的夹具前提，change design D13）。
  let nextSlot = 1;
  engine.on('plan', async () => {
    if (planDelayMs > 0) await new Promise((resolve) => setTimeout(resolve, planDelayMs));
    return { slot: nextSlot++, planJson: {} };
  });
  engine.on('commit', () => null);
  engine.on('getDescriptor', () => ({ encoding: 'Utf8', identity: { headHash: 'aa', tailHash: 'bb' } }));
  engine.on('markCount', () => 0);
  engine.on('rowCount', () => rowCount);
  engine.on('pollEvents', () => []);
  engine.on('page', () => [{ engineRow: 0, level: 3, pid: 1, tid: 2, tag: 'T', text: 'line 1' }]);
}

// ── 夹具 ──

let fixtureDir: string;
let fixturePath: string;
/** 第二份夹具：多档并存用例用（与 fixturePath 不同路径、不同行数）。 */
let secondPath: string;

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-close-info-'));
  fixturePath = path.join(fixtureDir, 'fixture.log');
  writeFileSync(fixturePath, Array.from({ length: 40 }, (_, i) => `line ${i + 1}`).join('\n') + '\n');
  secondPath = path.join(fixtureDir, 'second.log');
  writeFileSync(secondPath, Array.from({ length: 7 }, (_, i) => `second ${i + 1}`).join('\n') + '\n');
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

function makeManager(engine: FakeEngine): DocumentManager {
  return new DocumentManager(
    engine as unknown as LogcoreEngine,
    path.join(fixtureDir, 'tmp'),
    path.join(fixtureDir, 'cache'),
  );
}

describe('close tool contract', () => {
  it('有驻留文档时关闭并释放句柄', async () => {
    const engine = new FakeEngine();
    installLoadHandlers(engine);
    const manager = makeManager(engine);
    await manager.open(fixturePath);
    assert.equal(manager.list().length, 1);

    const result = await createCloseTool(manager).handle();
    assert.deepEqual(result, { closed: true });
    assert.equal(manager.list().length, 0);
    const closeCalls = engine.calls.filter((entry) => entry.op === 'closeAndFree');
    assert.equal(closeCalls.length, 1);
    assert.equal(closeCalls[0]?.args['slot'], 1);
  });

  it('无驻留文档时幂等成功且不触碰引擎', async () => {
    const engine = new FakeEngine();
    installLoadHandlers(engine);
    const manager = makeManager(engine);

    const result = await createCloseTool(manager).handle();
    assert.deepEqual(result, { closed: false });
    assert.equal(engine.calls.filter((entry) => entry.op === 'closeAndFree').length, 0);
  });

  it('关闭后文档访问走既有的无文档错误通道', async () => {
    const engine = new FakeEngine();
    installLoadHandlers(engine);
    const manager = makeManager(engine);
    await manager.open(fixturePath);
    await createCloseTool(manager).handle();

    await assert.rejects(
      manager.rows({ start: 1, count: 5 }),
      (error: unknown) => error instanceof ToolError && error.code === ToolErrorCode.DocNotFound,
    );
  });

  it('打开进行中调用 close 按互斥排队：打开不被取消且关闭作用于完成后的文档', async () => {
    const engine = new FakeEngine();
    installLoadHandlers(engine, 40, 50);
    const manager = makeManager(engine);

    const openPromise = manager.open(fixturePath);
    // 打开尚在装载延迟窗口内发起 close：必须排队，不取消打开。
    const closePromise = createCloseTool(manager).handle();
    const meta = await openPromise;
    assert.equal(meta.path, fixturePath);
    const closeResult = await closePromise;
    assert.deepEqual(closeResult, { closed: true });

    const ops = engine.calls.map((entry) => entry.op);
    const closeIndex = ops.indexOf('closeAndFree');
    assert.notEqual(closeIndex, -1, 'closeAndFree must be called');
    assert.ok(closeIndex > ops.indexOf('commit'), 'close must be queued after the in-flight open completes');
    assert.equal(manager.list().length, 0);
  });

  it('导出作业进行中关闭不中断作业', async () => {
    const engine = new FakeEngine();
    installLoadHandlers(engine);
    engine.on('openQuery', () => 2);
    engine.on('queryExport', () => 3);
    engine.on('queryExportWithOptions', () => 3);
    engine.on('exportFormatsCapability', () => 'supported');
    engine.on('freeQuery', () => null);
    const manager = makeManager(engine);
    await manager.open(fixturePath);
    let signalFirstPoll: (() => void) | null = null;
    const firstPoll = new Promise<void>((resolve) => {
      signalFirstPoll = resolve;
    });
    let exportPolls = 0;
    engine.on('exportPollEvents', () => {
      exportPolls += 1;
      if (exportPolls === 1) {
        signalFirstPoll?.();
        // 受理后的首个轮询延迟出事件，让 close 落在作业进行中窗口。
        return new Promise((resolve) => setTimeout(() => resolve([{ type: 'progress', writtenRows: 10, totalRows: 40 }]), 20));
      }
      if (exportPolls === 2) {
        return new Promise((resolve) =>
          setTimeout(() => resolve([{ type: 'progress', writtenRows: 20, totalRows: 40 }]), 20),
        );
      }
      return [{ type: 'done', rows: 40, bytes: 240 }];
    });

    const exportPromise = manager.export({ path: path.join(fixtureDir, 'out.txt'), overwrite: true });
    // 等首个轮询：此时导出作业已受理、引擎侧进行中，close 才能对应 spec 场景。
    await firstPoll;
    const closeResult = await createCloseTool(manager).handle();
    assert.deepEqual(closeResult, { closed: true });

    const exportResult = await exportPromise;
    assert.equal(exportResult.rows, 40);
    assert.ok(exportPolls >= 3, `export polled to completion (polls=${exportPolls})`);
    assert.equal(manager.list().length, 0);
  });

  it('按标识关闭指定文档：其余保留、活跃切到剩余最近打开者、只释放该档句柄', async () => {
    const engine = new FakeEngine();
    installLoadHandlers(engine);
    const manager = makeManager(engine);
    const a = await manager.open(fixturePath);
    const b = await manager.open(secondPath);
    assert.deepEqual(
      manager.list().map((doc) => [doc.docId, doc.active]),
      [
        [b.docId, true],
        [a.docId, false],
      ],
      '打开 B 后 B 在前且为活跃文档',
    );

    const result = await createCloseTool(manager).handle({ doc: a.docId });
    assert.deepEqual(result, { closed: true });

    const rest = manager.list();
    assert.deepEqual(rest.map((doc) => doc.docId), [b.docId], 'A 关闭后只剩 B');
    assert.equal(rest[0]?.active, true, '剩余文档成为活跃文档');
    const closeCalls = engine.calls.filter((entry) => entry.op === 'closeAndFree');
    assert.deepEqual(closeCalls.map((entry) => entry.args['slot']), [1], '只释放 A 的引擎句柄');
    // B 仍可查询（不携带标识即作用于活跃文档 B）。
    const page = await manager.rows({ start: 1, count: 1 });
    assert.equal(page.returned, 1);
  });

  it('关闭不存在的标识返回 TOOL_DOC_NOT_FOUND 且驻留文档不受影响', async () => {
    const engine = new FakeEngine();
    installLoadHandlers(engine);
    const manager = makeManager(engine);
    const a = await manager.open(fixturePath);

    await assert.rejects(
      () => createCloseTool(manager).handle({ doc: 'doc-999' }),
      (error: unknown) => error instanceof ToolError && error.code === ToolErrorCode.DocNotFound,
    );
    assert.deepEqual(manager.list().map((doc) => doc.docId), [a.docId]);
    assert.equal(engine.calls.filter((entry) => entry.op === 'closeAndFree').length, 0);
  });

  it('省略标识关闭活跃文档：另一份保留并成为活跃，不携带标识的查询随之切换', async () => {
    const engine = new FakeEngine();
    installLoadHandlers(engine);
    const manager = makeManager(engine);
    const a = await manager.open(fixturePath);
    const b = await manager.open(secondPath);

    const result = await createCloseTool(manager).handle();
    assert.deepEqual(result, { closed: true });

    const rest = manager.list();
    assert.deepEqual(rest.map((doc) => [doc.docId, doc.active]), [[a.docId, true]], 'A 成为活跃文档');
    assert.deepEqual(
      engine.calls.filter((entry) => entry.op === 'closeAndFree').map((entry) => entry.args['slot']),
      [2],
      '关闭的是 B（第二个 slot）',
    );
    const page = await manager.rows({ start: 1, count: 1 });
    assert.equal(page.returned, 1);
    assert.notEqual(a.docId, b.docId);
  });

  it('close 出参模式接受 closed 形状并拒绝未知入参键', async () => {
    assert.ok(closeOutputSchema.safeParse({ closed: true }).success);
    assert.ok(closeOutputSchema.safeParse({ closed: false }).success);
    assert.ok(!closeOutputSchema.safeParse({}).success);
    const parsed = closeInputSchema.safeParse({ extra: 1 });
    assert.equal(parsed.success, false);
    // 单文档调用方零改参：无入参与仅带 doc 都合法。
    assert.ok(closeInputSchema.safeParse({}).success);
    assert.ok(closeInputSchema.safeParse({ doc: 'doc-1' }).success);
    assert.equal(closeInputSchema.safeParse({ doc: 1 }).success, false);
  });
});

describe('info runtime contract', () => {
  it('缓存目录统计：子目录递归求和', async () => {
    const { mkdirSync } = await import('node:fs');
    const dir = path.join(fixtureDir, 'cache-stat');
    mkdirSync(path.join(dir, 'sub'), { recursive: true });
    writeFileSync(path.join(dir, 'a.log'), 'x'.repeat(100));
    writeFileSync(path.join(dir, 'sub', 'b.log'), 'y'.repeat(50));

    const usage = await cacheDirUsage(dir);
    assert.equal(usage.available, true);
    assert.equal(usage.path, dir);
    assert.equal(usage.bytes, 150);
  });

  it('缓存目录不可访问时降级为 available:false', async () => {
    const usage = await cacheDirUsage(path.join(fixtureDir, 'does-not-exist'));
    assert.equal(usage.available, false);
    assert.equal(usage.bytes, null);
    assert.equal(usage.path, path.join(fixtureDir, 'does-not-exist'));
  });

  it('引擎运行时信息不触发引擎加载', async () => {
    const engine = new FakeEngine();
    installLoadHandlers(engine);
    const real = new (await import('../src/logcore/engine.js')).LogcoreEngine();
    try {
      const info = await real.runtimeInfo();
      assert.equal(info.loaded, false);
      // 发现链命中与否取决于环境：命中则 available:true + 路径在位，未命中则降级。
      if (info.available) {
        assert.notEqual(info.dllPath, null);
        assert.equal(info.abiVersion, null, 'unloaded engine must not report abi info');
      } else {
        assert.equal(info.dllPath, null);
      }
      // 关键断言：自述调用后引擎仍未加载（availability 不离开 idle）。
      const availability = (real as unknown as { availability: string }).availability;
      assert.equal(availability, 'idle');
    } finally {
      await real.dispose();
    }
  });

  it('引擎库解析失败时自述如实降级', () => {
    // 纯壳层（无数据工具）的引擎自述形态：不解析、不加载、字段全部降级。
    // 环境无关的解析失败注入不可行（env 是进程级），此处固化降级形状契约。
    assert.deepEqual(UNAVAILABLE_ENGINE_INFO, {
      available: false,
      abiVersion: null,
      engineVersion: null,
      dllPath: null,
      loaded: false,
    });
  });

  it('info 出参模式接受完整自述形状', () => {
    const payload = buildInfoOutput({
      serverVersion: '',
      protocolVersion: '2025-06-18',
      capabilities: {},
      engine: { available: true, abiVersion: 3, engineVersion: '0.1.0', dllPath: 'x.dll', loaded: true },
      cache: { path: '/cache', bytes: 1024, available: true },
    });
    assert.ok(infoOutputSchema.safeParse(payload).success);
    const degraded = buildInfoOutput({
      serverVersion: '',
      protocolVersion: '2025-06-18',
      capabilities: {},
      engine: UNAVAILABLE_ENGINE_INFO,
      cache: { path: '', bytes: null, available: false },
    });
    assert.ok(infoOutputSchema.safeParse(degraded).success);
  });
});

describe('truncation declaration', () => {
  it('rows 出参模式显式声明 truncated 与 originalLength', () => {
    const json = z.toJSONSchema(rowsOutputSchema) as {
      properties?: { rows?: { items?: { properties?: Record<string, unknown> } } };
    };
    const rowProps = json['properties']?.['rows']?.['items']?.['properties'] ?? {};
    assert.ok('truncated' in rowProps, 'rows row schema must declare truncated');
    assert.ok('originalLength' in rowProps, 'rows row schema must declare originalLength');
  });

  it('context 出参模式的行级模式继承截断声明', () => {
    const json = z.toJSONSchema(contextOutputSchema) as {
      properties?: { rows?: { items?: { properties?: Record<string, unknown> } } };
    };
    const rowProps = json['properties']?.['rows']?.['items']?.['properties'] ?? {};
    assert.ok('truncated' in rowProps, 'context row schema must declare truncated');
    assert.ok('originalLength' in rowProps, 'context row schema must declare originalLength');
  });

  it('truncateRow 运行时与声明一致：截断行携带两字段、未截断行无标记', () => {
    const longRow = { line: 1, level: 3, text: 'x'.repeat(5000), marked: false };
    const truncated = truncateRow(longRow) as Record<string, unknown>;
    assert.equal(truncated['truncated'], true);
    assert.equal(truncated['originalLength'], 5000);
    assert.ok(rowSchema.safeParse(truncated).success, 'truncated row must pass declared row schema');

    const shortRow = { line: 2, level: 3, text: 'short', marked: false };
    const untouched = truncateRow(shortRow) as Record<string, unknown>;
    assert.ok(!('truncated' in untouched), 'untruncated row must not carry truncated');
    assert.ok(!('originalLength' in untouched), 'untruncated row must not carry originalLength');
  });
});

describe('description surface', () => {
  it('close 描述关键句在位（幂等、排队、导出不受扰、标记落盘 best-effort、不卸载引擎）', () => {
    assert.ok(closeToolDescription.includes('"closed": false'), 'idempotent no-doc semantics');
    assert.ok(closeToolDescription.includes('not cancelled'), 'queued close does not cancel the open');
    assert.ok(closeToolDescription.includes('Pending export jobs are not interrupted'), 'export jobs survive close');
    assert.ok(closeToolDescription.includes('best-effort'), 'mark flush disclosure');
    assert.ok(closeToolDescription.includes('does not shut down the server or unload the engine'), 'server stays alive');
  });

  it('close 描述披露多文档口径（按标识关闭、活跃文档、失效标识错误码、活跃切换）', () => {
    assert.match(closeToolDescription, /optional "doc"/, 'doc parameter advertised');
    assert.match(closeToolDescription, /active document/, 'active document default');
    assert.match(closeToolDescription, /other resident documents stay resident/, 'other documents survive');
    assert.match(closeToolDescription, /TOOL_DOC_NOT_FOUND/, 'failure code disclosed');
    assert.match(closeToolDescription, /most recently opened of the remaining documents/, 'active switch');
    assert.doesNotMatch(closeToolDescription, /currently open log document/, '旧单文档表述已退役');
  });

  it('info 描述关键句在位（引擎运行时与缓存占用、不加载引擎）', () => {
    assert.ok(infoToolDescription.includes('engine runtime info'), 'engine section advertised');
    assert.ok(infoToolDescription.includes('cache directory usage'), 'cache section advertised');
    assert.ok(infoToolDescription.includes('does not load the engine'), 'no-load guarantee');
  });
});
