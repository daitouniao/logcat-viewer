import { isAbsolute } from 'node:path';

import { z } from 'zod';

import { ToolErrorCode } from '../contract.js';
import { ToolError } from '../tool-error.js';
import type { DocumentManager, DocMeta, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

export const listOutputSchema = z.object({
  docs: z.array(
    z.object({
      docId: z.string(),
      path: z.string(),
      rowCount: z.number().int().nonnegative(),
      encoding: z.string(),
      /** 当前标记总数：打开时从侧车恢复的标记加上本会话经 marks 写入后的实时值。 */
      markedCount: z.number().int().nonnegative(),
      identity: z.union([z.null(), z.record(z.string(), z.unknown())]),
      elapsedMs: z.number().nonnegative(),
    }),
  ),
});

export type ListOutput = z.infer<typeof listOutputSchema>;

/**
 * 打开路径：可选参数，显式声明供客户端内省；缺省 = 查询当前驻留文档。
 * 不设 min(1)：空串属于「打开请求缺少路径」，须穿透到 handler 以
 * `TOOL_PATH_REQUIRED` 报错（spec 锁定的错误码），不能被 schema 校验拦下。
 * strict 拒绝未知键：挡住调用方拼错参数名后静默失效。
 */
export const listInputSchema = z
  .object({
    path: z.string().optional().describe('要打开的日志文件绝对路径；省略则查询当前驻留文档'),
    encoding: z
      .enum(['Utf8', 'Gbk'])
      .optional()
      .describe('显式指定文件编码（Utf8 或 Gbk）；省略时由引擎自动判定'),
  })
  .strict();

export const listToolTitle = 'Open or inspect the log document (optional explicit encoding)';

/**
 * 工具描述（面向模型）。
 *
 * 编码口径如实披露（mcp/log-access「正文按引擎归一后的文本返回」）：
 * UTF-8 与 GBK 均受支持，编码标识取引擎判定结果，GBK 源正文已归一为
 * UTF-8 返回（不是乱码）。只读边界一并声明，避免模型尝试写入类操作。
 * 标记口径与 search/marks 一致：markedCount 为当前总数（打开恢复 +
 * 本会话写入的实时回填值）。
 */
export const listToolDescription =
  'Open a log file by absolute path and return its metadata (document id, path, total row ' +
  'count, encoding, current mark count, file identity), or omit "path" to inspect the ' +
  'currently open document. The mark count ("markedCount") is the current total of rows ' +
  'marked in the document — marks restored from the companion mark file at open plus any ' +
  'marks written via the "marks" tool in this session; query them with "rows" using a ' +
  'filter {"markedOnly": true}. Files are opened ' +
  'read-only; this tool never modifies the file. UTF-8 and GBK text logs are supported: ' +
  'the log engine detects the file encoding and the "encoding" field reports it ("Utf8" ' +
  'or "Gbk"); GBK files are transcoded to UTF-8, so their Chinese text is returned ' +
  'readable instead of garbled. To override detection, pass "encoding" ("Utf8" or ' +
  '"Gbk"); when omitted the engine detects the encoding automatically. Explicit ' +
  'encoding requires an engine that supports it. Binary files are rejected. Opening a ' +
  'large file may take a while (progress is reported when supported); cancellation is ' +
  'honored.';

/** 构造 list 工具的元信息条目（无驻留文档时 docs 为空数组）。 */
function toDocEntry(meta: DocMeta): ListOutput['docs'][number] {
  return {
    docId: meta.docId,
    path: meta.path,
    rowCount: meta.rowCount,
    encoding: meta.encoding,
    markedCount: meta.markedCount,
    identity: (meta.identity as Record<string, unknown> | null) ?? null,
    elapsedMs: meta.elapsedMs,
  };
}

export function createListTool(manager: DocumentManager): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args: Record<string, unknown>, ctx: ToolContext): Promise<ListOutput>;
} {
  return {
    name: 'list',
    title: listToolTitle,
    description: listToolDescription,
    inputSchema: listInputSchema,
    outputSchema: listOutputSchema,
    async handle(args, ctx) {
      // schema 已把 path 校验为 string | undefined（null 在校验层拒绝），此处断言收窄。
      const path = args['path'] as string | undefined;
      const encoding = args['encoding'] as 'Utf8' | 'Gbk' | undefined;
      const openCtx: OpenContext = {
        signal: ctx.signal,
        progress: ctx.progress,
        ...(encoding !== undefined ? { encoding } : {}),
      };

      if (path === undefined) {
        const current = manager.current();
        return { docs: current === null ? [] : [toDocEntry(current)] };
      }

      if (path === '') {
        throw new ToolError(ToolErrorCode.PathRequired, 'A non-empty absolute path is required to open a log');
      }

      if (!isAbsolute(path)) {
        // 引擎对相对路径只会报难懂的 InvalidArg；此处显式拒绝并回显原路径，
        // 与 spec「显式绝对路径打开」及工具描述口径一致，不做 cwd 归一化猜测。
        throw new ToolError(
          ToolErrorCode.Failed,
          `"${path}" is not an absolute path; log files must be opened by absolute path`,
        );
      }

      const meta = await manager.open(path, openCtx);
      return { docs: [toDocEntry(meta)] };
    },
  };
}
