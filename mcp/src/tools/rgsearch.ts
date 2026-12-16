import { z } from 'zod';

import { withErrorEnvelope } from '../contract.js';
import type { LogcoreEngine } from '../logcore/engine.js';

/**
 * 引擎响应的形态三态（logcore/raw-search）：content → hits；count → count +
 * filesMatched；files → files。字段按形态可选，truncated 与 elapsedMs 恒在。
 */
const contextLineSchema = z.object({
  line: z.number().int().nonnegative(),
  text: z.string(),
});

const hitSchema = z.object({
  path: z.string(),
  line: z.number().int().nonnegative(),
  text: z.string(),
  context: z.array(contextLineSchema).optional(),
});

export const rgsearchOutputSchema = z.object({
  hits: z.array(hitSchema).optional(),
  count: z.number().int().nonnegative().optional(),
  filesMatched: z.number().int().nonnegative().optional(),
  files: z
    .array(z.object({ path: z.string(), count: z.number().int().nonnegative() }))
    .optional(),
  truncated: z.boolean(),
  elapsedMs: z.number().nonnegative(),
});

export type RgsearchOutput = z.infer<typeof rgsearchOutputSchema>;

/**
 * 服务端本地校验限于形状与类型（spec 校验职责划分）：取值域硬帽
 * （maxHits 超引擎硬帽、offset 超宽松上限）不在本地预判，由引擎权威判定
 * 并经既有错误映射原样透传。
 */
export const rgsearchInputSchema = z
  .object({
    /** 起始路径：文件或目录（任意路径，不绑定驻留文档）。 */
    path: z.string().min(1).describe('File or directory path to search'),
    /** Rust 正则语法（引擎正则语法口径）。 */
    pattern: z.string().min(1).describe('Rust regex syntax pattern'),
    /** 结果形态三态：content（缺省）/ count / files。 */
    mode: z
      .union([z.literal('content'), z.literal('count'), z.literal('files')])
      .optional()
      .describe(
        'Result shape: "content" returns hit details (default), "count" returns the exact total hit count and matched-file count across all files (full scan, ignores maxHits), "files" returns a per-file hit-count distribution',
      ),
    /** 分页跳过（全局命中序跨文件累计，仅明细形态生效）。 */
    offset: z
      .number().int().nonnegative().optional()
      .describe(
        'Skip the first N hits of the deterministic global hit order (traversal order, ascending line within a file; multi-line matches count by their start line). Applies to "content" mode only. Use for paging through large result sets',
      ),
    /** glob 模式列表（rg 原生口径：相对路径匹配，`!` 排除优先）。 */
    glob: z
      .array(z.string().min(1)).optional()
      .describe(
        'Glob patterns (rg -g semantics, matched against the path relative to the search root): a pattern like *.log narrows the search to log files; prefix ! to exclude, e.g. a pair of *.log plus !node_modules/**; exclude patterns take precedence. Providing a whitelist glob un-excludes files ignored by ignore rules (rg native behavior). Ignored when "path" is a single file (explicit files are always searched, matching rg behavior)',
      ),
    /** 大小写三模式：sensitive（缺省）/ insensitive / smart。 */
    case: z
      .union([z.literal('sensitive'), z.literal('insensitive'), z.literal('smart')])
      .optional()
      .describe(
        'Case mode: "sensitive" (default, rg default), "insensitive", or "smart" (case-insensitive when the pattern is all lowercase, case-sensitive when it contains uppercase)',
      ),
    /**
     * 结果上限：content 限命中条数、files 限文件数、count 不适用；
     * 缺省 100（引擎硬帽 1000，超出由引擎拒绝并透传）。
     */
    maxHits: z
      .number().int().positive().optional()
      .describe(
        'Cap on returned hits in "content" mode or listed files in "files" mode (the count in "count" mode is never capped). Defaults to 100; the engine hard cap is 1000 and exceeding it is rejected by the engine as an error (truncation sets "truncated": true)',
      ),
    /** 前置上下文行数（缺省 0；仅明细形态生效，其余形态忽略）。 */
    before: z
      .number().int().nonnegative().optional()
      .describe(
        'Context lines before each hit (each with its own line number and raw text; window clamped to the file boundary, never counts toward maxHits). Defaults to 0; ignored in "count"/"files" modes',
      ),
    /** 后置上下文行数（缺省 0；仅明细形态生效，其余形态忽略）。 */
    after: z
      .number().int().nonnegative().optional()
      .describe('Context lines after each hit (same semantics as "before"). Defaults to 0; ignored in "count"/"files" modes'),
    /** 多行匹配（缺省否）。 */
    multiline: z
      .boolean().optional()
      .describe(
        'Allow the pattern to match across line boundaries (default false); a multi-line hit reports its start line and the full matched line block as text, as rg --multiline prints',
      ),
    /** 搜索隐藏文件与隐藏目录（缺省跳过）。 */
    hidden: z
      .boolean().optional()
      .describe(
        'Also search hidden files and directories (dot-prefixed). Defaults to false (skipped, rg default); irrelevant when "path" is a single file',
      ),
    /** 无视 ignore 规则（缺省尊重）。 */
    noIgnore: z
      .boolean().optional()
      .describe(
        'Ignore .gitignore / .ignore / .rgignore rules (rg --no-ignore). Defaults to false (rules are respected); irrelevant when "path" is a single file',
      ),
  })
  .strict();

