/**
 * 会话文档管理器（design D3/D4/D7）。
 *
 * v0 单文档模型：打开新路径先建后切（失败保留驻留文档）；文档标识
 * `doc-<n>` 会话内自增；源文件变化在下次查询前重建（保留原文档标识）。
 * 打开过程可干预：进度经回调上报（调用方再按进度令牌转发），取消经
 * AbortSignal 传播到引擎。
 */
import { stat as statPath } from 'node:fs/promises';

import { ToolErrorCode } from '../contract.js';
import { ToolError } from '../tool-error.js';
import { MAX_PAGE_ROWS } from '../tools/rows.js';
import type { LogcoreEngine } from '../logcore/engine.js';

/** 引擎身份摘要（descriptor.identity，透传给调用方）。 */
export interface DocIdentity {
  size: number;
  mtimeMs: number;
  headHash?: string;
  tailHash?: string;
}

export interface DocMeta {
  docId: string;
  path: string;
  rowCount: number;
  encoding: string;
  identity: DocIdentity | null;
  elapsedMs: number;
}

interface ResidentDoc {
  docId: string;
  path: string;
  slot: number;
  rowCount: number;
  encoding: string;
  identity: DocIdentity | null;
}

export interface OpenContext {
  /** 打开进度回调（仅携带进度令牌时由调用方提供）。 */
  progress?(stage: string, value: number, total: number | null): void;
  /** 取消信号：中止打开（或中止查询触发的重建）。 */
  signal?: AbortSignal;
}

const OPEN_TICK_MS = 25;
/** plan 请求 JSON（design D2：形状镜像 C# LogFileLoader，proxy 为形状占位）。 */
function buildRequestJson(path: string, tempDir: string, cacheDir: string): string {
  return JSON.stringify({
    kind: 'File',
    path,
    mode: 'Auto',
    proxy: {
      pipeName: `logcat-mcp-${process.pid}-${Date.now()}`,
      // 契约要求非空；本地直开不启动代理，占位满足形状（同 C# 先例）。
      launchFile: 'logcat-mcp-unused.exe',
      launchArgs: [],
      launchTimeoutMs: 3000,
    },
    options: { tempDir, sidecar: { dir: cacheDir } },
  });
}

/** 把任意异常翻译成工具层带码失败；引擎不可用统一归 TOOL_ENGINE_UNAVAILABLE。 */
function normalizeEngineError(error: unknown): ToolError {
  if (error instanceof ToolError) return error;
  const message = error instanceof Error ? error.message : String(error);
  return new ToolError(ToolErrorCode.EngineUnavailable, `Logcore engine failure: ${message}`);
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => {
    setTimeout(resolve, ms);
  });
}

export class DocumentManager {
  private resident: ResidentDoc | null = null;
  private nextDocNumber = 1;
  /** 打开互斥：并发打开/重建请求排队，杜绝双打开竞态（design D8）。 */
  private openQueue: Promise<unknown> = Promise.resolve();

  constructor(
    private readonly engine: LogcoreEngine,
    private readonly tempDir: string,
    private readonly cacheDir: string,
  ) {}

  /** 当前驻留文档元信息；无驻留返回 null。 */
  current(): DocMeta | null {
    const doc = this.resident;
    if (doc === null) return null;
    return {
      docId: doc.docId,
      path: doc.path,
      rowCount: doc.rowCount,
      encoding: doc.encoding,
      identity: doc.identity,
      elapsedMs: 0,
    };
  }

  /** 打开（或复用/重建）文档并返回元信息；打开互斥下串行执行。 */
  async open(path: string, ctx: OpenContext = {}): Promise<DocMeta> {
    const task = this.openQueue.then(() => this.openInner(path, ctx));
    this.openQueue = task.catch(() => undefined);
    return task;
  }

