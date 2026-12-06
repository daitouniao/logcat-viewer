/**
 * 崩溃类别对照表与行记录字段形状的契约层用例（纯契约，不依赖引擎 dll）。
 *
 * 分两层守护：
 * - 对照表：映射结果 + 与 core 的 `KIND_*` 常量逐项对照（直接扫 core 源码，
 *   core 侧改动类别编码时该断言即刻失败）。
 * - 行记录形状：崩溃相关字段一律可缺省——不可得即不出现该键，不以空值占位。
 *
 * 端到端部分（行记录实际携带崩溃字段）见 `crash-rows.e2e.test.ts`，带 dll 门控。
 */
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { CRASH_KIND_NAMES, CRASH_KIND_UNKNOWN, crashKindName } from '../src/logcore/crash-kind.js';
import { rowSchema } from '../src/tools/rows.js';
import { request, startServer, type ServerProcess } from './helpers/server-process.js';

/** 定位仓库根（其下有 crates/core/src/crash.rs）。 */
function findRepoRoot(): string {
  let dir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
  for (let depth = 0; depth < 8; depth += 1) {
    if (fs.existsSync(path.join(dir, 'crates', 'core', 'src', 'crash.rs'))) return dir;
    const parent = path.dirname(dir);
    if (parent === dir) break;
    dir = parent;
  }
  throw new Error('cannot locate repository root: crates/core/src/crash.rs not found');
}

/** 解析 core 的类别常量：`pub const KIND_JAVA: u8 = 0;` */
function readCoreCrashKinds(): Map<string, number> {
  const source = fs.readFileSync(
    path.join(findRepoRoot(), 'crates', 'core', 'src', 'crash.rs'),
    'utf8',
  );
  const kinds = new Map<string, number>();
  for (const match of source.matchAll(/pub const (KIND_[A-Z]+): u8 = (\d+);/g)) {
    kinds.set(match[1] as string, Number(match[2]));
  }
  return kinds;
}

/** core 常量名 → MCP 侧命名枚举。 */
const CORE_KIND_TO_NAME: Record<string, (typeof CRASH_KIND_NAMES)[number]> = {
  KIND_JAVA: 'java',
  KIND_NATIVE: 'native',
  KIND_ANR: 'anr',
  KIND_TOMBSTONE: 'tombstone',
};

/** 一条不含崩溃字段的普通行（含 DLT 字段缺省形状：null / 0）。 */
const PLAIN_ROW = {
  line: 1,
  level: 3,
  pid: 1000,
  tid: 2000,
  tag: 'ExampleApp',
  text: 'routine event processed',
  marked: false,
  ecu: null,
  session: null,
  mcnt: 0,
  noar: 0,
  type: null,
  subtype: null,
  apid: null,
  ctid: null,
};

describe('崩溃类别对照表', () => {
  it('四个已知编码映射为命名枚举', () => {
    assert.equal(crashKindName(0), 'java');
    assert.equal(crashKindName(1), 'native');
    assert.equal(crashKindName(2), 'anr');
    assert.equal(crashKindName(3), 'tombstone');
  });

  it('集合之外的编码落入未知类别且不推断含义', () => {
    assert.equal(crashKindName(4), CRASH_KIND_UNKNOWN);
    assert.equal(crashKindName(255), CRASH_KIND_UNKNOWN);
  });

  it('对照表与 core 的类别常量逐项一致', () => {
    const coreKinds = readCoreCrashKinds();
    assert.ok(coreKinds.size > 0, 'core 侧未解析到任何类别常量');
    for (const [coreName, code] of coreKinds) {
      const expected = CORE_KIND_TO_NAME[coreName];
      assert.ok(
        expected !== undefined,
        `core 新增了未映射的类别常量 ${coreName}（编码 ${code}）——对照表需同步`,
      );
      assert.equal(crashKindName(code), expected);
    }
  });

  it('对照表覆盖 core 的全部类别，无多余取值', () => {
    const coreKinds = readCoreCrashKinds();
    const coreNames = [...coreKinds.keys()].map((name) => CORE_KIND_TO_NAME[name]);
    assert.deepEqual(
      [...CRASH_KIND_NAMES].sort(),
      coreNames.filter((name) => name !== undefined).sort(),
    );
  });
});

describe('行记录的崩溃字段形状', () => {
  it('普通行不携带任何崩溃字段', () => {
    const parsed = rowSchema.parse(PLAIN_ROW) as Record<string, unknown>;
    assert.ok(!('crash' in parsed), '非崩溃行不应出现 crash 字段');
    assert.ok(!('crashKind' in parsed), '非崩溃行不应出现 crashKind 字段');
    assert.ok(!('exception' in parsed), '非崩溃行不应出现 exception 字段');
    assert.ok(!('pkg' in parsed), '非崩溃行不应出现 pkg 字段');
  });

  it('崩溃行携带命名类别与数字编码', () => {
    const parsed = rowSchema.parse({
      ...PLAIN_ROW,
      crash: 'java',
      crashKind: 0,
      exception: 'java.lang.RuntimeException',
      pkg: 'com.example.app',
    }) as Record<string, unknown>;
    assert.equal(parsed['crash'], 'java');
    assert.equal(parsed['crashKind'], 0);
    assert.equal(parsed['exception'], 'java.lang.RuntimeException');
    assert.equal(parsed['pkg'], 'com.example.app');
  });

  it('不可得字段以缺省表达而非空值', () => {
    // 空值占位与规范冲突：不可得的字段应不出现，而非取值为 null。
    for (const key of ['crash', 'crashKind', 'exception', 'pkg']) {
      const result = rowSchema.safeParse({ ...PLAIN_ROW, [key]: null });
      assert.equal(result.success, false, `${key} 不得以空值占位`);
    }
  });
});

describe('崩溃字段的描述面', () => {
  it('rows 与 context 的描述声明崩溃字段的形态与缺省口径', async () => {
    const server = startServer({});
    try {
      server.send(
        request(1, 'initialize', {
          protocolVersion: LATEST_PROTOCOL_VERSION,
          capabilities: {},
          clientInfo: { name: 'crash-docs-test-client', version: '0.0.0' },
        }),
      );
      await server.waitForResponse(1);
      server.send({ jsonrpc: '2.0', method: 'notifications/initialized' });

      server.send(request(2, 'tools/list', {}));
      const response = await server.waitForResponse(2);
      const tools = ((response.result ?? {}) as {
        tools?: Array<{ name: string; description: string }>;
      }).tools ?? [];

      const rows = tools.find((tool) => tool.name === 'rows');
      assert.ok(rows, 'rows 工具必须已注册');
      assert.match(rows.description, /"crash"/);
      assert.match(rows.description, /"crashKind"/);
      assert.match(rows.description, /"tombstone"/);
      assert.match(rows.description, /"unknown"/);
      assert.match(rows.description, /non-crash\s+row carries none/i);
      assert.match(rows.description, /absent rather than null/i);

      const context = tools.find((tool) => tool.name === 'context');
      assert.ok(context, 'context 工具必须已注册');
      assert.match(context.description, /"crash"/);
      assert.match(context.description, /absent rather than null/i);
    } finally {
      server.kill();
    }
  });
});
