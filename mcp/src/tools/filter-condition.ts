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

/** 有效条件白名单以外的补充说明见文末「容器形状与列名校验」（change `mcp-hygiene-b-batch`）。 */

import { ToolError } from '../tool-error.js';
import { ToolErrorCode } from '../contract.js';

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

/**
 * 过滤条件的容器形状与顶层列名校验（change `mcp-hygiene-b-batch`）。
 *
 * 引擎 `FilterExpr` 带 `deny_unknown_fields`，形状/列名错误只回泛化
 * `invalid argument: filter`；`{"timeRange":"..."}` 与 `{"markedOnly":1}`
 * 更会被判成「不含有效条件」，误报为空条件。因此在触碰引擎之前由宿主
 * 先做两道参数面校验：
 *
 * - 容器形状：对象列必须是对象、数组列必须是数组、`timeRange` 必须是对象、
 *   `markedOnly` 必须是布尔。
 * - 顶层列名：键必须属已知集合；未知键点明键名并列出可用列名。
 *
 * 边界：`values` 元素类型/取值域、嵌套键拼写等仍交引擎，宿主不重复校验。
 */

/** 数值对象列（列序即报错时取首个不合规项的顺序）。 */
const NUMERIC_OBJECT_COLUMNS = ['pids', 'tids', 'sessions', 'messageCounters', 'noars'] as const;

/** 字符串对象列。 */
const STRING_OBJECT_COLUMNS = [
  'tags',
  'ecus',
  'apids',
  'ctids',
  'types',
  'subtypes',
  'msg',
] as const;

/** 全部对象列（数值列在前，保证同一输入得到稳定文案）。 */
const OBJECT_COLUMNS: readonly string[] = [...NUMERIC_OBJECT_COLUMNS, ...STRING_OBJECT_COLUMNS];

/** 数组列。 */
const ARRAY_COLUMNS = ['levels', 'minutes', 'crashKinds'] as const;

/** 已知的过滤条件顶层键（15 个列键 + 两个非列条件）。 */
export const KNOWN_FILTER_KEYS: readonly string[] = [
  ...OBJECT_COLUMNS,
  ...ARRAY_COLUMNS,
  'timeRange',
  'markedOnly',
];

/** 工具描述共用的形状提示（描述与校验同源，防漂移）。 */
export const FILTER_SHAPE_HINT =
  'Filter columns are type-checked before the engine runs: object columns ("pids", "tids", ' +
  '"tags", "sessions", "messageCounters", "noars", "ecus", "apids", "ctids", "types", ' +
  '"subtypes", "msg") take a value-filter object such as {"values":[123]} (or ' +
  '{"values":["example"]} for text columns), array columns ("levels", "minutes", ' +
  '"crashKinds") take a JSON array such as [3], "timeRange" takes an object such as ' +
  '{"from":"12-21 10:00:00"} and "markedOnly" takes a boolean; a bare array, a scalar or ' +
  'an unknown column name is rejected with an explicit shape error naming the column. ' +
  'COLUMNS INTERSECT: conditions on different columns are AND-combined — a row matches ' +
  'only when it satisfies EVERY column condition present, on both logcat and DLT ' +
  'documents, for any combination of logcat columns ("levels", "pids", "tids", ' +
  '"crashKinds", "tags", "msg"), DLT header columns ("ecus", "apids", "ctids", "types", ' +
  '"subtypes", "sessions", "messageCounters", "noars") and the shared conditions ' +
  '("tags", "msg", "timeRange", "markedOnly"). Combined examples: ' +
  '{"levels":[4],"tags":{"values":["ActivityManager"]},"msg":{"values":["ANR"]}} matches ' +
  'logcat rows that are level W AND tagged ActivityManager AND contain ANR in the message ' +
  'body; {"ecus":{"values":["MGUL"]},"apids":{"values":["DAPP"]},"msg":{"values":["fail"]}} ' +
  'matches DLT rows with that ECU AND that APID AND that message text. Rows lacking a ' +
  'value for a column never match a positive condition on it and are kept when that ' +
  'condition is "exclude" — combining a DLT-only column with a logcat document therefore ' +
  'yields an empty result (0 hits), not an error. Reminder: "msg" matches the message ' +
  'body only — a tag name must go into "tags"; for DLT rows the tag column shows the ' +
  'composite "APID/CTID" string, so filter by application name with "apids" instead.';

/** 普通对象判定（数组与 null 都不算）。 */
function isPlainObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** 顶层列名校验：未知键以参数错误拒绝并列出可用列名。 */
export function assertKnownFilterColumns(query: Record<string, unknown>): void {
  const unknown = Object.keys(query).find((key) => !KNOWN_FILTER_KEYS.includes(key));
  if (unknown === undefined) return;
  throw new ToolError(
    ToolErrorCode.Failed,
    `filter "${unknown}" is not a known filter column; valid columns are ${KNOWN_FILTER_KEYS.map(
      (key) => `"${key}"`,
    ).join(', ')} (check the spelling)`,
  );
}

/** 容器形状校验：对象列/数组列/`timeRange`/`markedOnly` 逐项比对。 */
export function assertFilterShape(query: Record<string, unknown>): void {
  for (const key of OBJECT_COLUMNS) {
    if (!(key in query)) continue;
    if (isPlainObject(query[key])) continue;
    const example = STRING_OBJECT_COLUMNS.includes(key as (typeof STRING_OBJECT_COLUMNS)[number])
      ? '{"values":["example"]}'
      : '{"values":[123]}';
    throw new ToolError(
      ToolErrorCode.Failed,
      `filter "${key}" must be an object such as ${example} (the "${key}" column takes a ` +
        'value-filter object, not a bare array or scalar)',
    );
  }
  for (const key of ARRAY_COLUMNS) {
    if (!(key in query)) continue;
    if (Array.isArray(query[key])) continue;
    throw new ToolError(
      ToolErrorCode.Failed,
      `filter "${key}" must be an array such as [3] (the "${key}" column takes a list of ` +
        'numbers, not an object or scalar)',
    );
  }
  if ('timeRange' in query && !isPlainObject(query['timeRange'])) {
    throw new ToolError(
      ToolErrorCode.Failed,
      'filter "timeRange" must be an object such as {"from":"12-21 10:00:00","to":"12-21 23:59:59"} ' +
        '(at least one endpoint non-empty; a bare string or any other shape is not accepted)',
    );
  }
  if ('markedOnly' in query && typeof query['markedOnly'] !== 'boolean') {
    throw new ToolError(
      ToolErrorCode.Failed,
      'filter "markedOnly" must be a boolean (true or false)',
    );
  }
}

/** 入口统一调用：先列名、后形状；两者都在触碰引擎之前。 */
export function validateFilter(query: Record<string, unknown>): void {
  assertKnownFilterColumns(query);
  assertFilterShape(query);
}