  private async openInner(path: string, ctx: OpenContext): Promise<DocMeta> {
    const started = Date.now();
    const stat = await this.statFile(path, ctx);
    const doc = this.resident;

    if (doc !== null && doc.path === path && this.sameIdentity(doc.identity, stat)) {
      return this.metaOf(doc);
    }

    // 先建后切：新文档完整建立才释放旧文档（spec 原子切换语义）。
    // 同路径重建（新鲜度触发）保留原文档标识（design D8）。
    const isRebuild = doc !== null && doc.path === path;
    const newDoc = await this.buildDoc(path, stat, ctx, isRebuild ? doc.docId : undefined);
    const oldDoc = this.resident;
    this.resident = newDoc;
    if (oldDoc !== null && oldDoc.slot !== newDoc.slot) {
      await this.engine.call('closeAndFree', { slot: oldDoc.slot }).catch(() => undefined);
    }
    return { ...this.metaOf(newDoc), elapsedMs: Date.now() - started };
  }

  /**
   * 确保驻留文档可用：源文件在打开后被改写则重建（保留文档标识）。
   * 查询触发重建视同打开，复用进度与取消语义（design D8）。
   */
  private async ensureFresh(ctx: OpenContext): Promise<ResidentDoc> {
    const doc = this.resident;
    if (doc === null) {
      throw new ToolError(ToolErrorCode.DocNotFound, 'No document is open in this session');
    }
    const stat = await this.statFile(doc.path, ctx);
    if (!this.sameIdentity(doc.identity, stat)) {
      await this.open(doc.path, ctx);
    }
    const fresh = this.resident;
    if (fresh === null) {
      throw new ToolError(ToolErrorCode.DocNotFound, 'No document is open in this session');
    }
    return fresh;
  }

  /** 源文件 stat；不存在/不可读直接抛对应带码失败（本方法不会返回 null）。 */
  private async statFile(path: string, ctx: OpenContext): Promise<Stats> {
    this.throwIfCancelled(ctx);
    try {
      const stat = await statPath(path);
      if (stat.isDirectory()) {
        throw new ToolError(
          ToolErrorCode.FormatUnsupported,
          `Input is a directory, not a text log: ${path}`,
        );
      }
      return { size: stat.size, mtimeMs: stat.mtimeMs, isDirectory: () => stat.isDirectory() };
    } catch (error) {
      if (error instanceof ToolError) throw error;
      const code = (error as NodeJS.ErrnoException).code ?? '';
      if (code === 'ENOENT') {
        throw new ToolError(ToolErrorCode.FileNotFound, `Log file not found: ${path}`);
      }
      throw new ToolError(
        ToolErrorCode.FileUnreadable,
        `Log file is not readable: ${path} (${code || 'unknown error'})`,
      );
    }
  }

  private throwIfCancelled(ctx: OpenContext): void {
    if (ctx.signal?.aborted === true) {
      throw new ToolError(ToolErrorCode.Cancelled, 'Request was cancelled by the client');
    }
  }

  private sameIdentity(identity: DocIdentity | null, stat: Stats): boolean {
    if (identity === null) return false;
    return identity.size === stat.size && identity.mtimeMs === stat.mtimeMs;
  }

  private metaOf(doc: ResidentDoc): DocMeta {
    return {
      docId: doc.docId,
      path: doc.path,
      rowCount: doc.rowCount,
      encoding: doc.encoding,
      identity: doc.identity,
      elapsedMs: 0,
    };
  }

