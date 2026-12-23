/**
 * 引擎 FFI 绑定（design D1/D2/D5）。
 *
 * 本模块只在专用 worker 线程内使用：引擎的最近失败记录是线程本地存储
 * （`logcore_take_last_error`），koffi 的 async 调用跑在 libuv 线程池上，
 * 跨线程取错误必空——所以全部 FFI 调用收敛到单线程执行，错误查询与失败
 * 调用天然同线程。这也让句柄槽位表成为可能：句柄是不透明指针，不能跨
 * worker 边界传递，宿主侧以槽位号引用。
 *
 * 调用约定全部经真实 dll 冒烟验证：出参用单元素数组 + `_Out_` 原型注解；
 * 引擎堆分配的字符串经 disposable 类型挂 `logcore_free_string` 释放
 * （Rust 分配不能用 libc free）。
 */
import koffi from 'koffi';

import { ToolErrorCode } from '../contract.js';
import { layoutVersionMismatchMessage, mapEngineError } from './codes.js';
import { resolveDllPath, type DllSource } from './discovery.js';
import { decodePage, PageLayoutVersionError } from './layout.js';

/** 句柄槽位号：宿主侧引用引擎句柄的唯一凭据。 */
export type SlotId = number;

/** koffi 库句柄与导出函数类型：koffi 未导出这两个类名，按返回值推断。 */
type LogcoreLib = ReturnType<typeof koffi.load>;
type KoffiFn = ReturnType<LogcoreLib['func']>;

/** 引擎操作失败：映射后的对外错误码与描述。 */
export class EngineOpError extends Error {
  readonly engineCode: number;
  readonly mapped: { code: string; message: string };

  constructor(engineCode: number, mapped: { code: string; message: string }) {
    super(mapped.message);
    this.name = 'EngineOpError';
    this.engineCode = engineCode;
    this.mapped = mapped;
  }
}

/** 引擎不可用（dll 缺失或加载失败）。 */
export class EngineUnavailableError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'EngineUnavailableError';
  }
}

interface Slot {
  kind: 'source' | 'query' | 'export' | 'dirScan';
  handle: unknown;
}

/** 启动维护的统计结果（core 维护原语的返回形状）。 */
export interface MaintainStats {
  status: string;
  removedCorrupt: number;
  removedTempWrites: number;
  removedOrphans: number;
  skippedInUse: number;
  evicted: number;
  kept: number;
  freedBytes: number;
}

/** 引擎 ABI 自省结果（core `logcore_abi_info` 的返回形状）。 */
export interface AbiInfo {
  abiVersion: number;
  engineVersion: string;
  capabilities: string[];
}

/**
 * 能力查询三态：`supported` 引擎声明支持；`unsupported` 能力集可用但缺少该标识；
 * `unknown` 自省不可用（符号缺失、调用失败或负载无法解析）。
 */
export type CapabilityState = 'supported' | 'unsupported' | 'unknown';

/** 绑定实例：持 dll 与句柄槽位表。单线程使用，不做内部加锁。 */
export class LogcoreBinding {
  private readonly slots = new Map<SlotId, Slot>();
  private nextSlot = 1;
  private readonly lib: LogcoreLib;
  private readonly fns: Record<string, KoffiFn>;
  /**
   * 实际加载的引擎产物路径（design D3）。
   *
   * 留存是为了「宿主与引擎不同代」的失败能报出实际命中的产物路径——调用方
   * 据此可自行修正（重编产物或改环境变量指向正确档位）。
   */
  readonly dllPath: string;
  /**
   * 可选导出：缺失时不抛错、记为不可用（design D3）。
   *
   * koffi 在绑定期即解析符号，缺失即抛——故绑定处 try/catch 即可。
   * 必需符号仍维持硬绑：缺一即整个 MCP 不可用（与既有口径一致）。
   */
  private readonly optionalFns: Record<string, KoffiFn | undefined>;

  /** 解析到的引擎 dll 路径与来源（供诊断记录）。 */
  readonly dllSource: DllSource | null;

