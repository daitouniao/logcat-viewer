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
      /** 文档打开时从侧车恢复的标记行数（无恢复标记为 0）。 */
      markedCount: z.number().int().nonnegative(),
      identity: z.union([z.null(), z.record(z.string(), z.unknown())]),
      elapsedMs: z.number().nonnegative(),
    }),
  ),
});

export type ListOutput = z.infer<typeof listOutputSchema>;

export const listInputSchema = z.object({}).passthrough();

export const listToolTitle = 'Open or inspect the log document';

/**
 * 工具描述（面向模型）。
 *
 * UTF-8-only 与 GBK 乱码的已知行为在此如实披露（design D7）；只读边界
 * 一并声明，避免模型尝试写入类操作。
 */
export const listToolDescription =
  'Open a log file by absolute path and return its metadata (document id, path, total row ' +
  'count, encoding, restored mark count, file identity), or omit "path" to inspect the ' +
  'currently open document. The restored mark count ("markedCount") reflects rows marked in ' +
  'a desktop shell session and persisted in the companion mark file; marks are read-only ' +
  'here — query them with "rows" using a filter {"markedOnly": true}. Files are opened ' +
  'read-only; this tool never modifies the file. Only UTF-8 text logs are supported: ' +
  'non-UTF-8 text (e.g. GBK) opens without error but its content will show mojibake, and ' +
  'binary files are rejected. Opening a large file may take a while (progress is reported ' +
  'when supported); cancellation is honored.';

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
      const path = typeof args['path'] === 'string' ? args['path'] : undefined;
      const openCtx: OpenContext = { signal: ctx.signal, progress: ctx.progress };

      if (path === undefined || path === '') {
        if (args['path'] === '') {
          throw new ToolError(ToolErrorCode.PathRequired, 'A non-empty absolute path is required to open a log');
        }
        const current = manager.current();
        return { docs: current === null ? [] : [toDocEntry(current)] };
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
