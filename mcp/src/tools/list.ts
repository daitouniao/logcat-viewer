import { isAbsolute } from 'node:path';

import { z } from 'zod';

import { ToolErrorCode, withErrorEnvelope } from '../contract.js';
import { ToolError } from '../tool-error.js';
import type { DocMeta, DocumentManager, ExplicitEncoding, OpenContext } from '../docs/manager.js';
import type { ToolContext } from '../tool-context.js';

/** 显式编码四值（与引擎编码轴一致；能力守卫沿用 encodingOverride）。 */
const EXPLICIT_ENCODINGS = ['Utf8', 'Gbk', 'Utf16Le', 'Utf16Be'] as const;

export const listOutputSchema = z.object({
  docs: z.array(
    z.object({
      docId: z.string(),
      path: z.string(),
      rowCount: z.number().int().nonnegative(),
      encoding: z.string(),
      /**
       * 该文档是否为会话的活跃文档（`doc` 缺省时各文档访问工具作用的文档；
       * 会话内恰一条为 true，无驻留文档时列表为空）。
       */
      active: z.boolean(),
      /** 当前标记总数：打开时从侧车恢复的标记加上本会话经 marks 写入后的实时值。 */
      markedCount: z.number().int().nonnegative(),
      identity: z.union([z.null(), z.record(z.string(), z.unknown())]),
      /** 源格式标识（引擎描述符 format，如 "Logcat" / "Dlt"）。 */
      format: z.string(),
      /** 声明列集（有序，每项含 id/labelKey/width/defaultVisible），供调用方按列标识构造查询与导出。 */
      columns: z.array(
        z.object({
          id: z.string(),
          labelKey: z.string(),
          width: z.number(),
          /** 该列在该源格式下是否缺省呈现（列池可能大于缺省可见列）。 */
          defaultVisible: z.boolean(),
        }),
      ),
      /** 装载模式："OneShot"（一次性装载）或 "Progressive"（渐进装载）。 */
      loadMode: z.string(),
      /** 引擎实际读取的源路径（与请求路径可能不同，如解码产物）。 */
      sourcePath: z.union([z.null(), z.string()]),
      elapsedMs: z.number().nonnegative(),
    }),
  ),
});

export type ListOutput = z.infer<typeof listOutputSchema>;

/**
 * 打开路径：可选参数，显式声明供客户端内省；缺省 = 查询会话内全部驻留文档。
 * 不设 min(1)：空串属于「打开请求缺少路径」，须穿透到 handler 以
 * `TOOL_PATH_REQUIRED` 报错（spec 锁定的错误码），不能被 schema 校验拦下。
 * strict 拒绝未知键：挡住调用方拼错参数名后静默失效。
 */
export const listInputSchema = z
  .object({
    path: z.string().optional().describe('要打开的日志文件绝对路径；省略则查询会话内全部驻留文档'),
    encoding: z
      .enum(EXPLICIT_ENCODINGS)
      .optional()
      .describe(
        '显式指定文件编码（Utf8 / Gbk / Utf16Le / Utf16Be）；省略时由引擎自动判定',
      ),
  })
  .strict();

export const listToolTitle = 'Open or inspect the log document (optional explicit encoding)';

/**
 * 工具描述（面向模型）。
 *
 * 编码口径如实披露（mcp/log-access「正文按引擎归一后的文本返回」）：四值编码
 * 轴均受支持，编码标识取引擎判定结果，非 UTF-8 源正文已归一为 UTF-8 返回
 * （不是乱码）。只读边界一并声明，避免模型尝试写入类操作。标记口径与
 * search/marks 一致：markedCount 为当前总数（打开恢复 + 本会话写入的实时
 * 回填值）。源描述元信息（format/columns/loadMode/sourcePath）原样取自引擎
 * 描述符，供调用方按列标识构造查询与导出。多文档会话口径（design D5/D9）：
 * 驻留上限、最近打开在前的排序、活跃标记与 LRU 淘汰语义都在此处披露。
 */
