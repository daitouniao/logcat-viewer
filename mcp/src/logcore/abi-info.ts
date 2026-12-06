/**
 * 引擎 ABI 自省诊断（design D3）。
 *
 * 自省是可选能力：符号缺失、调用失败或负载畸形时只按旧构建降级记录，
 * 不改变引擎加载与既有工具行为。格式化与写入分离，便于注入 fake binding 测试。
 */
import { reportDiagnostic } from '../diagnostics.js';

import type { AbiInfo } from './binding.js';
import type { DllSource } from './discovery.js';

/** 诊断所需的最小绑定面：dll 位置 + 可选自省结果。 */
export interface AbiInfoSource {
  readonly dllPath: string;
  readonly dllSource: DllSource | null;
  abiInfo(): AbiInfo | null;
}

/** 生成一条 ABI 自省诊断（可用时含版本与能力，不可用时按旧构建降级）。 */
export function abiInfoDiagnostic(source: AbiInfoSource, info: AbiInfo | null): string {
  const location = `dll=${source.dllPath} source=${source.dllSource ?? 'unknown'}`;
  if (info === null) {
    return `engine abi introspection unavailable: ${location}; treating as legacy build, capabilities unknown`;
  }
  return (
    `engine abi introspection: ${location} abiVersion=${info.abiVersion} ` +
    `engineVersion=${info.engineVersion} capabilities=${info.capabilities.join(',')}`
  );
}

/** 读取并记录 ABI 自省诊断；写入函数可注入，默认写标准错误。 */
export function reportAbiInfo(
  source: AbiInfoSource,
  report: (message: string) => void = reportDiagnostic,
): void {
  report(abiInfoDiagnostic(source, source.abiInfo()));
}
