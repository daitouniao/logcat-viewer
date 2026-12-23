/**
 * 目录时间覆盖查询工具（change `mcp-query-surface-batch`，capability `mcp/dir-scan`）。
 *
 * 把引擎的渐进事件流（`logcore/directory-scan`：file → range → 终态）压平成
 * 「限时扫描 + 部分结果」的单次调用：MCP 是请求-响应，不做渐进通知，也不做
 * jobId 双工具模型（design D2/D3）。
 *
 * 事件时序事实（`crates/core/src/dir_scan.rs`）：引擎先纯路径递归枚举、按体积
 * 升序排队，再逐个分类——`file` 事件在分类完成时才发出，`range` 事件随后补
 * 时间；终态（done / cancelled / error）恰为最后一条。超时或取消时先 cancel、
 * 再轮询至多 1.5 s 等终态、最后 free（design D4：free 会等扫描线程，先等终态
 * 避免阻塞引擎 worker）。
 *
 * 时间串口径：目录扫描的 first/last 全部经引擎 `TimeScan` 产出，定宽
 * `MM-DD HH:MM:SS`（文本与 DLT 同形），整体并集可直接字符串比较。
 */
import { readdir, stat } from 'node:fs/promises';
import { join, relative } from 'node:path';
import { z } from 'zod';

import { ToolErrorCode, withErrorEnvelope } from '../contract.js';
import { mapEngineError } from '../logcore/codes.js';
import type { LogcoreEngine } from '../logcore/engine.js';
import { ToolError } from '../tool-error.js';
import type { ToolContext } from '../tool-context.js';

/** 超时缺省与硬帽（spec「超时与部分结果」：缺省 15 秒，上限 120 秒）。 */
export const DEFAULT_TIMEOUT_MS = 15000;
export const MAX_TIMEOUT_MS = 120000;

/** 事件轮询间隔（与服务端进度通知节流同量级）。 */
const POLL_INTERVAL_MS = 150;
/** 取消后等终态的最长时间；超时未终态仍执行 free（design D4）。 */
const CANCEL_DRAIN_MS = 1500;
/** 逐文件项条数上限（design D5）。 */
export const MAX_FILES = 1000;
/** 候选路径条数上限（design D3）。 */
export const MAX_PENDING = 500;

const dirscanEntrySchema = z.object({
  name: z.string(),
  /** 目录列举型容器的 entry 才有大小；流式列举的 entry 缺省不下发。 */
  size: z.number().int().nonnegative().optional(),
  encrypted: z.boolean().optional(),
  supported: z.boolean().optional(),
  first: z.string().nullable(),
  last: z.string().nullable(),
});

const dirscanFileSchema = z.object({
  /** 相对扫描根目录的相对路径，`/` 分隔。 */
  path: z.string(),
  size: z.number().int().nonnegative(),
  /** 引擎 `FileClass::category` 的原样取值。 */
  category: z.enum(['text', 'dlt', 'gzip', 'tarGz', 'zip', 'sevenZ', 'unsupported']),
  /** 容器形态：目录列举型（zip / sevenZ）为 directory，流式列举型（tarGz）为 stream。 */
  listing: z.enum(['directory', 'stream']).optional(),
  first: z.string().nullable(),
  last: z.string().nullable(),
  /** 内容可解析出时间；false 时 first/last 为 null（不用修改时间或文件名推断）。 */
  timeAvailable: z.boolean(),
  entries: z.array(dirscanEntrySchema).optional(),
  /** 文件项自身的项级错误（如容器损坏）；子目录错误走顶层 errors。 */
  error: z.object({ code: z.string(), message: z.string() }).optional(),
});

export const dirscanOutputSchema = z.object({
  /** 原样回显调用方传入的 path（design D1：不解析、不规范化）。 */
  root: z.string(),
  /** 已完成分类的文件项数（截断前）。 */
  scannedFiles: z.number().int().nonnegative(),
  files: z.array(dirscanFileSchema),
  /** 目录整体时间范围：各文件项范围的并集（无任何可解析时间为双 null）。 */
  range: z.object({ first: z.string().nullable(), last: z.string().nullable() }),
  /** 非「已分类文件项」的项级错误（不可读子目录等）。 */
  errors: z.array(
    z.object({
      path: z.string(),
      entry: z.string().optional(),
      code: z.string(),
      message: z.string(),
    }),
  ),
  /** 超时或取消后未上报的候选路径（仅路径；只在 timedOut / cancelled 时下发）。 */
  pending: z.array(z.object({ path: z.string() })).optional(),
  timedOut: z.boolean(),
  cancelled: z.boolean().optional(),
  truncated: z.boolean(),
  elapsedMs: z.number().nonnegative(),
});

