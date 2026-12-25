import { z } from 'zod';

import { ToolErrorCode, withErrorEnvelope } from '../contract.js';
import { ToolError } from '../tool-error.js';
import { FILTER_SHAPE_HINT, isEmptyCondition, validateFilter } from './filter-condition.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

export const searchOutputSchema = z.object({
  count: z.number().int().nonnegative(),
  /** 定位行号（0 基对外行号）；仅 resolve 模式提供，无定位结果时为 null。 */
  row: z.union([z.null(), z.number().int().nonnegative()]).optional(),
  scannedRows: z.number().int().nonnegative(),
  elapsedMs: z.number().nonnegative(),
});

export type SearchOutput = z.infer<typeof searchOutputSchema>;

/**
 * 引擎过滤 JSON 的共享形状（search 与 export 共用，design D7）：按列分键，
 * 原样透传引擎，不做形状改写。
 */
export const logFilterSchema = z.record(z.string(), z.unknown());

export const searchInputSchema = z
  .object({
    /** 文档标识；缺省作用于活跃文档（会话内最近打开的文档）。 */
    doc: z.string().optional().describe('文档标识；缺省作用于活跃文档（会话内最近打开的文档）'),
    /**
     * 结果形态：count 返回命中总数，resolve 返回定位行号；缺省 count
     * （与工具描述一致，handler 的默认逻辑承接省略场景）。
     */
    mode: z
      .union([z.literal('count'), z.literal('resolve')])
      .optional()
      .describe('结果形态：count 返回命中总数，resolve 返回定位行号；缺省 count'),
    /**
     * 匹配条件：完整镜像引擎过滤 JSON（按列分键，如
     * `{"msg":{"values":["ANR"],"mode":"substring","case":false}}`），
     * 本服务端原样透传，不做形状改写。空条件会被拒绝。
     */
    query: logFilterSchema.describe(
      '匹配条件：按列分键的对象，形状与引擎过滤 JSON 一致（如 {"msg":{"values":["ANR"],"mode":"substring"}}），原样透传引擎；至少需含一个有效条件（任一列条件非空、timeRange 至少一端非空或 markedOnly 为 true），空条件被拒绝',
    ),
    /**
     * 定位锚点行号（0 基对外行号整数，仅 resolve 模式使用）：返回结果集中距该行
     * 最近的结果行，距离按对外行号差计算（平局取行号较小者；锚点小于首结果或
     * 缺省时取首个，大于末结果时取末个）。整数锚点不因取值（含负数与越界）
     * 被拒绝；非整数拒绝。
     */
    anchor: z.number().int().optional().describe('定位锚点行号（0 基整数，仅 resolve 模式使用；距离按对外行号差计算）'),
  })
  .strict();

export const searchToolTitle = 'Query and locate matching log rows';

