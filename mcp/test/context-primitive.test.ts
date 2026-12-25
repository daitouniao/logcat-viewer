/**
 * context 窗口原语接入的契约测试（design D6）。
 *
 * 不依赖真实 dll：以 FakeEngine 覆写能力查询与原语/分页入参，覆盖能力可用时
 * 一次原语调用、能力不可用时分批兜底，以及两条路径结果一致。
 */
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';

import { ToolErrorCode } from '../src/contract.js';
import { DocumentManager } from '../src/docs/manager.js';
import type { LogcoreEngine } from '../src/logcore/engine.js';
import { ToolError } from '../src/tool-error.js';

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

  async startupMaintain(): Promise<null> {
    return null;
  }
}

let fixtureDir: string;
let fixturePath: string;

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-context-primitive-'));
  fixturePath = path.join(fixtureDir, 'fixture.log');
  writeFileSync(fixturePath, 'a\nb\nc\n', 'utf8');
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

function pageRow(line: number): Record<string, unknown> {
  return { engineRow: line - 1, level: 3, pid: 1, tid: 2, tag: 'T', text: `line ${line}` };
}

const WINDOW_ROWS = [pageRow(1), pageRow(2), pageRow(3)];

async function makeManager(engine: FakeEngine, rowCount = 4): Promise<DocumentManager> {
  // 每次 plan 递增分配 slot（多档并存的夹具前提）。
  let nextSlot = 1;
  engine.on('plan', () => ({ slot: nextSlot++, planJson: {} }));
  engine.on('commit', () => null);
  engine.on('pollEvents', () => []);
  engine.on('rowCount', () => rowCount);
  engine.on('getDescriptor', () => ({ encoding: 'Utf8' }));
  engine.on('markCount', () => 0);
  engine.on('closeAndFree', () => null);
  const manager = new DocumentManager(
    engine as unknown as LogcoreEngine,
    path.join(fixtureDir, 'tmp'),
    path.join(fixtureDir, 'cache'),
  );
  await manager.open(fixturePath);
  return manager;
}

describe('context window primitive gate', () => {
  it('context_uses_primitive_when_available', async () => {
    const engine = new FakeEngine();
    const manager = await makeManager(engine);
    engine.on('contextWindowCapability', () => 'supported');
    engine.on('context', (args) => {
      assert.equal(args['anchor'], 1, '0 基锚点 2 的窗口起点为文档行 1');
      assert.equal(args['before'], 0, '窗口起止已由服务端按对外行号区间算定');
      assert.equal(args['after'], 2, 'docStart=1、docEnd=4 → 窗口内 3 条记录');
      return WINDOW_ROWS;
    });

    const result = await manager.window({ anchor: 2, before: 1, after: 1 });
    assert.deepEqual(
      result.rows.map((row) => row['line']),
      [0, 1, 2],
      '行号为引擎 0 基原值（文档行号口径）',
    );
    assert.equal(result.windowStart, 1);
    assert.equal(result.windowEnd, 3);
    assert.equal(
      engine.calls.some((call) => call.op === 'page'),
      false,
      '能力可用时不得再分批取页',
    );
  });

  it('context_falls_back_to_paged_window_without_symbol', async () => {
    for (const capability of ['unsupported', 'unknown'] as const) {
      const engine = new FakeEngine();
      const manager = await makeManager(engine);
      engine.on('contextWindowCapability', () => capability);
      engine.on('page', () => WINDOW_ROWS);

      const result = await manager.window({ anchor: 2, before: 1, after: 1 });
      assert.deepEqual(
        result.rows.map((row) => row['line']),
        [0, 1, 2],
        `能力 ${capability} 时走分批兜底`,
      );
      assert.equal(
        engine.calls.some((call) => call.op === 'context'),
        false,
        '能力不满足时不得调用原语',
      );
      assert.equal(engine.calls.some((call) => call.op === 'page'), true);
    }
  });

  it('context_primitive_matches_paged_result', async () => {
    const primitiveEngine = new FakeEngine();
    const primitiveManager = await makeManager(primitiveEngine);
    primitiveEngine.on('contextWindowCapability', () => 'supported');
    primitiveEngine.on('context', () => WINDOW_ROWS);

    const pagedEngine = new FakeEngine();
    const pagedManager = await makeManager(pagedEngine);
    pagedEngine.on('contextWindowCapability', () => 'unsupported');
    pagedEngine.on('page', () => WINDOW_ROWS);

    const primitive = await primitiveManager.window({ anchor: 2, before: 1, after: 1 });
    const paged = await pagedManager.window({ anchor: 2, before: 1, after: 1 });
    assert.deepEqual(primitive.rows, paged.rows, '两条路径行记录一致');
    assert.equal(primitive.anchor, paged.anchor);
    assert.equal(primitive.windowStart, paged.windowStart);
    assert.equal(primitive.windowEnd, paged.windowEnd);
    assert.equal(primitive.returned, paged.returned);
  });
});
