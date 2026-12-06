/**
 * 共享有效条件判定（change `mcp-core-alignment` design D1）。
 *
 * `search` / `rows` / `summarize` 共用「是否含有效匹配条件」的判定；`export`
 * 不接入本判定（空条件即全量导出，`mcp/export` 既有口径）。判定与引擎判空
 * 谓词逐键一致，`crates/core/src/filter.rs` 的 `FilterExpr::normalized_is_empty`
 * 为事实源。
 *
 * 有效 = 任一数组列（levels/minutes/crashKinds）元素非空 ∨
 * 任一对象列（pids/tids/tags/sessions/messageCounters/noars/ecus/apids/ctids/
 * types/subtypes/msg）values 非空 ∨ `timeRange` 的 `from` 或 `to` 至少一个
 * 非空字符串 ∨ markedOnly === true。
 *
 * - `timeRange` 只做形状识别（design D2）：端点格式、闭区间、倒序与跨年等
 *   语义校验全部交引擎，宿主原样透传；两端都空或都缺省视为未启用——单独
 *   提交时由宿主判空拒绝（TOOL_FAILED），与引擎对无边界区间的拒绝殊途同归。
 * - 级别列另有一条引擎特判（`mcp-filter-contract-align` design D2/D6）：条件
 *   恰好覆盖全部合法级别（1..=7）时引擎视为该列不生效，故服务端同样判为
 *   该列无效——否则服务端放行而引擎按恒等执行，计数结果等于文档总行数，与
 *   `mcp/log-access`「空条件 SHALL 拒绝、SHALL NOT 退化为全量行数统计」相抵。
 *   特判只限级别列：分钟列与崩溃类别列的全选在引擎侧按有效处理。
 */

/** 级别列的合法取值集合（引擎口径 1..=7）。 */
const VALID_LEVELS = [1, 2, 3, 4, 5, 6, 7];

/**
 * 级别条件是否覆盖了全部合法级别（引擎判为「该列不生效」的特判）。
 *
 * 与引擎逐键一致：引擎只统计落在 1..=7 的取值，越界取值另由引擎校验拒绝。
 */
function levelsCoverAllValid(levels: unknown[]): boolean {
  const present = new Set(levels.filter((value): value is number => typeof value === 'number'));
  return VALID_LEVELS.every((level) => present.has(level));
}

/** `timeRange` 的 `from` / `to` 至少一个非空字符串即视为启用。 */
function timeRangeHasEndpoint(value: unknown): boolean {
  if (value === null || typeof value !== 'object' || Array.isArray(value)) return false;
  const range = value as { from?: unknown; to?: unknown };
  return (
    (typeof range.from === 'string' && range.from !== '') ||
    (typeof range.to === 'string' && range.to !== '')
  );
}

export function hasValidCondition(query: Record<string, unknown>): boolean {
  const entries = Object.entries(query);
  if (entries.length === 0) return false;
  return entries.some(([key, column]) => {
    if (key === 'markedOnly') return column === true;
    if (key === 'timeRange') return timeRangeHasEndpoint(column);
    if (column === null || typeof column !== 'object') return false;
    if (Array.isArray(column)) {
      if (key === 'levels' && levelsCoverAllValid(column)) return false;
      return column.length > 0;
    }
    const values = (column as { values?: unknown }).values;
    return Array.isArray(values) && values.length > 0;
  });
}

/** 空条件判定：不含任何有效匹配条件（有效条件白名单的反向口径）。 */
export function isEmptyCondition(query: Record<string, unknown>): boolean {
  return !hasValidCondition(query);
}