export const searchToolDescription =
  'Query log rows matching a filter in the open document. IMPORTANT: "msg" matches the ' +
  'message body column ONLY — text that appears only in a log tag (e.g. searching a ' +
  'tag name like "hwcomposer" with "msg") yields 0 hits; search tags with the "tags" ' +
  'condition instead. The optional "doc" names the ' +
  'document to query — it defaults to the active document (the one opened most recently ' +
  'in this session; several documents can stay resident and are listed by "list"), and an ' +
  'identifier that matches no resident document (closed, evicted, or never opened) fails ' +
  'with TOOL_DOC_NOT_FOUND. The "query" object is passed ' +
  'through to the log engine unchanged and is column-keyed; columns intersect. Supported ' +
  'conditions: "msg" — {"values":[...],"mode":"substring"|"regex","op":"and"|"or",' +
  '"case":bool,"exclude":bool} (mode defaults to substring; regex uses Rust regex syntax, ' +
  'and a syntactically invalid regex is rejected with TOOL_FAILED whose message reports ' +
  'the offending pattern, its byte offset and line/column, and the engine diagnostic ' +
  'with a caret pointing at the offending character; ' +
  '"op" combines multiple values within the column; "case" defaults to false, i.e. ' +
  'matching is case-insensitive by default; "msg" matches the message body column ' +
  'ONLY — the tag column is NOT scanned); "tags" — same shape with ' +
  '"match":"exact"|"substring" instead of "mode"; "pids"/"tids" — {"values":[numbers],' +
  '"exclude":bool}; "levels"/"minutes"/"crashKinds" — plain numeric arrays, e.g. ' +
  '{"levels":[3]} or {"crashKinds":[0]}; the valid values are levels 1–7, minutes 0–59 ' +
  'and crash kinds 0–3, and out-of-range values are rejected as invalid arguments; ' +
  '"crashKinds" accepts 0 (Java), 1 (Native), ' +
  '2 (ANR), 3 (Tombstone) and matches only rows carrying one of those crash categories ' +
  '(an empty array is treated as absent); DLT dimensions: "ecus"/"types"/"subtypes"/' +
  '"apids"/"ctids" — same shape as "tags" ("match":"exact"|"substring"). Note that for ' +
  'DLT rows the "ecus" dimension is the ECU id shown in the ECU column ' +
  '(the extended-header WEID takes precedence over the storage-header ECU id, ' +
  'often one constant value ' +
  'per file), while the application/context ids that look like tag names live in ' +
  '"apids"/"ctids" — filter by "apids" for those; the tag column of a DLT row is the ' +
  'composite "APID/CTID" string; "sessions"/' +
  '"messageCounters"/"noars" — {"values":[numbers],"exclude":bool} with sessions ' +
  '0–4294967295 and messageCounters / noars 0–255 (out-of-range values are rejected); a row ' +
  'missing a DLT field does not match a positive DLT condition and is kept when that ' +
  'condition is "exclude"; non-DLT rows are treated as missing every DLT field; ' +
  '"timeRange" — {"from":"MM-DD HH:MM:SS","to":"MM-DD HH:MM:SS"}: a closed interval on the ' +
  'row timestamps with both endpoints optional but at least one required; the format is ' +
  'month-day hours:minutes:seconds, endpoint validation (format, ordering) is done by the ' +
  'engine and invalid or reversed intervals are rejected as errors; timestamps are shown ' +
  'as stored in the source with no timezone conversion, so endpoints must be filled in ' +
  'that same stored-time form (for DLT documents the stored time may differ from the ' +
  'file name\'s local time — e.g. a file named by 10:47 local time may store 02:47); a ' +
  'time range with at ' +
  'least one non-empty endpoint counts as a valid condition on its own; ' +
  '"markedOnly" — boolean; true matches rows ' +
  'marked in the document (marks restored at ' +
  'open plus marks written via the "marks" tool in this session). The query must contain ' +
  'at least one valid condition: an empty query or one whose every column is empty is ' +
  'rejected with an error (total row count is available via "list"); a "levels" condition ' +
  'covering every valid level (1–7) is likewise treated as no condition, because it ' +
  'selects every row, while a "timeRange" with at least one non-empty endpoint is a valid ' +
  'condition on its own. Invalid regexes are ' +
  'rejected by the engine and surfaced as errors. Modes: "count" (default shape) returns ' +
  'the total hit count — no row text; "resolve" returns "row" (0-based physical line ' +
  'number for text sources — the editor line number minus one — and 0-based document row ' +
  'number for sources without physical lines) of the hit nearest to "anchor" — distance is ' +
  'measured on external line numbers, ' +
  'so skipped blank/banner lines count; ties resolve to the smaller line number; below the ' +
  'first hit or without "anchor" the first hit is returned, beyond the last hit the ' +
  'last one; empty result sets return "row": null) plus "count", still without row ' +
  'text. Use "resolve" to locate where a hit set resumes around an anchor, then page ' +
  'with "rows"; use "export" to write a hit set to a file when it is too large to page; ' +
  'use "marks" to write or navigate the mark set itself. ' + FILTER_SHAPE_HINT;

export function createSearchTool(manager: DocumentManager): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args: Record<string, unknown>, ctx: ToolContext): Promise<SearchOutput>;
} {
  return {
    name: 'search',
    title: searchToolTitle,
    description: searchToolDescription,
    inputSchema: searchInputSchema,
    outputSchema: withErrorEnvelope(searchOutputSchema),
    async handle(args, ctx) {
      const query = args['query'] as Record<string, unknown>;
      validateFilter(query);
      if (isEmptyCondition(query)) {
        throw new ToolError(
          ToolErrorCode.Failed,
          'The query contains no match condition; "search" operates on filtered hits only (use "list" for the total row count)',
        );
      }

      const openCtx: OpenContext = { signal: ctx.signal };
      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;

      const mode = args['mode'] === 'resolve' ? 'resolve' : 'count';
      if (mode === 'resolve') {
        const anchor = typeof args['anchor'] === 'number' ? args['anchor'] : undefined;
        const result = await manager.resolve(query, anchor, docId, openCtx);
        return {
          count: result.count,
          row: result.row,
          scannedRows: result.scannedRows,
          elapsedMs: result.elapsedMs,
        };
      }

      const result = await manager.count(query, docId, openCtx);
      return {
        count: result.count,
        scannedRows: result.scannedRows,
        elapsedMs: result.elapsedMs,
      };
    },
  };
}
