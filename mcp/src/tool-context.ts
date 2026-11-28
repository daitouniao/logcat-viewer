/** 工具执行上下文：壳层在调用工具时注入。 */
export interface ToolContext {
  /** 客户端取消信号：打开/重建等长操作据此中止。 */
  signal: AbortSignal;
  /**
   * 进度上报回调。仅在客户端请求携带进度令牌时由壳层提供
   * （协议要求：未带令牌不得发送进度通知）。
   */
  progress?(stage: string, value: number, total: number | null): void;
}
