import { z } from 'zod';

import { ToolErrorCode, withErrorEnvelope } from '../contract.js';
import { ToolError } from '../tool-error.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import { MAX_BATCH_MARKS } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';
import { logFilterSchema } from './search.js';
import { hasValidCondition, validateFilter, FILTER_SHAPE_HINT } from './filter-condition.js';

/** 引擎标记行号上限（u32 口径；超过即参数错误，避免引擎侧类型转换噪音）。 */
const MAX_ENGINE_ROW = 0xffff_ffff;

export const marksOutputSchema = z.object({
  /** 本次执行的写入或导航动作。 */
  action: z.enum([
    'mark',
    'unmark',
    'markByFilter',
    'unmarkByFilter',
    'listMarks',
    'clear',
    'next',
    'prev',
  ]),
  /** 导航命中的标记行号（0 基对外行号）；写入动作与无导航结果时为 null。 */
  row: z.union([z.null(), z.number().int().nonnegative()]),
  /**
   * 本次实际发生状态变化的行数：动作前后文档标记总数的差值（幂等重放为 0）。
   * 清空与导航动作为 null。
   */
  written: z.union([z.null(), z.number().int().nonnegative()]),
  /** 当前全部标记行号（0 基对外行号，升序）；仅 listMarks 携带。 */
  rows: z.array(z.number().int().nonnegative()).optional(),
  /** 文档当前标记总数（动作执行后的实时值）。 */
  markedCount: z.number().int().nonnegative(),
  elapsedMs: z.number().nonnegative(),
});

export type MarksOutput = z.infer<typeof marksOutputSchema>;

const rangeSchema = z
  .object({
    /** 区间起点（0 基对外行号，含端点）。 */
    from: z.number().int().min(0).describe('区间起点（0 基整数，含端点）'),
    /** 区间终点（0 基对外行号，含端点，须 >= from 且不超过末条行号）。 */
    to: z
      .number()
      .int()
      .min(0)
      .describe('区间终点（0 基整数，含端点，须不小于 from 且不超过末条行号）'),
  })
  .strict()
  .describe('目标行号区间（含两端端点）；mark / unmark 与 row 二选一');

export const marksInputSchema = z
  .object({
    /** 文档标识；缺省作用于活跃文档（会话内最近打开的文档）。 */
    doc: z.string().optional().describe('文档标识；缺省作用于活跃文档（会话内最近打开的文档）'),
    /** 动作：mark / unmark 需携带 row 或 range（二选一）；markByFilter / unmarkByFilter 需携带 filter；clear、listMarks 无需行号；next / prev 可选携带 anchor。 */
    action: z
      .enum(['mark', 'unmark', 'markByFilter', 'unmarkByFilter', 'listMarks', 'clear', 'next', 'prev'])
      .describe(
        '动作：mark / unmark 需携带 row 或 range（二选一）；markByFilter / unmarkByFilter 需携带 filter；clear、listMarks 无需行号；next / prev 可选携带 anchor',
      ),
    /** 目标行号（0 基对外行号）；mark / unmark 与 range 二选一。 */
    row: z
      .number()
      .int()
      .optional()
      .describe('目标行号（0 基整数；文本源为物理行号，与编辑器行号恒差 1）；mark / unmark 与 range 二选一'),
    /** 目标行号区间（含端点，可选）；mark / unmark 与 row 二选一。 */
    range: rangeSchema.optional(),
    /**
     * 匹配条件：与 "search" 的 query 同一形状与有效性口径；markByFilter /
     * unmarkByFilter 必填，其余动作不接受。命中行数超过单次批量上限时拒绝。
     */
    filter: logFilterSchema
      .optional()
      .describe(
        '匹配条件：形状与 "search" 的 query 一致（至少含一个有效条件，空条件被拒绝），原样透传引擎；markByFilter / unmarkByFilter 必填，命中行数超过单次批量上限时拒绝并提示先计数',
      ),
    /** 导航锚点行号（0 基对外行号整数，可为负数或超出末条行号，按定位语义执行）；next / prev 可选。 */
    anchor: z
      .number()
      .int()
      .optional()
      .describe('导航锚点行号（0 基整数，可为负数或超出末条行号，按定位语义执行）；next / prev 动作可选'),
  })
  .strict();