  private constructor(lib: LogcoreLib, dllPath: string, dllSource: DllSource | null) {
    this.lib = lib;
    this.dllPath = dllPath;
    this.dllSource = dllSource;

    // 不透明句柄类型：引擎内是 Box<SourceHandle> / Box<QueryHandle> / Box<ExportJob>
    // / Box<DirScanJob> 裸指针。
    const SourceHandle = koffi.pointer('SourceHandle', koffi.opaque());
    const QueryHandle = koffi.pointer('QueryHandle', koffi.opaque());
    const ExportJob = koffi.pointer('ExportJob', koffi.opaque());
    const DirScanJob = koffi.pointer('DirScanJob', koffi.opaque());
    // 引擎堆分配字符串：转换后自动经 logcore_free_string 释放。
    const freeString = lib.func('void logcore_free_string(void *ptr)');
    const LogcoreStr = koffi.disposable('LogcoreStr', 'str', (ptr: unknown) => freeString(ptr));

    this.fns = {
      plan: lib.func(
        'int32_t logcore_plan(const char *request, _Out_ SourceHandle *out_handle, _Out_ LogcoreStr *out_plan)',
      ),
      commit: lib.func('int32_t logcore_commit(SourceHandle *handle)'),
      close: lib.func('int32_t logcore_close(SourceHandle *handle)'),
      cancel: lib.func('int32_t logcore_cancel(SourceHandle *handle)'),
      pollEvents: lib.func('int32_t logcore_poll_events(SourceHandle *handle, _Out_ LogcoreStr *out_json)'),
      getProgress: lib.func('int32_t logcore_get_progress(SourceHandle *handle, _Out_ LogcoreStr *out_json)'),
      getDescriptor: lib.func(
        'int32_t logcore_get_descriptor(SourceHandle *handle, _Out_ LogcoreStr *out_json)',
      ),
      rowCount: lib.func('int32_t logcore_row_count(SourceHandle *handle, _Out_ uint64_t *out_rows)'),
      markCount: lib.func('int32_t logcore_mark_count(SourceHandle *handle, _Out_ uint64_t *out_count)'),
      markBits: lib.func(
        'int32_t logcore_mark_bits(SourceHandle *handle, int64_t start, int64_t count, uint8_t *out, size_t cap, _Out_ size_t *written)',
      ),
      mark: lib.func('int32_t logcore_mark(SourceHandle *handle, uint32_t row)'),
      unmark: lib.func('int32_t logcore_unmark(SourceHandle *handle, uint32_t row)'),
      clearMarks: lib.func('int32_t logcore_clear_marks(SourceHandle *handle)'),
      nextMark: lib.func(
        'int32_t logcore_next_mark(SourceHandle *handle, int64_t anchor, _Out_ int64_t *out_row)',
      ),
      prevMark: lib.func(
        'int32_t logcore_prev_mark(SourceHandle *handle, int64_t anchor, _Out_ int64_t *out_row)',
      ),
      page: lib.func(
        'int32_t logcore_page(SourceHandle *handle, int64_t start, int64_t count, _Out_ void **out_ptr, _Out_ size_t *out_len)',
      ),
      freePage: lib.func('void logcore_free_page(void *ptr, size_t len)'),
      openQuery: lib.func(
        'int32_t logcore_open_query(SourceHandle *handle, const char *filter_json, _Out_ QueryHandle *out_query)',
      ),
      queryRowCount: lib.func('int32_t logcore_query_row_count(QueryHandle *query, _Out_ uint64_t *out_rows)'),
      queryResolve: lib.func(
        'int32_t logcore_query_resolve(QueryHandle *query, int64_t doc_row, _Out_ int64_t *out_doc_row)',
      ),
      queryPage: lib.func(
        'int32_t logcore_query_page(QueryHandle *query, int64_t start, int64_t count, _Out_ void **out_ptr, _Out_ size_t *out_len)',
      ),
      queryPageBackward: lib.func(
        'int32_t logcore_query_page_backward(QueryHandle *query, int64_t end, int64_t count, _Out_ void **out_ptr, _Out_ size_t *out_len)',
      ),
      freeQuery: lib.func('int32_t logcore_free_query(QueryHandle *query)'),
      queryExport: lib.func(
        'int32_t logcore_query_export(QueryHandle *query, const char *path, int32_t overwrite, _Out_ ExportJob *out_job)',
      ),
      exportPollEvents: lib.func(
        'int32_t logcore_export_poll_events(ExportJob *job, _Out_ LogcoreStr *out_json)',
      ),
      exportCancel: lib.func('int32_t logcore_export_cancel(ExportJob *job)'),
      exportFree: lib.func('int32_t logcore_export_free(ExportJob *job)'),
      freeHandle: lib.func('int32_t logcore_free_handle(SourceHandle *handle)'),
      takeLastError: lib.func('int32_t logcore_take_last_error(_Out_ LogcoreStr *out_json)'),
      shutdown: lib.func('int32_t logcore_shutdown()'),
    };

    // 可选导出：缺失时只降级本项能力，不影响其它导出与整体可用性。
    // 当前可选导出：startupMaintain、abiInfo、context、queryAggregate、queryCrashes、
    // queryExportWithOptions（结构化导出；须经 exportFormatsCapability 守卫后使用）、
    // 目录扫描四件（dir-timeline / mcp-query-surface-batch；须经 supportsDirScan 守卫）。
    this.optionalFns = {
      startupMaintain: this.tryBind(
        'int32_t logcore_startup_maintain(const char *request, _Out_ LogcoreStr *out_json)',
      ),
      abiInfo: this.tryBind('int32_t logcore_abi_info(_Out_ LogcoreStr *out_json)'),
      queryExportWithOptions: this.tryBind(
        'int32_t logcore_query_export_with_options(QueryHandle *query, const char *request, _Out_ ExportJob *out_job)',
      ),
      context: this.tryBind(
        'int32_t logcore_context(SourceHandle *handle, int64_t anchor, int64_t before, int64_t after, _Out_ void **out_ptr, _Out_ size_t *out_len)',
      ),
      // 分析原语（logcore/aggregation）：JSON 入参 / JSON 出参，出参由引擎分配、
      // 经 logcore_free_string 释放（沿 LogcoreStr 约定）。
      queryAggregate: this.tryBind(
        'int32_t logcore_query_aggregate(QueryHandle *query, const char *request, _Out_ LogcoreStr *out_json)',
      ),
      queryCrashes: this.tryBind(
        'int32_t logcore_query_crashes(QueryHandle *query, const char *request, _Out_ LogcoreStr *out_json)',
      ),
      // 通用行级搜索（logcore/raw-search）：JSON 入参 / JSON 出参，不绑句柄；
      // 出参由引擎分配、经 logcore_free_string 释放（沿 LogcoreStr 约定）。
      rawSearch: this.tryBind(
        'int32_t logcore_raw_search(const char *request_json, _Out_ LogcoreStr *out_json)',
      ),
      // 目录时间覆盖扫描（logcore/directory-scan）：路径入参 → 作业句柄；
      // 事件经轮询取走（JSON 数组），取消异步置位，释放等待扫描线程结束。
      beginDirScan: this.tryBind(
        'int32_t logcore_begin_dir_scan(const char *root, _Out_ DirScanJob *out_job)',
      ),
      pollDirScanEvents: this.tryBind(
        'int32_t logcore_poll_dir_scan_events(DirScanJob *job, _Out_ LogcoreStr *out_json)',
      ),
      cancelDirScan: this.tryBind('int32_t logcore_cancel_dir_scan(DirScanJob *job)'),
      freeDirScan: this.tryBind('int32_t logcore_free_dir_scan(DirScanJob *job)'),
    };
  }

