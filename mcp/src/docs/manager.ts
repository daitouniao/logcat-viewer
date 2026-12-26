/**
 * 会话文档管理器（design D1–D4、D8）。
 *
 * 多文档会话：驻留文档表（docId → 文档）+ 活跃指针 + 单调序号。打开新路径
 * 先建后入表（失败不改变会话状态），条目超上限时按「最久未被使用」淘汰，
 * 永不淘汰刚加入者；`doc` 缺省作用于活跃文档（最近一次成功打开的文档），
 * 显式引用只推进使用序、不改变活跃。文档标识 `doc-<n>` 会话内自增且不复用
 * ——失效标识必然报 TOOL_DOC_NOT_FOUND。源文件变化在下次查询前重建目标文档
 * （保留原标识与打开序）。打开过程可干预：进度经回调上报（调用方再按进度
 * 令牌转发），取消经 AbortSignal 传播到引擎。
 */
import { stat as statPath } from 'node:fs/promises';

import { ToolErrorCode } from '../contract.js';
import { ToolError } from '../tool-error.js';
import { MAX_PAGE_ROWS } from '../tools/rows.js';
import { CRASH_KIND_UNKNOWN, crashKindName } from '../logcore/crash-kind.js';
import { DEFAULT_MAX_RESIDENT_DOCS } from '../logcore/config.js';
import {
  presentCrashes,
  presentDistribution,
  type AnalysisDistribution,
  type CrashListing,
} from '../analysis.js';
import { EngineCode, invalidArgumentMessage, renderOsError } from '../logcore/codes.js';
import { maintainDiagnostic, runStartupMaintain } from '../logcore/maintain.js';
import type { MaintainLimits } from '../logcore/maintain-request.js';
import { reportDiagnostic } from '../diagnostics.js';
import type { LogcoreEngine } from '../logcore/engine.js';
import {
  OFF_FILE_PROXY,
  toOpenRequestProxy,
  type FileProxySettings,
} from '../logcore/file-proxy.js';

import {
  DOCUMENT_NUMBERING,
  isSkippedLine,
  lastDisplayLine,
  parseLineNumbering,
  toDisplayLine,
  toDocumentRow,
  type LineNumbering,
} from './line-numbering.js';

/** 引擎身份摘要（descriptor.identity，透传给调用方）。 */
export interface DocIdentity {
  size: number;
  mtimeMs: number;
  headHash?: string;
  tailHash?: string;
}

/** 显式编码轴（引擎编码轴四值；能力守卫沿用 encodingOverride，语义不变）。 */
export type ExplicitEncoding = 'Utf8' | 'Gbk' | 'Utf16Le' | 'Utf16Be';

/**
 * 批量写入与清单的单次上限（mcp/marks spec「单次批量上限」；design D2）：
 * 区间长度、条件命中数与清单行数共用同一常量，超限在循环前拒绝、
 * SHALL NOT 部分写入。常量不入 config.json（design D2：避免配置面扩张）。
 */
export const MAX_BATCH_MARKS = 10_000;

export interface DocMeta {
  docId: string;
  path: string;
  rowCount: number;
  encoding: string;
  /** 是否为会话的活跃文档（`doc` 缺省时各文档访问工具作用的文档）；会话内恰一条为真。 */
  active: boolean;
  /** 文档打开时从侧车恢复的标记行数（无恢复标记为 0）。 */
  markedCount: number;
  identity: DocIdentity | null;
  elapsedMs: number;
  /** 源格式标识（descriptor.format，原样透出；缺失为空字符串）。 */
  format: string;
  /** 声明列集（descriptor.columns，每项含 id/labelKey/width/defaultVisible；缺失为空数组）。 */
  columns: Array<Record<string, unknown>>;
  /** 装载模式（descriptor.loadMode：OneShot/Progressive；缺失为空字符串）。 */
  loadMode: string;
  /** 引擎实际读取路径（descriptor.sourcePath；缺失为 null）。 */
  sourcePath: string | null;
}

/** 声明列集条目形状（descriptor.columns 的每项）。 */
export interface DocColumn {
  id: string;
  labelKey: string;
  width: number;
  /** 该列在该源格式下是否缺省呈现（缺省标记缺失时视为可见）。 */
  defaultVisible: boolean;
}

interface ResidentDoc {
  docId: string;
  path: string;
  slot: number;
  rowCount: number;
  encoding: string;
  /** 打开时显式指定的编码；`undefined` 表示自动判定。重建时沿用该值。 */
  encodingOverride?: ExplicitEncoding;
  /** 源格式（descriptor.format）：决定行记录对外形状（DLT 平铺列池十二列语义）。 */
  format: string;
  /** 声明列集（descriptor.columns 原样驻留；缺失为空数组）。 */
  columns: Array<Record<string, unknown>>;
  /** 装载模式（descriptor.loadMode；缺失为空字符串）。 */
  loadMode: string;
  /** 引擎实际读取路径（descriptor.sourcePath；缺失为 null）。 */
  sourcePath: string | null;
  /** 对外行号口径（descriptor.lineNumbering）：文本源 0 基物理行号，其余回退文档行号。 */
  lineNumbering: LineNumbering;
  markedCount: number;
  identity: DocIdentity | null;
  /** 描述符渠道轴：Local / FileProxy / DeviceStream（代理文档不按本地戳判新鲜度）。 */
  channel: string;
  /** 打开序号：最近打开在前排序用（重建保留原值）。 */
  openedSeq: number;
  /** 使用序号：打开或被显式标识引用时推进，LRU 淘汰按它取最小。 */
  usedSeq: number;
}

export interface OpenContext {
  /** 打开进度回调（仅携带进度令牌时由调用方提供）。 */
  progress?(stage: string, value: number, total: number | null): void;
  /** 取消信号：中止打开（或中止查询触发的重建）。 */
  signal?: AbortSignal;
  /** 显式指定文件编码；省略时由引擎自动判定。 */
  encoding?: ExplicitEncoding;
}

/** rows 分页结果的统一形状（正向与反向共用）。 */
interface RowsPage {
  rows: Array<Record<string, unknown>>;
  start: number;
  returned: number;
  hitCount: number | null;
  elapsedMs: number;
}

/** 导出警示摘要（引擎 sizeThreshold 警示事件的回显；阈值由 core 固定，D5/D12）。 */
export interface ExportWarning {
  bytes: number;
  thresholdBytes: number;
}

/** 导出成功终态结果（spec：目标路径回显 + 最终写出行数 + 目标文件字节数 + 实际格式与压缩标记）。 */
export interface ExportResult {
  path: string;
  rows: number;
  bytes: number;
  warnings: ExportWarning[];
  elapsedMs: number;
  format: 'Text' | 'Csv' | 'Json';
  gzip: boolean;
}

const OPEN_TICK_MS = 25;
/** plan 请求 JSON（design D2：形状镜像 C# LogFileLoader，proxy 为形状占位）。 */
function buildRequestJson(
  path: string,
  tempDir: string,
  cacheDir: string,
  fileProxy: FileProxySettings,
  encoding?: ExplicitEncoding,
): string {
  const { mode, proxy } = toOpenRequestProxy(fileProxy);
  return JSON.stringify({
    kind: 'File',
    path,
    mode,
    proxy,
    options: {
      tempDir,
      sidecar: { dir: cacheDir },
      ...(encoding !== undefined ? { encoding } : {}),
    },
  });
}

/** 把任意异常翻译成工具层带码失败；引擎不可用统一归 TOOL_ENGINE_UNAVAILABLE。 */
function normalizeEngineError(error: unknown): ToolError {
  if (error instanceof ToolError) return error;
  const message = error instanceof Error ? error.message : String(error);
  return new ToolError(ToolErrorCode.EngineUnavailable, `Logcore engine failure: ${message}`);
}

/** 代理失败回显调用方传入的路径（不伪装文件不可读）。 */
function withOpenPath(error: unknown, path: string): ToolError {
  const toolError = normalizeEngineError(error);
  if (toolError.code !== ToolErrorCode.ProxyUnavailable || toolError.message.includes(`: ${path}`)) {
    return toolError;
  }
  return new ToolError(toolError.code, `${toolError.message}: ${path}`);
}

/**
 * 打开阶段的引擎错误描述（可单测的纯函数，design D1/D7）。
 *
 * 引擎已把失败归因到具体字段时，描述按参数类形态指明该字段与引擎原因原文
 * （含约束数值），不外露引擎码；否则沿用既有文案，保留「打开失败需重开文档」
 * 的提示。
 */