export type DirscanOutput = z.infer<typeof dirscanOutputSchema>;

export const dirscanInputSchema = z
  .object({
    /** 待扫描目录：只读访问，无允许根限制；路径指向文件或不存在时被拒绝。 */
    path: z.string().min(1).describe(
      'Directory path to scan for log time coverage. Read-only access with NO allow-root ' +
        'restriction (the same policy as opening documents). The path must be a directory; ' +
        'a missing path or one pointing at a file is rejected with TOOL_FAILED',
    ),
    /** 扫描超时上限毫秒：1–120000，缺省 15000；到点按部分结果返回。 */
    timeoutMs: z.number().int().min(1).max(MAX_TIMEOUT_MS).optional().describe(
      `Scan time budget in milliseconds (1-${MAX_TIMEOUT_MS}, default ${DEFAULT_TIMEOUT_MS}). The tool always ` +
        'returns within this budget: on timeout it returns a partial result (completed files with times, ' +
        'plus candidate paths under "pending") instead of an error',
    ),
  })
  .strict();

export const dirscanToolTitle = 'Scan a directory for log time coverage';

export const dirscanToolDescription =
  'Scan a local directory READ-ONLY and report the time coverage of the log files inside ' +
  'it — "what time range does this directory cover and which file covers when" — without ' +
  'opening any document and without any allow-root restriction (directory scanning is a ' +
  'read-only operation, the same policy as opening documents). Each item in "files" ' +
  'reports its relative path, category (text / dlt / gzip / tarGz / zip / sevenZ / ' +
  'unsupported; compressed containers carry "listing": "directory" for zip/7z or "stream" ' +
  'for tar.gz), and first/last time parsed from file CONTENT (shown as stored, no ' +
  'timezone conversion; files with no parsable time are marked "timeAvailable": false — ' +
  'file modification time or file name is never used as a substitute). Compressed ' +
  'containers expand to entries: the "entries" list carries per-entry time ranges and the ' +
  'file item itself carries the aggregate range (the union of its entry ranges). The ' +
  'overall "range" is the union of all reported file ranges. The result also reports ' +
  '"scannedFiles" (the number of classified file items before any cap) and "elapsedMs". ' +
  'The scan never loads files, ' +
  'never creates document handles, never writes to disk or cache, and does not touch any ' +
  'resident document. The tool returns within "timeoutMs" (default 15000, max 120000): on ' +
  'timeout or client cancellation it returns a PARTIAL result instead of an error — ' +
  'completed file items keep their times, while candidate paths not yet reported are ' +
  'listed under "pending" (path only, no category or time; container entries are not ' +
  'listed) so you can narrow "path" and retry, or pick a candidate and open it with ' +
  '"list"; the result sets "timedOut" or "cancelled" accordingly. "files" is capped at ' +
  '1000 items and "pending" at 500 — exceeding either sets "truncated": true. When the ' +
  'engine lacks the directory scan capability the call fails with TOOL_ENGINE_UNAVAILABLE ' +
  '(no per-file fallback is attempted); the path pre-check rejects a missing path with ' +
  'TOOL_FILE_NOT_FOUND and a path pointing at a file with TOOL_FAILED, and an engine-level ' +
  'root failure (unreadable or vanished mid-race) ends the scan with its mapped error, ' +
  'while errors on individual files or subdirectories are reported per item — the "error" ' +
  'field on the file item itself, or the top-level "errors" list for paths that are not ' +
  'classified files (such as unreadable subdirectories) — and do not fail the whole scan.';

