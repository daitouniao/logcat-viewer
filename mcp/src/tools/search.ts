import { z } from 'zod';

import { ToolErrorCode } from '../contract.js';
import { ToolError } from '../tool-error.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

export const searchOutputSchema = z.object({
  count: z.number().int().nonnegative(),
  /** 定位行号（1 基）；仅 resolve 模式提供，无定位结果时为 null。 */
  row: z.union([z.null(), z.number().int().positive()]).optional(),
  scannedRows: z.number().int().nonnegative(),
  elapsedMs: z.number().nonnegative(),
});

export type SearchOutput = z.infer<typeof searchOutputSchema>;

/**
 * 引擎过滤 JSON 的共享形状（search 与 export 共用，design D7）：按列分键，
 * 原样透传引擎，不做形状改写。
 */
export const logFilterSchema = z.record(z.string(), z.unknown());

export const searchInputSchema = z.object({
  /** 文档标识；缺省作用于当前驻留文档（design D7）。 */
  doc: z.string().optional(),
  /**
   * 结果形态：count 返回命中总数，resolve 返回定位行号；缺省 count
   * （与工具描述一致，handler 的默认逻辑承接省略场景）。
   */
  mode: z.union([z.literal('count'), z.literal('resolve')]).optional(),
  /**
   * 匹配条件：完整镜像引擎过滤 JSON（按列分键，如
   * `{"msg":{"values":["ANR"],"mode":"substring","case":false}}`），
   * 本服务端原样透传，不做形状改写。空条件会被拒绝。
   */
  query: logFilterSchema,
  /**
   * 定位锚点行号（1 基整数，仅 resolve 模式使用）：返回结果集中距该行最近的
   * 结果行（距离平局取行号较小者；锚点小于首结果或缺省时取首个，大于末结果
   * 时取末个）。整数锚点不因取值（含负数与越界）被拒绝；非整数拒绝。
   */
  anchor: z.number().int().optional(),
});

export const searchToolTitle = 'Query and locate matching log rows';

export const searchToolDescription =
  'Query log rows matching a filter in the open document. The "query" object is passed ' +
  'through to the log engine unchanged and is column-keyed; columns intersect. Supported ' +
  'conditions: "msg" — {"values":[...],"mode":"substring"|"regex","op":"and"|"or",' +
  '"case":bool,"exclude":bool} (mode defaults to substring; regex uses Rust regex syntax; ' +
  '"op" combines multiple values within the column; "case" defaults to false, i.e. ' +
  'matching is case-insensitive by default). NOTE: "msg" matches the message body ' +
  'column ONLY — the tag column is NOT scanned, so text that appears only in a log tag ' +
  '(e.g. searching a tag name with "msg") yields 0 hits; search tags with the "tags" ' +
  'condition instead; "tags" — same shape with ' +
  '"match":"exact"|"substring" instead of "mode"; "pids"/"tids" — {"values":[numbers],' +
  '"exclude":bool}; "levels"/"minutes"/"crashKinds" — plain numeric arrays, e.g. ' +
  '{"levels":[3]} or {"crashKinds":[0]}; "crashKinds" accepts 0 (Java), 1 (Native), ' +
  '2 (ANR), 3 (Tombstone) and matches only rows carrying one of those crash categories ' +
  '(an empty array is treated as absent); "markedOnly" — boolean; true matches rows ' +
  'marked in the document (marks restored at ' +
  'open plus marks written via the "marks" tool in this session). The query must contain ' +
  'at least one valid condition: an empty query or one whose every column is empty is ' +
  'rejected with an error (total row count is available via "list"). Invalid regexes are ' +
  'rejected by the engine and surfaced as errors. Modes: "count" (default shape) returns ' +
  'the total hit count — no row text; "resolve" returns "row" (1-based line number of ' +
  'the hit nearest to "anchor" — ties resolve to the smaller line number; below the ' +
  'first hit or without "anchor" the first hit is returned, beyond the last hit the ' +
  'last one; empty result sets return "row": null) plus "count", still without row ' +
  'text. Use "resolve" to locate where a hit set resumes around an anchor, then page ' +
  'with "rows"; use "export" to write a hit set to a file when it is too large to page; ' +
  'use "marks" to write or navigate the mark set itself.';

/**
 * 有效条件判定（design D1：与引擎判空谓词逐键一致，`crates/core/src/filter.rs`
 * 归一化空判定为事实源）。有效 = 任一数组列（levels/minutes/crashKinds）元素非空 ∨
 * 任一对象列（pids/tids/tags/msg）values 非空 ∨ markedOnly === true。
 */
export function hasValidCondition(query: Record<string, unknown>): boolean {
  const entries = Object.entries(query);
  if (entries.length === 0) return false;
  return entries.some(([key, column]) => {
    if (key === 'markedOnly') return column === true;
    if (column === null || typeof column !== 'object') return false;
    if (Array.isArray(column)) return column.length > 0;
    const values = (column as { values?: unknown }).values;
    return Array.isArray(values) && values.length > 0;
  });
}

/** 空条件判定：不含任何有效匹配条件（design D1 白名单的反向口径）。 */
export function isEmptyCondition(query: Record<string, unknown>): boolean {
  return !hasValidCondition(query);
}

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
    outputSchema: searchOutputSchema,
    async handle(args, ctx) {
      const query = args['query'] as Record<string, unknown>;
      if (isEmptyCondition(query)) {
        throw new ToolError(
          ToolErrorCode.Failed,
          'The query contains no match condition; "search" operates on filtered hits only (use "list" for the total row count)',
        );
      }

      const openCtx: OpenContext = { signal: ctx.signal };
      const resident = manager.current();
      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;
      if (docId !== undefined && (resident === null || resident.docId !== docId)) {
        throw new ToolError(ToolErrorCode.DocNotFound, `No open document matches doc id: ${docId}`);
      }

      const mode = args['mode'] === 'resolve' ? 'resolve' : 'count';
      if (mode === 'resolve') {
        const anchor = typeof args['anchor'] === 'number' ? args['anchor'] : undefined;
        const result = await manager.resolve(query, anchor, openCtx);
        return {
          count: result.count,
          row: result.row,
          scannedRows: result.scannedRows,
          elapsedMs: result.elapsedMs,
        };
      }

      const result = await manager.count(query, openCtx);
      return {
        count: result.count,
        scannedRows: result.scannedRows,
        elapsedMs: result.elapsedMs,
      };
    },
  };
}
