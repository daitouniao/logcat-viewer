/**
 * 跨列联合过滤端到端（change `mcp-query-surface-batch`，capability
 * `mcp/log-access`「跨列联合过滤（logcat 与 DLT）」）。
 *
 * 过滤 JSON 语义以 `crates/core/src/filter.rs` 为准：编译后的过滤器逐列判定、
 * 任一列不满足即短路——列间取交集是该结构的自然结果，本文件把它钉成端到端
 * 断言（logcat / DLT / 跨格式组合 / exclude / 与 timeRange 与 markedOnly 组合）。
 * 夹具行列写死，命中集合手工可算。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { request, startServer, type ServerProcess } from './helpers/server-process.js';
import { findDevtreeDll } from '../src/logcore/discovery.js';

const here = path.dirname(fileURLToPath(import.meta.url));

function resolveDllForTests(): string | null {
  const fromEnv = process.env.LOGCAT_LOGCORE_DLL;
  if (fromEnv !== undefined && fromEnv !== '') {
    return existsSync(fromEnv) ? fromEnv : null;
  }
  return findDevtreeDll([path.resolve(here, '..', '..')]);
}

const DLL_PATH: string | null = await resolveDllForTests();
const dllGate =
  DLL_PATH === null ? { skip: 'logcore.dll not found; engine e2e requires the library' } : {};

// ── logcat 夹具：12 行，tag/level/msg 组合写死 ──
// tag:  Alpha {1,4,7,10}  Beta {2,5,8,11}  Gamma {3,6,9,12}
// level: W {1,2,3,7,8,9}  I {4,5,6,10,11,12}
// msg:  'ANR detected…' {1,2,5,8}  'fail fast now' {3,6,9,12}  其余 'routine event N'
const TAG_ROWS = { Alpha: [1, 4, 7, 10], Beta: [2, 5, 8, 11], Gamma: [3, 6, 9, 12] };
const W_ROWS = [1, 2, 3, 7, 8, 9];
const ANR_ROWS = [1, 2, 5, 8];
const FAIL_ROWS = [3, 6, 9, 12];

function logcatLine(n: number): string {
  const stamp = `10-08 00:00:${String(n).padStart(2, '0')}.000`;
  const tag = (Object.entries(TAG_ROWS) as Array<[string, number[]]>).find(([, rows]) =>
    rows.includes(n),
  )?.[0];
  const level = W_ROWS.includes(n) ? 'W' : 'I';
  const message = ANR_ROWS.includes(n)
    ? 'ANR detected in process'
    : FAIL_ROWS.includes(n)
      ? 'fail fast now'
      : `routine event ${n}`;
  return `${stamp} 1000 2000 ${level} ${tag}: ${message}`;
}

// ── DLT 夹具：6 条 verbose 记录，ecu/apid/msg 组合写死 ──
// ecu:  ECUA {1,2,4}  ECUB {3,5,6}（storage-header ECU id）
// apid: DAPP {1,3,4}  DBSP {2,5,6}（standard-header application id）
// msg:  'fault detected' {1,2,5}  其余 'ok status N'

const DLT_CTID = 'DCTX';

function dltStorage(seconds: number, ecu: string): Buffer {
  const head = Buffer.from([0x44, 0x4c, 0x54, 0x01]);
  const body = Buffer.alloc(12);
  body.writeUInt32LE(seconds, 0);
  body.writeInt32LE(0, 4);
  body.write(ecu, 8, 'ascii');
  return Buffer.concat([head, body]);
}

function dltPayload(text: string): Buffer {
  const bytes = Buffer.from(text, 'utf8');
  const head = Buffer.alloc(6);
  head.writeUInt32LE(0x00000200, 0);
  head.writeUInt16LE(bytes.length, 4);
  return Buffer.concat([head, bytes]);
}

function dltRecord(
  seconds: number,
  ecu: string,
  apid: string,
  mcnt: number,
  mtin: number,
  message: string,
): Buffer {
  const payload = dltPayload(message);
  const len = 4 + 10 + payload.length;
  const msin = 1 | (mtin << 4);
  return Buffer.concat([
    dltStorage(seconds, ecu),
    Buffer.from([0x21, mcnt, (len >> 8) & 0xff, len & 0xff, msin, 1]),
    Buffer.from(apid, 'ascii'),
    Buffer.from(DLT_CTID, 'ascii'),
    payload,
  ]);
}

function dltRows(): Array<{ ecu: string; apid: string; message: string }> {
  return [
    { ecu: 'ECUA', apid: 'DAPP', message: 'fault detected' },
    { ecu: 'ECUA', apid: 'DBSP', message: 'fault detected' },
    { ecu: 'ECUB', apid: 'DAPP', message: 'ok status 3' },
    { ecu: 'ECUA', apid: 'DAPP', message: 'ok status 4' },
    { ecu: 'ECUB', apid: 'DBSP', message: 'fault detected' },
    { ecu: 'ECUB', apid: 'DBSP', message: 'ok status 6' },
  ];
}

function dltFileBytes(): Buffer {
  return Buffer.concat(
    dltRows().map((row, index) =>
      dltRecord(
        1_700_000_000 + index * 10,
        row.ecu,
        row.apid,
        11 + index,
        index % 2 === 0 ? 4 : 2,
        row.message,
      ),
    ),
  );
}

// ── 会话辅助（沿 log-access.test.ts 口径） ──

async function initialize(server: ServerProcess, id: number): Promise<void> {
  server.send(
    request(id, 'initialize', {
      protocolVersion: LATEST_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'cross-column-test-client', version: '0.0.0' },
    }),
  );
  await server.waitForResponse(id);
  server.send({ jsonrpc: '2.0', method: 'notifications/initialized' });
}

interface ToolResult {
  isError?: boolean;
  content?: Array<{ type: string; text: string }>;
  structuredContent: Record<string, unknown>;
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

function assertSuccess(result: ToolResult): Record<string, unknown> {
  assert.notEqual(result.isError, true, `期望成功，实际：${JSON.stringify(result.structuredContent)}`);
  return result.structuredContent;
}

async function hitCount(server: ServerProcess, id: number, query: Record<string, unknown>): Promise<number> {
  const result = assertSuccess(await callTool(server, id, 'search', { query }));
  return result['count'] as number;
}

// ── 用例 ──

let fixtureDir: string;
let logcatPath: string;
let dltPath: string;

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'cross-column-'));
  logcatPath = path.join(fixtureDir, 'combo.log');
  writeFileSync(logcatPath, `${[...Array(12)].map((_, index) => logcatLine(index + 1)).join('\n')}\n`);
  dltPath = path.join(fixtureDir, 'combo.dlt');
  writeFileSync(dltPath, dltFileBytes());
});

after(() => {
  rmSync(fixtureDir, { recursive: true, force: true });
});

describe('logcat 多列交集（引擎端到端）', dllGate, () => {
  it('tags 与 msg 联合命中为两条件行集的交集，且命中行两项都满足', async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: logcatPath });

      const alphaOnly = await hitCount(server, 3, { tags: { values: ['Alpha'] } });
      const anrOnly = await hitCount(server, 4, { msg: { values: ['ANR'] } });
      const joint = await hitCount(server, 5, {
        tags: { values: ['Alpha'] },
        msg: { values: ['ANR'] },
      });

      assert.equal(alphaOnly, TAG_ROWS.Alpha.length);
      assert.equal(anrOnly, ANR_ROWS.length);
      assert.equal(joint, 1, 'Alpha ∩ ANR = 行 1');
      assert.ok(joint <= Math.min(alphaOnly, anrOnly), '交集不大于任一单条件');

      const page = assertSuccess(
        await callTool(server, 6, 'rows', {
          filter: { tags: { values: ['Alpha'] }, msg: { values: ['ANR'] } },
          count: 10,
        }),
      );
      const rows = page['rows'] as Array<Record<string, unknown>>;
      assert.equal(rows.length, 1);
      assert.equal(rows[0]?.line, 0, '命中行为 0 基物理行号（源文件首行）');
      assert.equal(rows[0]?.tag, 'Alpha');
      assert.match(String(rows[0]?.text), /ANR/);
    } finally {
      server.kill();
    }
  });

  it('levels + tags + msg 三列同交，命中行三项都满足', async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: logcatPath });

      const wOnly = await hitCount(server, 3, { levels: [4] });
      const joint = await hitCount(server, 4, {
        levels: [4],
        tags: { values: ['Alpha'] },
        msg: { values: ['ANR'] },
      });

      assert.equal(wOnly, W_ROWS.length);
      assert.equal(joint, 1, 'W ∩ Alpha ∩ ANR = 行 1');

      const page = assertSuccess(
        await callTool(server, 5, 'rows', {
          filter: { levels: [4], tags: { values: ['Alpha'] }, msg: { values: ['ANR'] } },
          count: 10,
        }),
      );
      const rows = page['rows'] as Array<Record<string, unknown>>;
      assert.equal(rows.length, 1);
      assert.equal(rows[0]?.level, 4, '命中行级别为 W');
      assert.equal(rows[0]?.tag, 'Alpha');
      assert.match(String(rows[0]?.text), /ANR/);
    } finally {
      server.kill();
    }
  });
});

describe('正条件与排除条件组合（引擎端到端）', dllGate, () => {
  it('标签正条件 + 正文排除条件只计标签命中且正文不含该词的行', async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: logcatPath });

      const joint = await hitCount(server, 3, {
        tags: { values: ['Alpha'] },
        msg: { values: ['ANR'], exclude: true },
      });

      assert.equal(joint, 3, 'Alpha(4) − Alpha∩ANR(1) = 行 {4,7,10}');
    } finally {
      server.kill();
    }
  });
});

describe('时间区间与标记组合（引擎端到端）', dllGate, () => {
  it('timeRange + msg + markedOnly 三条件只计区间内且已标记的命中行', async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: logcatPath });

      // 会话内标记行（0 基对外行号 1 与 4，对应源文件第 2、5 行）。
      assertSuccess(await callTool(server, 3, 'marks', { action: 'mark', row: 1 }));
      assertSuccess(await callTool(server, 4, 'marks', { action: 'mark', row: 4 }));

      const joint = await hitCount(server, 5, {
        timeRange: { from: '10-08 00:00:01', to: '10-08 00:00:06' },
        msg: { values: ['ANR'] },
        markedOnly: true,
      });

      // ANR 行 {1,2,5,8} ∩ 时间 ≤ 行 6 = {1,2,5} ∩ 已标记 {2,5} = {2,5}。
      assert.equal(joint, 2);
    } finally {
      server.kill();
    }
  });
});

describe('DLT 多列交集（引擎端到端）', dllGate, () => {
  it('ecus + apids + msg 三列同交，命中行三项都满足', async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: dltPath });

      const ecuOnly = await hitCount(server, 3, { ecus: { values: ['ECUA'] } });
      const apidOnly = await hitCount(server, 4, { apids: { values: ['DAPP'] } });
      const msgOnly = await hitCount(server, 5, { msg: { values: ['fault'] } });
      const joint = await hitCount(server, 6, {
        ecus: { values: ['ECUA'] },
        apids: { values: ['DAPP'] },
        msg: { values: ['fault'] },
      });

      assert.equal(ecuOnly, 3, 'ECUA 行 {1,2,4}');
      assert.equal(apidOnly, 3, 'DAPP 行 {1,3,4}');
      assert.equal(msgOnly, 3, 'fault 行 {1,2,5}');
      assert.equal(joint, 1, 'ECUA ∩ DAPP ∩ fault = 行 1');
      assert.ok(joint <= Math.min(ecuOnly, apidOnly, msgOnly), '交集不大于任一单条件');

      const page = assertSuccess(
        await callTool(server, 7, 'rows', {
          filter: {
            ecus: { values: ['ECUA'] },
            apids: { values: ['DAPP'] },
            msg: { values: ['fault'] },
          },
          count: 10,
        }),
      );
      const rows = page['rows'] as Array<Record<string, unknown>>;
      assert.equal(rows.length, 1);
      assert.equal(rows[0]?.ecu, 'ECUA');
      assert.equal(rows[0]?.apid, 'DAPP');
      assert.match(String(rows[0]?.text), /fault/);
    } finally {
      server.kill();
    }
  });

  it('共用列在 DLT 文档同样生效：仅 msg 条件计数正确', async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: dltPath });

      const joint = await hitCount(server, 3, { msg: { values: ['fault'] } });
      assert.equal(joint, 3, '共用列 msg 在 DLT 文档不因源被忽略');
    } finally {
      server.kill();
    }
  });
});

describe('跨格式列组合为空集（引擎端到端）', dllGate, () => {
  it('logcat 文档提交 DLT 专有列正条件返回 0 命中而非错误', async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);
      await callTool(server, 2, 'list', { path: logcatPath });

      const joint = await hitCount(server, 3, {
        tags: { values: ['Alpha'] },
        ecus: { values: ['ECUA'] },
      });

      assert.equal(joint, 0, 'logcat 行缺失 ECU 列取值，正条件按缺失语义不命中');
    } finally {
      server.kill();
    }
  });
});
