/**
 * 目录时间覆盖查询（dirscan）真实引擎端到端。
 *
 * 临时目录内放：文本日志×2（不同时间段）、合成 DLT 二进制（沿 Next.Tests
 * DltFileLoadIT 的 verbose 形态）、stored 手工 zip 容器（两 entry）、无时间
 * 可解析文本、非支持二进制、子目录文件。断言逐文件范围、容器 entry 范围与
 * 聚合并集、整体范围、排序与只读边界；另覆盖绑定层作业槽位生命周期与重复
 * 释放幂等。前置：cargo build（或 logcore/target/debug/logcore.dll 在位）。
 */
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync, mkdirSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';

import { LogcoreBinding } from '../src/logcore/binding.js';
import { resolveDllPath } from '../src/logcore/discovery.js';
import { LogcoreEngine } from '../src/logcore/engine.js';
import { createDirscanTool } from '../src/tools/dirscan.js';
import type { DirscanOutput } from '../src/tools/dirscan.js';

const DLL_PATH = resolveDllPath().path;
const dllGate =
  DLL_PATH === null ? 'logcore.dll not found; engine e2e requires the library' : false;

// ── 合成 DLT 字节（与 crates/core/src/format/dlt/gen.rs 的 verbose 形态一致）──

const DLT_APID = 'DAPP';
const DLT_CTID = 'DCTX';

function dltStorage(seconds: number): Buffer {
  const head = Buffer.from([0x44, 0x4c, 0x54, 0x01]);
  const body = Buffer.alloc(12);
  body.writeUInt32LE(seconds, 0);
  body.writeInt32LE(0, 4);
  body.write('ECU1', 8, 'ascii');
  return Buffer.concat([head, body]);
}

function dltPayload(text: string): Buffer {
  const bytes = Buffer.from(text, 'utf8');
  const head = Buffer.alloc(6);
  head.writeUInt32LE(0x00000200, 0);
  head.writeUInt16LE(bytes.length, 4);
  return Buffer.concat([head, bytes]);
}

function dltRecord(seconds: number, mcnt: number, mtin: number, message: string): Buffer {
  const payload = dltPayload(message);
  const len = 4 + 10 + payload.length;
  const msin = 1 | (mtin << 4);
  return Buffer.concat([
    dltStorage(seconds),
    Buffer.from([0x21, mcnt, (len >> 8) & 0xff, len & 0xff, msin, 1]),
    Buffer.from(DLT_APID, 'ascii'),
    Buffer.from(DLT_CTID, 'ascii'),
    payload,
  ]);
}

// ── stored zip 手工构造（无压缩项，CRC32 自算）──

const CRC_TABLE = (() => {
  const table = new Uint32Array(256);
  for (let n = 0; n < 256; n += 1) {
    let c = n;
    for (let k = 0; k < 8; k += 1) {
      c = (c & 1) !== 0 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    }
    table[n] = c >>> 0;
  }
  return table;
})();

function crc32(data: Uint8Array): number {
  let c = 0xffffffff;
  for (let index = 0; index < data.length; index += 1) {
    const byte = data[index] ?? 0;
    const row = CRC_TABLE[(c ^ byte) & 0xff] ?? 0;
    c = row ^ (c >>> 8);
  }
  return (c ^ 0xffffffff) >>> 0;
}

function zipStore(entries: Array<{ name: string; data: Buffer }>): Buffer {
  const chunks: Buffer[] = [];
  const central: Buffer[] = [];
  let offset = 0;
  for (const entry of entries) {
    const nameBuf = Buffer.from(entry.name, 'utf8');
    const crc = crc32(entry.data);
    const local = Buffer.alloc(30);
    local.writeUInt32LE(0x04034b50, 0);
    local.writeUInt16LE(20, 4);
    local.writeUInt16LE(0, 6);
    local.writeUInt16LE(0, 8);
    local.writeUInt32LE(crc, 14);
    local.writeUInt32LE(entry.data.length, 18);
    local.writeUInt32LE(entry.data.length, 22);
    local.writeUInt16LE(nameBuf.length, 26);
    chunks.push(local, nameBuf, entry.data);
    const header = Buffer.alloc(46);
    header.writeUInt32LE(0x02014b50, 0);
    header.writeUInt16LE(20, 4);
    header.writeUInt16LE(20, 6);
    header.writeUInt32LE(crc, 16);
    header.writeUInt32LE(entry.data.length, 20);
    header.writeUInt32LE(entry.data.length, 24);
    header.writeUInt16LE(nameBuf.length, 28);
    header.writeUInt32LE(offset, 42);
    central.push(Buffer.concat([header, nameBuf]));
    offset += 30 + nameBuf.length + entry.data.length;
  }
  const centralBuf = Buffer.concat(central);
  const eocd = Buffer.alloc(22);
  eocd.writeUInt32LE(0x06054b50, 0);
  eocd.writeUInt16LE(entries.length, 8);
  eocd.writeUInt16LE(entries.length, 10);
  eocd.writeUInt32LE(centralBuf.length, 12);
  eocd.writeUInt32LE(offset, 16);
  return Buffer.concat([...chunks, centralBuf, eocd]);
}

