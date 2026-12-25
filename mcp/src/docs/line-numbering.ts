/**
 * 对外行号口径（physical-line-number design §2.3 / §2.4）。
 *
 * 引擎内部一律以 0 基文档行号工作；对外行号由源决定：
 * - 文本源：0 基物理行号，空行与横幅行占号（同一行与编辑器行号恒差 1）；
 * - 无物理行源（二进制 DLT、压缩包内二进制 DLT、实时采集流）：0 基文档行号。
 *
 * 换算集中在文档管理层：入口把对外行号换算为文档行号，出口把文档行号换回
 * 对外行号。缺键（旧引擎）或形状不符时回退文档行号，换算是恒等映射。
 */

export interface LineNumbering {
  /** 是否按物理行计号。 */
  physical: boolean;
  /** 未成记录的物理行区间（0 基闭区间，升序、互不重叠且不相邻）。 */
  skipped: Array<readonly [number, number]>;
}

/** 回退文档行号（换算恒等）。 */
export const DOCUMENT_NUMBERING: LineNumbering = { physical: false, skipped: [] };

/** `descriptor.lineNumbering` → 换算口径；缺键、非 physical 或区间形状不符一律回退。 */
export function parseLineNumbering(descriptor: Record<string, unknown>): LineNumbering {
  const raw = descriptor['lineNumbering'];
  if (typeof raw !== 'object' || raw === null) return DOCUMENT_NUMBERING;
  const record = raw as Record<string, unknown>;
  if (record['mode'] !== 'physical') return DOCUMENT_NUMBERING;
  const skipped = record['skippedRanges'];
  if (skipped === undefined) return { physical: true, skipped: [] };
  if (!Array.isArray(skipped)) return DOCUMENT_NUMBERING;
  const ranges: Array<readonly [number, number]> = [];
  for (const entry of skipped) {
    if (!Array.isArray(entry) || entry.length !== 2) return DOCUMENT_NUMBERING;
    const [start, end] = entry as [unknown, unknown];
    if (
      typeof start !== 'number' ||
      typeof end !== 'number' ||
      !Number.isInteger(start) ||
      !Number.isInteger(end) ||
      start < 0 ||
      end < start
    ) {
      return DOCUMENT_NUMBERING;
    }
    ranges.push([start, end]);
  }
  return { physical: true, skipped: ranges };
}

/** 严格小于给定对外行号的跳过物理行数。 */
function skippedBelow(numbering: LineNumbering, line: number): number {
  let count = 0;
  for (const [start, end] of numbering.skipped) {
    if (start >= line) break;
    count += Math.min(end, line - 1) - start + 1;
  }
  return count;
}

/** 文档行号（0 基）→ 对外行号。 */
export function toDisplayLine(numbering: LineNumbering, docRow: number): number {
  if (!numbering.physical) return docRow;
  let line = docRow;
  for (const [start, end] of numbering.skipped) {
    if (line < start) break;
    line += end - start + 1;
  }
  return line;
}

/**
 * 对外行号 → 文档行号（0 基）：扣除严格小于该行的跳过物理行。落在空行上的行号
 * 收敛到其后首条记录（上下文窗口允许锚点落空行，按窗口区间取记录）。
 */
export function toDocumentRow(numbering: LineNumbering, line: number): number {
  if (line <= 0 || !numbering.physical) return Math.max(0, line);
  return line - skippedBelow(numbering, line);
}

/** 末条记录的对外行号；空文档为 null。 */
export function lastDisplayLine(numbering: LineNumbering, rowCount: number): number | null {
  if (rowCount <= 0) return null;
  return toDisplayLine(numbering, rowCount - 1);
}

/** 该对外行号是否为未成记录的物理行（空行 / 横幅行）。 */
export function isSkippedLine(numbering: LineNumbering, line: number): boolean {
  if (!numbering.physical || line < 0) return false;
  for (const [start, end] of numbering.skipped) {
    if (line < start) return false;
    if (line <= end) return true;
  }
  return false;
}