  /** 绑定可选导出；符号缺失时返回 undefined（不抛错）。 */
  private tryBind(definition: string): KoffiFn | undefined {
    try {
      return this.lib.func(definition);
    } catch {
      return undefined;
    }
  }

  /**
   * 加载 dll 并构造绑定。路径解析失败或 koffi.load 失败一律抛
   * `EngineUnavailableError`，由上层决定降级。
   */
  static load(explicitPath?: string): LogcoreBinding {
    const resolution = resolveDllPath(explicitPath);
    if (resolution.path === null) {
      throw new EngineUnavailableError(
        'Logcore engine library not found (checked explicit path, LOGCAT_LOGCORE_DLL, vendor/, dev tree)',
      );
    }
    try {
      const lib = koffi.load(resolution.path);
      return new LogcoreBinding(lib, resolution.path, resolution.source);
    } catch (error) {
      const detail = error instanceof Error ? error.message : String(error);
      throw new EngineUnavailableError(`Failed to load logcore library (${resolution.path}): ${detail}`);
    }
  }

  /** 取导出函数（索引访问在 noUncheckedIndexedAccess 下可空，此处集中判定）。 */
  private fn(name: string): KoffiFn {
    const fn = this.fns[name];
    if (fn === undefined) throw new Error(`Missing logcore export: ${name}`);
    return fn;
  }

  /** 取走线程本地的最近失败并映射；引擎未记录时返回 null。 */
  private takeError(): { engineCode: number; mapped: { code: string; message: string } } | null {
    const out = [null];
    const rc = this.fn('takeLastError')(out);
    if (rc !== 0) return null;
    const raw = out[0];
    if (typeof raw !== 'string' || raw === '' || raw === 'null') return null;
    try {
      const parsed = JSON.parse(raw) as { code?: number; params?: Record<string, unknown> };
      if (typeof parsed.code !== 'number') return null;
      return { engineCode: parsed.code, mapped: mapEngineError({ code: parsed.code, params: parsed.params ?? {} }) };
    } catch {
      return null;
    }
  }

  /** 统一的调用收口：rc 非 0 即取错误并抛映射后的 `EngineOpError`。 */
  private invoke(name: string, ...args: unknown[]): void {
    const rc = this.fn(name)(...args) as number;
    if (rc !== 0) {
      const taken = this.takeError();
      const engineCode = taken?.engineCode ?? rc;
      const mapped = taken?.mapped ?? mapEngineError(null);
      throw new EngineOpError(engineCode, mapped);
    }
  }

  private slotHandle(slot: SlotId, kind: Slot['kind']): unknown {
    const entry = this.slots.get(slot);
    if (entry === undefined || entry.kind !== kind) {
      throw new EngineOpError(-1, {
        code: 'TOOL_ENGINE_HANDLE_INVALID',
        message: `Engine ${kind} slot ${slot} does not exist`,
      });
    }
    return entry.handle;
  }

  // ── 句柄生命周期 ──

  /** plan：返回新句柄槽位与计划 JSON。失败抛映射错误。 */
  plan(requestJson: string): { slot: SlotId; planJson: unknown } {
    const outHandle = [null];
    const outPlan = [null];
    this.invoke('plan', requestJson, outHandle, outPlan);
    const slot = this.nextSlot++;
    this.slots.set(slot, { kind: 'source', handle: outHandle[0] });
    return { slot, planJson: JSON.parse(String(outPlan[0])) };
  }

  commit(slot: SlotId): void {
    this.invoke('commit', this.slotHandle(slot, 'source'));
  }

  /** close + free：句柄槽位收回；幂等（槽位不存在时静默）。 */
  closeAndFree(slot: SlotId): void {
    const entry = this.slots.get(slot);
    if (entry === undefined || entry.kind !== 'source') return;
    this.slots.delete(slot);
    try {
      this.fn('close')(entry.handle);
    } catch {
      // close 失败不阻断释放：句柄终将被 free，进程退出时 OS 兜底。
    }
    try {
      this.fn('freeHandle')(entry.handle);
    } catch {
      // 同上。
    }
  }

