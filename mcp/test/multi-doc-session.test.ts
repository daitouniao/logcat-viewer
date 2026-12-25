/**
 * 多文档会话（change `mcp-multi-doc-session`）的契约测试，不依赖真实 dll。
 *
 * 以 FakeEngine 为每份文档分配独立 slot、按源文件内容生成行快照，覆盖：
 * - 驻留模型：两档并存、活跃文档（最近一次成功打开）、显式引用不改活跃、
 *   未知/已淘汰标识返回 TOOL_DOC_NOT_FOUND；
 * - 容量：超限淘汰最久未被使用者（不淘汰刚加入者、只释放被淘汰档句柄）、
 *   打开失败不淘汰任何档、淘汰不打断进行中的导出作业；
 * - 新鲜度：重建只作用于目标档（保留标识与打开序、不改活跃、其余档不动）；
 * - `list` 全景（最近打开在前 + 活跃标记唯一）与 `close` 的标识口径；
 * - 八个带 `doc` 的工具在「两档并存」下各取各的文档。
 */
import assert from 'node:assert/strict';
import { appendFileSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';

import { ToolErrorCode } from '../src/contract.js';
import { ToolError } from '../src/tool-error.js';
import { DocumentManager } from '../src/docs/manager.js';
import { OFF_FILE_PROXY } from '../src/logcore/file-proxy.js';
import type { LogcoreEngine } from '../src/logcore/engine.js';
import { createCloseTool } from '../src/tools/close.js';
import { createContextTool } from '../src/tools/context.js';
import { createCrashesTool } from '../src/tools/crashes.js';
import { createExportTool } from '../src/tools/export.js';
import { createListTool } from '../src/tools/list.js';
import { createMarksTool } from '../src/tools/marks.js';
import { createRowsTool } from '../src/tools/rows.js';
import { createSearchTool } from '../src/tools/search.js';
import { createSummarizeTool } from '../src/tools/summarize.js';

// ── FakeEngine：每档一个 slot，行内容取自源文件（重建即重新读取） ──

interface EngineRow {
  engineRow: number;
  level: number;
  pid: number;
  tid: number;
  tag: string;
  text: string;
}

class FakeEngine {
  calls: Array<{ op: string; args: Record<string, unknown> }> = [];
  /** 路径 → 最近一次 plan 分配的 slot（断言「取到哪一档」）。 */
  readonly slotOfPath = new Map<string, number>();
  /** 导出首个终态轮询的延迟：给「作业进行中触发淘汰」留窗口。 */
  exportPollDelayMs = 0;
  private readonly rowsBySlot = new Map<number, EngineRow[]>();
  private readonly markedBySlot = new Map<number, Set<number>>();
  private readonly queries = new Map<number, { slot: number; filter: Record<string, unknown> }>();
  private readonly jobs = new Map<number, { querySlot: number; rowCount: number }>();
  private nextSlot = 1;
  private nextQuerySlot = 101;
  private nextJobSlot = 501;

  /** 维护入口：本组用例不关心维护，按「不支持」跳过。 */
  async startupMaintain(): Promise<null> {
    return null;
  }

  /** 收尾入口（manager.dispose 会调用）。 */
  async dispose(): Promise<void> {
    return undefined;
  }

  async call<T>(op: string, args: Record<string, unknown> = {}): Promise<T> {
    this.calls.push({ op, args });
    if (op === 'exportPollEvents') return (await this.pollExport(args)) as T;
    return this.handle(op, args) as T;
  }

  private async pollExport(args: Record<string, unknown>): Promise<unknown> {
    const job = this.jobs.get(Number(args['jobSlot']));
    if (job === undefined) throw new Error('FakeEngine: unknown export job');
    if (this.exportPollDelayMs > 0) {
      await new Promise((resolve) => setTimeout(resolve, this.exportPollDelayMs));
    }
    return [{ type: 'done', rows: job.rowCount, bytes: job.rowCount * 2 }];
  }

  private slotOf(args: Record<string, unknown>): number {
    return Number(args['slot']);
  }

  private rowsOf(slot: number): EngineRow[] {
    const rows = this.rowsBySlot.get(slot);
    if (rows === undefined) throw new Error(`FakeEngine: unknown slot ${slot}`);
    return rows;
  }

  /** 过滤条件求值（只覆盖本组用例用到的 msg / markedOnly）。 */
  private matches(slot: number, filter: Record<string, unknown>): EngineRow[] {
    const rows = this.rowsOf(slot);
    const marked = this.markedBySlot.get(slot) ?? new Set<number>();
    const msg = filter['msg'] as { values?: unknown[]; case?: boolean } | undefined;
    const needles = (msg?.values ?? []).map((value) => String(value));
    return rows.filter((row) => {
      if (filter['markedOnly'] === true && !marked.has(row.engineRow)) return false;
      if (needles.length === 0) return true;
      const text = msg?.case === true ? row.text : row.text.toLowerCase();
      return needles.some((needle) =>
        text.includes(msg?.case === true ? needle : needle.toLowerCase()),
      );
    });
  }

  private handle(op: string, args: Record<string, unknown>): unknown {
    switch (op) {
      case 'plan': {
        const request = JSON.parse(String(args['requestJson'])) as { path?: string };
        const file = String(request.path ?? '');
        const rows = readLines(file);
        const slot = this.nextSlot++;
        this.rowsBySlot.set(slot, rows);
        this.markedBySlot.set(slot, new Set());
        this.slotOfPath.set(file, slot);
        return { slot, planJson: {} };
      }
      case 'commit':
        return null;
      case 'pollEvents':
        return [];
      case 'rowCount':
        return this.rowsOf(this.slotOf(args)).length;
      case 'getDescriptor':
        return { encoding: 'Utf8', format: 'Logcat', identity: { headHash: 'hh', tailHash: 'tt' } };
      case 'contextWindowCapability':
        // 走分批取窗路径（本轮用例只关心「取到哪一档」，不关心引擎原语）。
        return 'unsupported';
      case 'markCount':
        return (this.markedBySlot.get(this.slotOf(args)) ?? new Set<number>()).size;
      case 'closeAndFree':
        return null;
      case 'page': {
        const rows = this.rowsOf(this.slotOf(args));
        const start = Number(args['start'] ?? 0);
        const count = Number(args['count'] ?? rows.length);
        return rows.slice(start, start + count);
      }
      case 'openQuery': {
        const querySlot = this.nextQuerySlot++;
        this.queries.set(querySlot, {
          slot: this.slotOf(args),
          filter: JSON.parse(String(args['filterJson'] ?? '{}')) as Record<string, unknown>,
        });
        return querySlot;
      }
      case 'queryRowCount': {
        const query = this.queries.get(Number(args['querySlot']));
        if (query === undefined) throw new Error('FakeEngine: unknown query');
        return this.matches(query.slot, query.filter).length;
      }
      case 'queryPage': {
        const query = this.queries.get(Number(args['querySlot']));
        if (query === undefined) throw new Error('FakeEngine: unknown query');
        const hits = this.matches(query.slot, query.filter);
        const start = Number(args['start'] ?? 0);
        const count = Number(args['count'] ?? hits.length);
        return hits.filter((row) => row.engineRow >= start).slice(0, count);
      }
      case 'queryResolve': {
        const query = this.queries.get(Number(args['querySlot']));
        if (query === undefined) throw new Error('FakeEngine: unknown query');
        const hits = this.matches(query.slot, query.filter);
        const anchor = Number(args['anchor'] ?? 0);
        const found = hits.find((row) => row.engineRow >= anchor) ?? hits[hits.length - 1];
        return found === undefined ? null : found.engineRow;
      }
      case 'queryAggregate': {
        const querySlot = Number(args['querySlot']);
        const query = this.queries.get(querySlot);
        if (query === undefined) throw new Error('FakeEngine: unknown query');
        return {
          items: [{ value: `slot-${query.slot}`, count: this.matches(query.slot, query.filter).length }],
          totalDistinct: 1,
          truncated: false,
        };
      }
      case 'queryCrashes': {
        const query = this.queries.get(Number(args['querySlot']));
        if (query === undefined) throw new Error('FakeEngine: unknown query');
        return {
          items: [
            { row: 0, kind: 0, packageName: `pkg-slot-${query.slot}` },
          ],
          total: 1,
          truncated: false,
        };
      }
      case 'mark': {
        const slot = this.slotOf(args);
        this.markedBySlot.get(slot)?.add(Number(args['row']));
        return null;
      }
      case 'unmark': {
        const slot = this.slotOf(args);
        this.markedBySlot.get(slot)?.delete(Number(args['row']));
        return null;
      }
      case 'clearMarks':
        this.markedBySlot.get(this.slotOf(args))?.clear();
        return null;
      case 'markBits': {
        const slot = this.slotOf(args);
        const marked = this.markedBySlot.get(slot) ?? new Set<number>();
        const start = Number(args['start'] ?? 0);
        const count = Number(args['count'] ?? 0);
        return Uint8Array.from({ length: count }, (_, offset) =>
          marked.has(start + offset) ? 1 : 0,
        );
      }
      case 'queryExport': {
        const querySlot = Number(args['querySlot']);
        const query = this.queries.get(querySlot);
        if (query === undefined) throw new Error('FakeEngine: unknown query');
        const jobSlot = this.nextJobSlot++;
        this.jobs.set(jobSlot, {
          querySlot,
          rowCount: this.matches(query.slot, query.filter).length,
        });
        return jobSlot;
      }
      case 'freeQuery':
      case 'exportFree':
      case 'exportCancel':
        return null;
      default:
        throw new ToolError(ToolErrorCode.Failed, `FakeEngine: no handler for ${op}`);
    }
  }
}

/** 源文件 → 引擎行快照（空行不计行）。 */
function readLines(file: string): EngineRow[] {
  const text = readFileSync(file, 'utf8');
  return text
    .split('\n')
    .filter((line) => line !== '')
    .map((line, index) => ({
      engineRow: index,
      level: 3,
      pid: 100,
      tid: 200,
      tag: 'FakeTag',
      text: line,
    }));
}

// ── 夹具 ──

let fixtureDir: string;

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-multi-doc-'));
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

/** 写一份夹具日志并返回绝对路径（文件名唯一，避免用例间串扰）。 */
function writeDoc(name: string, lines: string[]): string {
  const file = path.join(fixtureDir, name);
  writeFileSync(file, `${lines.join('\n')}\n`, 'utf8');
  return file;
}

function makeManager(engine: FakeEngine, maxResidentDocs = 4): DocumentManager {
  return new DocumentManager(
    engine as unknown as LogcoreEngine,
    path.join(fixtureDir, 'tmp'),
    path.join(fixtureDir, 'cache'),
    {},
    () => OFF_FILE_PROXY,
    maxResidentDocs,
  );
}

const ctx = { signal: new AbortController().signal };

/** 轮询等待谓词成立（避免依赖固定 sleep 时长）。 */
async function waitFor(predicate: () => boolean, timeoutMs = 2000): Promise<void> {
  const started = Date.now();
  while (!predicate()) {
    if (Date.now() - started > timeoutMs) throw new Error('waitFor timed out');
    await new Promise((resolve) => setTimeout(resolve, 5));
  }
}

function assertDocNotFound(promise: Promise<unknown>): Promise<void> {
  return assert.rejects(
    () => promise,
    (error: unknown) => error instanceof ToolError && error.code === ToolErrorCode.DocNotFound,
  );
}

// ── 驻留模型 ──

describe('多文档驻留模型', () => {
  it('两档并存：list 返回两项、最近打开在前、恰一条活跃', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('pair-a.log', ['a-line-1', 'a-line-2']);
    const bPath = writeDoc('pair-b.log', ['b-line-1', 'b-line-2', 'b-line-3']);

    const a = await manager.open(aPath);
    const b = await manager.open(bPath);

    const docs = manager.list();
    assert.deepEqual(docs.map((doc) => doc.path), [bPath, aPath], '最近打开在前');
    assert.deepEqual(docs.map((doc) => doc.active), [true, false], '活跃标记唯一且落在最近打开者');
    assert.deepEqual(docs.map((doc) => doc.rowCount), [3, 2]);
    assert.notEqual(a.docId, b.docId, '两档标识不同');
  });

  it('缺省标识作用于活跃文档；显式引用只推进使用序、不改活跃', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('active-a.log', ['a-line-1']);
    const bPath = writeDoc('active-b.log', ['b-line-1']);

    const a = await manager.open(aPath);
    await manager.open(bPath);

    const implicit = await manager.rows({ start: 0, count: 5 });
    assert.match(String(implicit.rows[0]?.['text']), /b-line-1/, '缺省作用于最近打开的 B');

    const explicit = await manager.rows({ start: 0, count: 5 }, a.docId);
    assert.match(String(explicit.rows[0]?.['text']), /a-line-1/, '显式标识取到 A 的行');

    const again = await manager.rows({ start: 0, count: 5 });
    assert.match(String(again.rows[0]?.['text']), /b-line-1/, '显式引用 A 后缺省仍作用于 B');
    assert.equal(manager.list().find((doc) => doc.docId === a.docId)?.active, false);
  });

  it('未知标识返回 TOOL_DOC_NOT_FOUND（不改动驻留集合）', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('unknown-a.log', ['a-line-1']);
    const a = await manager.open(aPath);

    await assertDocNotFound(manager.rows({ start: 0, count: 1 }, 'doc-999'));
    assert.deepEqual(manager.list().map((doc) => doc.docId), [a.docId]);
  });

  it('打开失败保留全部驻留文档且不改活跃', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine, 2);
    const aPath = writeDoc('fail-a.log', ['a-line-1']);
    const bPath = writeDoc('fail-b.log', ['b-line-1']);
    await manager.open(aPath);
    const b = await manager.open(bPath);

    await assert.rejects(
      () => manager.open(path.join(fixtureDir, 'does-not-exist.log')),
      (error: unknown) =>
        error instanceof ToolError && error.code === ToolErrorCode.FileNotFound,
    );

    const docs = manager.list();
    assert.deepEqual(docs.map((doc) => doc.path), [bPath, aPath], '失败的打开不淘汰任何档');
    assert.equal(docs[0]?.active, true);
    assert.equal(docs[0]?.docId, b.docId, '活跃文档不变');
    assert.equal(engine.calls.filter((entry) => entry.op === 'closeAndFree').length, 0);
  });

  it('超限淘汰最久未被使用：刚加入者保留、其余按使用序淘汰并释放句柄', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine, 2);
    const aPath = writeDoc('lru-a.log', ['a-line-1']);
    const bPath = writeDoc('lru-b.log', ['b-line-1']);
    const cPath = writeDoc('lru-c.log', ['c-line-1']);

    const a = await manager.open(aPath);
    const b = await manager.open(bPath);
    const slotA = engine.slotOfPath.get(aPath);
    const slotB = engine.slotOfPath.get(bPath);

    // 以 A 的标识引用一次 → B 变成最久未被使用者。
    await manager.rows({ start: 0, count: 1 }, a.docId);
    const c = await manager.open(cPath);

    const docs = manager.list();
    assert.deepEqual(docs.map((doc) => doc.docId), [c.docId, a.docId], 'B 被淘汰');
    assert.notEqual(b.docId, c.docId);
    assert.deepEqual(
      engine.calls.filter((entry) => entry.op === 'closeAndFree').map((entry) => entry.args['slot']),
      [slotB],
      '只释放被淘汰档的句柄（刚加入者不淘汰）',
    );
    await assertDocNotFound(manager.rows({ start: 0, count: 1 }, b.docId));
    // 其余两档仍可用。
    assert.equal((await manager.rows({ start: 0, count: 1 }, a.docId)).returned, 1);
    assert.equal((await manager.rows({ start: 0, count: 1 })).returned, 1);
    assert.notEqual(slotA, slotB);
  });

  it('源文件变化只重建目标档：保留标识、不改活跃、其余档不动', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('fresh-a.log', ['a-line-1']);
    const bPath = writeDoc('fresh-b.log', ['b-line-1', 'b-line-2']);
    const a = await manager.open(aPath);
    const b = await manager.open(bPath);
    const slotBBefore = engine.slotOfPath.get(bPath);

    appendFileSync(aPath, 'a-line-2 appended\n', 'utf8');
    const page = await manager.rows({ start: -1, count: 5 }, a.docId);
    assert.equal(page.returned, 1);
    assert.match(String(page.rows[0]?.['text']), /appended/, '重建后读到新内容');

    const docs = manager.list();
    assert.deepEqual(docs.map((doc) => doc.docId), [b.docId, a.docId], '重建保留标识与打开序');
    assert.equal(docs[1]?.rowCount, 2, 'A 的行数反映新内容');
    assert.equal(docs[0]?.active, true, '重建不改活跃文档');
    assert.equal(engine.slotOfPath.get(bPath), slotBBefore, 'B 未被重建');
    assert.equal((await manager.rows({ start: 0, count: 5 }, b.docId)).returned, 2);
  });

  it('会话收尾关闭全部驻留文档', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    await manager.open(writeDoc('dispose-a.log', ['a-line-1']));
    await manager.open(writeDoc('dispose-b.log', ['b-line-1']));

    await manager.dispose();

    const closed = engine.calls.filter((entry) => entry.op === 'closeAndFree');
    assert.deepEqual(closed.map((entry) => entry.args['slot']), [1, 2], '两档句柄都被释放');
    assert.deepEqual(manager.list(), []);
  });
});

