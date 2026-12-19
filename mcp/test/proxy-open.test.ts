/**
 * MCP 打开链路适配（change next-file-proxy / spec mcp/log-access）：
 * 预 stat 按模式分流、代理文档重复打开重新拉取、查询不因本地 stat 失败。
 */
import assert from 'node:assert/strict';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';

import { ToolErrorCode } from '../src/contract.js';
import { DocumentManager, type OpenContext } from '../src/docs/manager.js';
import type { LogcoreEngine } from '../src/logcore/engine.js';
import {
  OFF_FILE_PROXY,
  type FileProxySettings,
} from '../src/logcore/file-proxy.js';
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
}

const PROXY_SETTINGS: FileProxySettings = {
  mode: 'on',
  pipeName: 'logcat-fileproxy',
  launchFile: '',
  launchArgs: [],
  launchTimeoutMs: 3000,
};

let dir: string;
before(() => {
  dir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-proxy-open-'));
});
after(() => {
  rmSync(dir, { recursive: true, force: true });
});

function makeManager(
  engine: FakeEngine,
  proxy: FileProxySettings = OFF_FILE_PROXY,
  descriptor: Record<string, unknown> = { channel: 'FileProxy', encoding: 'Utf8' },
): DocumentManager {
  let slot = 0;
  engine.on('plan', () => ({ slot: ++slot, planJson: {} }));
  engine.on('commit', () => null);
  engine.on('pollEvents', () => []);
  engine.on('rowCount', () => 3);
  engine.on('markCount', () => 0);
  engine.on('getDescriptor', () => descriptor);
  engine.on('clearMarks', () => null);
  engine.on('closeAndFree', () => null);
  return new DocumentManager(
    engine as unknown as LogcoreEngine,
    path.join(dir, 'tmp'),
    path.join(dir, 'cache'),
    {},
    () => proxy,
  );
}

function planRequest(engine: FakeEngine): Record<string, unknown> {
  const call = engine.calls.find((item) => item.op === 'plan');
  assert.ok(call, 'plan 应被调用');
  return JSON.parse(String(call.args['requestJson'])) as Record<string, unknown>;
}

describe('proxy-aware open', () => {
  it('on mode skips pre-stat and passes mode/proxy to engine', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine, PROXY_SETTINGS);
    const missing = path.join(dir, 'missing', 'a.log');

    const meta = await manager.open(missing);

    assert.equal(meta.rowCount, 3);
    const request = planRequest(engine);
    assert.equal(request['mode'], 'On');
    const proxy = request['proxy'] as Record<string, unknown>;
    assert.equal(proxy['pipeName'], 'logcat-fileproxy');
    assert.equal(proxy['launchFile'], '');
  });

  it('auto mode continues to engine when stat fails', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine, { ...PROXY_SETTINGS, mode: 'auto' });
    const missing = path.join(dir, 'missing', 'b.log');

    await manager.open(missing);

    const request = planRequest(engine);
    assert.equal(request['mode'], 'Auto');
  });

  it('off mode keeps fast-fail for unreadable files', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine, OFF_FILE_PROXY);
    const missing = path.join(dir, 'missing', 'c.log');

    await assert.rejects(
      () => manager.open(missing),
      (error: unknown) =>
        error instanceof ToolError
        && (error.code === ToolErrorCode.FileNotFound
          || error.code === ToolErrorCode.FileUnreadable),
    );
    assert.equal(engine.calls.some((call) => call.op === 'plan'), false);
  });

  it('reopening a proxy document re-pulls (no local identity reuse)', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine, PROXY_SETTINGS);
    const missing = path.join(dir, 'missing', 'd.log');

    await manager.open(missing);
    await manager.open(missing);

    assert.equal(engine.calls.filter((call) => call.op === 'plan').length, 2);
    const request = planRequest(engine);
    assert.equal(request['mode'], 'On');
  });

  it('queries reuse proxy document without local stat', async () => {
    const engine = new FakeEngine();
    const manager = makeManager(engine, PROXY_SETTINGS);
    const missing = path.join(dir, 'missing', 'e.log');
    await manager.open(missing);

    // 本地路径不存在；代理文档的 ensureFresh 不得 stat，否则会 FileUnreadable。
    const result = await manager.marksWrite('clearMarks', {}, undefined, {} as OpenContext);
    assert.equal(result.markedCount, 0);
  });

  it('direct document still uses stat for freshness', async () => {
    const engine = new FakeEngine();
    const file = path.join(dir, 'direct.log');
    writeFileSync(file, '10-08 00:00:00.000 1 2 D Tag: hello\n', 'utf8');
    const manager = makeManager(engine, OFF_FILE_PROXY, { channel: 'Local', encoding: 'Utf8' });
    await manager.open(file);
    rmSync(file, { force: true });

    await assert.rejects(
      () => manager.marksWrite('clearMarks', {}, undefined, {} as OpenContext),
      (error: unknown) =>
        error instanceof ToolError
        && (error.code === ToolErrorCode.FileNotFound
          || error.code === ToolErrorCode.FileUnreadable),
    );
  });
});