export function openEngineErrorMessage(code: number, params: unknown): string {
  const p = (params ?? {}) as Record<string, unknown>;
  const field = typeof p['field'] === 'string' ? p['field'] : '';
  if (field !== '') {
    const reason = typeof p['reason'] === 'string' ? p['reason'] : '';
    return invalidArgumentMessage(field, reason);
  }
  return `Logcore failed during load (engine code ${code}); reopen the document`;
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => {
    setTimeout(resolve, ms);
  });
}

export class DocumentManager {
  /** 驻留文档表（docId → 文档）；docId 单调递增且不复用。 */
  private readonly docs = new Map<string, ResidentDoc>();
  /** 活跃文档标识：最近一次成功打开的文档；无驻留文档时为 null。 */
  private activeDocId: string | null = null;
  private nextDocNumber = 1;
  /** 单调序号：打开与显式标识引用都推进（打开序取打开时的值，使用序取最近一次引用）。 */
  private nextSeq = 1;
  /** 打开互斥：并发打开/重建/关闭请求排队，杜绝双打开竞态（design D8）。 */
  private openQueue: Promise<unknown> = Promise.resolve();
  /** 启动维护：同进程至多执行一次（design D4）。 */
  private maintainPromise: Promise<void> | null = null;

  constructor(
    private readonly engine: LogcoreEngine,
    private readonly tempDir: string,
    private readonly cacheDir: string,
    /** 缓存容量上限（配置文件覆盖；缺省用 core 默认）。 */
    private readonly maintainLimits: MaintainLimits = {},
    /** 文件代理配置提供者：每次打开读取（不缓存）；测试缺省关闭。 */
    private readonly fileProxyProvider: () => FileProxySettings = () => OFF_FILE_PROXY,
    /** 会话同时驻留文档数上限（配置文件 maxResidentDocs 覆盖）。 */
    private readonly maxResidentDocs: number = DEFAULT_MAX_RESIDENT_DOCS,
  ) {}

  /** 会话内全部驻留文档的元信息（最近打开在前；每条带活跃标记）。 */
  list(): DocMeta[] {
    return Array.from(this.docs.values())
      .sort((left, right) => right.openedSeq - left.openedSeq)
      .map((doc) => this.metaOf(doc));
  }

  /**
   * 解析请求作用的驻留文档（design D4）：省略标识取活跃文档，显式标识推进
   * 使用序（「被使用」= 被打开或被任一文档访问工具引用）。无驻留文档或标识
   * 未命中（含已关闭、已淘汰）抛 TOOL_DOC_NOT_FOUND——错误码与文案只从这一条
   * 路径出口，工具层不再各自比对。
   */
  private resolveResident(docId?: string): ResidentDoc {
    if (docId === undefined) {
      const active = this.activeDocId === null ? undefined : this.docs.get(this.activeDocId);
      if (active === undefined) {
        throw new ToolError(ToolErrorCode.DocNotFound, 'No document is open in this session');
      }
      return active;
    }
    const doc = this.docs.get(docId);
    if (doc === undefined) {
      throw new ToolError(ToolErrorCode.DocNotFound, `No open document matches doc id: ${docId}`);
    }
    doc.usedSeq = this.nextSeq++;
    return doc;
  }

  /**
   * 主动关闭驻留文档（close 工具编排，design D6）：入打开互斥队列串行——
   * 装载进行中调用时排队到装载完成后执行，不取消进行中的打开。
   *
   * 携带标识只关该文档、其余保留；省略则关活跃文档。无驻留文档且未携带标识
   * 时幂等返回「未释放」；携带的标识不存在（含排队期间被关闭或淘汰）抛
   * TOOL_DOC_NOT_FOUND。引擎不卸载（懒加载语义不受影响），服务端继续可用。
   * 引擎 close 内标记侧车同步落盘（best-effort，失败无宿主可见结果）。
   */
  async closeResident(docId?: string): Promise<{ closed: boolean }> {
    const task = this.openQueue.then(() => this.closeInner(docId));
    this.openQueue = task.catch(() => undefined);
    return task;
  }

  private async closeInner(docId?: string): Promise<{ closed: boolean }> {
    if (docId === undefined) {
      const active = this.activeDocId === null ? undefined : this.docs.get(this.activeDocId);
      if (active === undefined) return { closed: false };
      return this.release(active);
    }
    const doc = this.docs.get(docId);
    if (doc === undefined) {
      throw new ToolError(ToolErrorCode.DocNotFound, `No open document matches doc id: ${docId}`);
    }
    return this.release(doc);
  }

  /** 移出文档表并释放引擎句柄（主动关闭与淘汰共用同一释放口径）。 */
  private async release(doc: ResidentDoc): Promise<{ closed: true }> {
    this.docs.delete(doc.docId);
    if (this.activeDocId === doc.docId) this.selectActive();
    await this.engine.call('closeAndFree', { slot: doc.slot }).catch(() => undefined);
    return { closed: true };
  }

  /** 活跃指针切到剩余文档中最近打开者；无剩余文档时清空。 */
  private selectActive(): void {
    let latest: ResidentDoc | null = null;
    for (const doc of this.docs.values()) {
      if (latest === null || doc.openedSeq > latest.openedSeq) latest = doc;
    }
    this.activeDocId = latest === null ? null : latest.docId;
  }

  /** 打开（或复用/重建）文档并返回元信息；打开互斥下串行执行。 */
  async open(path: string, ctx: OpenContext = {}): Promise<DocMeta> {
    const task = this.openQueue.then(() => this.openForCaller(path, ctx));
    this.openQueue = task.catch(() => undefined);
    return task;
  }

  private async openForCaller(path: string, ctx: OpenContext): Promise<DocMeta> {
    const started = Date.now();
    const doc = await this.openInner(path, ctx);
    return { ...this.metaOf(doc), elapsedMs: Date.now() - started };
  }

  /**
   * 打开主体。`target` 缺省 = 调用方打开：成功后该文档成为活跃文档并推进
   * 打开序与使用序，条目超上限时淘汰最久未被使用者。`target` 显式给出 =
   * 查询触发的新鲜度重建：只重建该文档、保留标识与打开序，不改活跃指针。
   */
  private async openInner(
    path: string,
    ctx: OpenContext,
    target?: ResidentDoc,
  ): Promise<ResidentDoc> {
    // 文件代理配置每次打开读取（不缓存）：关闭保留既有快速失败；
    // 开启跳过预 stat；自动在 stat 失败时仍下发引擎（design D11）。
    const fileProxy = this.fileProxyProvider();
    let stat: Stats | null = null;
    if (fileProxy.mode === 'off') {
      stat = await this.statFile(path, ctx);
    } else if (fileProxy.mode === 'auto') {
      stat = await this.statFile(path, ctx).catch(() => null);
    }
    // 复用/重建的对象：调用方打开按路径找；查询重建按标识找（入队前已校验在表内）。
    const existing = target ?? this.docByPath(path);

    if (
      existing !== undefined &&
      stat !== null &&
      existing.channel !== 'FileProxy' &&
      this.sameIdentity(existing.identity, stat) &&
      existing.encodingOverride === ctx.encoding
    ) {
      if (target === undefined) {
        // 复用同路径同样算「打开成功」：置为活跃并推进打开序与使用序
        // （spec「活跃标记随打开切换」：复用打开后该档排到最前）。
        this.activeDocId = existing.docId;
        const reused = this.nextSeq++;
        existing.openedSeq = reused;
        existing.usedSeq = reused;
      }
      return existing;
    }

    // 先建后入表：新文档完整建立才动会话状态（打开失败不淘汰任何档、不改活跃）。
    const newDoc = await this.buildDoc(path, stat, fileProxy, ctx, existing?.docId);
    if (existing !== undefined) {
      this.docs.delete(existing.docId);
      // 重建保留打开序（会话内的打开先后不因重建漂移）。
      newDoc.openedSeq = existing.openedSeq;
      newDoc.usedSeq = this.nextSeq++;
    } else {
      const opened = this.nextSeq++;
      newDoc.openedSeq = opened;
      newDoc.usedSeq = opened;
    }
    this.docs.set(newDoc.docId, newDoc);
    if (target === undefined) this.activeDocId = newDoc.docId;
    await this.evictOverflow(newDoc.docId);
    return newDoc;
  }