// ── 淘汰与导出作业 ──

describe('淘汰与在途导出作业', () => {
  it('淘汰不打断进行中的导出作业：作业照常推进至完成', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine, 1);
    const aPath = writeDoc('export-a.log', ['a-line-1', 'a-line-2', 'a-line-3']);
    const bPath = writeDoc('export-b.log', ['b-line-1']);
    await manager.open(aPath);
    engine.exportPollDelayMs = 40;

    const exportPromise = manager.export({
      path: path.join(fixtureDir, 'export-out.txt'),
      overwrite: true,
    });
    // 等导出作业受理并进入轮询窗口，再打开新档触发淘汰。
    await waitFor(() => engine.calls.some((entry) => entry.op === 'exportPollEvents'));
    const b = await manager.open(bPath);

    const result = await exportPromise;
    assert.equal(result.rows, 3, '导出作业按受理时的结果集完成');
    assert.deepEqual(manager.list().map((doc) => doc.docId), [b.docId], 'A 已被淘汰');
    assert.ok(engine.calls.some((entry) => entry.op === 'exportFree'), '作业句柄照常释放');
  });
});

// ── list 工具全景 ──

describe('list 工具全景', () => {
  it('无路径返回全部驻留文档；带路径打开后同样返回全景且活跃唯一', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const tool = createListTool(manager);
    const aPath = writeDoc('list-a.log', ['a-line-1']);
    const bPath = writeDoc('list-b.log', ['b-line-1']);

    assert.deepEqual((await tool.handle({}, ctx)).docs, [], '无驻留文档时为空数组');

    const first = await tool.handle({ path: aPath }, ctx);
    assert.deepEqual(first.docs.map((doc) => doc.path), [aPath]);
    assert.equal(first.docs[0]?.active, true);

    const second = await tool.handle({ path: bPath }, ctx);
    assert.deepEqual(second.docs.map((doc) => doc.path), [bPath, aPath], '最近打开在前');
    assert.deepEqual(second.docs.map((doc) => doc.active), [true, false]);
    assert.equal(second.docs.filter((doc) => doc.active).length, 1, '活跃标记恰一条为真');

    const panorama = await tool.handle({}, ctx);
    assert.deepEqual(panorama.docs.map((doc) => doc.docId), second.docs.map((doc) => doc.docId));
  });

  it('复用同路径打开：活跃切回该档且排到最前', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const tool = createListTool(manager);
    const aPath = writeDoc('reuse-a.log', ['a-line-1']);
    const bPath = writeDoc('reuse-b.log', ['b-line-1']);
    const a = (await tool.handle({ path: aPath }, ctx)).docs[0]!;
    await tool.handle({ path: bPath }, ctx);

    const reopened = await tool.handle({ path: aPath }, ctx);
    assert.deepEqual(reopened.docs.map((doc) => doc.docId), [a.docId, reopened.docs[1]?.docId]);
    assert.equal(reopened.docs[0]?.active, true, '复用打开算打开成功，活跃回到 A 且排到最前');
    assert.equal(reopened.docs[1]?.active, false);
  });
});

