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

  it('utf16_explicit_encoding_passes_plan_option_and_reports_descriptor', async () => {
    for (const encoding of ['Utf16Le', 'Utf16Be'] as const) {
      const engine = new FakeEngine();
      let planOptions: Record<string, unknown> | undefined;
      engine.on('encodingOverrideCapability', () => 'supported');
      engine.on('plan', (args) => {
        const request = JSON.parse(String(args['requestJson'])) as Record<string, unknown>;
        planOptions = request['options'] as Record<string, unknown>;
        return { slot: 1, planJson: {} };
      });

      const manager = makeManager(engine, { encoding });
      const meta = await manager.open(fixturePath, { encoding });

      assert.equal(
        planOptions?.['encoding'],
        encoding,
        'UTF-16 显式编码须原样写入 plan 请求 options.encoding',
      );
      assert.equal(meta.encoding, encoding, '元信息编码标识取引擎描述符返回值');
    }
  });

  it('utf16_explicit_encoding_unsupported_engine_rejected', async () => {
    for (const capability of ['unsupported', 'unknown'] as const) {
      const engine = new FakeEngine();
      engine.on('encodingOverrideCapability', () => capability);
      const tool = createListTool(makeManager(engine));

      await assert.rejects(
        () =>
          tool.handle(
            { path: fixturePath, encoding: 'Utf16Le' },
            { signal: new AbortController().signal },
          ),
        (error: unknown) =>
          error instanceof ToolError && error.code === ToolErrorCode.EngineUnavailable,
        `能力 ${capability} 时 UTF-16 显式编码须拒绝为 TOOL_ENGINE_UNAVAILABLE`,
      );
      assert.equal(
        engine.calls.some((call) => call.op === 'plan'),
        false,
        '能力不满足时不得静默退化为自动判定（不发起 plan）',
      );
    }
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

describe('list 源描述元信息（mcp-core-alignment design D4）', () => {
  const LOGCAT_COLUMNS = [
    { id: 'time', labelKey: 'ColTime', width: 130 },
    { id: 'level', labelKey: 'ColLevel', width: 40 },
    { id: 'pid', labelKey: 'ColPid', width: 60 },
    { id: 'tid', labelKey: 'ColTid', width: 60 },
    { id: 'tag', labelKey: 'ColTag', width: 100 },
    { id: 'message', labelKey: 'ColMessage', width: 420 },
  ];
  const DLT_COLUMNS = [
    { id: 'time', labelKey: 'ColTime', width: 130, defaultVisible: true },
    { id: 'timestamp', labelKey: 'ColTimestamp', width: 140, defaultVisible: true },
    { id: 'ecu', labelKey: 'ColEcu', width: 80, defaultVisible: true },
    { id: 'session', labelKey: 'ColSession', width: 60, defaultVisible: false },
    { id: 'mcnt', labelKey: 'ColMcnt', width: 50, defaultVisible: false },
    { id: 'noar', labelKey: 'ColNoar', width: 50, defaultVisible: false },
    { id: 'type', labelKey: 'ColType', width: 60, defaultVisible: true },
    { id: 'subtype', labelKey: 'ColSubtype', width: 60, defaultVisible: true },
    { id: 'apid', labelKey: 'ColApid', width: 70, defaultVisible: true },
    { id: 'ctid', labelKey: 'ColCtid', width: 70, defaultVisible: true },
    { id: 'level', labelKey: 'ColLevel', width: 40, defaultVisible: false },
    { id: 'message', labelKey: 'ColPayload', width: 600, defaultVisible: true },
  ];

  function makeMetaTool(engine: FakeEngine, descriptors: Record<string, unknown>) {
    return createListTool(makeManager(engine, descriptors));
  }

  it('logcat 文档元信息含六列、装载模式与源路径', async () => {
    const engine = new FakeEngine();
    engine.on('encodingOverrideCapability', () => 'supported');
    engine.on('plan', () => ({ slot: 1, planJson: {} }));
    const tool = makeMetaTool(engine, {
      format: 'Logcat',
      columns: LOGCAT_COLUMNS,
      loadMode: 'OneShot',
      sourcePath: fixturePath,
    });

    const output = await tool.handle(
      { path: fixturePath },
      { signal: new AbortController().signal },
    );
    const doc = output.docs[0]!;
    assert.equal(doc.format, 'Logcat');
    assert.deepEqual(
      doc.columns.map((column) => column.id),
      ['time', 'level', 'pid', 'tid', 'tag', 'message'],
      'logcat 六列按声明顺序输出',
    );
    assert.equal(doc.loadMode, 'OneShot');
    assert.equal(doc.sourcePath, fixturePath);
  });

  it('DLT 文档元信息含十二列（列池）', async () => {
    const engine = new FakeEngine();
    engine.on('encodingOverrideCapability', () => 'supported');
    engine.on('plan', () => ({ slot: 1, planJson: {} }));
    const tool = makeMetaTool(engine, {
      format: 'Dlt',
      columns: DLT_COLUMNS,
      loadMode: 'Progressive',
      sourcePath: fixturePath,
    });

    const output = await tool.handle(
      { path: fixturePath },
      { signal: new AbortController().signal },
    );
    const doc = output.docs[0]!;
    assert.equal(doc.format, 'Dlt');
    assert.equal(doc.columns.length, 12, 'DLT 列池十二列');
    assert.deepEqual(
      doc.columns.map((column) => column.id),
      ['time', 'timestamp', 'ecu', 'session', 'mcnt', 'noar', 'type', 'subtype', 'apid', 'ctid', 'level', 'message'],
    );
    assert.equal(doc.loadMode, 'Progressive');
  });

  it('描述符缺字段时回退空值且不失败', async () => {
    const engine = new FakeEngine();
    engine.on('encodingOverrideCapability', () => 'supported');
    engine.on('plan', () => ({ slot: 1, planJson: {} }));
    // makeManager 的 getDescriptor 兜底只给 encoding；其余字段全部缺失。
    const tool = makeMetaTool(engine, {});

    const output = await tool.handle(
      { path: fixturePath },
      { signal: new AbortController().signal },
    );
    const doc = output.docs[0]!;
    assert.equal(doc.format, '');
    assert.deepEqual(doc.columns, []);
    assert.equal(doc.loadMode, '');
    assert.equal(doc.sourcePath, null);
  });
});

describe('list 多档全景（mcp-multi-doc-session）', () => {
  it('两档并存：返回两项、最近打开在前、活跃唯一、标识稳定', async () => {
    const engine = new FakeEngine();
    // 每次 plan 递增分配 slot：两档不会落到同一引擎槽位。
    let nextSlot = 1;
    engine.on('plan', () => ({ slot: nextSlot++, planJson: {} }));
    const tool = createListTool(makeManager(engine));
    const secondPath = path.join(fixtureDir, 'second.log');
    writeFileSync(secondPath, '10-08 00:00:01.000 1000 2000 D Tag: second\n', 'utf8');
    const openCtx = { signal: new AbortController().signal };

    const first = await tool.handle({ path: fixturePath }, openCtx);
    const firstId = first.docs[0]!.docId;

    const second = await tool.handle({ path: secondPath }, openCtx);
    assert.deepEqual(second.docs.map((doc) => doc.path), [secondPath, fixturePath], '最近打开在前');
    assert.deepEqual(second.docs.map((doc) => doc.active), [true, false], '活跃标记唯一');
    assert.equal(second.docs[1]?.docId, firstId, '既有文档标识保持稳定');

    const panorama = await tool.handle({}, openCtx);
    assert.deepEqual(panorama.docs.map((doc) => doc.docId), second.docs.map((doc) => doc.docId));
  });
});