  /** 打开中途取消：阻塞直至引擎装载线程退出，随后收回句柄槽位。 */
  cancelAndFree(slot: SlotId): void {
    const entry = this.slots.get(slot);
    if (entry === undefined || entry.kind !== 'source') return;
    try {
      this.fn('cancel')(entry.handle);
    } catch {
      // 已不在可取消状态（如已装载完成）：按关闭处理。
    }
    this.closeAndFree(slot);
  }

  // ── 装载观察 ──

  /** poll_events：返回本引擎事件数组（空数组表示暂无新事件）。 */
  pollEvents(slot: SlotId): Array<Record<string, unknown>> {
    const out = [null];
    this.invoke('pollEvents', this.slotHandle(slot, 'source'), out);
    const parsed: unknown = JSON.parse(String(out[0]));
    return Array.isArray(parsed) ? (parsed as Array<Record<string, unknown>>) : [];
  }

  /** get_progress：`{stage, value, total}` 快照。 */
  getProgress(slot: SlotId): { stage: string; value: number; total: number | null } {
    const out = [null];
    this.invoke('getProgress', this.slotHandle(slot, 'source'), out);
    return JSON.parse(String(out[0]));
  }

  /** get_descriptor：引擎描述符 JSON。仅在 Loaded 后可用。 */
  getDescriptor(slot: SlotId): Record<string, unknown> {
    const out = [null];
    this.invoke('getDescriptor', this.slotHandle(slot, 'source'), out);
    return JSON.parse(String(out[0]));
  }

  /** row_count：仅在 Loaded 后可用；未就绪抛引擎错误（调用方判定重试）。 */
  rowCount(slot: SlotId): number {
    const out = [0n];
    this.invoke('rowCount', this.slotHandle(slot, 'source'), out);
    return Number(out[0]);
  }

  /** mark_count：文档打开时从侧车恢复的标记行数；仅在 Loaded 后可用。 */
  markCount(slot: SlotId): number {
    const out = [0n];
    this.invoke('markCount', this.slotHandle(slot, 'source'), out);
    return Number(out[0]);
  }

  /**
   * mark_bits：`[start, start + count)` 区间（0 基）逐行标记状态，一字节一行。
   * 返回按实际写出行数截取的字节数组（引擎对越界区间收缩，见失败路径 written 清 0）。
   */
  markBits(slot: SlotId, start: number, count: number): Uint8Array {
    const buffer = Buffer.allocUnsafe(count);
    const written = [0n];
    this.invoke(
      'markBits',
      this.slotHandle(slot, 'source'),
      BigInt(start),
      BigInt(count),
      buffer,
      BigInt(count),
      written,
    );
    return buffer.subarray(0, Number(written[0]));
  }

  // ── 标记写与导航（design D3：引擎侧 0 基原值，行号换算由工具层收口） ──

  /** mark：标记一行（引擎 0 基行号）；越界 / 状态门禁抛映射错误。 */
  mark(slot: SlotId, row: number): void {
    this.invoke('mark', this.slotHandle(slot, 'source'), row);
  }

  /** unmark：取消一行标记（引擎 0 基行号）；口径同 mark。 */
  unmark(slot: SlotId, row: number): void {
    this.invoke('unmark', this.slotHandle(slot, 'source'), row);
  }

  /** clear_marks：清空全部标记（含打开时恢复的标记）；空集清空幂等成功。 */
  clearMarks(slot: SlotId): void {
    this.invoke('clearMarks', this.slotHandle(slot, 'source'));
  }

  /**
   * next_mark：严格排他取大于锚点的最小标记行（引擎 0 基）；无结果返回
   * null（引擎经 cabi 写 -1，此处归一）。锚点由调用方透传（含负值取首个
   * 的引擎语义，design D7）。
   */
  nextMark(slot: SlotId, anchor: number): number | null {
    const out = [0n];
    this.invoke('nextMark', this.slotHandle(slot, 'source'), BigInt(anchor), out);
    const value = Number(out[0]);
    return value >= 0 ? value : null;
  }

  /** prev_mark：严格排他取小于锚点的最大标记行；口径同 nextMark。 */
  prevMark(slot: SlotId, anchor: number): number | null {
    const out = [0n];
    this.invoke('prevMark', this.slotHandle(slot, 'source'), BigInt(anchor), out);
    const value = Number(out[0]);
    return value >= 0 ? value : null;
  }

  // ── 数据面 ──

  /**
   * 页解码收口：版本不符（宿主与引擎不同代）时转成带产物路径与双版本号的
   * 可定位失败（design D2 / D3）。
   *
   * 单独收口而非在三个调用点各写一遍：三处页解码（page / queryPage /
   * queryPageBackward）共用同一失败形态，集中一处才不会漂移。
   */
  private decodePageBuffer(buffer: Uint8Array): ReturnType<typeof decodePage> {
    try {
      return decodePage(buffer);
    } catch (error) {
      if (error instanceof PageLayoutVersionError) {
        throw new EngineOpError(-1, {
          code: ToolErrorCode.EngineHandleInvalid,
          message: layoutVersionMismatchMessage(
            this.dllPath,
            error.expectedVersion,
            error.actualVersion,
          ),
        });
      }
      throw error;
    }
  }

