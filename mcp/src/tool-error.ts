import { type ToolErrorCodeValue } from './contract.js';

/**
 * 带错误码的工具失败。
 *
 * 壳层对数据工具有一条约定：抛出本类型时，错误码与描述原样进错误结果信封，
 * 不再归一为泛 `TOOL_FAILED`。其余异常仍走壳层既有的泛失败路径。
 */
export class ToolError extends Error {
  readonly code: ToolErrorCodeValue;

  constructor(code: ToolErrorCodeValue, message: string) {
    super(message);
    this.name = 'ToolError';
    this.code = code;
  }
}
