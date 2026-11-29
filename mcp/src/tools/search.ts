import { z } from 'zod';

import { ToolErrorCode } from '../contract.js';
import { ToolError } from '../tool-error.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

export const searchOutputSchema = z.object({
  count: z.number().int().nonnegative(),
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
  /** v0 仅支持 count 模式。 */
  mode: z.literal('count'),
  /**
   * 匹配条件：完整镜像引擎过滤 JSON（按列分键，如
   * `{"msg":{"values":["ANR"],"mode":"substring","case":false}}`），
   * 本服务端原样透传，不做形状改写。空条件会被拒绝。
   */
  query: logFilterSchema,
});

export const searchToolTitle = 'Count matching log rows';

export const searchToolDescription =
  'Count log rows matching a filter in the open document. The "query" object is passed ' +
  'through to the log engine unchanged and is column-keyed; columns intersect. Supported ' +
  'conditions: "msg" — {"values":[...],"mode":"substring"|"regex","op":"and"|"or",' +
  '"case":bool,"exclude":bool} (mode defaults to substring; regex uses Rust regex syntax; ' +
  '"op" combines multiple values within the column); "tags" — same shape with ' +
  '"match":"exact"|"substring" instead of "mode"; "pids"/"tids" — {"values":[numbers],' +
  '"exclude":bool}; "levels"/"minutes" — plain numeric arrays, e.g. {"levels":[3]}; ' +
  '"markedOnly" — boolean; true matches rows marked in the document. Marks come from the ' +
  'companion mark file restored when the document was opened (written by a desktop shell ' +
  'session — this server never writes marks); a document without restorable marks yields 0 ' +
  'hits. Check "markedCount" via "list" first, then page the marked rows with "rows". ' +
  'The query must contain at least one valid condition: an empty query ' +
  'or one whose every column is empty is rejected with an error (total row count is ' +
  'available via "list"). Invalid regexes are rejected by the engine and surfaced as errors. ' +
  'This tool returns only a count — no row text; use "rows" to read matching lines, ' +
  'or "export" to write matching rows to a file when the result set is too large to page.';

/**
 * 有效条件判定（design D1：与引擎判空谓词逐键一致，`crates/core/src/filter.rs`
 * 归一化空判定为事实源）。有效 = 任一数组列（levels/minutes）元素非空 ∨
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
          'The query contains no match condition; "search" counts filtered hits only (use "list" for the total row count)',
        );
      }

      const openCtx: OpenContext = { signal: ctx.signal };
      const resident = manager.current();
      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;
      if (docId !== undefined && (resident === null || resident.docId !== docId)) {
        throw new ToolError(ToolErrorCode.DocNotFound, `No open document matches doc id: ${docId}`);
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
