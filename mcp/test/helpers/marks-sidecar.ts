/**
 * 标记侧车（.lcm）测试夹具（design D6）。
 *
 * 格式与恢复口径以引擎为事实源：marks_persist.rs 的 encode/decode 与
 * load_into（头指纹 + 文件未变短 + 逐条行偏移复验）、sidecar.rs 的
 * derive_marks_name、identity.rs 的 fnv1a 头指纹（首 64KB 采样）。
 * 引擎格式单测（marks_persist_* / identity_*）为同步依赖：格式变更时本
 * 夹具随之更新。仅覆盖测试夹具所需的路径形状（ASCII 文件名、日志以
 * 单个 '\n' 分行、行内容不含换行）。
 */
import { mkdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const FNV_OFFSET = 14695981039346656037n;
const FNV_PRIME = 1099511628211n;
/** 与引擎 identity.rs 的 FINGERPRINT_BYTES 一致（头指纹采样长度）。 */
const FINGERPRINT_BYTES = 64 * 1024;
/** 与引擎 sidecar.rs 的 MAX_PREFIX_LEN 一致。 */
const MAX_PREFIX_LEN = 24;

/** fnv1a-64（与引擎 identity.rs 同参数：偏移基与素数一致，64 位环绕乘）。 */
export function fnv1a64(bytes: Uint8Array): bigint {
  let hash = FNV_OFFSET;
  for (const byte of bytes) {
    hash ^= BigInt(byte);
    hash = BigInt.asUintN(64, hash * FNV_PRIME);
  }
  return hash;
}

/** 引擎 derive_marks_name 的 JS 复刻：`<前缀>_<fnv1a(大写规范化路径) 十六位>.lcm`。 */
function deriveMarksName(sourcePath: string): string {
  const normalized = sourcePath.replace(/\//g, '\\');
  const base = normalized.split('\\').pop() ?? normalized;
  const dot = base.lastIndexOf('.');
  const stem = dot > 0 ? base.slice(0, dot) : base;
  let prefix = '';
  for (const ch of stem) {
    if (prefix.length >= MAX_PREFIX_LEN) break;
    prefix += /[a-zA-Z0-9]/.test(ch) ? ch : '_';
  }
  const hash = fnv1a64(Buffer.from(normalized.toUpperCase(), 'utf8'));
  return `${prefix === '' ? 'log' : prefix}_${hash.toString(16).padStart(16, '0')}.lcm`;
}

/** 引擎侧车文件定位（与 writeMarksSidecar 的落盘位置一致）。 */
export function sidecarPathFor(logPath: string, cacheDir: string): string {
  return join(cacheDir, deriveMarksName(logPath));
}

/**
 * 生成夹具日志的标记侧车。
 *
 * `lineByteLengths[i]` 为第 i 行（0 基）的 UTF-8 字节长度，行间以单个 '\n'
 * 分隔、文件以 '\n' 结尾（与 log-access 夹具写法一致）；引擎恢复校验按
 * 「行起始字节偏移 + 行字节长（不含换行）」逐条复验。`markedRows` 为 1 基
 * 行号（内部转 0 基且升序写入）。返回侧车文件路径。
 */
export function writeMarksSidecar(
  logPath: string,
  cacheDir: string,
  lineByteLengths: number[],
  markedRows: number[],
): string {
  mkdirSync(cacheDir, { recursive: true });
  const content = readFileSync(logPath);
  const size = statSync(logPath).size;
  const headHash = fnv1a64(content.subarray(0, Math.min(FINGERPRINT_BYTES, content.length)));

  const rows = [...new Set(markedRows)].sort((a, b) => a - b);
  const header = Buffer.alloc(32);
  header.write('LCMM', 0, 'latin1');
  header.writeInt32LE(1, 4);
  header.writeBigUInt64LE(BigInt(size), 8);
  header.writeBigUInt64LE(headHash, 16);
  header.writeUInt32LE(lineByteLengths.length, 24);
  header.writeUInt32LE(rows.length, 28);

  const chunks: Buffer[] = [header];
  for (const row of rows) {
    let offs = 0;
    for (let i = 0; i < row - 1; i += 1) offs += (lineByteLengths[i] ?? 0) + 1;
    const entry = Buffer.alloc(16);
    entry.writeUInt32LE(row - 1, 0);
    entry.writeBigInt64LE(BigInt(offs), 4);
    entry.writeInt32LE(lineByteLengths[row - 1] ?? 0, 12);
    chunks.push(entry);
  }

  const target = sidecarPathFor(logPath, cacheDir);
  writeFileSync(target, Buffer.concat(chunks));
  return target;
}