/** 扫描期间的休眠：客户端取消立即唤醒。 */
function sleep(ms: number, signal: AbortSignal | undefined): Promise<void> {
  return new Promise((resolve) => {
    const done = () => {
      clearTimeout(timer);
      signal?.removeEventListener('abort', done);
      resolve();
    };
    const timer = setTimeout(done, ms);
    if (signal !== undefined) {
      if (signal.aborted) {
        done();
        return;
      }
      signal.addEventListener('abort', done, { once: true });
    }
  });
}

interface ScanEntryItem {
  name: string;
  size?: number;
  encrypted?: boolean;
  supported?: boolean;
  first: string | null;
  last: string | null;
}

interface ScanFileItem {
  path: string;
  size: number;
  category: 'text' | 'dlt' | 'gzip' | 'tarGz' | 'zip' | 'sevenZ' | 'unsupported';
  listing?: 'directory' | 'stream';
  first: string | null;
  last: string | null;
  timeAvailable: boolean;
  entries?: ScanEntryItem[];
  error?: { code: string; message: string };
}

interface ScanItemError {
  path: string;
  entry?: string;
  code: string;
  message: string;
}

/** 终态事件形状（done / cancelled / error）。 */
type TerminalEvent =
  | { type: 'done' }
  | { type: 'cancelled' }
  | { type: 'error'; code: number; params: Record<string, unknown> };

/**
 * 事件聚合器：file / range / itemError 归并为逐文件项与项级错误清单。
 *
 * 引擎契约保证 file 事件先于其 range 事件；range 先到而 file 未到时以占位
 * 文件项承接（category 暂记 unsupported，正常实现不触发）。
 */
class DirScanAggregator {
  readonly files = new Map<string, ScanFileItem>();
  readonly itemErrors: ScanItemError[] = [];
  terminal: TerminalEvent | null = null;

  consume(events: Array<Record<string, unknown>>): void {
    for (const event of events) {
      const type = event['type'];
      if (type === 'file') {
        this.onFile(event);
      } else if (type === 'range') {
        this.onRange(event);
      } else if (type === 'itemError') {
        this.onItemError(event);
      } else if (type === 'done') {
        this.terminal = { type: 'done' };
      } else if (type === 'cancelled') {
        this.terminal = { type: 'cancelled' };
      } else if (type === 'error') {
        this.terminal = {
          type: 'error',
          code: typeof event['code'] === 'number' ? event['code'] : -1,
          params: (event['params'] as Record<string, unknown> | undefined) ?? {},
        };
      }
    }
  }

  private onFile(event: Record<string, unknown>): void {
    const path = String(event['path'] ?? '');
    if (path === '') return;
    const listing = event['listing'];
    const item: ScanFileItem = {
      path,
      size: typeof event['size'] === 'number' ? event['size'] : 0,
      category: (typeof event['category'] === 'string' ? event['category'] : 'unsupported') as ScanFileItem['category'],
      ...(listing === 'directory' || listing === 'stream' ? { listing } : {}),
      first: null,
      last: null,
      timeAvailable: false,
      ...(Array.isArray(event['entries']) && event['entries'].length > 0
        ? {
            entries: (event['entries'] as Array<Record<string, unknown>>).map((entry) => ({
              name: String(entry['name'] ?? ''),
              ...(typeof entry['size'] === 'number' ? { size: entry['size'] } : {}),
              ...(typeof entry['encrypted'] === 'boolean' ? { encrypted: entry['encrypted'] } : {}),
              ...(typeof entry['supported'] === 'boolean' ? { supported: entry['supported'] } : {}),
              first: null,
              last: null,
            })),
          }
        : {}),
    };
    this.files.set(path, item);
  }

  private onRange(event: Record<string, unknown>): void {
    const path = String(event['path'] ?? '');
    if (path === '') return;
    let item = this.files.get(path);
    if (item === undefined) {
      // 引擎契约保证 file 先于 range；防御性占位。
      item = { path, size: 0, category: 'unsupported', first: null, last: null, timeAvailable: false };
      this.files.set(path, item);
    }
    const first = typeof event['first'] === 'string' ? event['first'] : null;
    const last = typeof event['last'] === 'string' ? event['last'] : null;
    const entry = typeof event['entry'] === 'string' && event['entry'] !== '' ? event['entry'] : null;
    if (entry !== null) {
      let target = item.entries?.find((candidate) => candidate.name === entry);
      if (target === undefined) {
        // 流式列举（tarGz）的 entry 由 range 事件现场建档。
        target = { name: entry, first: null, last: null };
        item.entries = [...(item.entries ?? []), target];
      }
      target.first = first;
      target.last = last;
      return;
    }
    // entry 为空：散装文件范围或容器聚合范围，同一承接路径。
    item.first = first;
    item.last = last;
    item.timeAvailable = item.first !== null && item.last !== null;
  }

