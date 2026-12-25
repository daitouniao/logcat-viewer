import { z } from 'zod';

import { withErrorEnvelope } from '../contract.js';
import type { LogcoreEngine } from '../logcore/engine.js';
import { assertPathAllowed, loadSearchConfig, statIsDirectory } from '../search-config.js';

/**
 * 引擎响应的形态三态（logcore/raw-search）：content → hits；count → count +
 * filesMatched；files → files。字段按形态可选，truncated / timedOut / elapsedMs
 * 恒在（timedOut 为超时部分结果标志，change rgsearch-robustness）。
 */
const contextLineSchema = z.object({
  line: z.number().int().nonnegative(),
  text: z.string(),
});

const hitSchema = z.object({
  path: z.string(),
  line: z.number().int().nonnegative(),
  text: z.string(),
  /** 来源编码（仅编码探测转码的文件命中携带）。 */
  encoding: z.string().optional(),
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
  /** 超时标志：时限触发返回部分结果（与 truncated 独立）。 */
  timedOut: z.boolean(),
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
    /** 起始路径：文件或目录（必须落在服务端允许根白名单内）。 */
    path: z.string().min(1).describe(
      'File or directory path to search. The path must be inside one of the configured search allow-roots; when no allow-roots are configured the tool is entirely disabled and every call fails with TOOL_PATH_FORBIDDEN (the error message explains how to configure it). A denied call lists the current allow-roots so you can pick a valid path',
    ),
    /** Rust 正则语法（引擎正则语法口径）。 */
    pattern: z.string().min(1).describe(
      'Rust regex syntax pattern (the engine regex dialect). A syntactically invalid pattern is rejected with TOOL_FAILED; the error message reports the offending pattern, its byte offset and line/column, and the engine diagnostic with a caret pointing at the offending character',
    ),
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
    /** glob 模式列表（rg 原生口径：相对路径匹配，`!` 排除优先；缺省排除叠加注入）。 */
    glob: z
      .array(z.string().min(1)).optional()
      .describe(
        'Glob patterns (rg -g semantics, matched against the path relative to the search root): a pattern like *.log narrows the search to log files; prefix ! to exclude, e.g. a pair of *.log plus !node_modules/**. A whitelist glob (one WITHOUT "!") overrides any other ignore logic (ripgrep wording: "This always overrides any other ignore logic"): files it matches are searched even when they are hidden or excluded by .gitignore/.ignore, and the "hidden"/"noIgnore" switches then have no effect on them. When several patterns match the same file the LAST one wins: ["!a.txt", "*.txt"] still searches a.txt, while ["*.txt", "!a.txt"] excludes it. To narrow without widening, put the exclusion AFTER the inclusion, e.g. ["*.txt", "!.hidden.txt"]. The server additionally merges its configured default exclusion globs (common build-artifact directories) into directory searches and those cannot be un-excluded - to search inside an excluded directory, pass the directory itself as "path". Ignored when "path" is a single file (explicit files are always searched, matching rg behavior)',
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
  '"path" may be any file or directory inside the configured allow-roots and no "doc" routing is involved. ' +
  'This tool can also be served as the only data tool of a search-only server instance (the ' +
  'log tools are then not registered at all); its arguments, results and errors are identical ' +
  'in either instance. Hit text is the RAW ' +
  'line content with 0-based PHYSICAL line numbers: lines are never re-mapped to parsed ' +
  'document rows, no log parsing or folding is applied, and these numbers are the same ' +
  '0-based numbering the log tools use (identical to the editor line number minus one). ' +
  'Regular expressions use Rust regex syntax; a ' +
  'syntactically invalid pattern is rejected with TOOL_FAILED and the error message ' +
  'reports the offending pattern, its byte offset and line/column, and the engine ' +
  'diagnostic with a caret pointing at the offending character. Directory ' +
  'searches follow rg traversal semantics: ignore rules (.gitignore / .ignore / .rgignore) ' +
  'are respected and hidden files are skipped by default (toggle with "noIgnore" / ' +
  '"hidden"); binary files (NUL bytes) are silently skipped; UTF-16 files are transcoded ' +
  'via BOM detection, non-BOM non-UTF-8 text files are probed with a GBK-first heuristic and ' +
  'detected-encoding hits carry an "encoding" label, while undetectable files keep the ' +
  'lossy fallback (undecodable bytes rendered as replacement characters); file ' +
  'paths in results are shown relative to the search root with "/" separators. Result ' +
  'shapes ("mode"): "content" (default) returns hits with path, line, text and optional ' +
  'context; "count" returns the exact total hit count plus the number of matched files ' +
  '(full scan, output stays tiny); "files" returns a distribution of hit counts per file ' +
  '(in traversal order). Case modes: "sensitive" (default, rg default), "insensitive", or ' +
  '"smart" (insensitive when the pattern is all lowercase, sensitive when it contains ' +
  'uppercase). Caps: "maxHits" defaults to 100 and caps hits in "content" mode or listed ' +
  'files in "files" mode; the engine hard cap is 1000 and exceeding it is rejected by the ' +
  'engine (value-domain validation is the engine\'s authority — the server validates ' +
  'argument shape only). Context lines: "before" and "after" (integers, default 0) add that ' +
  'many surrounding lines to each hit in "content" mode; every context line carries its own ' +
  'line number and raw text, it never counts toward "maxHits", and the window is clamped at ' +
  'the file boundary; both are ignored in "count"/"files" modes. They are the only context ' +
  'arguments — there is no "context" parameter, unknown arguments are rejected outright, so ' +
  'request surrounding lines with "before"/"after" and read them back from each hit\'s ' +
  '"context" array. Globs follow rg -g semantics matched against the path relative ' +
  'to the search root with "!" exclusion taking precedence; a whitelist glob (one without ' +
  '"!") overrides any other ignore logic (ripgrep wording: "This always overrides any ' +
  'other ignore logic"), so files it matches are searched even when they are hidden or ' +
  'excluded by .gitignore/.ignore - the "hidden"/"noIgnore" switches do not apply to them; ' +
  'when several patterns match one file the LAST one wins, so to narrow without widening ' +
  'put the exclusion after the inclusion, e.g. ["*.txt", "!.hidden.txt"]; the server merges its ' +
  'configured default exclusion globs (common build-artifact directories: node_modules, ' +
  'target, dist, build, bin, obj, .git, ...) into every directory search and they cannot ' +
  'be un-excluded by caller globs — to search inside an excluded directory, pass the ' +
  'directory itself as "path" (default exclusions never apply to an explicit single-file ' +
  'path, matching rg behavior); ' +
  '"multiline" allows cross-line matches reported as the full matched line block like rg ' +
  '--multiline. TIME BOUND: every search is bounded by a server-configured time limit ' +
  '(default 20000 ms, soft cap at checkpoint granularity); when the limit triggers the ' +
  'scan stops and the call returns the hits collected so far with "timedOut": true — ' +
  'independent of "truncated", which only reflects the maxHits cap; partial counts and ' +
  'distributions in that case are not exact. LARGE RESULT WORKFLOW: when you expect many hits, first call with ' +
  'mode "count" to learn the scale, then mode "files" to see which files hold the hits, ' +
  'narrow with "glob" (e.g. one noisy file), and finally page the details with "offset" + ' +
  '"maxHits" instead of pulling everything into context. ACCESS CONTROL: every search ' +
  'path must be inside one of the configured allow-roots ("allowRoots" in the search ' +
  'config file "search.json" at the server deployment root, next to the dist directory); ' +
  'when no allow-roots are configured the tool is entirely disabled and every call fails ' +
  'with TOOL_PATH_FORBIDDEN — the error message explains how to configure it, and a ' +
  'denied call lists the current allow-roots so you can pick a valid path. When that file ' +
  'is missing the server writes it with built-in defaults (empty allow-roots, so the tool ' +
  'stays disabled until an allow-root is filled in). Configuration ' +
  'changes take effect on the next call (no server restart needed). Truncation: when the cap is ' +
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
      // 策略（允许根 / 缺省排除 / 超时）逐调用热加载（design D5）。
      const config = loadSearchConfig();
      const pathInput = args['path'] as string;
      assertPathAllowed(pathInput, config);

      const request: Record<string, unknown> = {
        path: pathInput,
        pattern: args['pattern'],
        maxHits: typeof args['maxHits'] === 'number' ? args['maxHits'] : 100,
        timeoutMs: config.timeoutMs,
      };
      // 缺省排除注入：目录形态将配置排除模式以 `!` 前缀叠加在调用方 glob 之后
      // （rg Override 后者优先 → 缺省排除不可被调用方解除）；单文件形态不注入。
      if (statIsDirectory(pathInput) === true && config.defaultExcludes.length > 0) {
        const caller = Array.isArray(args['glob']) ? (args['glob'] as string[]) : [];
        request['glob'] = [...caller, ...config.defaultExcludes.map((p) => `!${p}`)];
      } else if (args['glob'] !== undefined) {
        request['glob'] = args['glob'];
      }
      if (args['mode'] !== undefined) request['mode'] = args['mode'];
      if (args['offset'] !== undefined) request['offset'] = args['offset'];
      if (args['case'] !== undefined) request['case'] = args['case'];
      if (args['before'] !== undefined) request['before'] = args['before'];
      if (args['after'] !== undefined) request['after'] = args['after'];
      if (args['multiline'] !== undefined) request['multiline'] = args['multiline'];
      if (args['hidden'] !== undefined) request['hidden'] = args['hidden'];
      if (args['noIgnore'] !== undefined) request['noIgnore'] = args['noIgnore'];

      const raw = (await engine.rawSearch(JSON.stringify(request))) as RgsearchOutput;
      return shiftLinesToZeroBased(raw);
    },
  };
}

/**
 * 引擎 raw-search 的行号为 1 基物理行号；对外统一为 0 基物理行号（与 rows /
 * context / marks 同口径，恒与编辑器行号差 1）。命中行与上下文行同口径；
 * "count" / "files" 形态不含行号，原样返回。
 */
function shiftLinesToZeroBased(result: RgsearchOutput): RgsearchOutput {
  if (result.hits === undefined) return result;
  return {
    ...result,
    hits: result.hits.map((hit) => ({
      ...hit,
      line: Math.max(0, hit.line - 1),
      ...(hit.context !== undefined
        ? {
            context: hit.context.map((contextLine) => ({
              ...contextLine,
              line: Math.max(0, contextLine.line - 1),
            })),
          }
        : {}),
    })),
  };
}
