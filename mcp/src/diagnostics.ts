/**
 * 诊断输出（design D7）。
 *
 * 标准输出只走协议消息，诊断一律走标准错误（mcp/server-shell 契约）。
 * 统一前缀便于排障时过滤。
 */

/** 写一条诊断到标准错误。 */
export function reportDiagnostic(message: string): void {
  console.error(`[logcat-mcp] ${message}`);
}