export const marksToolTitle = 'Mark log rows, batch-mark by range or filter, and navigate marks';

export const marksToolDescription =
  'Mark or unmark rows and navigate between marks. Every line number here is a 0-based ' +
  'external line number: for text sources it is the 0-based PHYSICAL line number (blank ' +
  'lines and banners keep their numbers, so it is the editor line number minus one), for ' +
  'sources without physical lines (binary DLT, DLT inside an archive, live capture) it is ' +
  'the 0-based document row number. Single-row write: "action": ' +
  '"mark"/"unmark" with "row" (0-based line number; a blank or banner line has no record ' +
  'and is rejected). Batch by range: the same ' +
  'actions with "range": {"from","to"} (both endpoints included, 0-based, ' +
  '"to" must not exceed the last line; lines inside the range that are not records are ' +
  'skipped) instead of "row" — "row" and "range" ' +
  'are mutually exclusive. Batch by filter: "action": "markByFilter"/' +
  '"unmarkByFilter" with "filter" in the same shape as the "search" query ' +
  '(at least one valid condition is required; an empty condition is rejected ' +
  'rather than treated as "every row"). Batch actions ("range" or "filter") ' +
  'are rejected with TOOL_FAILED when the target row count exceeds the ' +
  'single-call limit of ' +
  String(MAX_BATCH_MARKS) +
  ' — nothing is written on rejection; count the hits with "search" first ' +
  'and split the work. Writes are idempotent: re-marking a marked row or ' +
  'unmarking an unmarked row succeeds without changing the total, so batch ' +
  'actions are safe to retry after a mid-way failure. Clear all marks with ' +
  '"action": "clear". Return the full ascending list of marked rows with ' +
  '"action": "listMarks" (empty array when none; rejected with TOOL_FAILED ' +
  'when the document has more than ' +
  String(MAX_BATCH_MARKS) +
  ' marks — read them via "rows" with a filter {"markedOnly": true} instead). ' +
  'Navigate between marked rows with "action": "next"/"prev" — the smallest ' +
  'mark greater than "anchor" or the largest mark smaller than it; navigation ' +
  'is strictly exclusive, the anchor itself is never returned. The optional ' +
  '"doc" names the document whose mark set is addressed — it defaults to the ' +
  'active document (the one opened most recently in this session; several ' +
  'documents can stay resident and are listed by "list"), and an identifier ' +
  'that matches no resident document (closed, evicted, or never opened) fails ' +
  'with TOOL_DOC_NOT_FOUND. Navigation always operates on the CURRENT mark set ' +
  '(marks restored at open plus any marks written in this session); without ' +
  '"anchor", "next" returns the first mark and "prev" returns the last one. ' +
  'Writes only affect the mark set — the log file itself is never modified. ' +
  'Each result carries "markedCount" (total marks after the action), ' +
  '"written" (rows whose state actually changed in this call — the difference ' +
  'in the mark total before and after the action; re-marking an already-marked ' +
  'row or unmarking an unmarked row succeeds but reports 0; null for ' +
  'clear/navigation) and "rows" (the ' +
  'ascending mark list, "listMarks" only). Integer anchors beyond the document ' +
  'bounds (including negative) are valid and follow the navigation semantics; ' +
  'only non-integers are rejected. A navigation miss returns "row": null ' +
  'rather than an error. Marks made here are visible to "rows"/"search" ' +
  'filters ("markedOnly") immediately; persistence to the companion mark file ' +
  'is handled asynchronously by the log engine — marks become restorable ' +
  'across sessions shortly after being written, persistence is best-effort, ' +
  'and its failures are not reported as errors on the write itself. "list" ' +
  'reports the same current mark total ("markedCount"). ' + FILTER_SHAPE_HINT;

