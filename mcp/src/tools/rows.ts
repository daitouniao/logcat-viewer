import { z } from 'zod';

import { ToolErrorCode, withErrorEnvelope } from '../contract.js';
import { ToolError } from '../tool-error.js';
import { CRASH_KIND_NAMES, CRASH_KIND_UNKNOWN } from '../logcore/crash-kind.js';
import { FILTER_SHAPE_HINT, isEmptyCondition, validateFilter } from './filter-condition.js';
import { logFilterSchema } from './search.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

/** 单行消息文本上限（design D7：固定值不入参，超限截断并显式标记）。 */
export const MAX_TEXT_CHARS = 2000;

/** 页大小上限（design D7：缺省 500、上限 2000，超限拒绝不静默截断）。
 *  供 context 工具复用为单侧窗口上限与分批读取批大小（上限口径单一事实源）。 */
export const MAX_PAGE_ROWS = 2000;

export const rowSchema = z
  .object({
    /** 行号（0 基对外行号：文本源为物理行号，无物理行源为文档行号）。 */
    line: z.number().int().nonnegative(),
    level: z.number().int(),
    /** logcat 专属；DLT 文档省略。 */
    pid: z.number().int().optional(),
    /** logcat 专属；DLT 文档省略。 */
    tid: z.number().int().optional(),
    /** logcat 专属；DLT 文档省略。 */
    tag: z.union([z.null(), z.string()]).optional(),
    text: z.string(),
    /** 该行消息是否因超过服务端截断上限被截断；仅截断行携带（truncateRow 口径）。 */
    truncated: z.literal(true).optional(),
    /** 截断前的原始文本长度（字符数）；仅截断行携带。 */
    originalLength: z.number().int().positive().optional(),
    /** 该行在当前文档中的标记状态（含文档打开时从侧车恢复的标记）。 */
    marked: z.boolean(),
    /**
     * 崩溃类别（命名枚举）：`java` / `native` / `anr` / `tombstone`，
     * 引擎未覆盖的类别为 `unknown`。不可得时该字段缺省，不以空值占位。
     */
    crash: z.enum([...CRASH_KIND_NAMES, CRASH_KIND_UNKNOWN]).optional(),
    /** 崩溃类别的引擎原始数字编码（0 / 1 / 2 / 3）；与 `crash` 同时缺省或同时在位。 */
    crashKind: z.number().int().optional(),
    /** 异常类型；不可得时该字段缺省，不以空值占位。 */
    exception: z.string().optional(),
    /** 包名；不可得时该字段缺省，不以空值占位。 */
    pkg: z.string().optional(),
    /** DLT ECU 列现值（扩展头 WEID 优先，其次存储头 ECU）；仅 DLT 文档的行携带，缺失为 null。 */
    ecu: z.union([z.null(), z.string()]).optional(),
    /** DLT 会话号；仅 DLT 文档的行携带，缺失为 null（0 是有效会话号）。 */
    session: z.union([z.null(), z.number().int()]).optional(),
    /** DLT 消息计数（DLT 行恒有，缺失为 0）。 */
    mcnt: z.number().int().optional(),
    /** DLT Noar（DLT 行恒有，缺失为 0）。 */
    noar: z.number().int().optional(),
    /** DLT 消息类型名；仅 DLT 文档的行携带，缺失为 null。 */
    type: z.union([z.null(), z.string()]).optional(),
    /** DLT 消息子类型名；仅 DLT 文档的行携带，缺失为 null。 */
    subtype: z.union([z.null(), z.string()]).optional(),
    /** DLT 应用标识；仅 DLT 文档的行携带，缺失为 null。 */
    apid: z.union([z.null(), z.string()]).optional(),
    /** DLT 上下文标识；仅 DLT 文档的行携带，缺失为 null；上下文注册映射命中时为映射长名。 */
    ctid: z.union([z.null(), z.string()]).optional(),
    /** DLT 相对时间戳（`分:秒.四位小数`，源自标准头扩展 0.1ms 计数，分不封顶；仅 DLT 文档的行携带，未携带相对时间戳时缺省）。 */
    timestamp: z.string().optional(),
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

export const rowsInputSchema = z
  .object({
    /** 文档标识；缺省作用于活跃文档（会话内最近打开的文档）。 */
    doc: z.string().optional().describe('文档标识；缺省作用于活跃文档（会话内最近打开的文档）'),
    /** 起始行号（0 基对外行号）；缺省自首行；负数自尾部倒数（-N = 自倒数第 N 行起）。与 end 互斥。 */
    start: z
      .number()
      .int()
      .optional()
      .describe(
        '起始行号（0 基；文本源为物理行号，与编辑器行号恒差 1）；缺省自首行；负数自尾部倒数（-N = 自倒数第 N 行起）；与 end 互斥',
      ),
    /**
     * 排他终点行号（0 基对外行号）；与 start 互斥。返回行集中行号小于该终点行的行中
     * 自终点向前计数的页，页内升序；终点行本身不返回。终点为 0 时返回空页；
     * 终点越界（大于末条行号）时返回行集末段。非整数或负数非法。
     */
    end: z
      .number()
      .int()
      .optional()
      .describe(
        '排他终点行号（0 基）；与 start 互斥；终点行本身不返回；终点为 0 返回空页；越界时返回行集末段；非整数或负数非法',
      ),
    /** 页大小；缺省 500，上限 2000，超限拒绝。 */
    count: z
      .number()
      .int()
      .positive()
      .max(MAX_PAGE_ROWS)
      .optional()
      .describe('页大小；缺省 500，上限 2000，超限按参数错误拒绝'),
    /**
     * 过滤条件（形状同 "search" 的 query，按列分键、原样透传）。缺省对全
     * 文档行分页；携带时对命中行集分页——正向返回对外行号 ≥ start 的前 count
     * 条命中行（行号锚点语义），反向返回对外行号 < end 的末尾命中行，
     * "hitCount" 为命中总数。
     */
    filter: logFilterSchema
      .optional()
      .describe(
        '过滤条件：按列分键的对象，形状与 "search" 的 query 一致（含 timeRange 至少一端非空即生效），原样透传引擎；缺省对全文档行分页，携带时只对命中行集分页并给出 hitCount',
      ),
  })
  .strict();

export const rowsToolTitle = 'Read log rows with paging';

export const rowsToolDescription =
  'Read rows from the open document with paging. The optional "doc" names the document to ' +
  'read — it defaults to the active document (the one opened most recently in this ' +
  'session; several documents can stay resident and are listed by "list"), and an ' +
  'identifier that matches no resident document (closed, evicted, or never opened) fails ' +
  'with TOOL_DOC_NOT_FOUND. Every line number in this tool is a 0-based external line ' +
  'number: for text sources it is the 0-based PHYSICAL line number (blank lines and "----' +
  ' beginning of" banners keep their numbers, so it is always the editor line number minus ' +
  'one); for sources without physical lines (binary DLT, DLT inside an archive, live ' +
  'capture) it is the 0-based document row number. Forward paging: "start" (0-based line ' +
  'number; negative counts from the end, e.g. -50 reads the last 50 rows). ' +
  'Backward paging: "end" (exclusive 0-based line number; mutually exclusive with "start") ' +
  'returns the page of rows immediately before that line, in ascending order — useful for ' +
  'stepping backwards through a filtered hit set; "end": 0 returns an empty page. With "filter" (same column-keyed shape as ' +
  '"search", including regex mode, "markedOnly" and the "timeRange" interval condition ' +
  '{"from":"MM-DD HH:MM:SS","to":"MM-DD HH:MM:SS"} — a closed interval with at least one ' +
  'non-empty endpoint; the column value ranges are the same as ' +
  'in "search" — levels 1–7, minutes 0–59, crash kinds 0–3, sessions 0–4294967295, message ' +
  'counters / noars 0–255 — and out-of-range values are ' +
  'rejected as invalid arguments): pages over matching rows only, plus ' +
  '"hitCount" (total matches) — combine with "search" to count first, then page through ' +
  'hits by line number in either direction. "markedOnly": true matches rows marked in the ' +
  'document; marks are the current mark set — marks restored from the companion mark file ' +
  'at open plus marks written via the "marks" tool in this session. A document with no ' +
  'marks yields 0 hits; check "markedCount" via "list" first. An empty ' +
  '"filter" (no valid condition) is rejected with an error rather than falling back to ' +
  'paging all rows — a "levels" filter covering every valid level (1–7) counts as no valid ' +
  'condition, since it selects every row, while a "timeRange" with at least one non-empty ' +
  'endpoint is a valid condition on its own. Each row carries its line number, level, pid/tid, ' +
  'tag, the raw line ' +
  'text and "marked" (whether the row carries a mark). Crash rows additionally carry ' +
  '"crash" (the crash kind by name: "java", "native", "anr", "tombstone", or "unknown" ' +
  'for a kind the engine does not cover) together with "crashKind" (the engine\'s numeric ' +
  'code for that kind), plus "exception" and "pkg" when they are available; a non-crash ' +
  'row carries none of these four fields, and a field that is not available is absent ' +
  'rather than null. In DLT documents rows omit "pid"/"tid"/"tag" and carry the DLT header ' +
  'fields "ecu", "session", "mcnt", "noar", "type", "subtype", "apid" and "ctid" instead — ' +
  '"session" may be 0, which is a valid id; missing segments are null (or 0 for "mcnt"/' +
  '"noar"). DLT rows also carry "timestamp": the row time as "minutes:seconds.fraction" ' +
  'with four fraction digits, derived from the DLT standard-header relative timestamp ' +
  '(0.1 ms counts; minutes are ' +
  'unbounded and may exceed 59, seconds are floor(counts/10000) mod 60, the fraction is ' +
  'counts % 10000 zero-padded to four digits — one count is 0.1 ms = 0.0001 s, so the four ' +
  'digits keep the full native resolution of the count, from the same source as the official ' +
  'DLT viewer\'s Timestamp column). It is independent of the row\'s time text (which comes from the storage-header ' +
  'wall clock) and is absent when the row carries no relative timestamp. Context registration mapping applies to "ctid": vendor CTXT registration frames ' +
  '(context id "CTXT") register (ecu, apid, short name) to the long name, and rows after the ' +
  'registration — and rows matching a persisted mapping from earlier sessions — carry the ' +
  'long name in "ctid". ' +
  'Non-DLT documents keep the logcat row shape without these eight fields. ' +
  'Column visibility is a host concern: this server always returns every DLT field, ' +
  'regardless of which columns the user interface hides. ' +
  'Message text longer than the server ' +
  'limit is truncated and flagged ("truncated": true with "originalLength"). To read the ' +
  'surrounding lines of a specific hit, prefer the "context" tool; to write a hit set to a ' +
  'file when it is too large to page, use "export". Page size defaults to ' +
  '500 and is capped at 2000. ' + FILTER_SHAPE_HINT;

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
    outputSchema: withErrorEnvelope(rowsOutputSchema),
    async handle(args, ctx) {
      const start = typeof args['start'] === 'number' ? args['start'] : undefined;
      const end = typeof args['end'] === 'number' ? args['end'] : undefined;
      if (end !== undefined) {
        if (!Number.isInteger(end) || end < 0) {
          throw new ToolError(
            ToolErrorCode.Failed,
            'end must be an integer line number >= 0 (exclusive; the end row itself is not returned)',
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
      if (filter !== undefined) validateFilter(filter);
      if (filter !== undefined && isEmptyCondition(filter)) {
        throw new ToolError(
          ToolErrorCode.Failed,
          'The query contains no match condition; "rows" paginates filtered hits only ' +
            '(omit "filter" to page over all document rows)',
        );
      }

      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;

      const count = typeof args['count'] === 'number' ? args['count'] : 500;
      const openCtx: OpenContext = { signal: ctx.signal };

      const result = await manager.rows({ start, end, count, filter }, docId, openCtx);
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
