/**
 * 引擎页缓冲（布局 v1）解码。
 *
 * `logcore_page` / `logcore_query_page` 产出的不是 JSON，而是引擎分配的
 * 二进制缓冲：36 字节头 + 每行 52 字节记录 + 三段字符串表 + 文本块。
 * 布局由 `crates/core/src/page.rs` 定义，本文件是对应的宿主侧解码。
 *
 * 行记录里的 `textOff` 指向末尾文本块中该行的原始行内容（从源文件按装载
 * 快照回读的整行，不含行尾符）。
 */

export const MAGIC = 0x4741504c; // "LPAG" 小端
export const VERSION = 1;
export const HEADER_BYTES = 36;
export const ROW_RECORD_BYTES = 52;

/** 解码出的单行记录：引擎列字段 + 该行原始文本。 */
export interface DecodedRow {
  /** 文档行号（引擎 0 基原值；对外 1 基换算由调用方收口）。 */
  engineRow: number;
  level: number;
  pid: number;
  tid: number;
  /** 标签列；引擎未承载时为 null。 */
  tag: string | null;
  /** 消息在原始行内的起始偏移（列还原用，原样透传）。 */
  messageOffset: number;
  /** 崩溃种类；非崩溃行为 null。 */
  crashKind: number | null;
  /** 异常类名；引擎未承载时为 null。 */
  exception: string | null;
  /** 进程名；引擎未承载时为 null。 */
  pkg: string | null;
  /** 该行原始文本（整行，不含行尾符）。 */
  text: string;
}

export class PageLayoutError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'PageLayoutError';
  }
}

function readU32(bytes: Uint8Array, offset: number): number {
  return (
    bytes[offset]! |
    (bytes[offset + 1]! << 8) |
    (bytes[offset + 2]! << 16) |
    (bytes[offset + 3]! << 24)
  ) >>> 0;
}

function readU64(bytes: Uint8Array, offset: number): number {
  const low = readU32(bytes, offset);
  const high = readU32(bytes, offset + 4);
  return low + high * 0x1_0000_0000;
}

function readI32(bytes: Uint8Array, offset: number): number {
  return readU32(bytes, offset) | 0;
}

/**
 * 解码字符串表：紧挨的若干条 {len u32, bytes}，无表级计数前缀——条数在
 * 页头（tagCount / excCount / pkgCount），由调用方传入。
 */
function decodeStringTable(
  bytes: Uint8Array,
  cursor: { offset: number },
  count: number,
): (string | null)[] {
  const values: (string | null)[] = [];
  const decoder = new TextDecoder('utf-8', { fatal: false });
  for (let index = 0; index < count; index += 1) {
    const len = readU32(bytes, cursor.offset);
    cursor.offset += 4;
    const slice = bytes.subarray(cursor.offset, cursor.offset + len);
    cursor.offset += len;
    values.push(decoder.decode(slice));
  }
  return values;
}

/**
 * 解码整页缓冲。
 *
 * 头部幻数与版本不符、或各段长度与总长不一致均视为布局错误抛出——
 * 这只可能来自引擎版本错配，属于编程错误而非工具失败。
 */
export function decodePage(bytes: Uint8Array): DecodedRow[] {
  if (bytes.length < HEADER_BYTES) {
    throw new PageLayoutError('Page buffer shorter than layout v1 header');
  }
  if (readU32(bytes, 0) !== MAGIC) {
    throw new PageLayoutError('Page buffer magic mismatch');
  }
  if (readU32(bytes, 4) !== VERSION) {
    throw new PageLayoutError('Page buffer layout version mismatch');
  }

  const rowCount = readU32(bytes, 8);
  const tagCount = readU32(bytes, 16);
  const excCount = readU32(bytes, 20);
  const pkgCount = readU32(bytes, 24);
  const textBytes = readU64(bytes, 28);

  const expected =
    HEADER_BYTES + rowCount * ROW_RECORD_BYTES + Number(textBytes);
  // 字符串表长度要到读完后才能对账，先做总长下限校验。
  if (bytes.length < expected) {
    throw new PageLayoutError('Page buffer truncated');
  }

  const rowsStart = HEADER_BYTES;
  const stringsStart = rowsStart + rowCount * ROW_RECORD_BYTES;
  const cursor = { offset: stringsStart };
  const tags = decodeStringTable(bytes, cursor, tagCount);
  const excs = decodeStringTable(bytes, cursor, excCount);
  const pkgs = decodeStringTable(bytes, cursor, pkgCount);
  const textStart = cursor.offset;

  if (bytes.length !== textStart + Number(textBytes)) {
    throw new PageLayoutError('Page buffer string table length mismatch');
  }

  const NO_REF = 0xffff_ffff;
  const decoder = new TextDecoder('utf-8', { fatal: false });
  const rows: DecodedRow[] = [];
  for (let index = 0; index < rowCount; index += 1) {
    const base = rowsStart + index * ROW_RECORD_BYTES;
    const docRow = readU32(bytes, base);
    const level = bytes[base + 4]!;
    const hasCrash = bytes[base + 5] !== 0;
    const crashKind = hasCrash ? bytes[base + 6]! : null;
    const pid = readI32(bytes, base + 8);
    const tid = readI32(bytes, base + 12);
    const messageOffset = readU32(bytes, base + 16);
    const textOff = readU64(bytes, base + 28);
    const textLen = readU32(bytes, base + 36);
    const tagRef = readU32(bytes, base + 40);
    const excRef = readU32(bytes, base + 44);
    const pkgRef = readU32(bytes, base + 48);

    const textStartAt = textStart + Number(textOff);
    rows.push({
      engineRow: docRow,
      level,
      pid,
      tid,
      tag: tagRef === NO_REF ? null : (tags[tagRef] ?? null),
      messageOffset,
      crashKind,
      exception: excRef === NO_REF ? null : (excs[excRef] ?? null),
      pkg: pkgRef === NO_REF ? null : (pkgs[pkgRef] ?? null),
      text: decoder.decode(bytes.subarray(textStartAt, textStartAt + textLen)),
    });
  }
  return rows;
}
