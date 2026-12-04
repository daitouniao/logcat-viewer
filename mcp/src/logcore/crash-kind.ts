/**
 * 崩溃类别对照表（design D3）。
 *
 * 崩溃类别的**定义与判定**归 core，core 是权威定义方：引擎在
 * `crates/core/src/crash.rs` 中以常量给出类别编码
 * （`KIND_JAVA` = 0、`KIND_NATIVE` = 1、`KIND_ANR` = 2、`KIND_TOMBSTONE` = 3），
 * 并随页下发。
 *
 * 本模块只做「引擎数字编码 → 对外命名枚举」的对照，不重新定义类别：
 * 引擎给集合之外的编码时一律呈现为 `unknown`，同时由行记录携带引擎原始编码，
 * 宿主不得自行推断其含义。
 *
 * 与 core 常量的对应关系由 `mcp/test/crash-kinds.test.ts` 直接扫描
 * `crates/core/src/crash.rs` 断言——core 侧改动时该断言即刻失败。
 */

/** 对外崩溃类别的命名枚举取值（对应引擎编码 0 / 1 / 2 / 3）。 */
export const CRASH_KIND_NAMES = ['java', 'native', 'anr', 'tombstone'] as const;

/** 引擎未覆盖的类别在对外表示中的取值。 */
export const CRASH_KIND_UNKNOWN = 'unknown';

/** 引擎数字编码 → 对外命名枚举。 */
const CRASH_KIND_BY_CODE: ReadonlyMap<number, (typeof CRASH_KIND_NAMES)[number]> = new Map<
  number,
  (typeof CRASH_KIND_NAMES)[number]
>([
  [0, 'java'],
  [1, 'native'],
  [2, 'anr'],
  [3, 'tombstone'],
]);

/**
 * 把引擎下发的崩溃类别编码翻译为对外命名枚举。
 *
 * 集合之外的编码返回 `unknown`（不得推断其含义）；调用方负责决定是否携带
 * 该字段——非崩溃行不产出任何崩溃字段。
 */
export function crashKindName(code: number): string {
  return CRASH_KIND_BY_CODE.get(code) ?? CRASH_KIND_UNKNOWN;
}
