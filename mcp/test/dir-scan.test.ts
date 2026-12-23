/**
 * 目录时间覆盖查询（dirscan）单测。
 *
 * 覆盖：可选符号绑定的齐备/缺失两态（真 dll + 替换可选符号表，沿 abi-info
 * 惯例）、入参模式、能力守卫、事件聚合（容器 entry / 聚合并集 / 时间不可用 /
 * 项级错误）、超时与取消的部分结果、候选路径补齐（去重 / 符号链接跳过 / 上限
 * 截断）、排序与截断。真实引擎端到端见 dir-scan.e2e.test.ts。
 */
import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';

import { LogcoreBinding } from '../src/logcore/binding.js';
import { resolveDllPath } from '../src/logcore/discovery.js';
import {
  createDirscanTool,
  dirscanInputSchema,
  MAX_FILES,
  MAX_PENDING,
} from '../src/tools/dirscan.js';
import type { LogcoreEngine } from '../src/logcore/engine.js';

const DLL_PATH = resolveDllPath().path;
const dllGate =
  DLL_PATH === null ? 'logcore.dll not found; binding tests require the library' : false;

// ── stub 引擎：只实现 dirscan 用到的引擎面 ──

interface StubState {
  supports: boolean;
  /** 每次 pollDirScan 依次返回的事件批；耗尽后返回空数组。 */
  polls: Array<Array<Record<string, unknown>>>;
  begins: string[];
  cancels: number;
  frees: number[];
}

function stubEngine(state: StubState): LogcoreEngine {
  let pollCount = 0;
  let nextSlot = 1;
  return {
    dirScanSupported: async () => state.supports,
    beginDirScan: async (root: string) => {
      state.begins.push(root);
      return nextSlot++;
    },
    pollDirScan: async () => {
      const batch = state.polls[pollCount];
      pollCount += 1;
      return batch ?? [];
    },
    cancelDirScan: async () => {
      state.cancels += 1;
    },
    freeDirScan: async (slot: number) => {
      state.frees.push(slot);
    },
  } as unknown as LogcoreEngine;
}

function fileEvent(path: string, extra: Record<string, unknown> = {}): Record<string, unknown> {
  return { type: 'file', path, size: 100, category: 'text', ...extra };
}

function rangeEvent(
  path: string,
  first: string | null,
  last: string | null,
  extra: Record<string, unknown> = {},
): Record<string, unknown> {
  return { type: 'range', path, first, last, aggregate: false, ...extra };
}

/** 测试内的短名别名（与既有用例书写习惯一致）。 */
const createTool = createDirscanTool;

/** 宿主路径预检要求真实存在的目录：stub 测试一律建空临时目录。 */
function makeEmptyDir(): string {
  return mkdtempSync(path.join(tmpdir(), 'dirscan-stub-'));
}

describe('dirscan 可选符号绑定', { skip: dllGate }, () => {
  let binding: LogcoreBinding | null = null;

  before(() => {
    binding = LogcoreBinding.load(DLL_PATH ?? undefined);
  });

  after(() => {
    binding?.shutdown();
  });

  type OptionalFns = Record<string, ((...args: unknown[]) => unknown) | undefined>;

  function setOptional(name: string, fn: OptionalFns[string]): void {
    (binding as unknown as { optionalFns: OptionalFns }).optionalFns[name] = fn;
  }

  it('符号齐全时能力可用', () => {
    assert.equal(binding?.supportsDirScan, true);
  });

  it('四件符号缺一即不可用（逐一验证）', () => {
    const current = binding;
    assert.ok(current !== null);
    const names = ['beginDirScan', 'pollDirScanEvents', 'cancelDirScan', 'freeDirScan'];
    for (const name of names) {
      const original = (current as unknown as { optionalFns: OptionalFns }).optionalFns[name];
      setOptional(name, undefined);
      assert.equal(current.supportsDirScan, false, `缺 ${name} 时应不可用`);
      setOptional(name, original);
    }
    assert.equal(current.supportsDirScan, true, '全部还原后应恢复可用');
  });
});

describe('dirscan 入参模式', () => {
  it('缺路径被拒绝', () => {
    assert.equal(dirscanInputSchema.safeParse({}).success, false);
  });

  it('非法超时被拒绝（非整数 / 越界）', () => {
    assert.equal(dirscanInputSchema.safeParse({ path: 'C:/x', timeoutMs: 0 }).success, false);
    assert.equal(dirscanInputSchema.safeParse({ path: 'C:/x', timeoutMs: 120001 }).success, false);
    assert.equal(dirscanInputSchema.safeParse({ path: 'C:/x', timeoutMs: 1.5 }).success, false);
    assert.equal(dirscanInputSchema.safeParse({ path: 'C:/x', timeoutMs: 120000 }).success, true);
  });

  it('未知入参键被拒绝', () => {
    assert.equal(dirscanInputSchema.safeParse({ path: 'C:/x', doc: 'a' }).success, false);
  });
});