  /**
   * 淘汰最久未被使用的驻留文档直至回到上限（永不淘汰刚加入者）。
   * 淘汰静默完成：释放失败只影响句柄回收，不让打开请求失败。
   */
  private async evictOverflow(keepDocId: string): Promise<void> {
    while (this.docs.size > this.maxResidentDocs) {
      let victim: ResidentDoc | null = null;
      for (const doc of this.docs.values()) {
        if (doc.docId === keepDocId) continue;
        if (victim === null || doc.usedSeq < victim.usedSeq) victim = doc;
      }
      if (victim === null) return;
      await this.release(victim);
    }
  }

  private docByPath(path: string): ResidentDoc | undefined {
    for (const doc of this.docs.values()) {
      if (doc.path === path) return doc;
    }
    return undefined;
  }

  /**
   * 确保解析出的文档可用：源文件在打开后被改写则重建该文档（保留标识与
   * 打开序、其余文档与活跃指针不受影响）。查询触发重建视同打开，复用进度
   * 与取消语义（design D8）。
   */
  private async ensureFresh(doc: ResidentDoc, ctx: OpenContext): Promise<ResidentDoc> {
    // 代理文档 identity 为空（本地不可读 / 本地戳不代表远端），查询直接复用已建立文档；
    // 内容新鲜度由「每次打开重新拉取」保证（spec mcp/log-access 代理文档的打开与新鲜度）。
    if (doc.channel === 'FileProxy') return doc;
    const stat = await this.statFile(doc.path, ctx);
    if (this.sameIdentity(doc.identity, stat)) return doc;
    // 重建沿用原显式编码，避免身份变化后编码轴漂移。
    return this.rebuild(doc, { ...ctx, encoding: doc.encodingOverride });
  }

