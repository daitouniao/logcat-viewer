/**
 * 统计分布聚合工具（mcp/analysis；design D2/D5/D8/D10/D11）。
 *
 * 答「什么分布」：返回请求作用文档（`doc` 缺省为活跃文档）按指定维度的分布
 * 计数。数据取自引擎分析原语（`query_aggregate`），宿主不做全量扫描（design D1）。
 */
import { z } from 'zod';

import { ToolErrorCode, withErrorEnvelope } from '../contract.js';
import { ToolError } from '../tool-error.js';
import { FILTER_SHAPE_HINT, isEmptyCondition, validateFilter } from './filter-condition.js';
import { logFilterSchema } from './search.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

/** 分布取值上限（缺省 100、上限 1000，超限按参数错误拒绝）。 */
export const MAX_DISTRIBUTION_ITEMS = 1000;

/**
 * 聚合维度（与引擎维度同名）：级别 / 标签 / 进程标识 / 分钟，及 DLT 头部三维度
 * 来源标识（ECU）/ 应用标识（APID）/ 消息类型。
 */
export const AGGREGATE_DIMENSIONS = [
  'level',
  'tag',
  'pid',
  'minute',
  'ecu',
  'apid',
  'type',
] as const;

export const summarizeOutputSchema = z.object({
  /** 分布计数项（按计数降序；「元数据缺失」项独立保留在末位）。 */
  items: z.array(
    z.object({
      /** 取值（级别 / 进程号为数字，标签为文本，分钟为小时内分钟 0–59）；缺失项为 null。 */
      value: z.union([z.null(), z.string(), z.number()]),
      /** 该取值的行数。 */
      count: z.number().int().nonnegative(),
      /** 该项是否「元数据缺失」项（该维度取值不可得）。 */
      missing: z.boolean(),
    }),
  ),
  /** 截断前的去重有效取值项数（不含缺失项）。 */
  totalDistinct: z.number().int().nonnegative(),
  /** 分布是否被取值上限截断。 */
  truncated: z.boolean(),
  /** 结果集行数（本次分析覆盖的文档行数）。 */
  hitCount: z.number().int().nonnegative(),
  elapsedMs: z.number().nonnegative(),
});

export type SummarizeOutput = z.infer<typeof summarizeOutputSchema>;

export const summarizeInputSchema = z
  .object({
    /** 文档标识；缺省作用于活跃文档（会话内最近打开的文档）。 */
    doc: z.string().optional().describe('文档标识；缺省作用于活跃文档（会话内最近打开的文档）'),
    /** 聚合维度（必填）：级别 / 标签 / 进程标识 / 分钟，及 DLT 的 ecu / apid / type。 */
    groupBy: z
      .enum(AGGREGATE_DIMENSIONS)
      .describe(
        '聚合维度（必填）：level 级别 / tag 标签 / pid 进程标识 / minute 分钟（小时内分钟 0–59）；' +
          'ecu ECU 列现值（扩展头 WEID 优先，其次存储头 ECU）/ apid 应用标识 / type 消息类型（仅 DLT 文档有值，其余文档归缺失项）',
      ),
    /** 取值上限；缺省 100，上限 1000，超限按参数错误拒绝。 */
    topN: z
      .number()
      .int()
      .positive()
      .max(MAX_DISTRIBUTION_ITEMS)
      .optional()
      .describe('取值上限；缺省 100，上限 1000，超限按参数错误拒绝'),
    /**
     * 过滤条件（形状同 "search" 的 query，按列分键、原样透传）。缺省对全
     * 文档行聚合；携带时先筛后聚合——各维度计数之和等于该条件的命中总数。
     */
    filter: logFilterSchema
      .optional()
      .describe(
        '过滤条件：按列分键的对象，形状与 "search" 的 query 一致（含 timeRange 至少一端非空即生效），原样透传引擎；缺省对全文档行聚合，携带时先筛后聚合',
      ),
  })
  .strict();