  /** 完整打开流程：plan → commit → 装载观察循环 → descriptor。重建时传入原文档标识。 */
  private async buildDoc(
    path: string,
    stat: Stats,
    ctx: OpenContext,
    reuseDocId?: string,
  ): Promise<ResidentDoc> {
    this.throwIfCancelled(ctx);
    await this.ensureStorageDirs();

    const requestJson = buildRequestJson(path, this.tempDir, this.cacheDir);
    const plan = await this.engine
      .call<{ slot: number; planJson: unknown }>('plan', { requestJson })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    const slot = plan.slot;

    try {
      await this.engine.call('commit', { slot });
      const rowCount = await this.awaitLoaded(slot, ctx);
      const descriptor = await this.engine
        .call<Record<string, unknown>>('getDescriptor', { slot })
        .catch((error: unknown) => {
          throw normalizeEngineError(error);
        });
      return {
        docId: reuseDocId ?? `doc-${this.nextDocNumber++}`,
        path,
        slot,
        rowCount,
        encoding: typeof descriptor['encoding'] === 'string' ? descriptor['encoding'] : 'Utf8',
        identity: {
          size: stat.size,
          mtimeMs: stat.mtimeMs,
          ...(typeof (descriptor['identity'] as DocIdentity | undefined)?.headHash === 'string'
            ? { headHash: (descriptor['identity'] as DocIdentity).headHash }
            : {}),
          ...(typeof (descriptor['identity'] as DocIdentity | undefined)?.tailHash === 'string'
            ? { tailHash: (descriptor['identity'] as DocIdentity).tailHash }
            : {}),
        },
      };
    } catch (error) {
      // 打开失败/被取消：收回本次句柄，不驻留任何文档。
      await this.engine.call('closeAndFree', { slot }).catch(() => undefined);
      throw error;
    }
  }

  /**
   * 装载观察循环：轮询事件（进度/终态）+ row_count 探测（Loaded 判定）。
   * 取消路径：信号中止 → 引擎 cancel（阻塞至装载线程退出）→ TOOL_CANCELLED。
   */
  private async awaitLoaded(slot: number, ctx: OpenContext): Promise<number> {
    let cancelRequested = false;
    const onCancel = () => {
      cancelRequested = true;
    };
    ctx.signal?.addEventListener('abort', onCancel, { once: true });

    try {
      for (;;) {
        if (cancelRequested) {
          // 阻塞调用在专用 worker 内执行，不卡主线程事件循环。
          await this.engine.call('cancelAndFree', { slot });
          throw new ToolError(ToolErrorCode.Cancelled, 'Open request was cancelled by the client');
        }

        const events = await this.engine
          .call<Array<Record<string, unknown>>>('pollEvents', { slot })
          .catch(() => [] as Array<Record<string, unknown>>);
        for (const event of events) {
          const type = event['type'];
          if (type === 'stage' && ctx.progress !== undefined) {
            ctx.progress(
              String(event['stage'] ?? ''),
              typeof event['value'] === 'number' ? event['value'] : 0,
              typeof event['total'] === 'number' ? event['total'] : null,
            );
          } else if (type === 'error') {
            const engineCode = typeof event['code'] === 'number' ? event['code'] : -1;
            throw this.engineCodeToToolError(engineCode, event['params']);
          }
          // done 事件不作为唯一完成信号（见 design D9 实施批注）：
          // 以 row_count 成功为 Loaded 判定，事件只承载进度与错误。
        }

        try {
          return await this.engine.call<number>('rowCount', { slot });
        } catch {
          // 未 Loaded（Committing）时 row_count 被状态门禁拒绝，继续轮询。
        }

        await sleep(OPEN_TICK_MS);
      }
    } finally {
      ctx.signal?.removeEventListener('abort', onCancel);
    }
  }

  /** 引擎错误事件（{code, params}）→ 工具层带码失败。 */
  private engineCodeToToolError(code: number, params: unknown): ToolError {
    const p = (params ?? {}) as Record<string, unknown>;
    switch (code) {
      case 13: // NOT_FOUND
        return new ToolError(
          ToolErrorCode.FileNotFound,
          `Log file not found: ${typeof p['path'] === 'string' ? p['path'] : '(unknown path)'}`,
        );
      case 14: // UNSUPPORTED_FORMAT
        return new ToolError(
          ToolErrorCode.FormatUnsupported,
          `Input is not a supported text log (format: ${typeof p['format'] === 'string' ? p['format'] : 'unknown'})`,
        );
      case 15: // IO_ERROR
      case 12: // DIRECT_OPEN_FAILED
        return new ToolError(
          ToolErrorCode.FileUnreadable,
          `Log file is not readable: ${typeof p['path'] === 'string' ? p['path'] : '(unknown path)'}`,
        );
      default:
        return new ToolError(
          ToolErrorCode.EngineHandleInvalid,
          `Logcore failed during load (engine code ${code}); reopen the document`,
        );
    }
  }