  /**
   * page：解码后的行记录数组（布局解码在本层完成，缓冲取回即释放）。
   * `start` / `count` 由调用方完成校验（引擎侧另有上限，越界按引擎语义返回空）。
   */
  page(slot: SlotId, start: number, count: number): ReturnType<typeof decodePage> {
    const outPtr = [null];
    const outLen = [0n];
    this.invoke('page', this.slotHandle(slot, 'source'), BigInt(start), BigInt(count), outPtr, outLen);
    const length = Number(outLen[0]);
    try {
      if (outPtr[0] === null || length === 0) return [];
      const view = koffi.view(outPtr[0], length);
      return this.decodePageBuffer(new Uint8Array(view));
    } finally {
      this.fn('freePage')(outPtr[0], BigInt(length));
    }
  }

  /**
   * 上下文窗口（可选符号 `logcore_context`）：锚点与前后窗为 0 基文档行号。
   * 返回既有页布局解码后的行；符号缺失时抛引擎不可用（调用方应先按能力门控）。
   */
  context(
    slot: SlotId,
    anchor: number,
    before: number,
    after: number,
  ): ReturnType<typeof decodePage> {
    const fn = this.optionalFns['context'];
    if (fn === undefined) {
      throw new EngineOpError(-1, {
        code: 'TOOL_ENGINE_UNAVAILABLE',
        message: 'Engine context window symbol is not available',
      });
    }
    const outPtr = [null];
    const outLen = [0n];
    const rc = fn(
      this.slotHandle(slot, 'source'),
      BigInt(anchor),
      BigInt(before),
      BigInt(after),
      outPtr,
      outLen,
    ) as number;
    if (rc !== 0) {
      const taken = this.takeError();
      const engineCode = taken?.engineCode ?? rc;
      const mapped = taken?.mapped ?? mapEngineError(null);
      throw new EngineOpError(engineCode, mapped);
    }
    const length = Number(outLen[0]);
    try {
      if (outPtr[0] === null || length === 0) return [];
      const view = koffi.view(outPtr[0], length);
      return this.decodePageBuffer(new Uint8Array(view));
    } finally {
      this.fn('freePage')(outPtr[0], BigInt(length));
    }
  }

  /** open_query：同步扫描完成后返回查询槽位。 */
  openQuery(slot: SlotId, filterJson: string): SlotId {
    const outQuery = [null];
    this.invoke('openQuery', this.slotHandle(slot, 'source'), filterJson, outQuery);
    const querySlot = this.nextSlot++;
    this.slots.set(querySlot, { kind: 'query', handle: outQuery[0] });
    return querySlot;
  }

  queryRowCount(querySlot: SlotId): number {
    const out = [0n];
    this.invoke('queryRowCount', this.slotHandle(querySlot, 'query'), out);
    return Number(out[0]);
  }

  /**
   * query_resolve：结果集中与锚点（引擎 0 基）距离最近的结果行；
   * 空结果集返回 null（引擎经 cabi 写 -1）。锚点由调用方透传。
   */
  queryResolve(querySlot: SlotId, docRow: number): number | null {
    const out = [0n];
    this.invoke('queryResolve', this.slotHandle(querySlot, 'query'), BigInt(docRow), out);
    const value = Number(out[0]);
    return value >= 0 ? value : null;
  }

  queryPage(querySlot: SlotId, start: number, count: number): ReturnType<typeof decodePage> {
    const outPtr = [null];
    const outLen = [0n];
    this.invoke(
      'queryPage',
      this.slotHandle(querySlot, 'query'),
      BigInt(start),
      BigInt(count),
      outPtr,
      outLen,
    );
    const length = Number(outLen[0]);
    try {
      if (outPtr[0] === null || length === 0) return [];
      const view = koffi.view(outPtr[0], length);
      return this.decodePageBuffer(new Uint8Array(view));
    } finally {
      this.fn('freePage')(outPtr[0], BigInt(length));
    }
  }

  /**
   * query_page_backward：反向取页——终点 `end` 为排他文档行号（0 基），
   * 取文档行号小于 `end` 的命中行中自终点向前计数的 `count` 行，页内升序。
   * 缓冲取回即释放（与 queryPage 同一口径）。
   */
  queryPageBackward(querySlot: SlotId, end: number, count: number): ReturnType<typeof decodePage> {
    const outPtr = [null];
    const outLen = [0n];
    this.invoke(
      'queryPageBackward',
      this.slotHandle(querySlot, 'query'),
      BigInt(end),
      BigInt(count),
      outPtr,
      outLen,
    );
    const length = Number(outLen[0]);
    try {
      if (outPtr[0] === null || length === 0) return [];
      const view = koffi.view(outPtr[0], length);
      return this.decodePageBuffer(new Uint8Array(view));
    } finally {
      this.fn('freePage')(outPtr[0], BigInt(length));
    }
  }

  /** free_query：查询槽位收回；幂等。 */
  freeQuery(querySlot: SlotId): void {
    const entry = this.slots.get(querySlot);
    if (entry === undefined || entry.kind !== 'query') return;
    this.slots.delete(querySlot);
    try {
      this.fn('freeQuery')(entry.handle);
    } catch {
      // 引擎侧已不可释放时忽略，槽位不再复用。
    }
  }

  // ── 导出作业（design D2：槽位经 disposeAll 兜底，正常路径单次调用内释放） ──

