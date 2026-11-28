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
  query: z.record(z.string(), z.unknown()),
});

export const searchToolTitle = 'Count matching log rows';

export const searchToolDescription =
  'Count log rows matching a substring filter in the open document. The "query" object is ' +
  'passed through to the log engine unchanged and is column-keyed, e.g. ' +
  '{"msg":{"values":["ANR"],"mode":"substring","case":false}} counts rows whose message ' +
  'contains "ANR" (case-insensitive); other columns follow the same shape ("tags" uses ' +
  '"match", "pids"/"tids" take numeric "values"). This tool returns only a count — no row ' +
  'text; use "rows" to read matching lines. The query must contain at least one condition: ' +
  'an empty query is rejected (total row count is available via "list").';

/** 空条件判定：对象无任何键，或每列的 values 均为空数组。 */
export function isEmptyCondition(query: Record<string, unknown>): boolean {
  const columns = Object.values(query);
  if (columns.length === 0) return true;
  return columns.every((column) => {
    if (column === null || typeof column !== 'object') return true;
    const values = (column as { values?: unknown }).values;
    return !Array.isArray(values) || values.length === 0;
  });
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