export const rgsearchToolTitle = 'Search files and directories with the ripgrep engine';

export const rgsearchToolDescription =
  'Search files or directory trees with the ripgrep engine (grep-regex / grep-searcher): ' +
  'recursive multi-file line search that is completely independent of any open document — ' +
  '"path" may be any file or directory and no "doc" routing is involved. Hit text is the RAW ' +
  'line content with 1-based PHYSICAL line numbers: lines are never re-mapped to parsed ' +
  'document rows, no log parsing or folding is applied, and physical line numbers have no ' +
  'mapping to document row numbers. Regular expressions use Rust regex syntax. Directory ' +
  'searches follow rg traversal semantics: ignore rules (.gitignore / .ignore / .rgignore) ' +
  'are respected and hidden files are skipped by default (toggle with "noIgnore" / ' +
  '"hidden"); binary files (NUL bytes) are silently skipped; UTF-16 files are transcoded ' +
  'via BOM detection and undecodable bytes are rendered as replacement characters; file ' +
  'paths in results are shown relative to the search root with "/" separators. Result ' +
  'shapes ("mode"): "content" (default) returns hits with path, line, text and optional ' +
  'context; "count" returns the exact total hit count plus the number of matched files ' +
  '(full scan, output stays tiny); "files" returns a distribution of hit counts per file ' +
  '(in traversal order). Case modes: "sensitive" (default, rg default), "insensitive", or ' +
  '"smart" (insensitive when the pattern is all lowercase, sensitive when it contains ' +
  'uppercase). Caps: "maxHits" defaults to 100 and caps hits in "content" mode or listed ' +
  'files in "files" mode; the engine hard cap is 1000 and exceeding it is rejected by the ' +
  'engine (value-domain validation is the engine\'s authority — the server validates ' +
  'argument shape only). Globs follow rg -g semantics matched against the path relative ' +
  'to the search root with "!" exclusion taking precedence, and never filter an explicit ' +
  'single-file path (explicit files are always searched, matching rg behavior); ' +
  '"multiline" allows cross-line matches reported as the full matched line block like rg ' +
  '--multiline. LARGE RESULT WORKFLOW: when you expect many hits, first call with ' +
  'mode "count" to learn the scale, then mode "files" to see which files hold the hits, ' +
  'narrow with "glob" (e.g. one noisy file), and finally page the details with "offset" + ' +
  '"maxHits" instead of pulling everything into context. Truncation: when the cap is ' +
  'reached the scan stops and "truncated" is true (hits returned equal the cap); in ' +
  '"count" mode the total is never truncated. Errors: a missing path fails with ' +
  'TOOL_FILE_NOT_FOUND, unreadable paths with TOOL_FILE_UNREADABLE, invalid regexes or ' +
  'values beyond engine caps are rejected by the engine and surfaced as errors — the ' +
  'server validates argument shape only. Deterministic ordering: files are traversed in ' +
  'sorted order and hits ascend by line within a file, so "offset" paging is stable ' +
  'across calls.';

export function createRgsearchTool(engine: LogcoreEngine): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args: Record<string, unknown>): Promise<RgsearchOutput>;
} {
  return {
    name: 'rgsearch',
    title: rgsearchToolTitle,
    description: rgsearchToolDescription,
    inputSchema: rgsearchInputSchema,
    outputSchema: withErrorEnvelope(rgsearchOutputSchema),
    async handle(args) {
      // 服务端本地校验限于形状与类型（zod strict 已在壳层执行）；取值域
      // 硬帽由引擎权威判定并透传。maxHits 缺省 100 为服务端定值（spec）。
      const request: Record<string, unknown> = {
        path: args['path'],
        pattern: args['pattern'],
        maxHits: typeof args['maxHits'] === 'number' ? args['maxHits'] : 100,
      };
      if (args['mode'] !== undefined) request['mode'] = args['mode'];
      if (args['offset'] !== undefined) request['offset'] = args['offset'];
      if (args['glob'] !== undefined) request['glob'] = args['glob'];
      if (args['case'] !== undefined) request['case'] = args['case'];
      if (args['before'] !== undefined) request['before'] = args['before'];
      if (args['after'] !== undefined) request['after'] = args['after'];
      if (args['multiline'] !== undefined) request['multiline'] = args['multiline'];
      if (args['hidden'] !== undefined) request['hidden'] = args['hidden'];
      if (args['noIgnore'] !== undefined) request['noIgnore'] = args['noIgnore'];

      const raw = await engine.rawSearch(JSON.stringify(request));
      return raw as RgsearchOutput;
    },
  };
}
