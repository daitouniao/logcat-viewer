/**
 * 主动关闭驻留文档工具（mcp-hygiene-close-schema-info；design D1；多文档口径
 * 见 change `mcp-multi-doc-session` design D6）。
 *
 * 长会话中释放驻留文档的引擎句柄：编排走 manager 的打开互斥队列（装载进行
 * 中调用时排队到装载完成后执行，不取消进行中的打开）。携带 `doc` 只关该档、
 * 其余保留；省略则关活跃文档。无驻留文档且无标识时幂等成功，携带的标识不
 * 存在（含排队期间被关闭 / 淘汰）返回 TOOL_DOC_NOT_FOUND。引擎 close 内标记
 * 侧车同步落盘（best-effort，失败无宿主可见结果），描述里向调用方披露该
 * 口径。引擎与服务端不随本次调用卸载。
 */
import { z } from 'zod';

import { withErrorEnvelope } from '../contract.js';
import type { DocumentManager } from '../docs/manager.js';

/** close 工具的出参模式：是否释放了驻留文档（宿主受理口径）。 */
export const closeOutputSchema = z.object({
  /** 本次调用是否释放了一个驻留文档；无驻留文档时为 false（幂等成功）。 */
  closed: z.boolean(),
});

export type CloseOutput = z.infer<typeof closeOutputSchema>;

/** close 工具的标题与描述：面向模型的说明文本。 */
export const closeToolTitle = 'logcat MCP close document';

export const closeToolDescription =
  'Release a resident log document and free its engine handle. Use it in long ' +
  'sessions after finishing with a document to free memory; the optional "doc" names the ' +
  'document to close — when omitted the active document (the one opened most recently in ' +
  'this session) is closed and the other resident documents stay resident; with an ' +
  'identifier only that document is closed and the rest keep working. The call is ' +
  'idempotent for the no-identifier form — ' +
  'with no resident document it succeeds with "closed": false instead of erroring, while ' +
  'an identifier that matches no resident document (already closed, evicted, or never ' +
  'opened here) fails with TOOL_DOC_NOT_FOUND. After a close the active document becomes ' +
  'the most recently opened of the remaining documents. If an ' +
  'open request is still in progress, the close is applied after that open completes ' +
  '(the open itself is not cancelled). Pending export jobs are not interrupted: they ' +
  'keep their own data reference and run to completion. On close the engine ' +
  'synchronously flushes pending mark state to its sidecar file; flushing is ' +
  'best-effort, so marks made since the last successful flush may be lost if it ' +
  'fails. This does not shut down the server or unload the engine — the document can ' +
  'be opened again afterwards.';

/** close 工具的输入模式：可选文档标识（省略 = 活跃文档）。 */
export const closeInputSchema = z
  .object({
    /** 文档标识；缺省关闭活跃文档（会话内最近打开的文档）。 */
    doc: z
      .string()
      .optional()
      .describe('文档标识；缺省关闭活跃文档（会话内最近打开的文档），其余驻留文档保留'),
  })
  .strict();

/** 构造 close 工具定义。 */
export function createCloseTool(manager: DocumentManager): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args?: Record<string, unknown>): Promise<CloseOutput>;
} {
  return {
    name: 'close',
    title: closeToolTitle,
    description: closeToolDescription,
    inputSchema: closeInputSchema,
    outputSchema: withErrorEnvelope(closeOutputSchema),
    handle(args) {
      const docId = typeof args?.['doc'] === 'string' ? (args['doc'] as string) : undefined;
      return manager.closeResident(docId);
    },
  };
}
