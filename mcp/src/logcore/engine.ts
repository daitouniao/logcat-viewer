/**
 * 引擎门面（主线程侧）。
 *
 * 惰性拉起专用 worker（design D1：壳层启动不触碰引擎，首次数据访问才加载），
 * 把主线程调用翻译成消息往返。worker 内操作天然串行——这同时实现了 D8 的
 * 保守回退形态：FFI 层无并发，引擎错误 TLS 与句柄槽位表都是单线程事实。
 */
import { Worker } from 'node:worker_threads';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

import { ToolError } from '../tool-error.js';
import { ToolErrorCode } from '../contract.js';
import { resolveDllPath } from './discovery.js';
import type { MaintainStats } from './binding.js';

/** 引擎运行时自述（info 工具 engine 字段的载荷；design D3）。 */
export interface EngineRuntimeInfo {
  /** 引擎库路径解析成功（不含 abi 自省可用性；abi 字段可另行缺省）。 */
  available: boolean;
  /** ABI 版本；未加载或自省不可用时为 null。 */
  abiVersion: number | null;
  /** 引擎版本；未加载或自省不可用时为 null。 */
  engineVersion: string | null;
  /** 引擎库路径解析结果；解析失败为 null。 */
  dllPath: string | null;
  /** 引擎库当前是否已加载（info 调用自身 MUST NOT 触发加载）。 */
  loaded: boolean;
}

interface PendingRequest {
  resolve(value: unknown): void;
  reject(error: ToolError): void;
  /** 该请求所属 worker（意外退出时只拒绝属于该 worker 的未决请求）。 */
  worker: Worker;
}

export interface EngineFailure {
  kind: 'unavailable' | 'engine' | 'internal';
  code?: string;
  message: string;
  /** 参数类拒绝的引擎归属字段（结构化，随失败跨 worker 边界）。 */
  field?: string;
  engineCode?: number;
}

/** 把 worker 失败翻译成带码的 ToolError（引擎映射已在 worker 内完成）。 */
function toToolError(failure: EngineFailure): ToolError {
  switch (failure.kind) {
    case 'unavailable':
      return new ToolError(ToolErrorCode.EngineUnavailable, failure.message);
    case 'engine':
      return new ToolError(
        (failure.code ?? ToolErrorCode.Failed) as ToolError['code'],
        failure.message,
        failure.field,
      );
    default:
      return new ToolError(ToolErrorCode.Failed, `Engine worker failure: ${failure.message}`);
  }
}

/** dll 全局收尾是进程级一次性的：多个引擎实例共享同一 dll，只能收一次。 */
let globalShutdownIssued = false;

export class LogcoreEngine {
  private worker: Worker | null = null;
  private nextRequestId = 1;
  private readonly pending = new Map<number, PendingRequest>();
  /** worker 就绪状态；unavailable 时后续调用直接失败，不重复拉起。 */
  private availability: 'idle' | 'starting' | 'available' | 'unavailable' = 'idle';
  /**
   * 搜索专用 worker（change rgsearch-robustness design D7）：rawSearch 在独立
   * worker 线程同步执行 FFI，长搜索不再阻塞引擎 worker 上的文档解析与查询
   * （spec「搜索不阻塞服务端消息处理」）。引擎错误 TLS 按线程隔离，搜索线程内
   * 调用与错误读取自洽；两 worker 各自串行队列，搜索天然串行化（超时以
   * 引擎 timeoutMs 入参自停，无需跨调用取消标志）。
   */
  private searchWorker: Worker | null = null;
  private searchAvailability: 'idle' | 'starting' | 'available' | 'unavailable' = 'idle';

  /** 首次访问时拉起 worker 并加载 dll；不可用抛 `TOOL_ENGINE_UNAVAILABLE`。 */
  private async ensureWorker(): Promise<void> {
    if (this.availability === 'available') return;
    if (this.availability === 'unavailable') {
      throw new ToolError(
        ToolErrorCode.EngineUnavailable,
        'Logcore engine is not available in this environment',
      );
    }

    if (this.availability === 'idle') {
      this.worker = this.launchWorker();
      this.availability = 'starting';
    }

    await this.rawCall(this.worker, 'load', {});
    this.availability = 'available';
  }