// ── 八个带 doc 的工具各取各的文档 ──

describe('文档访问工具按标识取档', () => {
  it('search：携带 B 的标识命中 B 的内容，缺省取活跃档', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('search-a.log', ['NEEDLE a', 'NEEDLE a2', 'other']);
    const bPath = writeDoc('search-b.log', ['NEEDLE b']);
    const tool = createSearchTool(manager);
    const a = await manager.open(aPath);
    await manager.open(bPath);

    const onA = await tool.handle({ doc: a.docId, query: { msg: { values: ['NEEDLE'] } } }, ctx);
    assert.equal(onA.count, 2, 'A 内两条命中');
    const implicit = await tool.handle({ query: { msg: { values: ['NEEDLE'] } } }, ctx);
    assert.equal(implicit.count, 1, '缺省作用于活跃文档 B');

    await assertDocNotFound(
      tool.handle({ doc: 'doc-999', query: { msg: { values: ['NEEDLE'] } } }, ctx),
    );
  });

  it('rows：携带 A 的标识取 A 的行', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('rows-a.log', ['a-line-1', 'a-line-2']);
    const bPath = writeDoc('rows-b.log', ['b-line-1']);
    const tool = createRowsTool(manager);
    const a = await manager.open(aPath);
    await manager.open(bPath);

    const onA = await tool.handle({ doc: a.docId, count: 10 }, ctx);
    assert.deepEqual(
      (onA.rows as Array<Record<string, unknown>>).map((row) => row['text']),
      ['a-line-1', 'a-line-2'],
    );
    const implicit = await tool.handle({ count: 10 }, ctx);
    assert.deepEqual(
      (implicit.rows as Array<Record<string, unknown>>).map((row) => row['text']),
      ['b-line-1'],
    );
  });

  it('context：携带 A 的标识取 A 的窗口', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('ctx-a.log', ['a1', 'a2', 'a3']);
    const bPath = writeDoc('ctx-b.log', ['b1', 'b2', 'b3', 'b4']);
    const tool = createContextTool(manager);
    const a = await manager.open(aPath);
    await manager.open(bPath);

    const onA = await tool.handle({ doc: a.docId, anchor: 1, before: 1, after: 1 }, ctx);
    assert.deepEqual(
      (onA.rows as Array<Record<string, unknown>>).map((row) => row['text']),
      ['a1', 'a2', 'a3'],
    );
    assert.equal(onA.windowEnd, 2, 'A 只有三行（末条对外行号 2，B 的行不参与）');
  });

  it('marks：按标识写入标记只影响该档的标记集', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('marks-a.log', ['a-line-1', 'a-line-2']);
    const bPath = writeDoc('marks-b.log', ['b-line-1']);
    const tool = createMarksTool(manager);
    const a = await manager.open(aPath);
    await manager.open(bPath);

    const marked = await tool.handle({ doc: a.docId, action: 'mark', row: 0 }, ctx);
    assert.equal(marked.markedCount, 1, 'A 的标记数为 1');
    const docs = manager.list();
    assert.equal(docs.find((doc) => doc.docId === a.docId)?.markedCount, 1);
    assert.equal(docs.find((doc) => doc.path === bPath)?.markedCount, 0, 'B 未被标记');

    await assertDocNotFound(tool.handle({ doc: 'doc-999', action: 'clear' }, ctx));
  });

  it('export：按标识导出该档的结果集', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('exp-a.log', ['NEEDLE a1', 'a2', 'NEEDLE a3']);
    const bPath = writeDoc('exp-b.log', ['b1']);
    const tool = createExportTool(manager);
    const a = await manager.open(aPath);
    await manager.open(bPath);

    const result = await tool.handle(
      {
        doc: a.docId,
        path: path.join(fixtureDir, 'exp-out.txt'),
        filter: { msg: { values: ['NEEDLE'] } },
      },
      ctx,
    );
    assert.equal(result.rows, 2, '导出 A 的两条命中');
    const queryCall = engine.calls.filter((entry) => entry.op === 'openQuery').pop();
    assert.equal(queryCall?.args['slot'], engine.slotOfPath.get(aPath), '查询句柄建立在 A 的 slot 上');
  });

  it('crashes：按标识取该档的崩溃清单', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('crash-a.log', ['a1']);
    const bPath = writeDoc('crash-b.log', ['b1']);
    const tool = createCrashesTool(manager);
    const a = await manager.open(aPath);
    await manager.open(bPath);

    const onA = await tool.handle({ doc: a.docId }, ctx);
    const slotA = engine.slotOfPath.get(aPath);
    assert.equal(
      (onA.crashes as Array<Record<string, unknown>>)[0]?.['pkg'],
      `pkg-slot-${slotA}`,
      '崩溃清单取自 A 的 slot',
    );
    assert.equal(onA.total, 1);
  });

  it('summarize：按标识聚合该档的分布', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const aPath = writeDoc('sum-a.log', ['a1', 'a2']);
    const bPath = writeDoc('sum-b.log', ['b1']);
    const tool = createSummarizeTool(manager);
    const a = await manager.open(aPath);
    await manager.open(bPath);

    const onA = await tool.handle({ doc: a.docId, groupBy: 'level' }, ctx);
    const slotA = engine.slotOfPath.get(aPath);
    assert.deepEqual(
      (onA.items as Array<Record<string, unknown>>).map((item) => item['value']),
      [`slot-${slotA}`],
      '聚合取自 A 的 slot',
    );
    assert.equal(onA.hitCount, 2);
  });
});

// ── close 工具按标识关闭 ──

describe('close 工具按标识关闭', () => {
  it('携带标识只关该档，其余保留并继续可用', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine);
    const tool = createCloseTool(manager);
    const aPath = writeDoc('close-a.log', ['a1']);
    const bPath = writeDoc('close-b.log', ['b1']);
    const a = await manager.open(aPath);
    const b = await manager.open(bPath);

    assert.deepEqual(await tool.handle({ doc: a.docId }), { closed: true });

    const docs = manager.list();
    assert.deepEqual(docs.map((doc) => doc.docId), [b.docId]);
    assert.equal(docs[0]?.active, true);
    await assertDocNotFound(manager.rows({ start: 0, count: 1 }, a.docId));
    assert.equal((await manager.rows({ start: 0, count: 1 })).returned, 1);
  });
});

