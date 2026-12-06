/**
 * list 工具显式编码覆盖的契约测试（design D5/D6）。
 *
 * 不依赖真实 dll：以 FakeEngine 覆写能力查询与 plan 入参，覆盖「透传编码到
 * plan 请求」与「引擎能力不满足时拒绝」两条契约。
 */
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';

import { ToolErrorCode } from '../src/contract.js';
import { DocumentManager } from '../src/docs/manager.js';
import type { LogcoreEngine } from '../src/logcore/engine.js';
import { createListTool } from '../src/tools/list.js';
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

  /** 维护入口：本组用例不关心维护，直接按「不支持」跳过。 */
  async startupMaintain(): Promise<null> {
    return null;
  }
}

let fixtureDir: string;
let fixturePath: string;

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-list-encoding-'));
  fixturePath = path.join(fixtureDir, 'fixture.log');
  writeFileSync(fixturePath, '10-08 00:00:00.000 1000 2000 D Tag: hello\n', 'utf8');
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

/** 构造 manager（FakeEngine 已装好装载面兜底）。 */
function makeManager(engine: FakeEngine, descriptors: Record<string, unknown> = {}): DocumentManager {
  engine.on('commit', () => null);
  engine.on('pollEvents', () => []);
  engine.on('rowCount', () => 1);
  engine.on('markCount', () => 0);
  engine.on('getDescriptor', () => ({ encoding: 'Gbk', ...descriptors }));
  engine.on('closeAndFree', () => null);
  return new DocumentManager(
    engine as unknown as LogcoreEngine,
    path.join(fixtureDir, 'tmp'),
    path.join(fixtureDir, 'cache'),
  );
}

describe('list explicit encoding contract', () => {
  it('open_with_explicit_encoding_passes_plan_option', async () => {
    const engine = new FakeEngine();
    let planOptions: Record<string, unknown> | undefined;
    engine.on('encodingOverrideCapability', () => 'supported');
    engine.on('plan', (args) => {
      const request = JSON.parse(String(args['requestJson'])) as Record<string, unknown>;
      planOptions = request['options'] as Record<string, unknown>;
      return { slot: 1, planJson: {} };
    });

    const manager = makeManager(engine);
    const meta = await manager.open(fixturePath, { encoding: 'Gbk' });

    assert.equal(meta.encoding, 'Gbk');
    assert.equal(planOptions?.['encoding'], 'Gbk', '显式编码须写入 plan 请求 options.encoding');
  });

  it('list_explicit_encoding_unsupported_engine_rejected', async () => {
    for (const capability of ['unsupported', 'unknown'] as const) {
      const engine = new FakeEngine();
      engine.on('encodingOverrideCapability', () => capability);
      const tool = createListTool(makeManager(engine));

      await assert.rejects(
        () =>
          tool.handle(
            { path: fixturePath, encoding: 'Gbk' },
            { signal: new AbortController().signal },
          ),
        (error: unknown) =>
          error instanceof ToolError && error.code === ToolErrorCode.EngineUnavailable,
        `能力 ${capability} 时显式编码须拒绝为 TOOL_ENGINE_UNAVAILABLE`,
      );
      assert.equal(
        engine.calls.some((call) => call.op === 'plan'),
        false,
        '能力不满足时不得静默退化为自动判定（不发起 plan）',
      );
    }
  });
});
