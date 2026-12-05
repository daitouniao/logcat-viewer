/**
 * 启动维护请求的组装（design D2 / D4）。
 *
 * 请求体形状与 core 侧维护原语一致：`{cacheDir, tempDir, entryLimitBytes?,
 * dirLimitBytes?}`。上限缺省时不写入该键——由 core 采用其自身默认值。
 */

/** 缓存容量上限（缺省表示不覆盖，由 core 取默认值）。 */
export interface MaintainLimits {
  entryLimitBytes?: number;
  dirLimitBytes?: number;
}

/** 组装维护请求 JSON：上限缺省时不写入该键。 */
export function buildMaintainRequest(
  cacheDir: string,
  tempDir: string,
  limits: MaintainLimits = {},
): string {
  const request: Record<string, unknown> = { cacheDir, tempDir };
  if (limits.entryLimitBytes !== undefined) {
    request['entryLimitBytes'] = limits.entryLimitBytes;
  }
  if (limits.dirLimitBytes !== undefined) {
    request['dirLimitBytes'] = limits.dirLimitBytes;
  }
  return JSON.stringify(request);
}