export const summarizeToolTitle = 'Summarize the open log by dimension';

export const summarizeToolDescription =
  'Summarize the open document by one dimension — "what the distribution is". ' +
  'Returns the row counts per value of the requested dimension ("groupBy": ' +
  '"level", "tag", "pid", "minute" (minute within the hour, 0–59), or, for DLT ' +
  'documents, "ecu" (the ECU column value; extended-header WEID takes precedence ' +
  'over the storage-header ECU id), "apid" (application id) or "type" ' +
  '(message type)), sorted by count descending, together with "totalDistinct" (the ' +
  'number of distinct values before truncation), a "truncated" flag, the ' +
  'number of rows covered ("hitCount") and the elapsed time. Rows whose ' +
  'value for that dimension is unavailable (unknown level or process id, ' +
  'missing tag, unknown timestamp; or any of the DLT dimensions on a non-DLT ' +
  'document) are reported as a separate ' +
  '"missing" item instead of being folded into any value, so the counts add ' +
  'up to the number of covered rows. The optional "doc" names the document ' +
  'to summarize — it defaults to the active document (the one opened most recently in ' +
  'this session; several documents can stay resident and are listed by "list"), and an ' +
  'identifier that matches no resident document (closed, evicted, or never opened) fails ' +
  'with TOOL_DOC_NOT_FOUND. ' +
  'The optional "filter" takes the same column-keyed object as the "search" ' +
  'tool\'s "query" (including the "timeRange" interval condition ' +
  '{"from":"MM-DD HH:MM:SS","to":"MM-DD HH:MM:SS"} — a closed interval on the row ' +
  'timestamps; timestamps are shown as stored in the source with no timezone ' +
  'conversion, so "timeRange" endpoints must be filled in that same stored-time ' +
  'form, which for DLT documents may differ from the file name\'s local time) and is applied ' +
  'before aggregating, so the counts then ' +
  'describe the matching rows only; a filter with no valid condition is ' +
  'rejected with TOOL_FAILED rather than silently meaning "no filter" — a "timeRange" ' +
  'with at least one non-empty endpoint is a valid condition on its own. ' +
  '"topN" caps the number of reported values (default 100, max 1000); when ' +
  'the distribution is truncated the result says so with "truncated": true. ' +
  'The analysis runs inside the log engine in one pass, so the time it takes ' +
  'grows with the document size — use "search" with a count first, or ' +
  'narrow the scope with a filter, when the document is large. ' + FILTER_SHAPE_HINT;

export function createSummarizeTool(manager: DocumentManager): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args: Record<string, unknown>, ctx: ToolContext): Promise<SummarizeOutput>;
} {
  return {
    name: 'summarize',
    title: summarizeToolTitle,
    description: summarizeToolDescription,
    inputSchema: summarizeInputSchema,
    outputSchema: withErrorEnvelope(summarizeOutputSchema),
    async handle(args, ctx) {
      const filter = (args['filter'] ?? undefined) as Record<string, unknown> | undefined;
      if (filter !== undefined) validateFilter(filter);
      if (filter !== undefined && isEmptyCondition(filter)) {
        throw new ToolError(
          ToolErrorCode.Failed,
          'The filter contains no match condition; "summarize" aggregates filtered hits only ' +
            '(omit "filter" to aggregate over all document rows)',
        );
      }

      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;

      const dimension = args['groupBy'] as (typeof AGGREGATE_DIMENSIONS)[number];
      const topN = typeof args['topN'] === 'number' ? args['topN'] : 100;
      const openCtx: OpenContext = { signal: ctx.signal };

      const result = await manager.aggregate({ dimension, topN, filter }, docId, openCtx);
      return {
        items: result.items,
        totalDistinct: result.totalDistinct,
        truncated: result.truncated,
        hitCount: result.hitCount,
        elapsedMs: result.elapsedMs,
      };
    },
  };
}