  /** 查询触发的新鲜度重建：入打开互斥队列，保留标识与打开序、不改活跃指针。 */
  private async rebuild(doc: ResidentDoc, ctx: OpenContext): Promise<ResidentDoc> {
    const task = this.openQueue.then(() => {
      const target = this.docs.get(doc.docId);
      if (target === undefined) {
        // 排队期间被关闭或淘汰：按既有文档不存在口径失败。
        throw new ToolError(
          ToolErrorCode.DocNotFound,
          `No open document matches doc id: ${doc.docId}`,
        );
      }
      return this.openInner(target.path, ctx, target);
    });
    this.openQueue = task.catch(() => undefined);
    return task;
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
      active: doc.docId === this.activeDocId,
      markedCount: doc.markedCount,
      identity: doc.identity,
      elapsedMs: 0,
      format: doc.format,
      columns: doc.columns,
      loadMode: doc.loadMode,
      sourcePath: doc.sourcePath,
    };
  }

  /** 完整打开流程：plan → commit → 装载观察循环 → descriptor。重建时传入原文档标识。 */
  private async buildDoc(
    path: string,
    stat: Stats | null,
    fileProxy: FileProxySettings,
    ctx: OpenContext,
    reuseDocId?: string,
  ): Promise<ResidentDoc> {
    this.throwIfCancelled(ctx);
    await this.ensureStorageDirs();
    // 启动维护在打开动作之前完成（design D4）：避免维护与在用缓存条目重叠。
    await this.ensureMaintained();

    const requestedEncoding = ctx.encoding;
    if (requestedEncoding !== undefined) {
      // 旧引擎会静默忽略新字段；显式编码必须前置探测能力，不得静默退化为自动判定。
      const capability = await this.engine.call<'supported' | 'unsupported' | 'unknown'>(
        'encodingOverrideCapability',
      );
      if (capability !== 'supported') {
        throw new ToolError(
          ToolErrorCode.EngineUnavailable,
          capability === 'unsupported'
            ? 'Logcore engine does not support explicit encoding selection; omit "encoding" or update the engine'
            : 'Unable to confirm logcore engine support for explicit encoding selection; omit "encoding" or update the engine',
        );
      }
    }

    const requestJson = buildRequestJson(
      path,
      this.tempDir,
      this.cacheDir,
      fileProxy,
      requestedEncoding,
    );
    const plan = await this.engine
      .call<{ slot: number; planJson: unknown }>('plan', { requestJson })
      .catch((error: unknown) => {
        throw withOpenPath(normalizeEngineError(error), path);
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
      const markedCount = await this.engine
        .call<number>('markCount', { slot })
        .catch((error: unknown) => {
          throw normalizeEngineError(error);
        });
      const channel = typeof descriptor['channel'] === 'string' ? descriptor['channel'] : '';
      return {
        docId: reuseDocId ?? `doc-${this.nextDocNumber++}`,
        path,
        slot,
        rowCount,
        encoding: typeof descriptor['encoding'] === 'string' ? descriptor['encoding'] : 'Utf8',
        ...(requestedEncoding !== undefined ? { encodingOverride: requestedEncoding } : {}),
        format: typeof descriptor['format'] === 'string' ? descriptor['format'] : '',
        columns: descriptorColumns(descriptor),
        loadMode: typeof descriptor['loadMode'] === 'string' ? descriptor['loadMode'] : '',
        sourcePath: typeof descriptor['sourcePath'] === 'string' ? descriptor['sourcePath'] : null,
        lineNumbering: parseLineNumbering(descriptor),
        markedCount,
        channel,
        // 序号在入表时由 openInner 赋值（调用方打开与查询重建分别取值）。
        openedSeq: 0,
        usedSeq: 0,
        // 代理文档不提供本地身份（引擎 identity 为空），不得用本地戳判新鲜度。
        identity:
          stat === null || channel === 'FileProxy'
            ? null
            : {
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
      throw withOpenPath(error, path);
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
      case 25: // PROXY_NOT_CONNECTED
        return new ToolError(
          ToolErrorCode.ProxyUnavailable,
          `File proxy is not connected (pipe: ${typeof p['pipeName'] === 'string' ? p['pipeName'] : 'unknown'})`,
        );
      case 16: // PROXY_LAUNCH_FAILED
        return new ToolError(
          ToolErrorCode.ProxyUnavailable,
          `File proxy launch failed (executable: ${typeof p['proxyPath'] === 'string' ? p['proxyPath'] : 'unknown'}, os error ${typeof p['osError'] === 'number' ? p['osError'] : 'unknown'})`,
        );
      case 10: // PROXY_LAUNCH_TIMEOUT
        return new ToolError(ToolErrorCode.ProxyUnavailable, 'File proxy launch timed out');
      case 11: // PROXY_DISCONNECT
        return new ToolError(
          ToolErrorCode.ProxyUnavailable,
          `File proxy connection interrupted${typeof p['reason'] === 'string' ? `: ${p['reason']}` : ''}`,
        );
      case 26: // PROXY_PROTOCOL_MISMATCH
        return new ToolError(
          ToolErrorCode.ProxyUnavailable,
          `File proxy protocol mismatch (pipe: ${typeof p['pipeName'] === 'string' ? p['pipeName'] : 'unknown'}${typeof p['reason'] === 'string' ? `; ${p['reason']}` : ''})`,
        );
      default:
        return new ToolError(
          ToolErrorCode.EngineHandleInvalid,
          openEngineErrorMessage(code, params),
        );
    }
  }

  private async ensureStorageDirs(): Promise<void> {
    const { mkdir } = await import('node:fs/promises');
    // 缓存目录不可用必须降级而不是阻断打开（同 C# 先例）：失败只忽略。
    await mkdir(this.tempDir, { recursive: true }).catch(() => undefined);
    await mkdir(this.cacheDir, { recursive: true }).catch(() => undefined);
  }

  // ── 启动维护（design D4：首次数据访问前一次，失败不阻断） ──

  /**
   * 执行启动维护（至多一次）。
   *
   * 维护是纯后台卫生：引擎未提供该能力、请求被拒或出现未预期错误时，一律
   * 记标准错误诊断后继续，绝不影响本次数据访问。
   */
  private async ensureMaintained(): Promise<void> {
    if (this.maintainPromise === null) {
      this.maintainPromise = this.runMaintain();
    }
    await this.maintainPromise;
  }

  /** 维护本体：执行一次维护并记录结果或失败原因（失败不外抛）。 */
  private async runMaintain(): Promise<void> {
    const outcome = await runStartupMaintain(this.engine, {
      cacheDir: this.cacheDir,
      tempDir: this.tempDir,
      limits: this.maintainLimits,
    });
    reportDiagnostic(maintainDiagnostic(outcome));
  }

  // ── 查询面（供工具层调用） ──

  /**
   * 标记写入（mcp/marks spec）：`op` 为引擎操作名（mark / unmark / clearMarks），
   * `row` 为 0 基对外行号，入口换算为文档行号（标记侧车按文档行号存放）。
   * 成功后取实时 mark_count 回填驻留快照
   * （design D5：decorateMarked 依赖该快照跳过 mark_bits，写后不同步会让
   * 后续行读取漏标），并作为结果返回。
   */
  async marksWrite(
    op: 'mark' | 'unmark' | 'clearMarks',
    args: { row?: number },
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<{ markedCount: number; written: number | null; elapsedMs: number }> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    const engineRow = op === 'clearMarks' ? 0 : this.displayRowToDocument(doc, args.row);
    // 写前实时标记总数（清空动作不带 written，省一次多余调用）。
    const before =
      op === 'clearMarks' ? null : await this.engine.call<number>('markCount', { slot: doc.slot });
    if (op === 'clearMarks') {
      await this.engine.call('clearMarks', { slot: doc.slot });
    } else {
      await this.engine.call(op, { slot: doc.slot, row: engineRow });
    }
    const markedCount = await this.engine.call<number>('markCount', { slot: doc.slot });
    // 回填驻留快照（按标识重新查找：重建后的条目可能已换对象）。
    const resident = this.docs.get(doc.docId);
    if (resident !== undefined && resident.slot === doc.slot) {
      resident.markedCount = markedCount;
    }
    // 本次实际变更行数 = 动作前后标记总数之差（幂等重放为 0）。
    const written = before === null ? null : Math.abs(markedCount - before);
    return { markedCount, written, elapsedMs: Date.now() - started };
  }

  /**
   * 标记导航（mcp/marks spec）：direction 为 next / prev，基于当前标记集
   * （含打开恢复与会话内变更）。缺省锚点按方向归一（design D7）：
   * next 传引擎 -1（负锚点取首个；传 0 会漏掉引擎 0 号行被标记的情形），
   * prev 传引擎口径总行数（严格排他 `< anchor`，末标记行必小于它）。
   * 显式锚点为 0 基对外行号：next 取对外行号严格大于锚点的首个标记，
   * prev 取严格小于的末个标记（均先换算为文档行号）。
   */
  async marksNavigate(
    direction: 'next' | 'prev',
    args: { anchor?: number },
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<{ row: number | null; markedCount: number; elapsedMs: number }> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    let engineAnchor: number;
    if (args.anchor === undefined) {
      engineAnchor = direction === 'next' ? -1 : doc.rowCount;
    } else if (direction === 'next') {
      // 严格大于锚点 ⇒ 文档行号下界为该锚点之后的记录
      engineAnchor = toDocumentRow(doc.lineNumbering, args.anchor + 1) - 1;
    } else {
      // 严格小于锚点 ⇒ 文档行号上界为该锚点之前的记录数
      engineAnchor = toDocumentRow(doc.lineNumbering, args.anchor);
    }
    const result =
      direction === 'next'
        ? await this.engine.nextMark(doc.slot, engineAnchor)
        : await this.engine.prevMark(doc.slot, engineAnchor);
    const markedCount = await this.engine.call<number>('markCount', { slot: doc.slot });
    return {
      row: result === null ? null : toDisplayLine(doc.lineNumbering, result),
      markedCount,
      elapsedMs: Date.now() - started,
    };
  }

  /**
   * 区间批量标记 / 取消标记（mcp/marks spec）：区间含两端端点，0 基对外行号。
   * 端点合法性在此兜底（工具层 schema 为主）；区间先换算为文档行号区间，
   * 跳过行（空行 / 横幅行）不成为记录、不写入。超限守卫在循环前判定，
   * SHALL NOT 部分写入。循环内引擎失败按「报错 + 回报已写入数」收口
   * （design D3 开放问题的 apply 期决策：快速失败，重试幂等安全）。
   */
  async marksWriteRange(
    op: 'mark' | 'unmark',
    range: { from: number; to: number },
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<{ markedCount: number; written: number; elapsedMs: number }> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    const { from, to } = range;
    if (!Number.isInteger(from) || !Number.isInteger(to) || from < 0 || from > to) {
      throw new ToolError(
        ToolErrorCode.Failed,
        'range must be integers with 0 <= from <= to (0-based, inclusive endpoints)',
      );
    }
    const lastLine = lastDisplayLine(doc.lineNumbering, doc.rowCount);
    if (lastLine === null || to > lastLine) {
      throw new ToolError(
        ToolErrorCode.Failed,
        `range endpoint ${to} exceeds the document's last line (${
          lastLine === null ? 'none' : lastLine
        })`,
      );
    }
    const span = to - from + 1;
    if (span > MAX_BATCH_MARKS) {
      throw new ToolError(
        ToolErrorCode.Failed,
        `batch range of ${span} rows exceeds the single-call limit of ${MAX_BATCH_MARKS}; split the range or narrow the filter (count first with "search")`,
      );
    }
    // 对外行号区间 → 文档行号区间 [docFrom, docTo)：跳过行不占记录，逐条记录写入
    const docFrom = toDocumentRow(doc.lineNumbering, from);
    const docTo = Math.min(toDocumentRow(doc.lineNumbering, to + 1), doc.rowCount);
    const before = await this.engine.call<number>('markCount', { slot: doc.slot });
    let attempted = 0;
    try {
      for (let row0 = docFrom; row0 < docTo; row0 += 1) {
        await this.engine.call(op, { slot: doc.slot, row: row0 });
        attempted += 1;
      }
    } catch (error) {
      throw new ToolError(
        ToolErrorCode.Failed,
        `Batch ${op} failed after ${attempted} rows written (lines ${from}..${from + attempted - 1}); the action is idempotent and safe to retry: ${
          error instanceof Error ? error.message : String(error)
        }`,
      );
    }
    const markedCount = await this.engine.call<number>('markCount', { slot: doc.slot });
    const resident = this.docs.get(doc.docId);
    if (resident !== undefined && resident.slot === doc.slot) {
      resident.markedCount = markedCount;
    }
    // 本次实际变更行数（幂等重放为 0）；错误路径文案仍用处理行数。
    const written = Math.abs(markedCount - before);
    return { markedCount, written, elapsedMs: Date.now() - started };
  }

  /**
   * 按条件批量标记 / 取消标记（mcp/marks spec）：filter 形状与 search 一致，
   * 空条件在工具层经 hasValidCondition 拒绝；此处先开 query 取命中总数做
   * 超限守卫（循环前判定，SHALL NOT 部分写入），再经 query_page 分块取命中
   * 行号后逐行写入。命中为零返回 written=0 成功。
   */
  async marksWriteByFilter(
    op: 'mark' | 'unmark',
    filter: Record<string, unknown>,
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<{ markedCount: number; written: number; elapsedMs: number }> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    const querySlot = await this.engine
      .call<number>('openQuery', { slot: doc.slot, filterJson: JSON.stringify(filter) })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    try {
      const hitCount = await this.engine.call<number>('queryRowCount', { querySlot });
      if (hitCount > MAX_BATCH_MARKS) {
        throw new ToolError(
          ToolErrorCode.Failed,
          `filter matches ${hitCount} rows, exceeding the single-call limit of ${MAX_BATCH_MARKS}; count first with "search" and narrow the filter`,
        );
      }
      const targetRows: number[] = [];
      for (let start0 = 0; start0 < hitCount; start0 += MAX_PAGE_ROWS) {
        const decoded = await this.engine
          .call<Array<Record<string, unknown>>>('queryPage', {
            querySlot,
            start: start0,
            count: MAX_PAGE_ROWS,
          })
          .catch((error: unknown) => {
            throw normalizeEngineError(error);
          });
        for (const row of decoded) {
          if (typeof row['engineRow'] === 'number') targetRows.push(row['engineRow'] as number);
        }
      }
      const before = await this.engine.call<number>('markCount', { slot: doc.slot });
      let attempted = 0;
      try {
        for (const row0 of targetRows) {
          await this.engine.call(op, { slot: doc.slot, row: row0 });
          attempted += 1;
        }
      } catch (error) {
        throw new ToolError(
          ToolErrorCode.Failed,
          `Batch ${op} by filter failed after ${attempted} rows written; the action is idempotent and safe to retry: ${
            error instanceof Error ? error.message : String(error)
          }`,
        );
      }
      const markedCount = await this.engine.call<number>('markCount', { slot: doc.slot });
      const resident = this.docs.get(doc.docId);
      if (resident !== undefined && resident.slot === doc.slot) {
        resident.markedCount = markedCount;
      }
      // 本次实际变更行数（幂等重放为 0）；错误路径文案仍用处理行数。
      const written = Math.abs(markedCount - before);
      return { markedCount, written, elapsedMs: Date.now() - started };
    } finally {
      await this.engine.call('freeQuery', { querySlot }).catch(() => undefined);
    }
  }

  /**
   * 标记清单（mcp/marks spec「标记清单」）：经 mark_bits 分块扫描收集置位
   * 行号（升序天然成立）。清单行数超上限在扫描前按实时标记总数守卫拒绝，
   * 错误描述提示改用 markedOnly 分页读取。
   */
  async marksList(
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<{ rows: number[]; markedCount: number; elapsedMs: number }> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    const markedCount = await this.engine.call<number>('markCount', { slot: doc.slot });
    if (markedCount > MAX_BATCH_MARKS) {
      throw new ToolError(
        ToolErrorCode.Failed,
        `document has ${markedCount} marks, exceeding the single-call limit of ${MAX_BATCH_MARKS}; read them with "rows" using a filter {"markedOnly": true} instead`,
      );
    }
    const out: number[] = [];
    const CHUNK = 4096; // 引擎 mark_bits 单次 count 上限（同 decorateMarked 口径）
    for (let start0 = 0; start0 < doc.rowCount; start0 += CHUNK) {
      const count = Math.min(CHUNK, doc.rowCount - start0);
      const bits = await this.engine.markBits(doc.slot, start0, count);
      for (let i = 0; i < bits.length; i += 1) {
        if (bits[i] === 1) out.push(toDisplayLine(doc.lineNumbering, start0 + i));
      }
    }
    return { rows: out, markedCount, elapsedMs: Date.now() - started };
  }

  /**
   * 查询结果集定位（mcp/log-access spec；行号为 0 基对外行号）：openQuery 后先取
   * 命中总数，再取距锚点最近的结果行（design D7）。缺省锚点取 0（即对外行号 0，
   * 语义上等同「首个结果行」）。距离按对外行号差计算：取锚点两侧各一条命中后比较，
   * 等距取较小行号（跳过行会改变两命中之间的间隔，不能沿用文档行号差）。空集为 null。
   */
  async resolve(
    query: Record<string, unknown>,
    anchor: number | undefined,
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<{ row: number | null; count: number; scannedRows: number; elapsedMs: number }> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    const querySlot = await this.engine
      .call<number>('openQuery', { slot: doc.slot, filterJson: JSON.stringify(query) })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    try {
      const count = await this.engine.call<number>('queryRowCount', { querySlot });
      const anchorLine = anchor === undefined ? 0 : anchor;
      const numbering = doc.lineNumbering;
      let resolved: number | null;
      if (!numbering.physical) {
        // 文档行号口径：引擎 resolve 的距离即对外距离，单次调用即可
        resolved = await this.engine.queryResolve(querySlot, anchorLine);
      } else {
        const anchorDoc = toDocumentRow(numbering, anchorLine);
        const forward = await this.engine
          .call<Array<Record<string, unknown>>>('queryPage', {
            querySlot,
            start: anchorDoc,
            count: 1,
          })
          .catch((error: unknown) => {
            throw normalizeEngineError(error);
          });
        const backward = await this.engine
          .call<Array<Record<string, unknown>>>('queryPageBackward', {
            querySlot,
            end: anchorDoc + 1,
            count: 1,
          })
          .catch((error: unknown) => {
            throw normalizeEngineError(error);
          });
        resolved = nearestByDisplayLine(numbering, anchorLine, [forward, backward]);
      }
      return {
        row: resolved === null ? null : toDisplayLine(doc.lineNumbering, resolved),
        count,
        scannedRows: doc.rowCount,
        elapsedMs: Date.now() - started,
      };
    } finally {
      await this.engine.call('freeQuery', { querySlot }).catch(() => undefined);
    }
  }

  /** 子串计数：返回 {count, scannedRows, elapsedMs}。 */
  async count(
    query: Record<string, unknown>,
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<{ count: number; scannedRows: number; elapsedMs: number }> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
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
   * 分页读行（design D7；行号为 0 基对外行号）：
   * - 正向（start）：无 filter 自文档读取；有 filter 返回文档行号 ≥ start 换算
   *   后的文档行号的前 count 条命中行（引擎 query_page 为行号锚点语义——2026-11-28
   *   实测钉死，序号式分页引擎不支持；契约随实测调整为行号锚点，见 spec）。
   * - 反向（end）：排他终点行号（0 基对外行号），返回行集内对外行号小于终点行的
   *   行中自终点向前计数的 count 行，页内升序；end 为 0 时无可用行，返回空页。
   *   有 filter 走引擎 query_page_backward（排他终点换算为文档行号）；无 filter 的
   *   行集为连续文档行，经正向 page 窗口换算完成，不加引擎调用。
   * - 行记录附 marked 标记状态（design D5）：文档无恢复标记时整体标注 false
   *   （零引擎调用）；有标记时按行跨度经 mark_bits 分块读取——引擎单次
   *   count 上限 4096（同 core 分页上限），过滤命中跨度可远超，必须分块。
   */
  async rows(
    args: {
      start?: number;
      end?: number;
      count: number;
      filter?: Record<string, unknown>;
    },
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<RowsPage> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    const numbering = doc.lineNumbering;
    const lastLine = lastDisplayLine(numbering, doc.rowCount);

    const filter = args.filter;
    // 反向取页（end 与 start 互斥在工具层 schema + handle 校验，此处兜底）。
    if (args.end !== undefined) {
      if (!Number.isInteger(args.end) || args.end < 0) {
        throw new ToolError(ToolErrorCode.Failed, 'end must be an integer line number >= 0');
      }
      if (args.end === 0 || lastLine === null) {
        // 终点行 0（及空文档）：排他终点之前无任何行，返回空页而非错误。
        const hitCount = filter === undefined ? null : await this.countHits(doc, filter);
        return {
          rows: [],
          start: args.end,
          returned: 0,
          hitCount,
          elapsedMs: Date.now() - started,
        };
      }
      if (filter === undefined) {
        return this.rowsBackwardFull(doc, args.end, args.count, started, lastLine);
      }
      return this.rowsBackwardFiltered(doc, args.end, args.count, filter, started);
    }

    if (filter === undefined) {
      // 对外行号总数 = 末条对外行号 + 1（跳过行占号）
      const total = lastLine === null ? 0 : lastLine + 1;
      const base = this.resolveStart(args.start, total);
      const engineStart = toDocumentRow(numbering, base);
      const decoded = await this.engine
        .call<Array<Record<string, unknown>>>('page', { slot: doc.slot, start: engineStart, count: args.count })
        .catch((error: unknown) => {
          throw normalizeEngineError(error);
        });
      const rows = await this.decorateMarked(doc, decoded);
      return {
        rows,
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
      const anchor = toDocumentRow(numbering, base); // 引擎行号锚点：docRow ≥ anchor
      const decoded = await this.engine
        .call<Array<Record<string, unknown>>>('queryPage', {
          querySlot,
          start: anchor,
          count: args.count,
        })
        .catch((error: unknown) => {
          throw normalizeEngineError(error);
        });
      const rows = await this.decorateMarked(doc, decoded);
      return {
        rows,
        start: base,
        returned: decoded.length,
        hitCount,
        elapsedMs: Date.now() - started,
      };
    } finally {
      await this.engine.call('freeQuery', { querySlot }).catch(() => undefined);
    }
  }

  /** 命中总数（反向取页空页分支用，与 filter 查询同口径）。 */
  private async countHits(doc: ResidentDoc, filter: Record<string, unknown>): Promise<number> {
    const querySlot = await this.engine
      .call<number>('openQuery', { slot: doc.slot, filterJson: JSON.stringify(filter) })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    try {
      return await this.engine.call<number>('queryRowCount', { querySlot });
    } finally {
      await this.engine.call('freeQuery', { querySlot }).catch(() => undefined);
    }
  }

  /**
   * 反向取页·全量行：窗口对外行号为 [0, min(end-1, 末条对外行号)] 的连续记录，
   * 换算为文档行号区间后经正向 page 读取（跳过行不占记录位）。
   */
  private async rowsBackwardFull(
    doc: ResidentDoc,
    end: number,
    count: number,
    started: number,
    lastLine: number,
  ): Promise<RowsPage> {
    const windowLast = Math.min(end - 1, lastLine); // 窗口末个对外行号；终点越界截到末条
    if (windowLast < 0) {
      return { rows: [], start: end, returned: 0, hitCount: null, elapsedMs: Date.now() - started };
    }
    // 窗口内记录数 = 对外行号 < windowLast+1 的记录数（即其文档行号排他终点）
    const docEnd = toDocumentRow(doc.lineNumbering, windowLast + 1);
    const wanted = Math.min(count, docEnd);
    if (wanted <= 0) {
      return { rows: [], start: end, returned: 0, hitCount: null, elapsedMs: Date.now() - started };
    }
    const start0 = docEnd - wanted; // 0 基文档行窗口起点，不越文档边界
    const decoded = await this.engine
      .call<Array<Record<string, unknown>>>('page', { slot: doc.slot, start: start0, count: wanted })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    const rows = await this.decorateMarked(doc, decoded);
    return {
      rows,
      start: decoded.length > 0 ? toDisplayLine(doc.lineNumbering, start0) : end,
      returned: decoded.length,
      hitCount: null,
      elapsedMs: Date.now() - started,
    };
  }

  /** 反向取页·过滤命中：引擎 query_page_backward，排他终点换算为文档行号。 */
  private async rowsBackwardFiltered(
    doc: ResidentDoc,
    end: number,
    count: number,
    filter: Record<string, unknown>,
    started: number,
  ): Promise<RowsPage> {
    const querySlot = await this.engine
      .call<number>('openQuery', { slot: doc.slot, filterJson: JSON.stringify(filter) })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    try {
      const hitCount = await this.engine.call<number>('queryRowCount', { querySlot });
      // 记录数（文档行号排他终点）：对外行号 < end 的记录数，且不越文档行数
      const docEnd = Math.min(toDocumentRow(doc.lineNumbering, end), doc.rowCount);
      if (docEnd <= 0) {
        return { rows: [], start: end, returned: 0, hitCount, elapsedMs: Date.now() - started };
      }
      const decoded = await this.engine
        .call<Array<Record<string, unknown>>>('queryPageBackward', {
          querySlot,
          end: docEnd, // docRow < docEnd ⇔ 对外行号 < end
          count,
        })
        .catch((error: unknown) => {
          throw normalizeEngineError(error);
        });
      const rows = await this.decorateMarked(doc, decoded);
      const first0 = decoded.length > 0 && typeof decoded[0]?.['engineRow'] === 'number'
        ? (decoded[0] as { engineRow: number })['engineRow']
        : docEnd - 1;
      return {
        rows,
        start: decoded.length > 0 ? toDisplayLine(doc.lineNumbering, first0) : end,
        returned: decoded.length,
        hitCount,
        elapsedMs: Date.now() - started,
      };
    } finally {
      await this.engine.call('freeQuery', { querySlot }).catch(() => undefined);
    }
  }

  /**
   * 行记录附标记状态（design D5）：无恢复标记直接标注 false（零引擎调用）；
   * 有标记时按行跨度经 mark_bits 分块读取。位图偏移以页内首行引擎行号为基准。
   */
  private async decorateMarked(
    doc: ResidentDoc,
    decoded: Array<Record<string, unknown>>,
  ): Promise<Array<Record<string, unknown>>> {
    if (decoded.length === 0) return [];
    if (doc.markedCount === 0) {
      return decoded.map((row) => ({
        ...presentRow(row, doc.format, doc.lineNumbering),
        marked: false,
      }));
    }
    const engineRows = decoded.map((row) =>
      typeof row['engineRow'] === 'number' ? row['engineRow'] : 0,
    );
    const first0 = engineRows[0] ?? 0;
    const last0 = engineRows[engineRows.length - 1] ?? first0;
    const span = last0 - first0 + 1;
    const bits = new Uint8Array(span);
    const CHUNK = 4096; // 引擎 mark_bits 单次 count 上限（同 core 分页上限）
    for (let off = 0; off < span; off += CHUNK) {
      const chunk = Math.min(CHUNK, span - off);
      const part = await this.engine
        .markBits(doc.slot, first0 + off, chunk)
        .catch(() => new Uint8Array(0));
      bits.set(part.subarray(0, Math.min(chunk, part.length)), off);
    }
    return decoded.map((row, i) => ({
      ...presentRow(row, doc.format, doc.lineNumbering),
      marked: (bits[(engineRows[i] ?? first0) - first0] ?? 0) === 1,
    }));
  }

  /** 起始行解析（0 基对外行号）：缺省 0；负数自尾倒数并收敛到 0。 */
  private resolveStart(start: number | undefined, total: number): number {
    if (start === undefined) return 0;
    if (start >= 0) return start;
    const base = total + start;
    return Math.max(base, 0);
  }

  /**
   * 单行写入的对外行号 → 文档行号：必须是 ≥0 的整数、不越末条对外行号，
   * 且必须指向一条记录（空行 / 横幅行没有可标记的记录，报错而非静默落到相邻行）。
   */
  private displayRowToDocument(doc: ResidentDoc, row: number | undefined): number {
    if (row === undefined || !Number.isInteger(row) || row < 0) {
      throw new ToolError(ToolErrorCode.Failed, 'row must be an integer line number >= 0');
    }
    const lastLine = lastDisplayLine(doc.lineNumbering, doc.rowCount);
    if (lastLine === null || row > lastLine) {
      throw new ToolError(
        ToolErrorCode.Failed,
        `row ${row} is beyond the document (last line: ${lastLine === null ? 'none' : lastLine})`,
      );
    }
    if (isSkippedLine(doc.lineNumbering, row)) {
      throw new ToolError(
        ToolErrorCode.Failed,
        `row ${row} does not correspond to a log record (blank or banner line)`,
      );
    }
    return toDocumentRow(doc.lineNumbering, row);
  }

  /**
   * 上下文窗口读取（context 工具 design D3/D4；行号为 0 基对外行号）：
   * 以锚点行号取前后窗口，区间在文档边界收缩（前界 ≥0、后界 ≤ 末条对外行号），
   * 收缩是正常结果非错误。锚点允许落在不含记录的行（空行）上，窗口按对外行号
   * 区间取记录，可能为空序列。窗口区间先换算为文档行号区间：引擎能力标识
   * `contextWindow` 为 supported 时一次原语调用（等价的连续记录窗口），否则按
   * 单次页上限分批顺序拼接。两条路径对调用方都是同一次读取、一份行序列。
   */
  async window(
    args: { anchor: number; before: number; after: number },
    docId?: string,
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
    // 校验在此兜底（工具层 schema 为主）：锚点必须 ≥0 的整数，前后窗非负整数。
    if (!Number.isInteger(args.anchor) || args.anchor < 0) {
      throw new ToolError(ToolErrorCode.Failed, 'anchor must be an integer line number >= 0');
    }
    if (!Number.isInteger(args.before) || args.before < 0) {
      throw new ToolError(ToolErrorCode.Failed, 'before must be a non-negative integer');
    }
    if (!Number.isInteger(args.after) || args.after < 0) {
      throw new ToolError(ToolErrorCode.Failed, 'after must be a non-negative integer');
    }

    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    const numbering = doc.lineNumbering;
    const lastLine = lastDisplayLine(numbering, doc.rowCount);
    const upper = lastLine ?? 0;
    if (args.anchor > upper) {
      throw new ToolError(
        ToolErrorCode.Failed,
        `anchor line ${args.anchor} is beyond the document (last line: ${lastLine === null ? 'none' : upper})`,
      );
    }

    const windowStart = Math.max(0, args.anchor - args.before);
    const windowEnd = Math.min(upper, args.anchor + args.after);
    // 窗口区间 → 文档行号区间（[docStart, docEnd)）；窗口内全是跳过行时为空
    const docStart = toDocumentRow(numbering, windowStart);
    const docEnd = Math.min(toDocumentRow(numbering, windowEnd + 1), doc.rowCount);
    const wanted = docEnd - docStart;
    const rows: Array<Record<string, unknown>> = [];
    if (wanted > 0) {
      // 能力标识为准：支持时一次原语调用；不支持或无法确认时按单次页上限分批拼接。
      const capability = await this.engine.call<'supported' | 'unsupported' | 'unknown'>(
        'contextWindowCapability',
      );
      if (capability === 'supported') {
        const decoded = await this.engine
          .call<Array<Record<string, unknown>>>('context', {
            slot: doc.slot,
            anchor: docStart,
            before: 0,
            after: wanted - 1,
          })
          .catch((error: unknown) => {
            throw normalizeEngineError(error);
          });
        rows.push(...decoded.map((row) => presentRow(row, doc.format, numbering)));
      } else {
        // 引擎 page 为 0 基起点；按服务端单次页上限分批（上限口径与 rows 一致）。
        for (let start = docStart; start < docEnd; start += MAX_PAGE_ROWS) {
          const batchRows = Math.min(MAX_PAGE_ROWS, docEnd - start);
          const decoded = await this.engine
            .call<Array<Record<string, unknown>>>('page', { slot: doc.slot, start, count: batchRows })
            .catch((error: unknown) => {
              throw normalizeEngineError(error);
            });
          rows.push(...decoded.map((row) => presentRow(row, doc.format, numbering)));
        }
      }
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

  /**
   * 查询结果集导出（mcp/export spec；design D1–D6、D13、D14）。
   *
   * 编排：ensureFresh → openQuery（filter 缺省/空对象传 `{}`——引擎恒等查询
   * 即全量导出，D3，不套 search 的空条件拒绝口径）→ 入口选择（D1：`format`
   * 显式非 `Text`、`columns` 字段出现（含空数组）或 `gzip` 为 true 时走
   * query_export_with_options，且前置 exportFormats 三态守卫（D2，仅 supported
   * 放行，不静默退化）；其余走旧 query_export，默认文本路径逐字节一致）→
   * 受理 → 立即释放查询句柄（D6：作业持快照，源/查询关闭不影响导出）→ 轮询作业
   * 事件至终态（25ms tick，同 OPEN_TICK_MS）→ export_free 兜底（D2：作业
   * 句柄生命周期收敛单次调用，释放即取消等待）。
   *
   * 终态映射（D4/D5/D14）：done → 成功（路径回显 + 行数 + 字节数 + 警示摘要 +
   * 实际 format/gzip 回显）；cancelled → TOOL_CANCELLED（消息含已写出行数）；
   * error → TOOL_FAILED（消息含失败路径与系统错误）。客户端取消经 AbortSignal →
   * export_cancel 置位 → 继续轮询至取消终态再返回。受理守卫拒绝与选项校验
   * （引擎统一 InvalidArg field=…，宿主不预校验列，D3/D4/D13）按字段归属分流：
   * format/columns 归选项拒绝，path 归目标路径拒绝并回显路径。
   */
  async export(
    args: {
      filter?: Record<string, unknown>;
      path: string;
      overwrite: boolean;
      format?: 'Text' | 'Csv' | 'Json';
      columns?: string[];
      gzip?: boolean;
    },
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<ExportResult> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    const filterJson = JSON.stringify(args.filter ?? {});
    const querySlot = await this.engine
      .call<number>('openQuery', { slot: doc.slot, filterJson })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    // 入口选择（D1）：按字段出现判据——`format` 显式非 `Text`、`columns` 字段
    // 出现（含空数组，交由引擎按空集合拒绝，不得静默落入默认文本路径）或
    // `gzip` 为 true 时走新入口；其余走旧 queryExport，默认文本路径逐字节一致。
    const format = args.format;
    const columns = args.columns;
    const gzip = args.gzip === true;
    const structured =
      (format !== undefined && format !== 'Text') || columns !== undefined || gzip;
    let jobSlot: number | null = null;
    try {
      try {
        if (structured) {
          // 能力守卫（D2）：与显式编码同款三态口径——仅 `supported` 放行；
          // 无能力或能力未知一律拒绝，不静默退化为默认文本导出。
          const capability = await this.engine.call<'supported' | 'unsupported' | 'unknown'>(
            'exportFormatsCapability',
          );
          if (capability !== 'supported') {
            throw new ToolError(
              ToolErrorCode.EngineUnavailable,
              capability === 'unsupported'
                ? 'Logcore engine does not support structured export options (format/columns/gzip); omit them or update the engine'
                : 'Unable to confirm logcore engine support for structured export options (format/columns/gzip); omit them or update the engine',
            );
          }
          // 请求 JSON 透传（D3）：显式给出的字段才写入，缺省即引擎默认；
          // 列白名单等校验全部由引擎按字段归属拒绝。
          const requestJson = JSON.stringify({
            path: args.path,
            overwrite: args.overwrite,
            ...(format !== undefined ? { format } : {}),
            ...(columns !== undefined ? { columns } : {}),
            ...(args.gzip !== undefined ? { gzip: args.gzip } : {}),
          });
          jobSlot = await this.engine.call<number>('queryExportWithOptions', {
            querySlot,
            requestJson,
          });
        } else {
          jobSlot = await this.engine.call<number>('queryExport', {
            querySlot,
            path: args.path,
            overwrite: args.overwrite,
          });
        }
      } catch (error) {
        if (error instanceof ToolError && error.code === ToolErrorCode.Failed) {
          // 引擎受理守卫与选项校验一律 InvalidArg(field=…)（design D3/D4）：
          // 按结构化字段归属分流——format/columns 归选项拒绝（保留字段归属，
          // D3），其余归既有目标路径拒绝口径并回显路径。字段取自错误对象的
          // `field` 属性，不反解描述文本（文案可自由演进，D4）。
          const field = error.field ?? '';
          if (field === 'format' || field === 'columns') {
            throw new ToolError(
              ToolErrorCode.Failed,
              `Export options rejected: ${args.path} (field: ${field})`,
            );
          }
          throw new ToolError(
            ToolErrorCode.Failed,
            `Export target rejected: ${args.path} (field: path)`,
          );
        }
        throw normalizeEngineError(error);
      } finally {
        await this.engine.call('freeQuery', { querySlot }).catch(() => undefined);
      }

      // 取消观察（spec R4）：注册监听 + 显式补查 aborted 状态——abort 事件
      // 只在 abort() 时刻派发一次，受理阶段（监听注册前）已中止的信号不会
      // 触发监听，必须显式补查，否则取消落在受理窗口内会被整个错过。
      let cancelRequested = ctx.signal?.aborted === true;
      const onCancel = () => {
        cancelRequested = true;
      };
      ctx.signal?.addEventListener('abort', onCancel, { once: true });
      try {
        let cancelSent = false;
        const warnings: ExportWarning[] = [];
        for (;;) {
          // 事件轮询失败直接上抛（finally 释放作业）：作业槽位失效属不可恢复。
          const events = await this.engine.call<Array<Record<string, unknown>>>(
            'exportPollEvents',
            { jobSlot },
          );
          for (const event of events) {
            const type = event['type'];
            if (type === 'progress') {
              // 进度转发（D14）：已写行数/总行数；节流在进度回调侧归并。
              ctx.progress?.(
                'export',
                typeof event['writtenRows'] === 'number' ? event['writtenRows'] : 0,
                typeof event['totalRows'] === 'number' ? event['totalRows'] : null,
              );
            } else if (type === 'warning') {
              const params = (event['params'] ?? {}) as Record<string, unknown>;
              warnings.push({
                bytes: typeof params['bytes'] === 'number' ? params['bytes'] : 0,
                thresholdBytes:
                  typeof params['thresholdBytes'] === 'number' ? params['thresholdBytes'] : 0,
              });
            } else if (type === 'done') {
              return {
                path: args.path,
                rows: typeof event['rows'] === 'number' ? event['rows'] : 0,
                bytes: typeof event['bytes'] === 'number' ? event['bytes'] : 0,
                warnings,
                elapsedMs: Date.now() - started,
                format: format ?? 'Text',
                gzip,
              };
            } else if (type === 'cancelled') {
              const written = typeof event['writtenRows'] === 'number' ? event['writtenRows'] : 0;
              throw new ToolError(
                ToolErrorCode.Cancelled,
                `Export cancelled by the client (wrote ${written} rows before cancellation)`,
              );
            } else if (type === 'error') {
              throw this.exportErrorToToolError(event);
            }
            // 终态事件恰为数组最后一条（引擎契约），命中即返回/上抛。
          }
          if (cancelRequested && !cancelSent) {
            cancelSent = true;
            await this.engine.call('exportCancel', { jobSlot }).catch(() => undefined);
          }
          await sleep(OPEN_TICK_MS);
        }
      } finally {
        ctx.signal?.removeEventListener('abort', onCancel);
      }
    } finally {
      if (jobSlot !== null) {
        await this.engine.call('exportFree', { jobSlot }).catch(() => undefined);
      }
    }
  }

  /** 导出运行期失败终态事件 → 工具层带码失败（错误口径：TOOL_FAILED + 路径与系统错误）。 */
  private exportErrorToToolError(event: Record<string, unknown>): ToolError {
    const code = typeof event['code'] === 'number' ? event['code'] : -1;
    const params = (event['params'] ?? {}) as Record<string, unknown>;
    if (code === EngineCode.IoError) {
      // IO_ERROR：params {path, osError(raw int)}（crates/core/src/error.rs）。
      const path = typeof params['path'] === 'string' ? params['path'] : '(unknown path)';
      return new ToolError(
        ToolErrorCode.Failed,
        `Export failed: ${path} (${renderOsError(params['osError'])})`,
      );
    }
    return new ToolError(ToolErrorCode.Failed, `Export failed (engine code ${code})`);
  }

  // ── 分析面（design D3/D4/D5/D6/D7：数据取自引擎分析原语） ──

  /**
   * 分布聚合（mcp/analysis）：在「先筛后聚合」的结果集上按维度计数。
   *
   * 编排：ensureFresh → 发起前检查取消（TOOL_CANCELLED）→ openQuery
   * （filter 缺省传 `{}`，即恒等查询＝全文档行集）→ query_row_count 取命中
   * 总数 → 引擎 `query_aggregate`（维度与 topN 原样透传）→ 释放查询句柄。
   *
   * 引擎原语为一次性同步调用：调用期间不产生中间进度、不可打断；返回时
   * 以完整结果收口（design D7）。「元数据缺失」项原样透出，各维度计数之和
   * （含缺失项）等于命中总数（design D6）。
   */
  async aggregate(
    args: { dimension: string; topN?: number; filter?: Record<string, unknown> },
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<AnalysisDistribution> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    this.throwIfCancelled(ctx);

    const querySlot = await this.engine
      .call<number>('openQuery', {
        slot: doc.slot,
        filterJson: JSON.stringify(args.filter ?? {}),
      })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    try {
      const hitCount = await this.engine.call<number>('queryRowCount', { querySlot });
      const request: Record<string, unknown> = { dimension: args.dimension };
      if (args.topN !== undefined) request['topN'] = args.topN;
      const raw = await this.engine
        .call<unknown>('queryAggregate', { querySlot, requestJson: JSON.stringify(request) })
        .catch((error: unknown) => {
          throw normalizeEngineError(error);
        });
      return presentDistribution(raw, hitCount, Date.now() - started);
    } finally {
      await this.engine.call('freeQuery', { querySlot }).catch(() => undefined);
    }
  }

  /**
   * 崩溃事件清单（mcp/analysis）：结果集内崩溃事件清单 + 分组计数。
   *
   * 编排：ensureFresh → 发起前检查取消 → openQuery（恒等查询 `{}`，即全文档
   * 行集）→ 引擎 `query_crashes`（**不传 limit、不下推类别**，取全量崩溃项）
   * → 释放查询句柄。
   *
   * 宿主侧整形（design D4）：引擎原始类别编码经既有对照表翻译为对外命名
   * 枚举；按对外类别名过滤（`'unknown'` 无对应引擎编码，只在宿主侧过滤，
   * 等价于无命中）；按「类别 × 异常类型 × 包名」分组计数（分组建立在全量
   * 崩溃项上，不随清单条数上限漂移）；清单按 limit 截断并显式标记。
   */
  async crashes(
    args: { kind?: string; limit?: number },
    docId?: string,
    ctx: OpenContext = {},
  ): Promise<CrashListing> {
    const started = Date.now();
    const doc = await this.ensureFresh(this.resolveResident(docId), ctx);
    this.throwIfCancelled(ctx);

    const querySlot = await this.engine
      .call<number>('openQuery', { slot: doc.slot, filterJson: '{}' })
      .catch((error: unknown) => {
        throw normalizeEngineError(error);
      });
    try {
      const hitCount = await this.engine.call<number>('queryRowCount', { querySlot });
      const raw = await this.engine
        .call<unknown>('queryCrashes', { querySlot, requestJson: '{}' })
        .catch((error: unknown) => {
          throw normalizeEngineError(error);
        });
      return presentCrashes(
        raw,
        args.kind,
        args.limit,
        hitCount,
        Date.now() - started,
        (docRow) => toDisplayLine(doc.lineNumbering, docRow),
      );
    } finally {
      await this.engine.call('freeQuery', { querySlot }).catch(() => undefined);
    }
  }

  /** 会话收尾：关闭全部驻留文档并释放句柄（spec 生命周期语义）。 */
  async dispose(): Promise<void> {
    const docs = Array.from(this.docs.values());
    this.docs.clear();
    this.activeDocId = null;
    for (const doc of docs) {
      await this.engine.call('closeAndFree', { slot: doc.slot }).catch(() => undefined);
    }
    await this.engine.dispose();
  }
}

/**
 * 描述符列集抽取（design D4：驻留而非二次读取）：columns 数组原样透出，
 * 仅过滤非对象项；字段缺失或形状不符回退空数组，不使打开失败。
 */
export function descriptorColumns(descriptor: Record<string, unknown>): Array<Record<string, unknown>> {
  const raw = descriptor['columns'];
  if (!Array.isArray(raw)) return [];
  return raw.filter(
    (entry): entry is Record<string, unknown> =>
      entry !== null && typeof entry === 'object' && !Array.isArray(entry),
  );
}

/**
 * 引擎行记录 → 对外行记录（design D12）：行号按对外行号口径换算（文本源 0 基物理
 * 行号，无物理行源 0 基文档行号）；按源格式给形状。
 *
 * - logcat：保持既有形状（line / level / pid / tid / tag / text + 崩溃字段）。
 * - DLT：列池十二列语义——省略 pid / tid / tag，平铺八个 DLT 字段
 *   （缺失为 null，mcnt / noar 为 0；session 0 是有效值）与 `timestamp`
 *   （`分:秒.四位小数`，源自标准头扩展相对时间戳；未携带时缺省不下发）。字段恒下发，不因宿主列显隐变化。
 */
export function presentRow(
  row: Record<string, unknown>,
  format: string,
  numbering: LineNumbering = DOCUMENT_NUMBERING,
): Record<string, unknown> {
  const isDlt = format.toLowerCase() === 'dlt';
  const presented: Record<string, unknown> = {
    line:
      typeof row['engineRow'] === 'number'
        ? toDisplayLine(numbering, row['engineRow'])
        : null,
    level: row['level'],
  };
  if (isDlt) {
    presented['ecu'] = row['ecu'] ?? null;
    presented['session'] = row['session'] ?? null;
    presented['mcnt'] = row['mcnt'] ?? 0;
    presented['noar'] = row['noar'] ?? 0;
    presented['type'] = row['type'] ?? null;
    presented['subtype'] = row['subtype'] ?? null;
    presented['apid'] = row['apid'] ?? null;
    presented['ctid'] = row['ctid'] ?? null;
    // 相对时间戳未携带（has_tm 为假）时缺省不下发，与其余 DLT 字段口径一致。
    if (typeof row['timestamp'] === 'string') presented['timestamp'] = row['timestamp'];
  } else {
    presented['pid'] = row['pid'];
    presented['tid'] = row['tid'];
    presented['tag'] = row['tag'] ?? null;
  }
  presented['text'] = row['text'] ?? '';
  if (row['crashKind'] !== null && row['crashKind'] !== undefined) {
    const code = row['crashKind'];
    presented['crash'] = typeof code === 'number' ? crashKindName(code) : CRASH_KIND_UNKNOWN;
    presented['crashKind'] = code;
  }
  if (row['exception'] !== null && row['exception'] !== undefined) {
    presented['exception'] = row['exception'];
  }
  if (row['pkg'] !== null && row['pkg'] !== undefined) {
    presented['pkg'] = row['pkg'];
  }
  return presented;
}

/**
 * 两侧各一次分页查询的命中中选距锚点最近者：按对外行号差比较，等距取较小行号。
 * 返回选中的文档行号；两侧皆空为 null。
 */
function nearestByDisplayLine(
  numbering: LineNumbering,
  anchorLine: number,
  pages: Array<Array<Record<string, unknown>>>,
): number | null {
  let bestDoc: number | null = null;
  let bestLine = 0;
  let bestDistance = 0;
  for (const page of pages) {
    for (const row of page) {
      const docRow = row['engineRow'];
      if (typeof docRow !== 'number') continue;
      const line = toDisplayLine(numbering, docRow);
      const distance = Math.abs(line - anchorLine);
      if (
        bestDoc === null ||
        distance < bestDistance ||
        (distance === bestDistance && line < bestLine)
      ) {
        bestDoc = docRow;
        bestLine = line;
        bestDistance = distance;
      }
    }
  }
  return bestDoc;
}

/** node:fs 的 Stats 类型最小面（避免整个类型的结构化克隆问题）。 */
interface Stats {
  size: number;
  mtimeMs: number;
  isDirectory(): boolean;
}