  /** 搜索 worker 惰性拉起：仅承接 rawSearch 操作（design D7）。 */
  private async ensureSearchWorker(): Promise<void> {
    if (this.searchAvailability === 'available') return;
    if (this.searchAvailability === 'unavailable') {
      throw new ToolError(
        ToolErrorCode.EngineUnavailable,
        'Logcore engine is not available in this environment',
      );
    }
    if (this.searchWorker === null) {
      this.searchWorker = this.launchWorker();
      this.searchAvailability = 'starting';
    }
    await this.rawCall(this.searchWorker, 'load', {});
    this.searchAvailability = 'available';
  }

  /** 创建引擎 worker（主 worker 与搜索 worker 共用同一脚本与消息协议）。 */
  private launchWorker(): Worker {
    const workerScript = join(
      dirname(fileURLToPath(import.meta.url)),
      'engine-worker.js',
    );
    const worker = new Worker(workerScript);
    // 不阻止进程自然退出：会话收尾经 dispose 显式终止。
    worker.unref();
    worker.on('exit', () => {
      // worker 意外退出：属于该 worker 的未决请求以引擎不可用收场。
      for (const [id, pending] of [...this.pending.entries()]) {
        if (pending.worker === worker) {
          pending.reject(
            new ToolError(ToolErrorCode.EngineUnavailable, 'Logcore engine worker exited unexpectedly'),
          );
          this.pending.delete(id);
        }
      }
      if (this.worker === worker) {
        this.worker = null;
        this.availability = 'unavailable';
      }
      if (this.searchWorker === worker) {
        this.searchWorker = null;
        this.searchAvailability = 'unavailable';
      }
    });
    // 请求/响应直接走 worker 自身的 parentPort 通道：worker 侧监听
    // parentPort（见 engine-worker.ts），无需额外 MessageChannel。
    worker.on('message', (message: { id: number; ok: boolean; value?: unknown; error?: EngineFailure }) => {
      const pending = this.pending.get(message.id);
      if (pending === undefined) return;
      this.pending.delete(message.id);
      if (message.ok) {
        pending.resolve(message.value);
      } else {
        pending.reject(toToolError(message.error ?? { kind: 'internal', message: 'Unknown engine failure' }));
      }
    });
    return worker;
  }

