import { z } from 'zod';

import { ToolErrorCode } from '../contract.js';
import { ToolError } from '../tool-error.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';
import { logFilterSchema } from './search.js';

export const exportOutputSchema = z.object({
  path: z.string().min(1),
  rows: z.number().int().nonnegative(),
  bytes: z.number().int().nonnegative(),
  warnings: z
    .array(
      z.object({
        bytes: z.number().nonnegative(),
        thresholdBytes: z.number().nonnegative(),
      }),
    )
    .optional(),
  elapsedMs: z.number().nonnegative(),
});

export type ExportOutput = z.infer<typeof exportOutputSchema>;

export const exportInputSchema = z
  .object({
    /** 文档标识；缺省作用于当前驻留文档。 */
    doc: z.string().optional().describe('文档标识；缺省作用于当前驻留文档'),
    /** 导出目标文件：必填，绝对路径由引擎受理守卫校验（design D4：宿主不预校验）。 */
    path: z
      .string()
      .min(1)
      .describe('导出目标文件路径（必填，绝对路径；绝对路径与受理守卫由引擎校验）'),
    /** 目标已存在时是否覆盖；缺省 false（已存在目标未声明覆盖会被拒绝）。 */
    overwrite: z.boolean().optional().describe('目标已存在时是否覆盖；缺省 false（已存在目标未声明覆盖会被拒绝）'),
    /**
     * 匹配条件：与 "search" 的 query 同一形状与有效性口径。省略或空对象 =
     * 导出全量文档（design D3：本工具不沿用 search 对空条件的拒绝口径）。
     */
    filter: logFilterSchema
      .optional()
      .describe(
        '匹配条件：形状与 "search" 的 query 一致（含 timeRange 至少一端非空即生效），原样透传引擎；省略或空对象表示导出全量文档（与 "search" 的空条件拒绝口径不同）',
      ),
  })
  .strict();

export const exportToolTitle = 'Export log rows to a file';

export const exportToolDescription =
  'Export log rows from the open document to a plain-text file. The optional "doc" names ' +
  'the document to export — it defaults to the currently open document, and an identifier ' +
  'that matches no open document fails with TOOL_DOC_NOT_FOUND. Each row is written as its ' +
  'raw record text followed by a newline, in ascending document order — byte-identical to ' +
  'what "rows" returns for the same result set; no headers, line numbers, or BOM. Accepts ' +
  'the same column-keyed "filter" object as "search" (msg substring/regex conditions, ' +
  'tags/pids/tids/levels/minutes, markedOnly, crashKinds — a numeric array of crash ' +
  'kinds 0–3: Java, Native, ANR, Tombstone, the "timeRange" interval condition ' +
  '{"from":"MM-DD HH:MM:SS","to":"MM-DD HH:MM:SS"} (closed interval, at least one ' +
  'non-empty endpoint, validated by the engine), and the DLT dimensions ecus/types/subtypes/' +
  'apids/ctids plus sessions/messageCounters/noars; the valid values are levels 1–7, ' +
  'minutes 0–59, crash kinds 0–3, sessions 0–4294967295 and message counters / noars ' +
  '0–255, and out-of-range values are rejected as invalid arguments). If ' +
  '"filter" is omitted or empty the WHOLE ' +
  'document is exported — unlike "search"/"rows", an empty condition is intentional here, ' +
  'not rejected. An empty result set (0 matching rows, e.g. "markedOnly": true when the ' +
  'document has no marks) creates the target file with 0 bytes and still completes ' +
  'successfully — check the expected hit count first ("markedCount" via "list", or count ' +
  'the hits with "search") before exporting. The call blocks until the export job reaches ' +
  'a terminal state, then returns ' +
  'the target path, written row count and output byte size; progress notifications are ' +
  'emitted while waiting, and a size-threshold warning summary is included in the result ' +
  'when the output exceeds the engine threshold. Guards are enforced by the engine: target ' +
  'must be an absolute path, its parent directory must exist, an existing target requires ' +
  '"overwrite":true, the target must be a regular file, and the target must not be the open ' +
  'source file itself; a rejected target yields an error naming the path field and echoing ' +
  'the path. The server applies no directory restrictions — the target is written exactly ' +
  'as requested, replacing existing content when overwrite is set. Concurrent exports to ' +
  'the same target path have undefined results. Use this when a result set is too large to ' +
  'page through with "rows".';

export function createExportTool(manager: DocumentManager): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args: Record<string, unknown>, ctx: ToolContext): Promise<ExportOutput>;
} {
  return {
    name: 'export',
    title: exportToolTitle,
    description: exportToolDescription,
    inputSchema: exportInputSchema,
    outputSchema: exportOutputSchema,
    async handle(args, ctx) {
      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;
      const resident = manager.current();
      if (docId !== undefined && (resident === null || resident.docId !== docId)) {
        throw new ToolError(ToolErrorCode.DocNotFound, `No open document matches doc id: ${docId}`);
      }

      const openCtx: OpenContext = { signal: ctx.signal };
      const result = await manager.export(
        {
          filter: args['filter'] as Record<string, unknown> | undefined,
          path: args['path'] as string,
          overwrite: args['overwrite'] === true,
        },
        openCtx,
      );
      return {
        path: result.path,
        rows: result.rows,
        bytes: result.bytes,
        ...(result.warnings.length > 0 ? { warnings: result.warnings } : {}),
        elapsedMs: result.elapsedMs,
      };
    },
  };
}
