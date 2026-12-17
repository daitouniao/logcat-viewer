/**
 * 引擎页缓冲（布局 v4）解码。
 *
 * `logcore_page` / `logcore_query_page` 产出的不是 JSON，而是引擎分配的
 * 二进制缓冲：56 字节头 + 每行 96 字节记录 + 八段字符串表 + 文本块。
 * 布局由 `crates/core/src/page.rs` 定义，本文件是对应的宿主侧解码。
 *
 * 行记录里的 `textOff` 指向末尾文本块中该行的原始行内容（从源文件按装载
 * 快照回读的整行，不含行尾符）。
 */

export const MAGIC = 0x4741504c; // "LPAG" 小端
export const VERSION = 4;
export const HEADER_BYTES = 56;
export const ROW_RECORD_BYTES = 96;

/** 行标志位：bit0 崩溃、bit1 已标记、bit2 会话存在、bit3 DLT 相对时间戳存在。 */
const FLAG_CRASH = 0x01;
const FLAG_MARKED = 0x02;
const FLAG_SESSION = 0x04;
const FLAG_TM = 0x08;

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
  /** DLT ECU 列现值（扩展头 WEID 优先，其次存储头）；非 DLT 行或缺失为 null。 */
  ecu: string | null;
  /** DLT 应用标识；非 DLT 行或缺失为 null。 */
  apid: string | null;
  /** DLT 上下文标识；非 DLT 行或缺失为 null；命中上下文注册映射时为映射长名。 */
  ctid: string | null;
  /** DLT 消息类型名；非 DLT 行或缺失为 null。 */
  type: string | null;
  /** DLT 消息子类型名；非 DLT 行或缺失为 null。 */
  subtype: string | null;
  /** DLT 会话号；无扩展头或非 DLT 行为 null（0 是有效会话号）。 */
  session: number | null;
  /** DLT 消息计数；非 DLT 行为 0。 */
  mcnt: number;
  /** DLT Noar；非 DLT 行为 0。 */
  noar: number;
  /** DLT 时间戳的整数秒（自 UTC 纪元的秒）；二进制 DLT 源清零，非 DLT 行或缺失为 0。 */
  tsSecs: number;
  /** DLT 时间戳的微秒部分；二进制 DLT 源清零，非 DLT 行或缺失为 0。 */
  tsMicros: number;
  /**
   * DLT 标准头扩展相对时间戳（0.1 毫秒计数）；仅二进制解码 DLT 源填充，
   * 其余源为 0（存在标志另行承载，0 是有效计数）。
   */
  tm: number;
  /** 相对时间戳存在标志；与 tm 并列承载（design D3）。 */
  hasTm: boolean;
  /**
   * 时间戳列文本（design D2）：有相对时间戳为 `分:秒.四位小数`（分不封顶），
   * 否则数值时间戳 `秒.微秒`（外部导出文本源）；两者皆无取 null，由调用方不下发。
   */
  timestamp: string | null;
  /** 该行原始文本（整行，不含行尾符）。 */
  text: string;
}

export class PageLayoutError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'PageLayoutError';
  }
}

/**
 * 页布局版本不符（宿主与引擎不同代）的失败（design D2）。
 *
 * 单独成类是为了让调用层能识别出「不同代」这一根因，并据此构造带
 * 「实际产物路径 + 期望版本 + 实际版本」的可定位失败，而不是笼统的
 * 解码异常——两者在错误通道上不同（前者为引擎句柄失效，后者为普通失败）。
 */
export class PageLayoutVersionError extends PageLayoutError {
  /** 宿主期望的页布局版本。 */
  readonly expectedVersion: number;
  /** 引擎产物实际携带的页布局版本。 */
  readonly actualVersion: number;