  /**
   * query_export：查询结果集上受理导出作业，返回作业槽位。受理守卫
   * （路径/覆盖/源文件目标）由引擎同步校验，拒绝抛映射错误（InvalidArg）。
   */
  queryExport(querySlot: SlotId, path: string, overwrite: boolean): SlotId {
    const outJob = [null];
    this.invoke('queryExport', this.slotHandle(querySlot, 'query'), path, overwrite ? 1 : 0, outJob);
    const jobSlot = this.nextSlot++;
    this.slots.set(jobSlot, { kind: 'export', handle: outJob[0] });
    return jobSlot;
  }

  /**
   * query_export_with_options：结构化导出受理（logcore/export 新入口，design D1）。
   *
   * 请求 JSON 字段 `path` / `overwrite` / `format` / `columns` / `gzip` 原样透传
   * 引擎（D3：宿主不做列白名单校验）；受理守卫与选项校验由引擎同步执行，拒绝
   * 抛映射错误（InvalidArg 带 field 归属）。作业槽位生命周期与旧入口共用。
   */
  queryExportWithOptions(querySlot: SlotId, requestJson: string): SlotId {
    const fn = this.optionalFns['queryExportWithOptions'];
    if (fn === undefined) {
      throw new EngineOpError(-1, {
        code: ToolErrorCode.EngineUnavailable,
        message:
          'The logcore engine artifact does not provide structured export; update the engine or omit format/columns/gzip',
      });
    }
    const outJob = [null];
    const rc = fn(this.slotHandle(querySlot, 'query'), requestJson, outJob) as number;
    if (rc !== 0) {
      const taken = this.takeError();
      throw new EngineOpError(
        taken?.engineCode ?? rc,
        taken?.mapped ?? mapEngineError(null),
      );
    }
    const jobSlot = this.nextSlot++;
    this.slots.set(jobSlot, { kind: 'export', handle: outJob[0] });
    return jobSlot;
  }

  /** export_poll_events：取走待处理导出事件数组（空数组表示暂无新事件）。 */
  exportPollEvents(jobSlot: SlotId): Array<Record<string, unknown>> {
    const out = [null];
    this.invoke('exportPollEvents', this.slotHandle(jobSlot, 'export'), out);
    const parsed: unknown = JSON.parse(String(out[0]));
    return Array.isArray(parsed) ? (parsed as Array<Record<string, unknown>>) : [];
  }

  /** export_cancel：置位即返回，终态事件由工作线程上报；对终态作业幂等。 */
  exportCancel(jobSlot: SlotId): void {
    this.invoke('exportCancel', this.slotHandle(jobSlot, 'export'));
  }

  /** export_free：作业槽位收回；释放即取消并等待写盘停止；幂等。 */
  exportFree(jobSlot: SlotId): void {
    const entry = this.slots.get(jobSlot);
    if (entry === undefined || entry.kind !== 'export') return;
    this.slots.delete(jobSlot);
    try {
      this.fn('exportFree')(entry.handle);
    } catch {
      // 引擎侧已不可释放时忽略，槽位不再复用。
    }
  }

  // ── 目录时间覆盖扫描（可选能力，mcp-query-surface-batch） ──

  /** 四个目录扫描符号是否齐备；缺一即能力不可用（工具入口据此守卫）。 */
  get supportsDirScan(): boolean {
    const names = ['beginDirScan', 'pollDirScanEvents', 'cancelDirScan', 'freeDirScan'] as const;
    return names.every((name) => this.optionalFns[name] !== undefined);
  }

  /**
   * begin_dir_scan：发起目录时间覆盖扫描，返回作业槽位。
   * 不建立源句柄、不装载文件、不写盘；重复发起即两个独立任务。
   * 根目录不可读等失败由引擎经终态 error 事件上报，不在此抛出。
   */
  beginDirScan(root: string): SlotId {
    const fn = this.optionalFns['beginDirScan'];
    if (fn === undefined) {
      throw new EngineOpError(-1, {
        code: ToolErrorCode.EngineUnavailable,
        message: 'The logcore engine artifact does not provide the directory scan capability',
      });
    }
    const outJob = [null];
    const rc = fn(root, outJob) as number;
    if (rc !== 0) {
      const taken = this.takeError();
      throw new EngineOpError(taken?.engineCode ?? rc, taken?.mapped ?? mapEngineError(null));
    }
    const slot = this.nextSlot++;
    this.slots.set(slot, { kind: 'dirScan', handle: outJob[0] });
    return slot;
  }

  /** poll_dir_scan_events：取走待处理目录扫描事件数组（空数组表示暂无新事件）。 */
  pollDirScanEvents(slot: SlotId): Array<Record<string, unknown>> {
    const fn = this.optionalFns['pollDirScanEvents'];
    if (fn === undefined) {
      throw new EngineOpError(-1, {
        code: ToolErrorCode.EngineUnavailable,
        message: 'The logcore engine artifact does not provide the directory scan capability',
      });
    }
    const out = [null];
    const rc = fn(this.slotHandle(slot, 'dirScan'), out) as number;
    if (rc !== 0) {
      const taken = this.takeError();
      throw new EngineOpError(taken?.engineCode ?? rc, taken?.mapped ?? mapEngineError(null));
    }
    const parsed: unknown = JSON.parse(String(out[0]));
    return Array.isArray(parsed) ? (parsed as Array<Record<string, unknown>>) : [];
  }

