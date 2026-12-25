/**
 * 崩溃事件清单工具（mcp/analysis；design D2/D4/D9/D11）。
 *
 * 答「崩了什么」：返回请求作用文档（`doc` 缺省为活跃文档）的崩溃事件清单、
 * 按「类别 × 异常类型 × 包名」分组的计数与崩溃总数。数据取自引擎分析原语
 * （`query_crashes`），宿主不做全量扫描（design D1）。
 */
import { z } from 'zod';

import { ToolErrorCode, withErrorEnvelope } from '../contract.js';
import { ToolError } from '../tool-error.js';
import { CRASH_KIND_NAMES, CRASH_KIND_UNKNOWN } from '../logcore/crash-kind.js';
import type { DocumentManager, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

/** 崩溃清单返回条数上限（缺省 500、上限 2000，超限按参数错误拒绝）。 */
export const MAX_CRASH_ITEMS = 2000;

export const crashesOutputSchema = z.object({
  /** 崩溃事件清单（按行号升序；可能已按上限截断）。 */
  crashes: z.array(
    z.object({
      /** 崩溃所在行号（0 基对外行号：文本源为物理行号，无物理行源为文档行号）。 */
      line: z.number().int().nonnegative(),
      /** 崩溃类别（命名枚举）：java / native / anr / tombstone / unknown。 */
      crash: z.enum([...CRASH_KIND_NAMES, CRASH_KIND_UNKNOWN]),
      /** 异常类型；不可得时缺省。 */
      exception: z.string().optional(),
      /** 包名；不可得时缺省。 */
      pkg: z.string().optional(),
    }),
  ),
  /** 崩溃事件总数（按类别筛选后；不受清单上限影响）。 */
  total: z.number().int().nonnegative(),
  /** 按「类别 × 异常类型 × 包名」分组的计数（按全量崩溃事件统计）。 */
  groups: z.array(
    z.object({
      crash: z.enum([...CRASH_KIND_NAMES, CRASH_KIND_UNKNOWN]),
      exception: z.union([z.null(), z.string()]),
      pkg: z.union([z.null(), z.string()]),
      count: z.number().int().nonnegative(),
    }),
  ),
  /** 清单是否被条数上限截断。 */
  truncated: z.boolean(),
  /** 结果集行数（本次分析覆盖的文档行数）。 */
  hitCount: z.number().int().nonnegative(),
  elapsedMs: z.number().nonnegative(),
});

export type CrashesOutput = z.infer<typeof crashesOutputSchema>;

export const crashesInputSchema = z
  .object({
    /** 文档标识；缺省作用于活跃文档（会话内最近打开的文档）。 */
    doc: z.string().optional().describe('文档标识；缺省作用于活跃文档（会话内最近打开的文档）'),
    /**
     * 崩溃类别筛选（命名枚举）：java / native / anr / tombstone / unknown；
     * 缺省返回全部类别。
     */
    kind: z
      .enum([...CRASH_KIND_NAMES, CRASH_KIND_UNKNOWN])
      .optional()
      .describe(
        '崩溃类别筛选：java / native / anr / tombstone / unknown；缺省返回全部类别',
      ),
    /** 清单返回条数上限；缺省 500，上限 2000，超限按参数错误拒绝。 */
    limit: z
      .number()
      .int()
      .positive()
      .max(MAX_CRASH_ITEMS)
      .optional()
      .describe('清单返回条数上限；缺省 500，上限 2000，超限按参数错误拒绝'),
  })
  .strict();

export const crashesToolTitle = 'List crash events in the open log';

export const crashesToolDescription =
  'List the crash events in the open document — "what crashed". Returns each ' +
  'crash event with its 0-based external line number (for text sources the 0-based ' +
  'physical line number, i.e. the editor line number minus one; for sources without ' +
  'physical lines the 0-based document row number), crash kind, exception type and ' +
  'package name, plus the total number of crash events and a breakdown ' +
  'grouped by kind x exception type x package name (the grouping counts ' +
  'cover every matching crash event, so they do not change when the list ' +
  'is truncated). The optional "doc" names the document to inspect — it ' +
  'defaults to the active document (the one opened most recently in this session; ' +
  'several documents can stay resident and are listed by "list"), and an identifier that ' +
  'matches no resident document (closed, evicted, or never opened) fails with ' +
  'TOOL_DOC_NOT_FOUND. The optional "kind" ' +
  'filters by crash kind, given by name: "java", "native", "anr", ' +
  '"tombstone", or "unknown" for a kind the engine does not cover — the ' +
  'same named values the "rows" tool reports for crash rows; a kind that ' +
  'does not occur in the document yields zero events. "limit" caps the ' +
  'number of listed events (default 500, max 2000); when the list is ' +
  'truncated the result says so with "truncated": true, and "total" still ' +
  'reports the real number of crash events. The analysis runs inside the log ' +
  'engine in one pass, so the time it takes grows with the document size — ' +
  'use "search" with a count first, or narrow the scope with a filter, when ' +
  'the document is large.';

export function createCrashesTool(manager: DocumentManager): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args: Record<string, unknown>, ctx: ToolContext): Promise<CrashesOutput>;
} {
  return {
    name: 'crashes',
    title: crashesToolTitle,
    description: crashesToolDescription,
    inputSchema: crashesInputSchema,
    outputSchema: withErrorEnvelope(crashesOutputSchema),
    async handle(args, ctx) {
      const docId = typeof args['doc'] === 'string' ? args['doc'] : undefined;

      const kind = typeof args['kind'] === 'string' ? args['kind'] : undefined;
      const limit = typeof args['limit'] === 'number' ? args['limit'] : 500;
      const openCtx: OpenContext = { signal: ctx.signal };

      const result = await manager.crashes({ kind, limit }, docId, openCtx);
      return {
        crashes: result.items,
        total: result.total,
        groups: result.groups,
        truncated: result.truncated,
        hitCount: result.hitCount,
        elapsedMs: result.elapsedMs,
      };
    },
  };
}