  private async ensureStorageDirs(): Promise<void> {
    const { mkdir } = await import('node:fs/promises');
    // 缓存目录不可用必须降级而不是阻断打开（同 C# 先例）：失败只忽略。
    await mkdir(this.tempDir, { recursive: true }).catch(() => undefined);
    await mkdir(this.cacheDir, { recursive: true }).catch(() => undefined);
  }

  // ── 查询面（供工具层调用） ──

  /** 子串计数：返回 {count, scannedRows, elapsedMs}。 */
  async count(
    query: Record<string, unknown>,
    ctx: OpenContext = {},
  ): Promise<{ count: number; scannedRows: number; elapsedMs: number }> {
    const started = Date.now();
    const doc = await this.ensureFresh(ctx);
    const querySlot = await this.engine
      .call<number>('openQuery', { slot: doc.slot, filterJson: JSON.stringify(query) })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    try {
      const count = await this.engine.call<number>('queryRowCount', { querySlot });
      return { count, scannedRows: doc.rowCount, elapsedMs: Date.now() - started };
    } finally {
      await this.engine.call('freeQuery', { querySlot }).catch(() => undefined);
    }
  }

  /**
   * 分页读行（design D7）：
   * - 无 filter：`start`（1 基行号，负数自尾倒数）起读 `count` 行文档行。
   * - 有 filter：返回文档行号 ≥ `start` 的前 `count` 条命中行（引擎
   *   query_page 为行号锚点语义——2026-11-28 实测钉死，序号式分页引擎
   *   不支持；契约随实测调整为行号锚点，见 spec）。
   */
  async rows(
    args: {
      start?: number;
      count: number;
      filter?: Record<string, unknown>;
    },
    ctx: OpenContext = {},
  ): Promise<{
    rows: Array<Record<string, unknown>>;
    start: number;
    returned: number;
    hitCount: number | null;
    elapsedMs: number;
  }> {
    const started = Date.now();
    const doc = await this.ensureFresh(ctx);

    const filter = args.filter;
    if (filter === undefined) {
      const total = doc.rowCount;
      const base = this.resolveStart(args.start, total);
      const engineStart = base - 1; // 引擎 0 基
      const decoded = await this.engine
        .call<Array<Record<string, unknown>>>('page', { slot: doc.slot, start: engineStart, count: args.count })
        .catch((error: unknown) => {
          throw normalizeEngineError(error);
        });
      return {
        rows: decoded.map((row) => this.presentRow(row)),
        start: base,
        returned: decoded.length,
        hitCount: null,
        elapsedMs: Date.now() - started,
      };
    }

    const querySlot = await this.engine
      .call<number>('openQuery', { slot: doc.slot, filterJson: JSON.stringify(filter) })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    try {
      const hitCount = await this.engine.call<number>('queryRowCount', { querySlot });
      const base = this.resolveStart(args.start, hitCount);
      const anchor = base - 1; // 引擎行号锚点：docRow ≥ anchor
      const decoded = await this.engine
        .call<Array<Record<string, unknown>>>('queryPage', {
          querySlot,
          start: anchor,
          count: args.count,
        })
        .catch((error: unknown) => {
          throw normalizeEngineError(error);
        });
      return {
        rows: decoded.map((row) => this.presentRow(row)),
        start: base,
        returned: decoded.length,
        hitCount,
        elapsedMs: Date.now() - started,
      };
    } finally {
      await this.engine.call('freeQuery', { querySlot }).catch(() => undefined);
    }
  }

  /** 起始行解析：缺省 1；负数自尾倒数；0 视为参数错误（design D7）。 */
  private resolveStart(start: number | undefined, total: number): number {
    if (start === undefined) return 1;
    if (start === 0) {
      throw new ToolError(ToolErrorCode.Failed, 'start must be a positive line number or a negative tail offset');
    }
    if (start > 0) return start;
    const base = total + start + 1;
    return Math.max(base, 1);
  }