  private onItemError(event: Record<string, unknown>): void {
    const path = String(event['path'] ?? '');
    if (path === '') return;
    const mapped = mapEngineError({
      code: typeof event['code'] === 'number' ? event['code'] : -1,
      params: (event['params'] as Record<string, unknown> | undefined) ?? {},
    });
    const entry = typeof event['entry'] === 'string' && event['entry'] !== '' ? event['entry'] : undefined;
    const item = this.files.get(path);
    if (item !== undefined) {
      item.error = { code: mapped.code, message: mapped.message };
      return;
    }
    // 不是已分类文件项（不可读子目录等）：单独成项，不编造类别。
    this.itemErrors.push({
      path,
      ...(entry !== undefined ? { entry } : {}),
      code: mapped.code,
      message: mapped.message,
    });
  }
}

/** 目录整体范围：各文件项范围的并集（引擎时间串为定宽 `MM-DD HH:MM:SS`，直接字符串比较）。 */
function unionRange(files: ScanFileItem[]): { first: string | null; last: string | null } {
  let first: string | null = null;
  let last: string | null = null;
  for (const item of files) {
    if (item.first !== null && (first === null || item.first < first)) first = item.first;
    if (item.last !== null && (last === null || item.last > last)) last = item.last;
  }
  return { first, last };
}

/** 文件项排序：首条时间升序（时间不可用置末），同序按相对路径（design D5）。 */
function compareFileItems(a: ScanFileItem, b: ScanFileItem): number {
  if (a.first !== null && b.first !== null) {
    if (a.first !== b.first) return a.first < b.first ? -1 : 1;
  } else if (a.first !== null) {
    return -1;
  } else if (b.first !== null) {
    return 1;
  }
  return a.path < b.path ? -1 : a.path > b.path ? 1 : 0;
}

/**
 * 只读路径枚举（design D3.1–D3.5）：超时或取消后补齐候选路径。
 * 不跟随符号链接、不读内容；单条路径失败只跳过该项；按相对路径去重。
 */
async function enumerateCandidatePaths(
  root: string,
  reported: Set<string>,
  cap: number,
): Promise<string[]> {
  const found: string[] = [];
  const seen = new Set<string>(reported);
  const walk = async (dir: string): Promise<void> => {
    if (found.length >= cap) return;
    let entries;
    try {
      entries = await readdir(dir, { withFileTypes: true });
    } catch {
      return; // 不可读子目录静默跳过（引擎会以错误项上报，此处只补路径）。
    }
    for (const entry of entries) {
      if (found.length >= cap) return;
      if (entry.isSymbolicLink()) continue;
      const full = join(dir, entry.name);
      if (entry.isDirectory()) {
        await walk(full);
      } else if (entry.isFile()) {
        const rel = relative(root, full).replaceAll('\\', '/');
        if (seen.has(rel)) continue;
        seen.add(rel);
        found.push(rel);
      }
    }
  };
  await walk(root);
  return found;
}

/** 取消或超时后的收尾：先 cancel，再轮询至多 1.5 s 等终态，最后 free（design D3/D4）。 */
async function drainAfterStop(
  engine: LogcoreEngine,
  slot: number,
  aggregator: DirScanAggregator,
): Promise<void> {
  try {
    await engine.cancelDirScan(slot);
  } catch {
    // 已不在可取消状态（如已完成）：按既有事件收尾。
  }
  const deadline = Date.now() + CANCEL_DRAIN_MS;
  while (Date.now() < deadline && aggregator.terminal === null) {
    const events = await engine.pollDirScan(slot);
    aggregator.consume(events);
    if (aggregator.terminal !== null) break;
    await sleep(50, undefined);
  }
}

