import { type ToolErrorCodeValue } from './contract.js';

/**
 * 带错误码的工具失败。
 *
 * 壳层对数据工具有一条约定：抛出本类型时，错误码与描述原样进错误结果信封，
 * 不再归一为泛 `TOOL_FAILED`。其余异常仍走壳层既有的泛失败路径。
 *
 * `field` 承载参数类拒绝的引擎归属字段（内部结构化信息，不进对外描述）：
 * 需要按字段分流的位置读该属性，不得从描述文本反解（文案可自由演进）。
 */
export class ToolError extends Error {
  readonly code: ToolErrorCodeValue;
  readonly field?: string;

  constructor(code: ToolErrorCodeValue, message: string, field?: string) {
    super(message);
    this.name = 'ToolError';
    this.code = code;
    if (field !== undefined) this.field = field;
  }
}