  private rawCall(worker: Worker | null, op: string, args: Record<string, unknown>): Promise<unknown> {
    const id = this.nextRequestId++;
    if (worker === null) {
      return Promise.reject(new ToolError(ToolErrorCode.Failed, 'Engine worker is not running'));
    }
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject, worker });
      worker.postMessage({ id, op, args });
    });
  }

  /** 执行引擎操作；失败已是带码 ToolError（映射在 worker 内完成）。 */
  async call<T>(op: string, args: Record<string, unknown> = {}): Promise<T> {
    await this.ensureWorker();
    return (await this.rawCall(this.worker, op, args)) as T;
  }

  /** mark_count：文档打开时从侧车恢复的标记行数（Loaded 后可用）。 */
  markCount(slot: number): Promise<number> {
    return this.call<number>('markCount', { slot });
  }

  /** mark_bits：区间逐行标记状态（0 基起点，返回实际写出行数的字节数组）。 */
  markBits(slot: number, start: number, count: number): Promise<Uint8Array> {
    return this.call<Uint8Array>('markBits', { slot, start, count });
  }

  /** mark：标记一行（引擎 0 基行号；行号换算由 manager 层收口）。 */
  mark(slot: number, row: number): Promise<void> {
    return this.call<void>('mark', { slot, row });
  }

  /** unmark：取消一行标记（引擎 0 基行号）。 */
  unmark(slot: number, row: number): Promise<void> {
    return this.call<void>('unmark', { slot, row });
  }

  /** clear_marks：清空全部标记。 */
  clearMarks(slot: number): Promise<void> {
    return this.call<void>('clearMarks', { slot });
  }

  /** next_mark：大于锚点的最小标记行（引擎 0 基），无结果为 null。 */
  nextMark(slot: number, anchor: number): Promise<number | null> {
    return this.call<number | null>('nextMark', { slot, anchor });
  }

  /** prev_mark：小于锚点的最大标记行（引擎 0 基），无结果为 null。 */
  prevMark(slot: number, anchor: number): Promise<number | null> {
    return this.call<number | null>('prevMark', { slot, anchor });
  }

  /** query_resolve：结果集中距锚点（引擎 0 基）最近的结果行，空集为 null。 */
  queryResolve(querySlot: number, docRow: number): Promise<number | null> {
    return this.call<number | null>('queryResolve', { querySlot, docRow });
  }

  /** query_page_backward：排他终点行号反向取页，页内升序。 */
  queryPageBackward(
    querySlot: number,
    end: number,
    count: number,
  ): Promise<Array<Record<string, unknown>>> {
    return this.call('queryPageBackward', { querySlot, end, count });
  }

  /**
   * query_export：查询结果集上受理导出作业，返回作业槽位（design D2）。
   * 受理守卫拒绝（路径/覆盖/源文件目标）已在 worker 内映射为带码 ToolError。
   */
  queryExport(querySlot: number, path: string, overwrite: boolean): Promise<number> {
    return this.call<number>('queryExport', { querySlot, path, overwrite });
  }

  /** export_poll_events：取走待处理导出事件数组（空数组表示暂无新事件）。 */
  exportPollEvents(jobSlot: number): Promise<Array<Record<string, unknown>>> {
    return this.call('exportPollEvents', { jobSlot });
  }

  /** export_cancel：置位即返回，终态事件由工作线程上报；对终态作业幂等。 */
  exportCancel(jobSlot: number): Promise<void> {
    return this.call<void>('exportCancel', { jobSlot });
  }

  /** export_free：作业槽位收回；释放即取消并等待写盘停止；幂等。 */
  exportFree(jobSlot: number): Promise<void> {
    return this.call<void>('exportFree', { jobSlot });
  }

  // ── 目录时间覆盖扫描（可选能力，mcp-query-surface-batch） ──

  /** 四个目录扫描符号是否齐备；能力查询不触发引擎加载。 */
  async dirScanSupported(): Promise<boolean> {
    if (this.availability === 'unavailable') return false;
    try {
      await this.ensureWorker();
    } catch {
      return false;
    }
    return (await this.rawCall(this.worker, 'dirScanSupported', {})) as boolean;
  }

  /** begin_dir_scan：发起目录扫描，返回作业槽位（能力守卫由工具入口先行）。 */
  beginDirScan(root: string): Promise<number> {
    return this.call<number>('beginDirScan', { root });
  }

  /** poll_dir_scan：取走待处理事件数组（空数组表示暂无新事件）。 */
  pollDirScan(jobSlot: number): Promise<Array<Record<string, unknown>>> {
    return this.call('pollDirScan', { jobSlot });
  }

  /** cancel_dir_scan：异步置位，终态事件由扫描线程上报。 */
  cancelDirScan(jobSlot: number): Promise<void> {
    return this.call<void>('cancelDirScan', { jobSlot });
  }

  /** free_dir_scan：作业槽位收回；释放即取消并等待扫描线程结束；幂等。 */
  freeDirScan(jobSlot: number): Promise<void> {
    return this.call<void>('freeDirScan', { jobSlot });
  }

  /**
   * query_export_with_options：结构化导出受理（logcore/export 新入口，design D1）。
   *
   * 请求 JSON 原样透传引擎；仅经 `exportFormatsCapability` 守卫放行后可达。
   */
  queryExportWithOptions(querySlot: number, requestJson: string): Promise<number> {
    return this.call<number>('queryExportWithOptions', { querySlot, requestJson });
  }

  /**
   * query_aggregate：查询结果集上的分布聚合（logcore/aggregation）。
   *
   * 引擎原语为一次性同步调用：只在调用发起前可取消，调用中不打断。
   */
  queryAggregate(querySlot: number, requestJson: string): Promise<unknown> {
    return this.call('queryAggregate', { querySlot, requestJson });
  }

  /**
   * query_crashes：查询结果集内的崩溃事件清单（logcore/aggregation）。
   */
  queryCrashes(querySlot: number, requestJson: string): Promise<unknown> {
    return this.call('queryCrashes', { querySlot, requestJson });
  }

  /**
   * raw_search：通用行级搜索（logcore/raw-search，不绑文档句柄）。
   *
   * 请求 JSON 原样透传引擎；路径错误 / 取值域硬帽 / 正则错误由引擎权威判定
   * 并经既有映射上抛。执行走搜索专用 worker（design D7）：与引擎 worker 的
   * 文档解析/查询互不阻塞，搜索间串行；超时由请求内 timeoutMs 驱动引擎自停。
   */
  async rawSearch(requestJson: string): Promise<unknown> {
    await this.ensureSearchWorker();
    return (await this.rawCall(this.searchWorker, 'rawSearch', { requestJson })) as unknown;
  }

  /**
   * 启动维护（可选能力，design D3）。
   *
   * 引擎未提供维护原语时返回 null（调用方按「跳过」处理）；调用失败抛带码
   * ToolError（映射在 worker 内完成）。
   */
  startupMaintain(requestJson: string): Promise<MaintainStats | null> {
    return this.call<MaintainStats | null>('startupMaintain', { requestJson });
  }

  /** 引擎是否可用（只探测一次，结果缓存）。 */
  /**
   * 引擎运行时自述（info 工具用）：不触发引擎加载（spec：info 自述不得加载
   * 引擎）。dll 路径走发现链纯解析；abi 自省仅在引擎已加载时可取（worker 侧
   * abiInfo 操作对未加载引擎抛不可用，不拉起加载）。
   */
  async runtimeInfo(): Promise<EngineRuntimeInfo> {
    const resolution = resolveDllPath();
    const loaded = this.availability === 'available';
    if (resolution.path === null) {
      return { available: false, abiVersion: null, engineVersion: null, dllPath: null, loaded: false };
    }
    let abi: { abiVersion: number; engineVersion: string } | null = null;
    if (loaded) {
      try {
        const raw = (await this.rawCall(this.worker, 'abiInfo', {})) as
          | { abiVersion: number; engineVersion: string }
          | null;
        abi = raw;
      } catch {
        // 自省失败不改变自述可用性：abi 字段保持 null（旧构建无该导出）。
      }
    }
    return {
      available: true,
      abiVersion: abi?.abiVersion ?? null,
      engineVersion: abi?.engineVersion ?? null,
      dllPath: resolution.path,
      loaded,
    };
  }

  async isAvailable(): Promise<boolean> {
    try {
      await this.ensureWorker();
      return true;
    } catch {
      return false;
    }
  }

  /** 会话收尾：释放全部槽位、引擎全局收尾，再终止 worker。 */
  async dispose(): Promise<void> {
    if (this.worker !== null) {
      try {
        await this.rawCall(this.worker, 'disposeAll', {});
      } catch {
        // 收尾尽力而为。
      }
      try {
        // dll 全局收尾：终结引擎自有的后台线程，避免 worker 终止后
        // 进程退出阶段在 dll 拆卸路径上段错误（实测 5M 行取消场景复现）。
        // 收尾对整个 dll 全局生效且不可重入，进程内只发一次。
        if (!globalShutdownIssued) {
          await this.rawCall(this.worker, 'shutdown', {});
          globalShutdownIssued = true;
        }
      } catch {
        // 同上。
      }
    }
    this.worker?.terminate();
    this.worker = null;
    this.availability = 'unavailable';
    this.searchWorker?.terminate();
    this.searchWorker = null;
    this.searchAvailability = 'unavailable';
  }
}