/** 目录时间覆盖查询工具。 */
export function createDirscanTool(engine: LogcoreEngine): {
  name: string;
  title: string;
  description: string;
  inputSchema: z.ZodType;
  outputSchema: z.ZodType;
  handle(args: Record<string, unknown>, ctx?: ToolContext): Promise<DirscanOutput>;
} {
  return {
    name: 'dirscan',
    title: dirscanToolTitle,
    description: dirscanToolDescription,
    inputSchema: dirscanInputSchema,
    outputSchema: withErrorEnvelope(dirscanOutputSchema),
    async handle(args, ctx) {
      const signal = ctx?.signal;
      const root = args['path'] as string;
      const timeoutMs =
        typeof args['timeoutMs'] === 'number' ? (args['timeoutMs'] as number) : DEFAULT_TIMEOUT_MS;
      const startedAt = Date.now();

      // 能力守卫（spec：能力缺失以 TOOL_ENGINE_UNAVAILABLE 拒绝并点明能力名，
      // 不做逐文件打开的降级）。
      const supported = await engine.dirScanSupported();
      if (!supported) {
        throw new ToolError(
          ToolErrorCode.EngineUnavailable,
          'The logcore engine does not provide the directory scan capability ' +
            '(logcore_begin_dir_scan and related exports are missing); ' +
            'no per-file fallback is performed',
        );
      }

      // 路径预检（spec「路径指向文件被拒绝」）：不存在 → TOOL_FILE_NOT_FOUND，
      // 指向文件 → TOOL_FAILED；引擎侧校验仍在（竞态时终态 error 兜底）。
      let rootMeta;
      try {
        rootMeta = await stat(root);
      } catch {
        throw new ToolError(ToolErrorCode.FileNotFound, `Directory not found: ${root}`);
      }
      if (!rootMeta.isDirectory()) {
        throw new ToolError(ToolErrorCode.Failed, `Path is not a directory: ${root}`);
      }

      const slot = await engine.beginDirScan(root);
      const aggregator = new DirScanAggregator();
      let timedOut = false;
      let cancelled = false;
      try {
        const deadline = startedAt + timeoutMs;
        for (;;) {
          const events = await engine.pollDirScan(slot);
          aggregator.consume(events);
          if (aggregator.terminal !== null) break;
          if (signal?.aborted === true) {
            cancelled = true;
          } else if (Date.now() >= deadline) {
            timedOut = true;
          }
          if (timedOut || cancelled) {
            await drainAfterStop(engine, slot, aggregator);
            break;
          }
          await sleep(POLL_INTERVAL_MS, signal);
        }

        // 根目录级失败（不可访问 / 非目录 / 不存在）以错误终结；
        // 超时或取消后的终态 error 不升级为整体失败（部分结果优先）。
        const terminal = aggregator.terminal;
        if (terminal?.type === 'error' && !timedOut && !cancelled) {
          const mapped = mapEngineError({ code: terminal.code, params: terminal.params });
          throw new ToolError(mapped.code as ToolError['code'], mapped.message);
        }
      } finally {
        await engine.freeDirScan(slot);
      }
      // 排序与上限（design D5）：先排序后截断，truncated 按截断前数量判定。
      const allFiles = [...aggregator.files.values()].sort(compareFileItems);
      const truncated = allFiles.length > MAX_FILES;
      const files = allFiles.slice(0, MAX_FILES);

      const output: DirscanOutput = {
        root,
        scannedFiles: allFiles.length,
        files,
        range: unionRange(allFiles),
        errors: aggregator.itemErrors,
        timedOut,
        ...(cancelled ? { cancelled: true } : {}),
        truncated,
        elapsedMs: Date.now() - startedAt,
      };

      // 候选路径补齐（design D3）：仅在超时或取消时执行；多取 1 条以判定
      // 候选自身是否被上限截断。
      if (timedOut || cancelled) {
        const reported = new Set<string>(aggregator.files.keys());
        for (const error of aggregator.itemErrors) {
          reported.add(error.path);
        }
        const found = await enumerateCandidatePaths(root, reported, MAX_PENDING + 1);
        output.pending = found.slice(0, MAX_PENDING).map((path) => ({ path }));
        if (found.length > MAX_PENDING) {
          output.truncated = true;
        }
      }
      return output;
    },
  };
}