// ── fixture ──

let root: string;
let engine: LogcoreEngine | null = null;

function makeFixture(): string {
  const dir = mkdtempSync(path.join(tmpdir(), 'dirscan-e2e-'));
  writeFileSync(
    path.join(dir, 'text1.log'),
    ['12-21 09:00:00 I/MAIN: boot ok', '12-21 09:00:05 E/MAIN: fail fast', ''].join('\n'),
  );
  writeFileSync(
    path.join(dir, 'text2.log'),
    ['12-22 10:00:00 I/NET: connect', '12-22 10:30:00 I/NET: idle', ''].join('\n'),
  );
  mkdirSync(path.join(dir, 'nested'), { recursive: true });
  writeFileSync(
    path.join(dir, 'nested', 'sub.log'),
    ['12-21 11:00:00 I/SUB: begin', '12-21 11:00:01 I/SUB: end', ''].join('\n'),
  );
  writeFileSync(path.join(dir, 'notime.txt'), ['plain prose', 'second line', ''].join('\n'));
  writeFileSync(
    path.join(dir, 'unsupported.bin'),
    Buffer.from([0x00, 0x01, 0x02, 0x03, 0xff, 0xfe, 0x00, 0x01, 0x00]),
  );
  writeFileSync(
    path.join(dir, 'sample.dlt'),
    Buffer.concat([
      dltRecord(1_700_000_000, 11, 4, 'engine ready'),
      dltRecord(1_700_000_002, 12, 2, 'sensor lost'),
    ]),
  );
  writeFileSync(
    path.join(dir, 'container.zip'),
    zipStore([
      {
        name: 'first.log',
        data: Buffer.from(['12-23 08:00:00 I/Z: one', '12-23 08:01:00 I/Z: two', ''].join('\n')),
      },
      {
        name: 'second.log',
        data: Buffer.from(['12-23 09:00:00 I/Z: three', '12-23 09:02:00 I/Z: four', ''].join('\n')),
      },
    ]),
  );
  return dir;
}

async function scanFixture(): Promise<DirscanOutput> {
  const tool = createDirscanTool(engine as LogcoreEngine);
  return tool.handle({ path: root });
}

