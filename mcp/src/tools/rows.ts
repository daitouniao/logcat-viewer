import { z } from 'zod';

import { ToolErrorCode } from '../contract.js';
import { ToolError } from '../tool-error.js';
import { isEmptyCondition } from './search.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

/** 单行消息文本上限（design D7：固定值不入参，超限截断并显式标记）。 */
export const MAX_TEXT_CHARS = 2000;

/** 页大小上限（design D7：缺省 500、上限 2000，超限拒绝不静默截断）。
 *  供 context 工具复用为单侧窗口上限与分批读取批大小（上限口径单一事实源）。 */
export const MAX_PAGE_ROWS = 2000;

export const rowSchema = z
  .object({
    /** 行号（1 基，与文档总行数口径一致）。 */
    line: z.number().int().nonnegative(),
    level: z.number().int(),
    pid: z.number().int(),
    tid: z.number().int(),
    tag: z.union([z.null(), z.string()]),
    text: z.string(),
    /** 该行在当前文档中的标记状态（含文档打开时从侧车恢复的标记）。 */
    marked: z.boolean(),
  })
  .passthrough();

/** context 窗口行记录形状：与 rows 行记录一致但不含 marked（决策 2026-11-29：context 不加标记字段）。 */
export const contextRowSchema = rowSchema.omit({ marked: true });

export const rowsOutputSchema = z.object({
  rows: z.array(rowSchema),
  /** 本次实际起始行号（正向为负数换算后的结果；反向为首个返回行的行号，空页为终点行）。 */
  start: z.number().int(),
  returned: z.number().int().nonnegative(),
  /** 命中总数（仅 filter 模式提供）。 */
  hitCount: z.union([z.null(), z.number().int().nonnegative()]),
  elapsedMs: z.number().nonnegative(),
});

export type RowsOutput = z.infer<typeof rowsOutputSchema>;

export const rowsInputSchema = z.object({
  /** 文档标识；缺省作用于当前驻留文档（design D7）。 */
  doc: z.string().optional(),
  /** 起始行号（1 基）；缺省自首行；负数自尾部倒数（-N = 自倒数第 N 行起）；0 非法。与 end 互斥。 */
  start: z.number().int().optional(),
  /**
   * 排他终点行号（1 基）；与 start 互斥。返回行集中文档行号小于该终点行的行中
   * 自终点向前计数的页，页内升序；终点行本身不返回。终点为 1 时返回空页；
   * 终点越界（大于总行数）时返回行集末段。非整数、0 或负数非法。
   */
  end: z.number().int().optional(),
  /** 页大小；缺省 500，上限 2000，超限拒绝。 */
  count: z.number().int().positive().max(MAX_PAGE_ROWS).optional(),
  /**
   * 过滤条件（形状同 "search" 的 query，按列分键、原样透传）。缺省对全
   * 文档行分页；携带时对命中行集分页——正向返回文档行号 ≥ start 的前 count
   * 条命中行（行号锚点语义），反向返回文档行号 < end 的末尾命中行，
   * "hitCount" 为命中总数。
   */
  filter: z.record(z.string(), z.unknown()).optional(),
});

export const rowsToolTitle = 'Read log rows with paging';

export const rowsToolDescription =
  'Read rows from the open document with paging. Forward paging: "start" (1-based line ' +
  'number; negative counts from the end, e.g. -50 reads the last 50 rows; 0 is invalid). ' +
  'Backward paging: "end" (exclusive 1-based line number; mutually exclusive with "start") ' +
  'returns the page of rows immediately before that line, in ascending order — useful for ' +
  'stepping backwards through a filtered hit set. With "filter" (same column-keyed shape as ' +
  '"search", including regex mode and "markedOnly"): pages over matching rows only, plus ' +
  '"hitCount" (total matches) — combine with "search" to count first, then page through ' +
  'hits by line number in either direction. "markedOnly": true matches rows marked in the ' +
  'document; marks come from the companion mark file restored when the document was opened ' +
  '(written by a desktop shell session — this server never writes marks). A document ' +
  'without restorable marks yields 0 hits; check "markedCount" via "list" first. An empty ' +
  '"filter" (no valid condition) is rejected with an error rather than falling back to ' +
  'paging all rows. Each row carries its line number, level, pid/tid, tag, the raw line ' +
  'text and "marked" (whether the row carries a mark). Message text longer than the server ' +
  'limit is truncated and flagged ("truncated": true with "originalLength"). To read the ' +
  'surrounding lines of a specific hit, prefer the "context" tool; to write a hit set to a ' +
  'file when it is too large to page, use "export". Page size defaults to ' +
  '500 and is capped at 2000.';

/** 截断单行消息文本并追加显式标记（design D7：截断必须可观察）。
 *  context 工具复用同一截断口径（行记录形状一致）。 */
export function truncateRow(row: Record<string, unknown>): Record<string, unknown> {
  const text = typeof row['text'] === 'string' ? row['text'] : '';
  if (text.length <= MAX_TEXT_CHARS) return row;
  return {
    ...row,
    text: text.slice(0, MAX_TEXT_CHARS),
    truncated: true,
    originalLength: text.length,
  };
}

export function createRowsTool(manager: DocumentManager): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args: Record<string, unknown>, ctx: ToolContext): Promise<RowsOutput>;
} {
  return {
    name: 'rows',
    title: rowsToolTitle,
    description: rowsToolDescription,
    inputSchema: rowsInputSchema,
    outputSchema: rowsOutputSchema,
    async handle(args, ctx) {
      const start = typeof args['start'] === 'number' ? args['start'] : undefined;
      if (start === 0) {
        throw new ToolError(
          ToolErrorCode.Failed,
          'start must be a positive line number or a negative tail offset (0 is invalid)',
        );
      }
      const end = typeof args['end'] === 'number' ? args['end'] : undefined;
      if (end !== undefined) {
        if (!Number.isInteger(end) || end < 1) {
          throw new ToolError(
            ToolErrorCode.Failed,
            'end must be an integer line number >= 1 (exclusive; the end row itself is not returned)',
          );
        }
        if (start !== undefined) {
          throw new ToolError(
            ToolErrorCode.Failed,
            '"start" and "end" are mutually exclusive; pass exactly one of them',
          );
        }
      }
      const filter = (args['filter'] ?? undefined) as Record<string, unknown> | undefined;
      if (filter !== undefined && isEmptyCondition(filter)) {
        throw new ToolError(
          ToolErrorCode.Failed,
          'The query contains no match condition; "rows" paginates filtered hits only ' +
            '(omit "filter" to page over all document rows)',
        );
      }

      const resident = manager.current();
      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;
      if (docId !== undefined && (resident === null || resident.docId !== docId)) {
        throw new ToolError(ToolErrorCode.DocNotFound, `No open document matches doc id: ${docId}`);
      }

      const count = typeof args['count'] === 'number' ? args['count'] : 500;
      const openCtx: OpenContext = { signal: ctx.signal };

      const result = await manager.rows({ start, end, count, filter }, openCtx);
      return {
        rows: result.rows.map(truncateRow) as RowsOutput['rows'],
        start: result.start,
        returned: result.returned,
        hitCount: result.hitCount,
        elapsedMs: result.elapsedMs,
      };
    },
  };
}