  constructor(expectedVersion: number, actualVersion: number) {
    super(
      `Page buffer layout version mismatch: host expects v${expectedVersion}, engine produced v${actualVersion}`,
    );
    this.name = 'PageLayoutVersionError';
    this.expectedVersion = expectedVersion;
    this.actualVersion = actualVersion;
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
 * 由引擎下发的整数秒 / 微秒派生时间戳文本（design D3/D5）。
 *
 * 形态 `秒.微秒`，微秒零填充六位、不做时区换算；两字段皆为 0 表示该行无
 * 时间戳（非 DLT 源或缺失），派生为 null，由调用方决定不下发。
 */
function deriveTimestamp(secs: number, micros: number): string | null {
  if (secs === 0 && micros === 0) return null;
  return `${secs}.${String(micros).padStart(6, '0')}`;
}

/**
 * DLT 相对时间戳换算（design D2）：`分:秒.四位小数`，分不封顶、秒两位、小数四位；
 * 1 计数 = 0.1 毫秒 = 0.0001 秒，四位小数与计数的原生分辨率一一对应（零信息损失）。
 * 例：计数 72453 → `0:07.2453`，54000000 → `90:00.0000`。
 */
export function deriveTmTimestamp(tm: number): string {
  const minutes = Math.floor(tm / 600_000);
  const seconds = Math.floor(tm / 10_000) % 60;
  const frac = tm % 10_000;
  return `${minutes}:${String(seconds).padStart(2, '0')}.${String(frac).padStart(4, '0')}`;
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
    throw new PageLayoutError('Page buffer shorter than layout v4 header');
  }
  if (readU32(bytes, 0) !== MAGIC) {
    throw new PageLayoutError('Page buffer magic mismatch');
  }
  const version = readU32(bytes, 4);
  if (version !== VERSION) {
    // 不同代：带上双方版本号，供上层构造可定位失败（design D2）。
    throw new PageLayoutVersionError(VERSION, version);
  }

  const rowCount = readU32(bytes, 8);
  const tagCount = readU32(bytes, 16);
  const excCount = readU32(bytes, 20);
  const pkgCount = readU32(bytes, 24);
  const textBytes = readU64(bytes, 28);
  const ecuCount = readU32(bytes, 36);
  const apidCount = readU32(bytes, 40);
  const ctidCount = readU32(bytes, 44);
  const typeCount = readU32(bytes, 48);
  const subtypeCount = readU32(bytes, 52);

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
  const ecus = decodeStringTable(bytes, cursor, ecuCount);
  const apids = decodeStringTable(bytes, cursor, apidCount);
  const ctids = decodeStringTable(bytes, cursor, ctidCount);
  const types = decodeStringTable(bytes, cursor, typeCount);
  const subtypes = decodeStringTable(bytes, cursor, subtypeCount);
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
    const flags = bytes[base + 5]!;
    const crashKind = (flags & FLAG_CRASH) !== 0 ? bytes[base + 6]! : null;
    const pid = readI32(bytes, base + 8);
    const tid = readI32(bytes, base + 12);
    const messageOffset = readU32(bytes, base + 16);
    const textOff = readU64(bytes, base + 28);
    const textLen = readU32(bytes, base + 36);
    const tagRef = readU32(bytes, base + 40);
    const excRef = readU32(bytes, base + 44);
    const pkgRef = readU32(bytes, base + 48);
    const ecuRef = readU32(bytes, base + 52);
    const apidRef = readU32(bytes, base + 56);
    const ctidRef = readU32(bytes, base + 60);
    const typeRef = readU32(bytes, base + 64);
    const subtypeRef = readU32(bytes, base + 68);
    const sessionValue = readU32(bytes, base + 72);
    const tsSecs = readU64(bytes, base + 80);
    const tsMicros = readU32(bytes, base + 88);
    const hasTm = (flags & FLAG_TM) !== 0;
    const tm = readU32(bytes, base + 92);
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
      ecu: ecuRef === NO_REF ? null : (ecus[ecuRef] ?? null),
      apid: apidRef === NO_REF ? null : (apids[apidRef] ?? null),
      ctid: ctidRef === NO_REF ? null : (ctids[ctidRef] ?? null),
      type: typeRef === NO_REF ? null : (types[typeRef] ?? null),
      subtype: subtypeRef === NO_REF ? null : (subtypes[subtypeRef] ?? null),
      session: (flags & FLAG_SESSION) !== 0 ? sessionValue : null,
      mcnt: bytes[base + 76]!,
      noar: bytes[base + 77]!,
      tsSecs,
      tsMicros,
      tm,
      hasTm,
      timestamp: hasTm ? deriveTmTimestamp(tm) : deriveTimestamp(tsSecs, tsMicros),
      text: decoder.decode(bytes.subarray(textStartAt, textStartAt + textLen)),
    });
  }
  return rows;
}
