/**
 * context 窗口的 DLT 时间戳字段（change `dlt-columns-redefine` design D3/D11）。
 *
 * 窗口行与分页读行共用同一行记录整形：两条取窗路径（原语与分批兜底）都应
 * 携带 `timestamp`，且字段形状一致、不含 pid/tid/tag。
 */
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';

import { ToolErrorCode } from '../src/contract.js';
import { DocumentManager } from '../src/docs/manager.js';
import type { LogcoreEngine } from '../src/logcore/engine.js';
import { contextRowSchema } from '../src/tools/rows.js';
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
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-context-dlt-ts-'));
  fixturePath = path.join(fixtureDir, 'fixture.dlt');
  writeFileSync(fixturePath, 'a\nb\nc\n', 'utf8');
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

function dltRow(line: number, tsSecs: number, tsMicros: number, timestamp: string | null) {
  return {
    engineRow: line - 1,
    level: 3,
    pid: -1,
    tid: -1,
    tag: null,
    ecu: 'MGUL',
    session: 100,
    mcnt: line,
    noar: 1,
    type: 'log',
    subtype: 'info',
    apid: 'MON',
    ctid: 'CPUS',
    tsSecs,
    tsMicros,
    timestamp,
    text: `2023-11-14 22:13:2${line}.000000 [MGUL] line ${line}`,
  };
}

const WINDOW_ROWS = [
  dltRow(1, 1_311_688_845, 1, '1311688845.000001'),
  dltRow(2, 1_311_688_846, 476_917, '1311688846.476917'),
  dltRow(3, 0, 0, null),
];

async function makeManager(engine: FakeEngine, rowCount = 3): Promise<DocumentManager> {
  // 每次 plan 递增分配 slot（多档并存的夹具前提）。
  let nextSlot = 1;
  engine.on('plan', () => ({ slot: nextSlot++, planJson: {} }));
  engine.on('commit', () => null);
  engine.on('pollEvents', () => []);
  engine.on('rowCount', () => rowCount);
  engine.on('getDescriptor', () => ({ encoding: 'Utf8', format: 'Dlt' }));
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

describe('context：DLT 行时间戳', () => {
  for (const [capability, op] of [
    ['supported', 'context'],
    ['unsupported', 'page'],
  ] as const) {
    it(`${op} 取窗路径携带 timestamp 且形状一致`, async () => {
      const engine = new FakeEngine();
      const manager = await makeManager(engine);
      engine.on('contextWindowCapability', () => capability);
      engine.on(op, () => WINDOW_ROWS);

      const result = await manager.window({ anchor: 2, before: 1, after: 1 });
      assert.deepEqual(
        result.rows.map((row) => row['timestamp']),
        ['1311688845.000001', '1311688846.476917', undefined],
        '有时间的行下发 秒.微秒；无时间的行缺省',
      );
      for (const row of result.rows) {
        contextRowSchema.parse(row);
        assert.ok(!('pid' in row) && !('tid' in row) && !('tag' in row));
        assert.ok(!('marked' in row));
      }
    });
  }
});