export const listToolDescription =
  'Open a log file by absolute path and return the metadata of every document resident ' +
  'in this session (document id, path, total row count, encoding, whether it is the ' +
  'active document, current mark count, file identity, source format, declared columns, ' +
  'load mode and the engine\'s source path), or omit "path" to inspect the ' +
  'resident documents without opening anything. Opening a path keeps the previously ' +
  'opened documents resident and makes the new one the active document; the most recently ' +
  'opened document comes first, and exactly one entry carries "active": true — that is the ' +
  'document every other tool addresses when its optional "doc" is omitted. The session ' +
  'keeps up to 4 documents resident by default (config.json "maxResidentDocs" raises or ' +
  'lowers the limit); when opening another document would exceed it, the least recently ' +
  'used document is evicted and its engine handle freed without failing the open, and its ' +
  'id then fails with TOOL_DOC_NOT_FOUND (call "list" any time to see what is resident). ' +
  'The mark count ("markedCount") is the current total of rows ' +
  'marked in the document — marks restored from the companion mark file at open plus any ' +
  'marks written via the "marks" tool in this session; query them with "rows" using a ' +
  'filter {"markedOnly": true}. Files are opened ' +
  'read-only; this tool never modifies the file. UTF-8, GBK and UTF-16 (both byte orders) ' +
  'text logs are supported: ' +
  'the log engine detects the file encoding and the "encoding" field reports it ("Utf8", ' +
  '"Gbk", "Utf16Le" or "Utf16Be"); non-UTF-8 sources are transcoded to UTF-8, so their ' +
  'Chinese text is returned readable instead of garbled. To override detection, pass ' +
  '"encoding" ("Utf8", "Gbk", "Utf16Le" or "Utf16Be"); when omitted the engine detects ' +
  'the encoding automatically. Explicit ' +
  'encoding requires an engine that supports it. Binary files are rejected. Failure codes: ' +
  'a path that does not exist (or cannot be read) fails with TOOL_FILE_NOT_FOUND; a readable ' +
  'file that is not a supported log format (e.g. a binary such as an mp4) fails with ' +
  'TOOL_FORMAT_UNSUPPORTED; omitting "path" is always a successful inspection that returns an ' +
  'empty "docs" array when nothing is resident, so treat an empty array as "no document" ' +
  'instead of waiting for an error. The "format" ' +
  'field identifies the source format ("Logcat", "Dlt", ...) and "columns" is the ordered ' +
  'declared column pool (each entry carries "id", "labelKey", "width" and "defaultVisible") — ' +
  'use the column ids to build query and export conditions; "defaultVisible" tells whether ' +
  'that column is shown by default in the source format, so the pool can be larger than the ' +
  'default visible set. Column visibility is a host concern and does not change this ' +
  'metadata; "loadMode" is "OneShot" or "Progressive", and ' +
  '"sourcePath" is the path the engine actually reads (it can differ from the requested ' +
  'path, e.g. a decoded artifact). These fields come from the engine descriptor unchanged; ' +
  'a descriptor that lacks one of them yields an empty string, an empty array or null ' +
  'instead of failing the call. Opening uses the file-proxy settings file only when one is ' +
  'explicitly configured (LOGCAT_MCP_SETTINGS_FILE or config.json settingsPath); otherwise ' +
  'the proxy stays off. Off opens locally (failures report file errors), On always reads ' +
  'through the proxy, and Auto falls back to the proxy only when a direct open fails; a ' +
  'readable file that is not text is still rejected as unsupported. Proxy failures return ' +
  'TOOL_PROXY_UNAVAILABLE with the requested path and a discernible reason (not connected, ' +
  'launch failed, launch timed out, connection interrupted, protocol mismatch); a proxy ' +
  'failure is never reported as an unreadable file. Proxy documents are re-pulled on every ' +
  'open, so reopening picks up remote changes; queries within one open reuse the loaded ' +
  'document. Opening a large file may take a while (progress is reported when supported); ' +
  'cancellation is honored.';

/** 列集条目整形：描述符条目原样取值，形状不符按空值兜底（不使 list 失败）。
 *  `defaultVisible` 缺失视为可见（spec：缺省视为可见）。 */
function toColumnEntry(entry: Record<string, unknown>): {
  id: string;
  labelKey: string;
  width: number;
  defaultVisible: boolean;
} {
  return {
    id: typeof entry['id'] === 'string' ? entry['id'] : '',
    labelKey: typeof entry['labelKey'] === 'string' ? entry['labelKey'] : '',
    width: typeof entry['width'] === 'number' ? entry['width'] : 0,
    defaultVisible: typeof entry['defaultVisible'] === 'boolean' ? entry['defaultVisible'] : true,
  };
}

/** 构造 list 工具的元信息条目（无驻留文档时 docs 为空数组）。 */
function toDocEntry(meta: DocMeta): ListOutput['docs'][number] {
  return {
    docId: meta.docId,
    path: meta.path,
    rowCount: meta.rowCount,
    encoding: meta.encoding,
    active: meta.active,
    markedCount: meta.markedCount,
    identity: (meta.identity as Record<string, unknown> | null) ?? null,
    format: meta.format,
    columns: meta.columns.map(toColumnEntry),
    loadMode: meta.loadMode,
    sourcePath: meta.sourcePath,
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
    outputSchema: withErrorEnvelope(listOutputSchema),
    async handle(args, ctx) {
      // schema 已把 path 校验为 string | undefined（null 在校验层拒绝），此处断言收窄。
      const path = args['path'] as string | undefined;
      const encoding = args['encoding'] as ExplicitEncoding | undefined;
      const openCtx: OpenContext = {
        signal: ctx.signal,
        progress: ctx.progress,
        ...(encoding !== undefined ? { encoding } : {}),
      };

      if (path === undefined) {
        return { docs: manager.list().map(toDocEntry) };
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

      await manager.open(path, openCtx);
      // 打开成功后返回会话全景（最近打开在前，含活跃标记），而非仅新开项。
      return { docs: manager.list().map(toDocEntry) };
    },
  };
}
