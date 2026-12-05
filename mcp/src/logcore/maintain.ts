/**
 * 启动维护的执行与降级（design D4）。
 *
 * 维护是纯后台卫生：引擎未提供维护入口、请求被拒或出现未预期错误时，一律
 * 记诊断后继续，绝不影响本次数据访问。故此处把「执行 + 降级」收敛为独立
 * 的可测单元：调用方只需注入一个执行器。
 */
import { buildMaintainRequest, type MaintainLimits } from './maintain-request.js';
import type { MaintainStats } from './binding.js';

/** 维护执行器：与引擎门面的 `startupMaintain` 同形（便于注入替身）。 */
export interface MaintainRunner {
  /** 执行维护；引擎未提供该能力时返回 null。 */
  startupMaintain(requestJson: string): Promise<MaintainStats | null>;
}

/** 维护结果（供诊断与断言使用）。 */
export type MaintainOutcome =
  | { kind: 'performed'; stats: MaintainStats; elapsedMs: number }
  | { kind: 'skipped'; reason: string; elapsedMs: number }
  | { kind: 'failed'; reason: string; elapsedMs: number };

/** 维护的输入：落位目录与容量上限。 */
export interface MaintainInput {
  cacheDir: string;
  tempDir: string;
  limits?: MaintainLimits;
}

/**
 * 执行一次启动维护。
 *
 * 任何失败都被收敛为结果值而非异常——调用方只记诊断，不阻断数据访问。
 */
export async function runStartupMaintain(
  runner: MaintainRunner,
  input: MaintainInput,
): Promise<MaintainOutcome> {
  const started = Date.now();
  const requestJson = buildMaintainRequest(input.cacheDir, input.tempDir, input.limits ?? {});
  try {
    const stats = await runner.startupMaintain(requestJson);
    if (stats === null) {
      return {
        kind: 'skipped',
        reason: 'engine does not provide the maintenance entry',
        elapsedMs: Date.now() - started,
      };
    }
    return { kind: 'performed', stats, elapsedMs: Date.now() - started };
  } catch (error) {
    const reason = error instanceof Error ? error.message : String(error);
    return { kind: 'failed', reason, elapsedMs: Date.now() - started };
  }
}

/** 维护结果的单行诊断文案（写标准错误）。 */
export function maintainDiagnostic(outcome: MaintainOutcome): string {
  switch (outcome.kind) {
    case 'performed': {
      const s = outcome.stats;
      return (
        `startup maintain ${s.status}: removedCorrupt=${s.removedCorrupt} ` +
        `removedTempWrites=${s.removedTempWrites} removedOrphans=${s.removedOrphans} ` +
        `skippedInUse=${s.skippedInUse} evicted=${s.evicted} kept=${s.kept} ` +
        `freedBytes=${s.freedBytes} elapsedMs=${outcome.elapsedMs}`
      );
    }
    case 'skipped':
      return `startup maintain skipped: ${outcome.reason}`;
    default:
      return `startup maintain failed (${outcome.reason}); continuing`;
  }
}
