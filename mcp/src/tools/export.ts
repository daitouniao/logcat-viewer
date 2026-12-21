import { z } from 'zod';

import { ToolErrorCode, withErrorEnvelope } from '../contract.js';
import { ToolError } from '../tool-error.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';
import { validateFilter, FILTER_SHAPE_HINT } from './filter-condition.js';
import { logFilterSchema } from './search.js';

export const exportOutputSchema = z.object({
  path: z.string().min(1),
  rows: z.number().int().nonnegative(),
  bytes: z.number().int().nonnegative(),
  format: z.enum(['Text', 'Csv', 'Json']),
  gzip: z.boolean(),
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
    /** 文档标识；缺省作用于活跃文档（会话内最近打开的文档）。 */
    doc: z.string().optional().describe('文档标识；缺省作用于活跃文档（会话内最近打开的文档）'),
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
    /** 导出格式：缺省 Text（记录原文）；Csv/Json 为结构化输出。 */
    format: z
      .enum(['Text', 'Csv', 'Json'])
      .optional()
      .describe(
        '导出格式：Text（缺省，每行记录原文）、Csv（列标识表头 + RFC 4180 转义数据行）、Json（JSON Lines，每行一个对象，键为所选列标识）',
      ),
    /**
     * 列选择：结构化格式的声明列标识有序子集（即 "list" 元信息 columns[].id）。
     * 缺省输出全部声明列；Text 格式不接受列选择；未知/重复/空列由引擎拒绝。
     */
    columns: z
      .array(z.string().min(1))
      .optional()
      .describe(
        '结构化导出的列选择：该源格式声明列标识的有序子集（取值即 "list" 元信息返回的 columns[].id）；缺省输出全部声明列、顺序与选择一致；Text 格式不接受列选择；未知/重复/空列选择由引擎按参数错误拒绝',
      ),
    /** 是否 gzip 压缩：对最终输出流压缩；缺省 false。 */
    gzip: z
      .boolean()
      .optional()
      .describe('是否对最终输出流做 gzip 压缩；缺省 false；完成结果的 bytes 为压缩后大小'),
  })
  .strict();

export const exportToolTitle = 'Export log rows to a file';

export const exportToolDescription =
  'Export log rows from the open document to a plain-text file. The optional "doc" names ' +
  'the document to export — it defaults to the active document (the one opened most ' +
  'recently in this session; several documents can stay resident and are listed by ' +
  '"list"), and an identifier that matches no resident document (closed, evicted, or never ' +
  'opened) fails with TOOL_DOC_NOT_FOUND. Each row is written as its ' +
  'raw record text followed by a newline, in ascending document order — the ' +
  'full record text is always written, with no per-field truncation applied: ' +
  'for rows whose message fits within the row-reading single-field limit the ' +
  'exported text is byte-identical to what "rows" returns for the same result ' +
  'set, while longer messages are written here in full even though "rows" ' +
  'returns them truncated and flagged ("truncated" with "originalLength"); ' +
  'no headers, line numbers, or BOM. Accepts ' +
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
  'the same target path have undefined results. Structured output: the optional ' +
  '"format" selects Text (default, raw record text), Csv (a column-id header row ' +
  'followed by RFC 4180-escaped data rows, LF line endings, UTF-8, no BOM) or Json ' +
  '(JSON Lines, one object per row whose keys are the selected column ids in order, ' +
  'numeric columns as numbers, missing metadata as null); the optional "columns" is ' +
  'an ordered subset of the source format\'s declared column ids — the ids are ' +
  'exactly the columns[].id returned by "list" metadata, defaults to all declared ' +
  'columns in declared order, and Text does not accept column selection; unknown, ' +
  'duplicated or empty column selections are rejected by the engine as invalid ' +
  'arguments naming the columns field. The optional "gzip" compresses the final ' +
  'output stream (default false; the reported bytes are the compressed size). ' +
  'Structured options require an engine with the exportFormats capability: when the ' +
  'loaded engine lacks it (or capability introspection is unavailable) requests ' +
  'carrying format/columns/gzip fail with TOOL_ENGINE_UNAVAILABLE instead of ' +
  'silently falling back — omit the options or update the engine. The default call ' +
  '(no format/columns/gzip) is byte-identical to previous versions. Example: ' +
  '{"path":"D:/tmp/out.csv.gz","format":"Csv","columns":["time","level","message"],' +
  '"gzip":true}. Use this when a result set is too large to page through with "rows". ' +
  FILTER_SHAPE_HINT;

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
    outputSchema: withErrorEnvelope(exportOutputSchema),
    async handle(args, ctx) {
      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;

      const filter = args['filter'] as Record<string, unknown> | undefined;
      if (filter !== undefined) validateFilter(filter);

      const openCtx: OpenContext = { signal: ctx.signal };
      const result = await manager.export(
        {
          filter,
          path: args['path'] as string,
          overwrite: args['overwrite'] === true,
          format: args['format'] as 'Text' | 'Csv' | 'Json' | undefined,
          columns: args['columns'] as string[] | undefined,
          gzip: typeof args['gzip'] === 'boolean' ? args['gzip'] : undefined,
        },
        docId,
        openCtx,
      );
      return {
        path: result.path,
        rows: result.rows,
        bytes: result.bytes,
        format: result.format,
        gzip: result.gzip,
        ...(result.warnings.length > 0 ? { warnings: result.warnings } : {}),
        elapsedMs: result.elapsedMs,
      };
    },
  };
}