  /**
   * 上下文窗口读取（context 工具 design D3/D4）：以锚点行号取前后窗口，
   * 区间在文档边界收缩（前界 ≥1、后界 ≤ 总行数），收缩是正常结果非错误。
   * 窗口合计可达 before+after+1 行，超过引擎单次页上限时按上限分批顺序
   * 拼接，对调用方仍是一次读取、一份行序列；不新增引擎 FFI。
   */
  async window(
    args: { anchor: number; before: number; after: number },
    ctx: OpenContext = {},
  ): Promise<{
    rows: Array<Record<string, unknown>>;
    anchor: number;
    windowStart: number;
    windowEnd: number;
    returned: number;
    elapsedMs: number;
  }> {
    const started = Date.now();
    // 校验在此兜底（工具层 schema 为主）：锚点必须 ≥1 的整数，前后窗非负整数。
    if (!Number.isInteger(args.anchor) || args.anchor < 1) {
      throw new ToolError(ToolErrorCode.Failed, 'anchor must be an integer line number >= 1');
    }
    if (!Number.isInteger(args.before) || args.before < 0) {
      throw new ToolError(ToolErrorCode.Failed, 'before must be a non-negative integer');
    }
    if (!Number.isInteger(args.after) || args.after < 0) {
      throw new ToolError(ToolErrorCode.Failed, 'after must be a non-negative integer');
    }

    const doc = await this.ensureFresh(ctx);
    const total = doc.rowCount;
    if (args.anchor > total) {
      throw new ToolError(
        ToolErrorCode.Failed,
        `anchor line ${args.anchor} is beyond the document (total rows: ${total})`,
      );
    }

    const windowStart = Math.max(1, args.anchor - args.before);
    const windowEnd = Math.min(total, args.anchor + args.after);
    const rows: Array<Record<string, unknown>> = [];
    // 引擎 page 为 0 基起点；按服务端单次页上限分批（上限口径与 rows 一致）。
    for (let start = windowStart; start <= windowEnd; start += MAX_PAGE_ROWS) {
      const batchRows = Math.min(MAX_PAGE_ROWS, windowEnd - start + 1);
      const decoded = await this.engine
        .call<Array<Record<string, unknown>>>('page', { slot: doc.slot, start: start - 1, count: batchRows })
        .catch((error: unknown) => {
          throw normalizeEngineError(error);
        });
      rows.push(...decoded.map((row) => this.presentRow(row)));
    }
    return {
      rows,
      anchor: args.anchor,
      windowStart,
      windowEnd,
      returned: rows.length,
      elapsedMs: Date.now() - started,
    };
  }

  /** 引擎行记录 → 对外行记录（行号 1 基；字段镜像引擎行结构）。 */
  private presentRow(row: Record<string, unknown>): Record<string, unknown> {
    const presented: Record<string, unknown> = {
      line: typeof row['engineRow'] === 'number' ? row['engineRow'] + 1 : null,
      level: row['level'],
      pid: row['pid'],
      tid: row['tid'],
      tag: row['tag'] ?? null,
      text: row['text'] ?? '',
    };
    if (row['crashKind'] !== null && row['crashKind'] !== undefined) {
      presented['crash'] = row['crashKind'];
    }
    if (row['exception'] !== null && row['exception'] !== undefined) {
      presented['exception'] = row['exception'];
    }
    if (row['pkg'] !== null && row['pkg'] !== undefined) {
      presented['pkg'] = row['pkg'];
    }
    return presented;
  }

  /** 会话收尾：关闭驻留文档并释放句柄（spec 生命周期语义）。 */
  async dispose(): Promise<void> {
    const doc = this.resident;
    this.resident = null;
    if (doc !== null) {
      await this.engine.call('closeAndFree', { slot: doc.slot }).catch(() => undefined);
    }
    await this.engine.dispose();
  }
}

/** node:fs 的 Stats 类型最小面（避免整个类型的结构化克隆问题）。 */
interface Stats {
  size: number;
  mtimeMs: number;
  isDirectory(): boolean;
}