  /** cancel_dir_scan：异步置位，扫描线程在下一个检查点停止并上报终态。 */
  cancelDirScan(slot: SlotId): void {
    const fn = this.optionalFns['cancelDirScan'];
    if (fn === undefined) return;
    this.invokeOptional(fn, this.slotHandle(slot, 'dirScan'));
  }

  /** free_dir_scan：作业槽位收回；释放即取消并等待扫描线程结束；幂等。 */
  freeDirScan(slot: SlotId): void {
    const entry = this.slots.get(slot);
    if (entry === undefined || entry.kind !== 'dirScan') return;
    this.slots.delete(slot);
    const fn = this.optionalFns['freeDirScan'];
    if (fn === undefined) return;
    try {
      fn(entry.handle);
    } catch {
      // 引擎侧已不可释放时忽略，槽位不再复用。
    }
  }

  /** 可选符号的统一调用收口：rc 非 0 即取错误并抛映射后的 EngineOpError。 */
  private invokeOptional(fn: KoffiFn, ...args: unknown[]): void {
    const rc = fn(...args) as number;
    if (rc !== 0) {
      const taken = this.takeError();
      throw new EngineOpError(taken?.engineCode ?? rc, taken?.mapped ?? mapEngineError(null));
    }
  }

  /** 引擎全局收尾（进程退出前调用；引擎是否仍有活动句柄均可安全调用）。 */
  shutdown(): void {
    try {
      this.fn('shutdown')();
    } catch {
      // 收尾失败不再上抛：进程即将退出。
    }
  }

  // ── 启动维护（可选能力，design D3） ──

  /** 引擎是否提供维护原语；缺失时本能力整体跳过。 */
  hasMaintain(): boolean {
    return this.optionalFns['startupMaintain'] !== undefined;
  }

  /**
   * 启动维护：对缓存目录做残留清理、损坏条目清理与超限回收。
   *
   * 引擎未提供该原语时返回 null（调用方按「跳过」处理）。
   * 请求体形状与 core 侧一致：`{cacheDir, tempDir, entryLimitBytes?, dirLimitBytes?}`。
   */
  startupMaintain(requestJson: string): MaintainStats | null {
    const fn = this.optionalFns['startupMaintain'];
    if (fn === undefined) return null;
    const out = [null];
    const rc = fn(requestJson, out) as number;
    if (rc !== 0) {
      const taken = this.takeError();
      const engineCode = taken?.engineCode ?? rc;
      const mapped = taken?.mapped ?? mapEngineError(null);
      throw new EngineOpError(engineCode, mapped);
    }
    const parsed = JSON.parse(String(out[0])) as Partial<MaintainStats>;
    const num = (value: unknown): number => (typeof value === 'number' ? value : 0);
    return {
      status: typeof parsed.status === 'string' ? parsed.status : 'Unknown',
      removedCorrupt: num(parsed.removedCorrupt),
      removedTempWrites: num(parsed.removedTempWrites),
      removedOrphans: num(parsed.removedOrphans),
      skippedInUse: num(parsed.skippedInUse),
      evicted: num(parsed.evicted),
      kept: num(parsed.kept),
      freedBytes: num(parsed.freedBytes),
    };
  }

  // ── 分析原语（可选能力，logcore/aggregation） ──

  /**
   * 分布聚合：请求 JSON 文本 → 响应 JSON 值。
   *
   * 引擎侧契约（logcore/aggregation）：请求 `{"dimension":"level|tag|pid|minute|ecu|apid|type",
   * "topN":N}`，响应 `{"items":[...],"totalDistinct":N,"truncated":bool}`。
   * 仅文件源查询可用；符号缺失或调用失败按带码失败上抛。
   */
  queryAggregate(querySlot: SlotId, requestJson: string): unknown {
    const fn = this.optionalFns['queryAggregate'];
    if (fn === undefined) throw this.analysisUnavailable('distribution aggregation');
    const out = [null];
    const rc = fn(this.slotHandle(querySlot, 'query'), requestJson, out) as number;
    if (rc !== 0) {
      const taken = this.takeError();
      throw new EngineOpError(
        taken?.engineCode ?? rc,
        taken?.mapped ?? mapEngineError(null),
      );
    }
    return JSON.parse(String(out[0]));
  }

  /**
   * 崩溃事件清单：请求 JSON 文本 → 响应 JSON 值。
   *
   * 引擎侧契约（logcore/aggregation）：请求 `{"crashKinds":[...],"limit":N}`，
   * 响应 `{"items":[...],"total":N,"truncated":bool}`；项字段
   * `row` / `kind` / `exceptionType` / `packageName` / `pid` / `tid`。
   */
  queryCrashes(querySlot: SlotId, requestJson: string): unknown {
    const fn = this.optionalFns['queryCrashes'];
    if (fn === undefined) throw this.analysisUnavailable('crash listing');
    const out = [null];
    const rc = fn(this.slotHandle(querySlot, 'query'), requestJson, out) as number;
    if (rc !== 0) {
      const taken = this.takeError();
      throw new EngineOpError(
        taken?.engineCode ?? rc,
        taken?.mapped ?? mapEngineError(null),
      );
    }
    return JSON.parse(String(out[0]));
  }

