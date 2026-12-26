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
      'File or directory to search; must be inside one of the configured search allow-roots. With no allow-roots configured every call fails with TOOL_PATH_FORBIDDEN and a denied call lists the current allow-roots',
    ),
    /** Rust 正则语法（引擎正则语法口径）。 */
    pattern: z.string().min(1).describe(
      'Rust regex syntax. An invalid pattern is rejected with TOOL_FAILED; the error gives the offending pattern, its byte offset, line/column and the engine diagnostic with a caret',
    ),
    /** 命中内容排除正则（可选；命中行/块被其匹配即剔除，引擎正则语法）。 */
    excludePattern: z
      .string().min(1).optional()
      .describe(
        'Optional Rust regex: a hit whose line text matches it is DROPPED - it applies to all three modes (a "count" total and "files"/"filesMatched" are then post-exclusion), takes no "offset" slot and no "maxHits" room, and a file whose every hit is dropped is not a matched file. Shares the "case" switch with "pattern"; in "multiline" mode the whole matched block is tested, so a match anywhere inside it drops the hit. An invalid exclusion pattern fails with TOOL_FAILED naming this field',
      ),
    /** 结果形态三态：content（缺省）/ count / files。 */
    mode: z
      .union([z.literal('content'), z.literal('count'), z.literal('files')])
      .optional()
      .describe(
        '"content" (default) hit details; "count" exact total hits plus matched files across all files (full scan, ignores maxHits); "files" per-file hit counts in traversal order',
      ),
    /** 分页跳过（全局命中序跨文件累计，仅明细形态生效）。 */
    offset: z
      .number().int().nonnegative().optional()
      .describe(
        'Skip the first N hits of the deterministic global hit order (sorted traversal, ascending line within a file; a multi-line match counts by its start line). "content" mode only; use for paging',
      ),
    /** glob 模式列表（rg 原生口径：相对路径匹配，`!` 排除优先；缺省排除叠加注入）。 */
    glob: z
      .array(z.string().min(1)).optional()
      .describe(
        'Glob patterns (rg -g semantics, matched against the path relative to the search root): *.log narrows the search; prefix "!" to exclude. A whitelist glob (one WITHOUT "!") overrides any other ignore logic: matched files are searched even when hidden or excluded by .gitignore/.ignore, and the "hidden"/"noIgnore" switches then have no effect on them. When several patterns match one file the LAST one wins, so to narrow without widening put the exclusion AFTER the inclusion, e.g. ["*.txt", "!.hidden.txt"]. The server merges its configured default exclusion globs into directory searches and they cannot be un-excluded by caller globs - to search inside an excluded directory, pass the directory itself as "path". Ignored when "path" is a single file',
      ),
    /** 大小写三模式：sensitive（缺省）/ insensitive / smart。 */
    case: z
      .union([z.literal('sensitive'), z.literal('insensitive'), z.literal('smart')])
      .optional()
      .describe(
        '"sensitive" (default, rg default), "insensitive", or "smart" (insensitive when the pattern is all lowercase, sensitive when it contains uppercase)',
      ),
    /**
     * 结果上限：content 限命中条数、files 限文件数、count 不适用；
     * 缺省 100（引擎硬帽 1000，超出由引擎拒绝并透传）。
     */
    maxHits: z
      .number().int().positive().optional()
      .describe(
        'Cap on hits in "content" mode or listed files in "files" mode (the "count" total is never capped). Defaults to 100; engine hard cap 1000 and beyond it the engine rejects the call; truncation sets "truncated": true',
      ),
    /** 前置上下文行数（缺省 0；仅明细形态生效，其余形态忽略）。 */
    before: z
      .number().int().nonnegative().optional()
      .describe(
        'Context LINES before each hit - a count, not a line-number range. Capped at 10 (larger values are rejected by the engine); the cap applies to "before" and "after" independently. Defaults to 0; ignored in "count"/"files" modes',
      ),
    /** 后置上下文行数（缺省 0；仅明细形态生效，其余形态忽略）。 */
    after: z
      .number().int().nonnegative().optional()
      .describe(
        'Context LINES after each hit - not a line-number range. Same semantics as "before", same independent cap of 10. Defaults to 0; ignored in "count"/"files" modes',
      ),
    /** 多行匹配（缺省否）。 */
    multiline: z
      .boolean().optional()
      .describe(
        'Allow matches across line boundaries (default false); a multi-line hit reports its start line and the full matched block as text, as rg --multiline prints',
      ),
    /** 搜索隐藏文件与隐藏目录（缺省跳过）。 */
    hidden: z
      .boolean().optional()
      .describe(
        'Also search hidden files and directories (default false, rg default); irrelevant when "path" is a single file',
      ),
    /** 无视 ignore 规则（缺省尊重）。 */
    noIgnore: z
      .boolean().optional()
      .describe(
        'Ignore .gitignore / .ignore / .rgignore rules (rg --no-ignore); defaults to false. Irrelevant when "path" is a single file',
      ),
  })
  .strict();