describe('dirscan 真实引擎端到端', { skip: dllGate }, () => {
  before(async () => {
    root = makeFixture();
    engine = new LogcoreEngine();
  });

  after(async () => {
    await engine?.dispose();
    rmSync(root, { recursive: true, force: true });
  });

  it('目录整体范围与逐文件项（引擎端到端）', { timeout: 60000 }, async () => {
    const output = await scanFixture();

    assert.equal(output.root, root);
    assert.equal(output.timedOut, false);
    assert.equal(output.truncated, false);
    assert.equal(output.errors.length, 0);
    assert.equal(output.pending, undefined);

    const paths = output.files.map((item) => item.path).sort();
    assert.deepEqual(paths, [
      'container.zip',
      'nested/sub.log',
      'notime.txt',
      'sample.dlt',
      'text1.log',
      'text2.log',
      'unsupported.bin',
    ]);

    const text1 = output.files.find((item) => item.path === 'text1.log');
    assert.ok(text1 !== undefined);
    assert.equal(text1.category, 'text');
    assert.equal(text1.timeAvailable, true);
    assert.equal(text1.first, '12-21 09:00:00');
    assert.equal(text1.last, '12-21 09:00:05');

    const sub = output.files.find((item) => item.path === 'nested/sub.log');
    assert.ok(sub !== undefined, '子目录递归上报且相对路径含目录段');
    assert.equal(sub.first, '12-21 11:00:00');

    const notime = output.files.find((item) => item.path === 'notime.txt');
    assert.ok(notime !== undefined);
    assert.equal(notime.timeAvailable, false, '无可解析时间显式标记而非推断');
    assert.equal(notime.first, null);

    const bin = output.files.find((item) => item.path === 'unsupported.bin');
    assert.ok(bin !== undefined);
    assert.equal(bin.category, 'unsupported');

    const dlt = output.files.find((item) => item.path === 'sample.dlt');
    assert.ok(dlt !== undefined);
    assert.equal(dlt.category, 'dlt');
    assert.equal(dlt.timeAvailable, true, 'DLT 存储头时间可解析');
    assert.ok(dlt.first !== null && dlt.last !== null);
    assert.ok(dlt.first < dlt.last);

    // 文件项按首条时间升序（引擎时间串定宽）；DLT 的 11 月串最靠前。
    const ordered = output.files
      .filter((item) => item.timeAvailable)
      .map((item) => item.first ?? '');
    assert.deepEqual([...ordered].sort(), ordered, 'files 按首条时间升序');
    assert.equal(output.files[0]?.path, 'sample.dlt');

    // 整体范围 = 各文件项并集：最早为 DLT 存储头时间（2023-11），最晚为 zip 聚合。
    const dltFirst = dlt.first ?? '';
    assert.equal(output.range.first, dltFirst);
    assert.ok(output.range.first.startsWith('11-'), 'DLT 存储头时间落到 11 月');
    assert.equal(output.range.last, '12-23 09:02:00');
  });

  it('容器 entry 范围与聚合并集（引擎端到端）', { timeout: 60000 }, async () => {
    const output = await scanFixture();
    const zip = output.files.find((item) => item.path === 'container.zip');
    assert.ok(zip !== undefined);
    assert.equal(zip.category, 'zip');
    assert.equal(zip.listing, 'directory');
    assert.equal(zip.entries?.length, 2);

    const first = zip.entries?.find((entry) => entry.name === 'first.log');
    assert.ok(first !== undefined);
    assert.equal(first.first, '12-23 08:00:00');
    assert.equal(first.last, '12-23 08:01:00');

    const second = zip.entries?.find((entry) => entry.name === 'second.log');
    assert.ok(second !== undefined);
    assert.equal(second.first, '12-23 09:00:00');
    assert.equal(second.last, '12-23 09:02:00');

    assert.equal(zip.first, '12-23 08:00:00', '容器聚合 = entry 范围并集的最早');
    assert.equal(zip.last, '12-23 09:02:00', '容器聚合 = entry 范围并集的最晚');
    assert.equal(zip.timeAvailable, true);
  });

  it('扫描不改文件与目录（只读边界）', { timeout: 60000 }, async () => {
    const beforeSizes = new Map(
      ['text1.log', 'sample.dlt', 'container.zip'].map((name) => [
        name,
        readFileSync(path.join(root, name)).byteLength,
      ]),
    );
    await scanFixture();
    for (const [name, size] of beforeSizes) {
      assert.equal(readFileSync(path.join(root, name)).byteLength, size, `${name} 未被改动`);
    }
  });

  it('绑定层作业槽位生命周期与重复释放幂等（引擎端到端）', { timeout: 60000 }, async () => {
    const binding = LogcoreBinding.load(DLL_PATH ?? undefined);
    try {
      assert.equal(binding.supportsDirScan, true);
      const slot = binding.beginDirScan(root);
      assert.ok(Number.isInteger(slot) && slot > 0);

      let terminal = false;
      let sawFileEvent = false;
      for (let attempt = 0; attempt < 2000 && !terminal; attempt += 1) {
        const events = binding.pollDirScanEvents(slot);
        for (const event of events) {
          if (event['type'] === 'file') sawFileEvent = true;
          if (event['type'] === 'done' || event['type'] === 'error' || event['type'] === 'cancelled') {
            terminal = true;
          }
        }
        if (!terminal) {
          await new Promise((resolve) => setTimeout(resolve, 20));
        }
      }
      assert.ok(terminal, '扫描应产出终态事件');
      assert.ok(sawFileEvent, '扫描应产出文件事件');

      binding.freeDirScan(slot);
      binding.freeDirScan(slot); // 幂等：槽位已收回时静默。
      assert.equal(binding.disposeAll(), undefined, '残余槽位收口可安全调用');
    } finally {
      binding.shutdown();
    }
  });

  it('引擎门面能力查询不触发加载即返回布尔', { timeout: 60000 }, async () => {
    const supported = await (engine as LogcoreEngine).dirScanSupported();
    assert.equal(supported, true);
  });
});