  /** 分析原语缺失的失败：明确指明缺哪个能力，不以空结果冒充。 */
  private analysisUnavailable(capability: string): EngineOpError {
    return new EngineOpError(-1, {
      code: ToolErrorCode.Failed,
      message: `The logcore engine artifact does not provide the analysis primitives (${capability})`,
    });
  }

  /**
   * 通用行级搜索（logcore/raw-search）：请求 JSON 文本 → 响应 JSON 值。
   *
   * 引擎侧契约（logcore/raw-search）：请求 `{"path":"...","pattern":"...",...}`
   * （camelCase 参数面），响应按形态三态：content → `hits`，count → `count` +
   * `filesMatched`，files → `files`，另带 `truncated` 与 `elapsedMs`。
   * 不绑定任何句柄；符号缺失或调用失败按带码失败上抛（路径错误 / 取值域
   * 硬帽 / 正则错误由引擎权威判定，经 mapEngineError 映射对外码）。
   */
  rawSearch(requestJson: string): unknown {
    const fn = this.optionalFns['rawSearch'];
    if (fn === undefined) {
      throw new EngineOpError(-1, {
        code: ToolErrorCode.Failed,
        message: 'The logcore engine artifact does not provide the raw search primitive',
      });
    }
    const out = [null];
    const rc = fn(requestJson, out) as number;
    if (rc !== 0) {
      const taken = this.takeError();
      throw new EngineOpError(
        taken?.engineCode ?? rc,
        taken?.mapped ?? mapEngineError(null),
      );
    }
    return JSON.parse(String(out[0]));
  }

  // ── ABI 自省（可选能力） ──

  /**
   * 引擎 ABI 自省：返回 ABI 版本、引擎版本与能力标识集合。
   *
   * 符号缺失、调用返回非零、返回内容无法解析或字段类型不符时返回 null；
   * 任何情况下不抛异常，避免自省失败影响引擎加载与既有工具。
   */
  abiInfo(): AbiInfo | null {
    const fn = this.optionalFns['abiInfo'];
    if (fn === undefined) return null;

    const out = [null];
    let rc: number;
    try {
      rc = fn(out) as number;
    } catch {
      return null;
    }
    if (rc !== 0) {
      try {
        this.takeError();
      } catch {
        // 自省失败不污染后续调用。
      }
      return null;
    }

    const raw: unknown = out[0];
    if (typeof raw !== 'string') return null;
    let parsed: unknown;
    try {
      parsed = JSON.parse(raw);
    } catch {
      return null;
    }
    if (typeof parsed !== 'object' || parsed === null) return null;
    const value = parsed as Partial<AbiInfo>;
    if (
      typeof value.abiVersion !== 'number' ||
      !Number.isInteger(value.abiVersion) ||
      typeof value.engineVersion !== 'string' ||
      value.engineVersion === '' ||
      !Array.isArray(value.capabilities) ||
      !value.capabilities.every((item) => typeof item === 'string')
    ) {
      return null;
    }
    return {
      abiVersion: value.abiVersion,
      engineVersion: value.engineVersion,
      capabilities: [...value.capabilities],
    };
  }

  /**
   * 显式编码覆盖能力查询。
   *
   * 能力集可用且含 `encodingOverride` → `supported`；能力集可用但缺失该标识 →
   * `unsupported`；自省不可用（符号缺失、调用失败、负载无法解析）→ `unknown`。
   */
  encodingOverrideCapability(): CapabilityState {
    const info = this.abiInfo();
    if (info === null) return 'unknown';
    return info.capabilities.includes('encodingOverride') ? 'supported' : 'unsupported';
  }

  /**
   * 上下文窗口能力查询。
   *
   * 能力集可用且含 `contextWindow` → `supported`；能力集可用但缺失该标识 →
   * `unsupported`；自省不可用（符号缺失、调用失败、负载无法解析）→ `unknown`。
   */
  contextWindowCapability(): CapabilityState {
    const info = this.abiInfo();
    if (info === null) return 'unknown';
    return info.capabilities.includes('contextWindow') ? 'supported' : 'unsupported';
  }

  /**
   * 结构化导出能力查询（design D2：与显式编码同款三态口径）。
   *
   * 能力集可用且含 `exportFormats` → `supported`；能力集可用但缺失该标识 →
   * `unsupported`；自省不可用（符号缺失、调用失败、负载无法解析）→ `unknown`。
   * 携带非默认导出选项时，仅 `supported` 放行。
   */
  exportFormatsCapability(): CapabilityState {
    const info = this.abiInfo();
    if (info === null) return 'unknown';
    return info.capabilities.includes('exportFormats') ? 'supported' : 'unsupported';
  }

  /** 释放全部残余槽位（会话收尾兜底）。export 作业释放即取消并等待写盘停止；目录扫描作业释放即取消并等待扫描线程结束。 */
  disposeAll(): void {
    for (const [slot, entry] of [...this.slots.entries()]) {
      try {
        if (entry.kind === 'source') {
          this.fn('close')(entry.handle);
          this.fn('freeHandle')(entry.handle);
        } else if (entry.kind === 'query') {
          this.fn('freeQuery')(entry.handle);
        } else if (entry.kind === 'dirScan') {
          this.optionalFns['freeDirScan']?.(entry.handle);
        } else {
          this.fn('exportFree')(entry.handle);
        }
      } catch {
        // 逐槽清理，单个失败不影响其余。
      }
      this.slots.delete(slot);
    }
  }
}