describe('dirscan 能力守卫与事件聚合（stub 引擎）', () => {
  it('能力缺失以 TOOL_ENGINE_UNAVAILABLE 拒绝并点明目录扫描', async () => {
    const state: StubState = { supports: false, polls: [], begins: [], cancels: 0, frees: [] };
    const tool = createTool(stubEngine(state));
    await assert.rejects(
      () => tool.handle({ path: 'C:/logs' }),
      (error: { code?: string; message?: string }) => {
        assert.equal(error.code, 'TOOL_ENGINE_UNAVAILABLE');
        assert.match(error.message ?? '', /directory scan/);
        assert.equal(state.begins.length, 0, '守卫应先于任何引擎调用');
        return true;
      },
    );
  });

  it('事件聚合：容器 entry 展开、聚合并集、时间不可用、项级错误分流', async () => {
    const state: StubState = {
      supports: true,
      polls: [
        [
          fileEvent('a.log'),
          rangeEvent('a.log', '01-01 00:00:00', '01-01 00:00:09'),
          fileEvent('b.zip', {
            category: 'zip',
            listing: 'directory',
            entries: [
              { name: 'e1.log', size: 10, encrypted: false, supported: true },
              { name: 'e2.log', size: 20, encrypted: false, supported: true },
            ],
          }),
          rangeEvent('b.zip', '01-02 01:00:00', '01-02 02:00:00', { entry: 'e1.log' }),
          rangeEvent('b.zip', '01-02 03:00:00', '01-02 04:00:00', { entry: 'e2.log' }),
          rangeEvent('b.zip', '01-02 01:00:00', '01-02 04:00:00', { aggregate: true }),
          fileEvent('c.txt'),
          rangeEvent('c.txt', null, null),
          { type: 'itemError', path: 'a.log', entry: null, code: 15, params: { path: 'a.log', osError: 5 } },
          { type: 'itemError', path: 'locked-dir', entry: null, code: 15, params: { path: 'locked-dir', osError: 5 } },
          { type: 'done' },
        ],
      ],
      begins: [],
      cancels: 0,
      frees: [],
    };
    const tool = createTool(stubEngine(state));
    const root = makeEmptyDir();
    let output;
    try {
      output = await tool.handle({ path: root });
    } finally {
      rmSync(root, { recursive: true, force: true });
    }

    assert.equal(output.root, root, 'root 原样回显');
    assert.equal(output.timedOut, false);
    assert.equal(output.truncated, false);
    assert.equal(output.pending, undefined, '正常完成无候选清单');
    assert.equal(output.scannedFiles, 3);

    const a = output.files.find((item) => item.path === 'a.log');
    assert.ok(a !== undefined);
    assert.equal(a.timeAvailable, true);
    assert.equal(a.first, '01-01 00:00:00');
    assert.ok(a.error !== undefined, '文件项自身错误随项下发');
    assert.equal(a.error.code, 'TOOL_FILE_UNREADABLE');

    const b = output.files.find((item) => item.path === 'b.zip');
    assert.ok(b !== undefined);
    assert.equal(b.listing, 'directory');
    assert.equal(b.entries?.length, 2);
    assert.equal(b.entries?.[0]?.first, '01-02 01:00:00');
    assert.equal(b.entries?.[1]?.last, '01-02 04:00:00');
    assert.equal(b.first, '01-02 01:00:00', '容器聚合范围 = entry 范围并集');
    assert.equal(b.last, '01-02 04:00:00');

    const c = output.files.find((item) => item.path === 'c.txt');
    assert.ok(c !== undefined);
    assert.equal(c.timeAvailable, false, '无可解析时间显式标记');
    assert.equal(c.first, null);
    assert.equal(c.last, null);

    assert.deepEqual(output.errors.map((error) => error.path), ['locked-dir'], '子目录错误单独成项');
    assert.equal(output.range.first, '01-01 00:00:00', '整体范围取各文件项并集的最早');
    assert.equal(output.range.last, '01-02 04:00:00', '整体范围取各文件项并集的最晚');
    assert.equal(state.frees.length, 1, '正常完成后释放作业槽位');
  });

  it('流式容器的 entry 由 range 事件现场建档', async () => {
    const state: StubState = {
      supports: true,
      polls: [
        [
          fileEvent('t.tar.gz', { category: 'tarGz', listing: 'stream' }),
          rangeEvent('t.tar.gz', '02-01 05:00:00', '02-01 06:00:00', { entry: 'inner.log' }),
          rangeEvent('t.tar.gz', '02-01 05:00:00', '02-01 06:00:00', { aggregate: true }),
          { type: 'done' },
        ],
      ],
      begins: [],
      cancels: 0,
      frees: [],
    };
    const tool = createTool(stubEngine(state));
    const root = makeEmptyDir();
    let output;
    try {
      output = await tool.handle({ path: root });
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
    const item = output.files[0];
    assert.ok(item !== undefined);
    assert.equal(item.entries?.length, 1);
    const entry = item.entries?.[0];
    assert.equal(entry?.name, 'inner.log');
    assert.equal(entry?.size, undefined, '流式 entry 无大小，缺省不下发');
    assert.equal(entry?.first, '02-01 05:00:00');
  });

  it('根目录级失败以映射错误终结并释放槽位', async () => {
    const state: StubState = {
      supports: true,
      polls: [[{ type: 'error', code: 13, params: { path: 'C:/nope' } }]],
      begins: [],
      cancels: 0,
      frees: [],
    };
    const tool = createTool(stubEngine(state));
    // 路径预检要求目录真实存在：终态 error 只能来自引擎（模拟预检后的竞态）。
    const root = makeEmptyDir();
    try {
      await assert.rejects(
        () => tool.handle({ path: root }),
        (error: { code?: string; message?: string }) => {
          assert.equal(error.code, 'TOOL_FILE_NOT_FOUND');
          assert.match(error.message ?? '', /C:\/nope/);
          return true;
        },
      );
      assert.equal(state.frees.length, 1, '失败路径同样释放作业槽位');
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  });

  it('路径指向文件以 TOOL_FAILED 拒绝，不发起扫描', async () => {
    const state: StubState = { supports: true, polls: [], begins: [], cancels: 0, frees: [] };
    const tool = createTool(stubEngine(state));
    const file = mkdtempSync(path.join(tmpdir(), 'dirscan-file-'));
    const target = path.join(file, 'plain.txt');
    writeFileSync(target, 'data');
    try {
      await assert.rejects(
        () => tool.handle({ path: target }),
        (error: { code?: string; message?: string }) => {
          assert.equal(error.code, 'TOOL_FAILED');
          assert.match(error.message ?? '', /not a directory/);
          return true;
        },
      );
      assert.equal(state.begins.length, 0, '路径预检先于引擎调用');
    } finally {
      rmSync(file, { recursive: true, force: true });
    }
  });

  it('路径不存在以 TOOL_FILE_NOT_FOUND 拒绝', async () => {
    const state: StubState = { supports: true, polls: [], begins: [], cancels: 0, frees: [] };
    const tool = createTool(stubEngine(state));
    await assert.rejects(
      () => tool.handle({ path: path.join(tmpdir(), 'dirscan-missing-zz') }),
      (error: { code?: string; message?: string }) => {
        assert.equal(error.code, 'TOOL_FILE_NOT_FOUND');
        return true;
      },
    );
  });
});

describe('dirscan 超时、取消与候选路径（stub 引擎 + 真实文件系统）', () => {
  function makeDir(files: Record<string, string>): string {
    const root = mkdtempSync(path.join(tmpdir(), 'dirscan-'));
    for (const [name, content] of Object.entries(files)) {
      const full = path.join(root, name);
      mkdirSync(path.dirname(full), { recursive: true });
      writeFileSync(full, content);
    }
    return root;
  }

  it('超时返回部分结果并补齐候选路径', { timeout: 10000 }, async () => {
    const root = makeDir({ 'a.log': 'x', 'b.log': 'y', 'sub/c.log': 'z' });
    const state: StubState = {
      supports: true,
      polls: [[fileEvent('a.log'), rangeEvent('a.log', '03-01 00:00:00', '03-01 00:00:01')]],
      begins: [],
      cancels: 0,
      frees: [],
    };
    const tool = createTool(stubEngine(state));
    try {
      const output = await tool.handle({ path: root, timeoutMs: 40 });
      assert.equal(output.timedOut, true, '到点按部分结果返回而非错误');
      assert.equal(output.cancelled, undefined);
      assert.equal(output.files.length, 1, '已完成项照常携带时间');
      assert.equal(output.files[0]?.path, 'a.log');
      assert.ok(output.pending !== undefined, '未上报候选项只给路径');
      const pendingPaths = output.pending.map((item) => item.path).sort();
      assert.deepEqual(pendingPaths, ['b.log', 'sub/c.log'], '候选与已上报项去重');
      assert.equal(state.cancels, 1, '超时先置取消');
      assert.equal(state.frees.length, 1);
      assert.ok(output.elapsedMs >= 0);
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  });

  it('调用方取消按部分结果返回且不返回错误码', { timeout: 10000 }, async () => {
    const root = makeDir({ 'a.log': 'x', 'b.log': 'y' });
    const state: StubState = {
      supports: true,
      polls: [[fileEvent('a.log'), rangeEvent('a.log', '03-01 00:00:00', '03-01 00:00:01')]],
      begins: [],
      cancels: 0,
      frees: [],
    };
    const tool = createTool(stubEngine(state));
    const controller = new AbortController();
    controller.abort();
    try {
      const output = await tool.handle({ path: root, timeoutMs: 120000 }, { signal: controller.signal });
      assert.equal(output.cancelled, true);
      assert.equal(output.timedOut, false);
      assert.ok(output.pending !== undefined);
      assert.deepEqual(output.pending.map((item) => item.path).sort(), ['b.log']);
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  });

  it('候选枚举跳过符号链接（junction）', { timeout: 10000 }, async () => {
    const root = makeDir({ 'real/inner.log': 'x', 'top.log': 'y' });
    let junctionCreated = false;
    try {
      symlinkSync(path.join(root, 'real'), path.join(root, 'link'), 'junction');
      junctionCreated = true;
    } catch {
      // 无权限创建 junction 时跳过符号链接断言，仅验证常规枚举。
    }
    const state: StubState = { supports: true, polls: [], begins: [], cancels: 0, frees: [] };
    const tool = createTool(stubEngine(state));
    try {
      const output = await tool.handle({ path: root, timeoutMs: 30 });
      const pendingPaths = (output.pending ?? []).map((item) => item.path).sort();
      assert.deepEqual(pendingPaths, ['real/inner.log', 'top.log']);
      if (junctionCreated) {
        assert.ok(!pendingPaths.some((candidate) => candidate.startsWith('link/')), 'junction 不跟随');
      }
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  });

  it('候选路径超上限置截断标记', { timeout: 20000 }, async () => {
    const root = mkdtempSync(path.join(tmpdir(), 'dirscan-many-'));
    try {
      for (let index = 0; index < MAX_PENDING + 2; index += 1) {
        writeFileSync(path.join(root, `f${String(index).padStart(4, '0')}.log`), 'x');
      }
      const state: StubState = { supports: true, polls: [], begins: [], cancels: 0, frees: [] };
      const tool = createTool(stubEngine(state));
      const output = await tool.handle({ path: root, timeoutMs: 30 });
      assert.equal(output.pending?.length, MAX_PENDING);
      assert.equal(output.truncated, true, '候选超上限置 truncated');
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  });
});

describe('dirscan 排序与截断（stub 引擎）', () => {
  it('文件项按首条时间升序、超上限截断并置标记', async () => {
    const total = MAX_FILES + 2;
    const events: Array<Record<string, unknown>> = [];
    for (let index = total - 1; index >= 0; index -= 1) {
      // 事件乱序下发（引擎按体积序），排序由宿主完成。
      const stamp = String(index).padStart(10, '0');
      events.push(fileEvent(`f${index}.log`));
      events.push(rangeEvent(`f${index}.log`, stamp, stamp));
    }
    events.push({ type: 'done' });
    const state: StubState = {
      supports: true,
      polls: [events],
      begins: [],
      cancels: 0,
      frees: [],
    };
    const tool = createTool(stubEngine(state));
    const root = makeEmptyDir();
    let output;
    try {
      output = await tool.handle({ path: root });
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
    assert.equal(output.scannedFiles, total, 'scannedFiles 记截断前数量');
    assert.equal(output.files.length, MAX_FILES);
    assert.equal(output.truncated, true);
    const stamps = output.files.map((item) => item.first ?? '');
    assert.deepEqual(
      [...stamps].sort(),
      stamps,
      'files 按首条时间升序（引擎时间串定宽可直接排序）',
    );
    assert.equal(output.range.first, stamps[0]);
    assert.equal(output.range.last, String(total - 1).padStart(10, '0'));
  });

  it('时间不可用的文件项排序置末并按路径定序', async () => {
    const state: StubState = {
      supports: true,
      polls: [
        [
          fileEvent('z.log'),
          rangeEvent('z.log', null, null),
          fileEvent('a.log'),
          rangeEvent('a.log', '01-01 00:00:00', '01-01 00:00:01'),
          fileEvent('m.log'),
          rangeEvent('m.log', null, null),
          { type: 'done' },
        ],
      ],
      begins: [],
      cancels: 0,
      frees: [],
    };
    const tool = createTool(stubEngine(state));
    const root = makeEmptyDir();
    let output;
    try {
      output = await tool.handle({ path: root });
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
    assert.deepEqual(
      output.files.map((item) => item.path),
      ['a.log', 'm.log', 'z.log'],
      '有时间者在前，无时间置末按路径排序',
    );
  });
});