export const rgsearchToolTitle = 'Search files and directories with the ripgrep engine';

export const rgsearchToolDescription =
  'Search files or directory trees with the ripgrep engine (grep-regex / grep-searcher): ' +
  'recursive multi-file line search, independent of any open document — "path" is any file or ' +
  'directory inside the configured allow-roots, with no "doc" routing. It can also be the only ' +
  'data tool of a search-only server instance (the log tools are then not registered at all); ' +
  'its arguments, results and errors are identical in either instance.\n\n' +
  'Hits: the RAW line content with 0-based PHYSICAL line numbers, never re-mapped to parsed ' +
  'document rows (no log parsing or folding) — the same 0-based numbering the log tools use ' +
  '(editor line number minus one). Paths are relative to the search root with "/" separators; ' +
  'files are traversed in sorted order and hits ascend by line, so "offset" paging is ' +
  'stable.\n\n' +
  'Shapes: "content" (default) hit details, "count" exact total hits plus matched files (full ' +
  'scan, ignores maxHits), "files" per-file counts — see each parameter for mode, case and the ' +
  'other rules. "excludePattern" drops hits, so they count nowhere in any of the three shapes.\n\n' +
  'Caps: "maxHits" defaults to 100, engine hard cap 1000 — beyond it the engine rejects the ' +
  'call (value-domain validation is the engine\'s authority; the server validates argument ' +
  'shape only); reaching the cap sets "truncated": true with hits returned equal the cap, ' +
  'while "count" totals are never truncated.\n\n' +
  'Context lines: "before" and "after" (integers, default 0) add that many surrounding lines to ' +
  'each hit in "content" mode — they are COUNTS of lines per hit, not a line-number range. ' +
  'Each side is capped at 10 lines independently (above 10 is rejected by the engine), every ' +
  'line carries its own line number and raw text, it never counts toward "maxHits", and the ' +
  'window is clamped at the file boundary; both are ignored in "count"/"files" modes. There is ' +
  'no "context" parameter — unknown arguments are rejected outright, so pass "before"/"after" ' +
  'and read them back from each hit\'s "context" array.\n\n' +
  'Traversal (directories): ignore rules (.gitignore / .ignore / .rgignore) are respected, ' +
  'hidden files are skipped by default (toggle with "noIgnore" / "hidden"), binary files (NUL ' +
  'bytes) are silently skipped; UTF-16 files are transcoded via BOM detection, non-BOM ' +
  'non-UTF-8 files are probed with a GBK-first heuristic and detected hits carry an "encoding" ' +
  'label, undetectable files keep the lossy fallback (replacement characters). GBK probing ' +
  'has a 256 MB size limit: larger files are searched as raw bytes without an encoding label. ' +
  'Glob rules: ' +
  'see "glob"; "multiline" reports cross-line matches as the full ' +
  'matched block like rg --multiline.\n\n' +
  'TIME BOUND: every search has a server-configured limit (default 20000 ms, soft cap at ' +
  'checkpoint granularity); on trigger the scan stops and returns the hits collected so far ' +
  'with "timedOut": true — independent of "truncated", which only reflects the maxHits cap; ' +
  'partial counts and distributions are then not exact.\n\n' +
  'LARGE RESULT WORKFLOW: check mode "count" for the scale, then "files" for which files ' +
  'hold the hits, narrow with "glob", and page with "offset" + "maxHits".\n\n' +
  'ACCESS CONTROL: every search path must be inside the configured allow-roots ("allowRoots" ' +
  'in "search.json" at the server deployment root); with none ' +
  'configured the tool is entirely disabled and every call fails with TOOL_PATH_FORBIDDEN — ' +
  'the error explains how to configure it and a denied call lists the current allow-roots; a ' +
  'missing file is written with built-in defaults (empty allow-roots) and changes take effect ' +
  'on the next call (no server restart needed).\n\n' +
  'Errors: a missing path fails with TOOL_FILE_NOT_FOUND, unreadable paths with ' +
  'TOOL_FILE_UNREADABLE; invalid regexes and out-of-cap values are rejected by the engine and ' +
  'surfaced as errors (the server validates argument shape only).';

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
      if (args['excludePattern'] !== undefined) request['excludePattern'] = args['excludePattern'];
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
