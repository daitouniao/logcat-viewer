/**
 * list 元信息的列声明：列池 + 缺省可见（change `dlt-columns-redefine` design D1/D11）。
 *
 * `columns` 原样透传引擎描述符：每项含 id / labelKey / width / defaultVisible，
 * 文案键与缺省可见标记不得被服务端猜测或改写；字段缺失时按「缺省视为可见」。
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
  private readonly handlers = new Map<string, OpHandler>();

  on(op: string, handler: OpHandler): void {
    this.handlers.set(op, handler);
  }

  async call<T>(op: string, args: Record<string, unknown> = {}): Promise<T> {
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
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-descriptor-columns-'));
  fixturePath = path.join(fixtureDir, 'fixture.dlt');
  writeFileSync(fixturePath, 'a\n', 'utf8');
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

/** DLT 列池十二列（schema 声明顺序；缺省可见八列）。 */
const DLT_COLUMNS = [
  { id: 'time', labelKey: 'column.time', width: 130, defaultVisible: true },
  { id: 'timestamp', labelKey: 'column.timestamp', width: 140, defaultVisible: true },
  { id: 'ecu', labelKey: 'column.ecu', width: 80, defaultVisible: true },
  { id: 'session', labelKey: 'column.session', width: 60, defaultVisible: false },
  { id: 'mcnt', labelKey: 'column.mcnt', width: 50, defaultVisible: false },
  { id: 'noar', labelKey: 'column.noar', width: 50, defaultVisible: false },
  { id: 'type', labelKey: 'column.type', width: 60, defaultVisible: true },
  { id: 'subtype', labelKey: 'column.subtype', width: 60, defaultVisible: true },
  { id: 'apid', labelKey: 'column.apid', width: 70, defaultVisible: true },
  { id: 'ctid', labelKey: 'column.ctid', width: 70, defaultVisible: true },
  { id: 'level', labelKey: 'column.level', width: 40, defaultVisible: false },
  { id: 'message', labelKey: 'column.payload', width: 600, defaultVisible: true },
];

function makeTool(descriptor: Record<string, unknown>) {
  const engine = new FakeEngine();
  // 每次 plan 递增分配 slot（多档并存的夹具前提）。
  let nextSlot = 1;
  engine.on('plan', () => ({ slot: nextSlot++, planJson: {} }));
  engine.on('commit', () => null);
  engine.on('pollEvents', () => []);
  engine.on('rowCount', () => 1);
  engine.on('getDescriptor', () => ({ encoding: 'Utf8', ...descriptor }));
  engine.on('markCount', () => 0);
  engine.on('closeAndFree', () => null);
  const manager = new DocumentManager(
    engine as unknown as LogcoreEngine,
    path.join(fixtureDir, 'tmp'),
    path.join(fixtureDir, 'cache'),
  );
  return createListTool(manager);
}

describe('list 列声明：defaultVisible 与文案键', () => {
  it('DLT 列池十二列透传 defaultVisible，正文列取 column.payload', async () => {
    const tool = makeTool({ format: 'Dlt', columns: DLT_COLUMNS });
    const output = await tool.handle({ path: fixturePath }, { signal: new AbortController().signal });
    const doc = output.docs[0]!;

    assert.equal(doc.columns.length, 12, '列池十二列');
    assert.deepEqual(
      doc.columns.map((column) => column.id),
      ['time', 'timestamp', 'ecu', 'session', 'mcnt', 'noar', 'type', 'subtype', 'apid', 'ctid', 'level', 'message'],
    );
    assert.deepEqual(
      doc.columns.filter((column) => column.defaultVisible).map((column) => column.id),
      ['time', 'timestamp', 'ecu', 'type', 'subtype', 'apid', 'ctid', 'message'],
      '缺省可见八列',
    );
    assert.equal(
      doc.columns.find((column) => column.id === 'message')?.labelKey,
      'column.payload',
      'DLT 正文列文案键原样透传',
    );
    assert.equal(doc.columns.find((column) => column.id === 'timestamp')?.width, 140);
  });

  it('描述符缺 defaultVisible 时视为可见（不使 list 失败）', async () => {
    const tool = makeTool({
      format: 'Logcat',
      columns: [{ id: 'time', labelKey: 'column.time', width: 130 }],
    });
    const output = await tool.handle({ path: fixturePath }, { signal: new AbortController().signal });
    const doc = output.docs[0]!;
    assert.equal(doc.columns[0]?.defaultVisible, true);
    assert.equal(doc.columns[0]?.labelKey, 'column.time');
  });

  it('描述符缺 columns 时回退空数组', async () => {
    const tool = makeTool({ format: 'Dlt' });
    const output = await tool.handle({ path: fixturePath }, { signal: new AbortController().signal });
    assert.deepEqual(output.docs[0]?.columns, []);
  });
});