export function createMarksTool(manager: DocumentManager): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args: Record<string, unknown>, ctx: ToolContext): Promise<MarksOutput>;
} {
  return {
    name: 'marks',
    title: marksToolTitle,
    description: marksToolDescription,
    inputSchema: marksInputSchema,
    outputSchema: withErrorEnvelope(marksOutputSchema),
    async handle(args, ctx) {
      const action = args['action'] as
        | 'mark'
        | 'unmark'
        | 'markByFilter'
        | 'unmarkByFilter'
        | 'listMarks'
        | 'clear'
        | 'next'
        | 'prev';
      const openCtx: OpenContext = { signal: ctx.signal };
      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;
      const row = typeof args['row'] === 'number' ? args['row'] : undefined;
      const range = args['range'] as { from: number; to: number } | undefined;
      const filter = args['filter'] as Record<string, unknown> | undefined;

      // 参数组合守卫（spec：动作与目标的搭配错配一律参数错误，先于引擎触碰）。
      const takesTarget = action === 'mark' || action === 'unmark';
      const takesFilter = action === 'markByFilter' || action === 'unmarkByFilter';
      const isNavigation = action === 'next' || action === 'prev';
      if (!takesTarget && !takesFilter && (row !== undefined || range !== undefined)) {
        throw new ToolError(
          ToolErrorCode.Failed,
          `Action "${action}" accepts neither "row" nor "range"`,
        );
      }
      if (!takesFilter && filter !== undefined) {
        throw new ToolError(
          ToolErrorCode.Failed,
          `Action "${action}" does not accept "filter"`,
        );
      }

      if (isNavigation) {
        const anchor = typeof args['anchor'] === 'number' ? args['anchor'] : undefined;
        const result = await manager.marksNavigate(action, { anchor }, docId, openCtx);
        return {
          action,
          row: result.row,
          written: null,
          markedCount: result.markedCount,
          elapsedMs: result.elapsedMs,
        };
      }

      if (action === 'listMarks') {
        const result = await manager.marksList(docId, openCtx);
        return {
          action,
          row: null,
          written: null,
          rows: result.rows,
          markedCount: result.markedCount,
          elapsedMs: result.elapsedMs,
        };
      }

      if (action === 'clear') {
        const result = await manager.marksWrite('clearMarks', {}, docId, openCtx);
        return {
          action,
          row: null,
          written: null,
          markedCount: result.markedCount,
          elapsedMs: result.elapsedMs,
        };
      }

      if (takesFilter) {
        if (filter === undefined) {
          throw new ToolError(
            ToolErrorCode.Failed,
            `Action "${action}" requires a "filter" (same shape as the "search" query)`,
          );
        }
        validateFilter(filter);
        if (!hasValidCondition(filter)) {
          throw new ToolError(
            ToolErrorCode.Failed,
            'filter must contain at least one valid condition (an empty condition would target every row); submit a column condition, a timeRange, or "markedOnly": true',
          );
        }
        const op = action === 'markByFilter' ? 'mark' : 'unmark';
        const result = await manager.marksWriteByFilter(op, filter, docId, openCtx);
        return {
          action,
          row: null,
          written: result.written,
          markedCount: result.markedCount,
          elapsedMs: result.elapsedMs,
        };
      }

      // mark / unmark：row 与 range 二选一。
      if (row !== undefined && range !== undefined) {
        throw new ToolError(
          ToolErrorCode.Failed,
          'Use either "row" (single-row write) or "range" (batch write), not both',
        );
      }
      if (range !== undefined) {
        const result = await manager.marksWriteRange(action as 'mark' | 'unmark', range, docId, openCtx);
        return {
          action,
          row: null,
          written: result.written,
          markedCount: result.markedCount,
          elapsedMs: result.elapsedMs,
        };
      }
      if (row === undefined) {
        throw new ToolError(
          ToolErrorCode.Failed,
          `Action "${action}" requires a "row" (single-row write) or a "range" (batch write)`,
        );
      }
      if (row < 0) {
        throw new ToolError(
          ToolErrorCode.Failed,
          'row must be an integer line number >= 0 (0-based external line number)',
        );
      }
      if (row > MAX_ENGINE_ROW) {
        throw new ToolError(ToolErrorCode.Failed, 'row is out of range for the log engine');
      }
      const result = await manager.marksWrite(action as 'mark' | 'unmark', { row }, docId, openCtx);
      return {
        action,
        row: null,
        written: result.written,
        markedCount: result.markedCount,
        elapsedMs: result.elapsedMs,
      };
    },
  };
}
