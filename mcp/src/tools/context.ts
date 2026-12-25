import { z } from 'zod';

import { ToolErrorCode, withErrorEnvelope } from '../contract.js';
import { ToolError } from '../tool-error.js';
import { MAX_PAGE_ROWS, contextRowSchema, truncateRow } from './rows.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

/** 前窗 / 后窗缺省行数（design D1：围绕锚点的语境取小值，与 rows 的批量缺省 500 区分）。 */
export const DEFAULT_CONTEXT_ROWS = 50;

export const contextOutputSchema = z.object({
  rows: z.array(contextRowSchema),
  /** 回显请求的锚点行号（0 基对外行号）。 */
  anchor: z.number().int().nonnegative(),
  /** 实际返回的窗口起止行号（0 基对外行号，边界收缩后的真值）。 */
  windowStart: z.number().int().nonnegative(),
  windowEnd: z.number().int().nonnegative(),
  returned: z.number().int().nonnegative(),
  elapsedMs: z.number().nonnegative(),
});

export type ContextOutput = z.infer<typeof contextOutputSchema>;

export const contextInputSchema = z
  .object({
    /** 文档标识；缺省作用于活跃文档（会话内最近打开的文档；与 rows / search 一致）。 */
    doc: z.string().optional().describe('文档标识；缺省作用于活跃文档（会话内最近打开的文档）'),
    /** 锚点行号（0 基对外行号，必填，必须不大于末条行号）。 */
    anchor: z
      .number()
      .int()
      .nonnegative()
      .describe('锚点行号（0 基；文本源为物理行号，与编辑器行号恒差 1；必填，必须不大于末条行号），窗口以此行为中心'),
    /** 前窗行数；缺省 50，上限 2000，0 为该侧不取行，负数非法。 */
    before: z
      .number()
      .int()
      .nonnegative()
      .max(MAX_PAGE_ROWS)
      .optional()
      .describe('前窗行数（锚点之前）；缺省 50，上限 2000，取 0 为该侧不取行；负数非法'),
    /** 后窗行数；缺省 50，上限 2000，0 为该侧不取行，负数非法。 */
    after: z
      .number()
      .int()
      .nonnegative()
      .max(MAX_PAGE_ROWS)
      .optional()
      .describe('后窗行数（锚点之后）；缺省 50，上限 2000，取 0 为该侧不取行；负数非法'),
  })
  .strict();

export const contextToolTitle = 'Read surrounding rows of an anchor line';

export const contextToolDescription =
  'Read the surrounding lines of a specific row (context window) from the open document. ' +
  'The optional "doc" names the document to read — it defaults to the active document ' +
  '(the one opened most recently in this session; several documents can stay resident and ' +
  'are listed by "list"), and an identifier that matches no resident document (closed, ' +
  'evicted, or never opened) fails with TOOL_DOC_NOT_FOUND. ' +
  '"anchor" is the required 0-based line number at the center of the window (it must not ' +
  'exceed the last line; for text sources it is the 0-based physical line number, i.e. the ' +
  'editor line number minus one, so an anchor may fall on a blank line and yield an empty ' +
  'window or one whose visible rows start later). "before"/"after" set how many rows to include on each side of the ' +
  'anchor: both default to 50, are capped at 2000 each, accept 0 to skip that side entirely; ' +
  'negative values are rejected. The window is clipped to the document bounds automatically — ' +
  'near the first or last row the returned range shrinks instead of erroring. Returns rows in ' +
  'ascending line order (same row shape as "rows" except without the "marked" field; ' +
  'crash fields "crash" / "crashKind" / "exception" / "pkg" appear on crash rows only, ' +
  'and a field that is not available is absent rather than null; DLT documents omit ' +
  '"pid"/"tid"/"tag" and carry "ecu" / "session" / "mcnt" / "noar" / "type" / "subtype" / ' +
  '"apid" / "ctid" instead (null / 0 when a segment is missing), plus "timestamp" — the row ' +
  'time as "minutes:seconds.fraction" with four fraction digits derived from the DLT ' +
  'standard-header relative ' +
  'timestamp (0.1 ms counts, minutes unbounded; independent of the storage-header wall-clock ' +
  'time text; absent when the row carries no relative timestamp). ' +
  'Column visibility is a host concern, so every DLT field is always returned no matter ' +
  'which columns the user interface hides; message ' +
  'text longer than the server limit is truncated and flagged) plus "anchor", the actual ' +
  '"windowStart"/"windowEnd" after ' +
  'clipping, and timing. Prefer this tool over paging with "rows" when you need the lines ' +
  'around a hit found via "search". To write a result set to a file instead of reading it ' +
  'in chat, use "export".';

export function createContextTool(manager: DocumentManager): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args: Record<string, unknown>, ctx: ToolContext): Promise<ContextOutput>;
} {
  return {
    name: 'context',
    title: contextToolTitle,
    description: contextToolDescription,
    inputSchema: contextInputSchema,
    outputSchema: withErrorEnvelope(contextOutputSchema),
    async handle(args, ctx) {
      const anchor = args['anchor'] as number;
      const before = typeof args['before'] === 'number' ? args['before'] : DEFAULT_CONTEXT_ROWS;
      const after = typeof args['after'] === 'number' ? args['after'] : DEFAULT_CONTEXT_ROWS;

      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;

      const openCtx: OpenContext = { signal: ctx.signal };
      const result = await manager.window({ anchor, before, after }, docId, openCtx);
      return {
        rows: result.rows.map(truncateRow) as ContextOutput['rows'],
        anchor: result.anchor,
        windowStart: result.windowStart,
        windowEnd: result.windowEnd,
        returned: result.returned,
        elapsedMs: result.elapsedMs,
      };
    },
  };
}
