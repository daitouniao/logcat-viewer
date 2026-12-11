import { z } from 'zod';

import { ToolErrorCode, withErrorEnvelope } from '../contract.js';
import { ToolError } from '../tool-error.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

/** 引擎标记行号上限（u32 口径；超过即参数错误，避免引擎侧类型转换噪音）。 */
const MAX_ENGINE_ROW = 0xffff_ffff;

export const marksOutputSchema = z.object({
  /** 本次执行的写入或导航动作。 */
  action: z.enum(['mark', 'unmark', 'clear', 'next', 'prev']),
  /** 导航命中的标记行号（1 基）；写入动作与无导航结果时为 null。 */
  row: z.union([z.null(), z.number().int().positive()]),
  /** 文档当前标记总数（动作执行后的实时值）。 */
  markedCount: z.number().int().nonnegative(),
  elapsedMs: z.number().nonnegative(),
});

export type MarksOutput = z.infer<typeof marksOutputSchema>;

export const marksInputSchema = z
  .object({
    /** 文档标识；缺省作用于当前驻留文档。 */
    doc: z.string().optional().describe('文档标识；缺省作用于当前驻留文档'),
    /** 动作：mark / unmark 需携带 row；clear 无需行号；next / prev 可选携带 anchor。 */
    action: z
      .enum(['mark', 'unmark', 'clear', 'next', 'prev'])
      .describe('动作：mark / unmark 需携带 row；clear 无需行号；next / prev 可选携带 anchor'),
    /** 目标行号（1 基，与文档总行数口径一致）；mark / unmark 必填。 */
    row: z.number().int().optional().describe('目标行号（1 基整数，与文档总行数口径一致）；mark / unmark 动作必填'),
    /** 导航锚点行号（1 基整数，可为负数或超出总行数，按引擎定位语义执行）；next / prev 可选。 */
    anchor: z
      .number()
      .int()
      .optional()
      .describe('导航锚点行号（1 基整数，可为负数或超出总行数，按引擎定位语义执行）；next / prev 动作可选'),
  })
  .strict();

export const marksToolTitle = 'Mark log rows and navigate marks';

export const marksToolDescription =
  'Mark or unmark a single row ("action": "mark"/"unmark" with "row", 1-based line ' +
  'number), clear all marks ("action": "clear"), or navigate between marked rows ' +
  '("action": "next"/"prev" — the smallest mark greater than "anchor" or the largest ' +
  'mark smaller than it; navigation is strictly exclusive, the anchor itself is never ' +
  'returned). The optional "doc" names the document whose mark set is addressed — it ' +
  'defaults to the currently open document, and an identifier that matches no open ' +
  'document fails with TOOL_DOC_NOT_FOUND. Navigation always operates on the CURRENT mark set (marks restored at ' +
  'open plus any marks written in this session); without "anchor", "next" returns the ' +
  'first mark and "prev" returns the last one. Writes only affect the mark set — the ' +
  'log file itself is never modified; each result carries "markedCount" (total marks ' +
  'after the action). Integer anchors beyond the document bounds (including negative) ' +
  'are valid and follow the navigation semantics; only non-integers are rejected. ' +
  'A navigation miss returns "row": null rather than an error. Marks made here are ' +
  'visible to "rows"/"search" filters ("markedOnly") immediately; persistence to the ' +
  'companion mark file is handled asynchronously by the log engine — marks become ' +
  'restorable across sessions shortly after being written, persistence is best-effort, ' +
  'and its failures are not reported as errors on the write itself. "list" reports the ' +
  'same current mark total ("markedCount").';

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
      const action = args['action'] as 'mark' | 'unmark' | 'clear' | 'next' | 'prev';
      const openCtx: OpenContext = { signal: ctx.signal };
      const resident = manager.current();
      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;
      if (docId !== undefined && (resident === null || resident.docId !== docId)) {
        throw new ToolError(ToolErrorCode.DocNotFound, `No open document matches doc id: ${docId}`);
      }

      if (action === 'mark' || action === 'unmark') {
        const row = args['row'];
        if (typeof row !== 'number') {
          throw new ToolError(
            ToolErrorCode.Failed,
            `Action "${action}" requires a "row" (1-based line number)`,
          );
        }
        if (row < 1) {
          throw new ToolError(
            ToolErrorCode.Failed,
            'row must be an integer line number >= 1 (1-based, matching the total row count)',
          );
        }
        if (row > MAX_ENGINE_ROW) {
          throw new ToolError(ToolErrorCode.Failed, 'row is out of range for the log engine');
        }
        const result = await manager.marksWrite(action, { row: row - 1 }, openCtx);
        return { action, row: null, markedCount: result.markedCount, elapsedMs: result.elapsedMs };
      }

      if (action === 'clear') {
        const result = await manager.marksWrite('clearMarks', {}, openCtx);
        return { action, row: null, markedCount: result.markedCount, elapsedMs: result.elapsedMs };
      }

      // 导航：next / prev。
      const anchor = typeof args['anchor'] === 'number' ? args['anchor'] : undefined;
      const result = await manager.marksNavigate(action, { anchor }, openCtx);
      return { action, row: result.row, markedCount: result.markedCount, elapsedMs: result.elapsedMs };
    },
  };
}
