/**
 * 契约常量与信封构造。
 *
 * 本文件是 MCP 端对外行为契约的实现处：结果信封、错误信封、错误码命名族
 * 与契约版本标识都在此定义。工具层只负责产出业务数据，不自行拼装信封。
 */
import { z } from 'zod';

/**
 * 契约版本标识：语义化版本串；契约发生不向后兼容的变更时递增。
 *
 * 0.2.0：行记录的崩溃类别由裸数字改为命名枚举字符串，并新增数字兼容字段
 * （不向后兼容变更；见 change `mcp-crash-kinds`）。
 * 0.3.0：打开行为接入文件代理分流，新增 `TOOL_PROXY_UNAVAILABLE` 错误码
 * （向后兼容的增量；见 change `next-file-proxy`）。
 * 0.4.0：各工具出参模式由「仅成功形状」放宽为「成功形状或错误信封」的任一
 * 匹配，错误结果的结构化内容自此符合声明模式（向后兼容的增量；见 change
 * `mcp-blackbox-alignment`）。
 * 0.5.0：新增 `close` 工具、rows/context 行级出参模式显式声明截断字段、
 * `info` 增补引擎运行时与缓存目录占用自述（向后兼容的增量；见 change
 * `mcp-hygiene-close-schema-info`）。
 * 0.6.0：rgsearch 出参模式新增 `timedOut`（必填）与命中 `encoding`（可选），
 * 工具面增补允许根 / 缺省排除 / 超时声明（见 change `rgsearch-robustness`）。
 * 0.7.0：DLT 行的 `timestamp` 字段取值形态由 `分:秒.百分秒`（两位小数）改为
 * `分:秒.四位小数`——四位小数与 0.1 毫秒计数的一一对应，无精度损失；
 * 既有客户端若按固定两位小数解析该字段会受影响，属不向后兼容变更
 * （见 change `dlt-timestamp-precision`）。
 * 0.8.0：正则语法拒绝的错误描述改为专用形态（pattern 原文 + 出错位置 + 带
 * 指示符的诊断原文）；引擎侧 `reason` 恒为语义枚举（`syntax` 等），不再承载
 * caret 长文本。既有客户端若按 `reason` 文本解析正则失败详情会受影响，属不
 * 向后兼容变更（见 change `regex-error-diagnostics`）。
 * 0.9.0：会话文档模型由单文档改为多文档——`list` 无路径返回全部驻留文档
 * （新增 `active` 标记）、打开新路径不再释放既有文档、`close` 增可选 `doc`、
 * 失效标识统一返回 `TOOL_DOC_NOT_FOUND`。既有客户端若依赖「打开新路径后旧
 * 标识失效」或「无路径元信息恰为一项」会受影响，属不向后兼容变更（见 change
 * `mcp-multi-doc-session`）。
 * 0.10.0：`marks` 的 `written` 由「本次目标行数」改为「本次实际发生状态变化的
 * 行数」（幂等重放为 0）；过滤条件的容器形状与顶层列名改为宿主侧前置拒绝并
 * 给出列名/期望形状。既有客户端若按 `written > 0` 判断是否写入、或依赖引擎
 * 的泛化形状报错文本会受影响，属不向后兼容变更（见 change
 * `mcp-hygiene-b-batch`）。
 * 0.11.0：新增 `dirscan` 工具（目录时间覆盖查询：整体范围 + 逐文件项 +
 * 容器 entry 展开；超时/取消按部分结果返回并附候选路径）。工具清单增量的
 * 向后兼容变更（见 change `mcp-query-surface-batch`）。
 */
export const CONTRACT_VERSION = '0.11.0';

/** 传输形态标识：本能力下只承载标准输入输出。 */
export const TRANSPORT = 'stdio';

/**
 * 工具层错误码：稳定英文标识，同属 `TOOL_` 前缀命名族。
 *
 * 错误码是调用方可按值分支的对外契约，故取值写死在此，不随实现漂移。
 */
export const ToolErrorCode = {
  /** 调用的工具不存在。 */
  NotFound: 'TOOL_NOT_FOUND',
  /** 工具处理失败：入参非法、处理抛错，或产出不符其声明的结果模式。 */
  Failed: 'TOOL_FAILED',
  /** 打开请求未携带路径。 */
  PathRequired: 'TOOL_PATH_REQUIRED',
  /** 路径指向的文件不存在。 */
  FileNotFound: 'TOOL_FILE_NOT_FOUND',
  /** 文件存在但无法读取。 */
  FileUnreadable: 'TOOL_FILE_UNREADABLE',
  /** 输入不是文本日志（二进制或本服务端不支持的格式）。 */
  FormatUnsupported: 'TOOL_FORMAT_UNSUPPORTED',
  /** 日志引擎缺失或加载失败。 */
  EngineUnavailable: 'TOOL_ENGINE_UNAVAILABLE',
  /** 引擎报告句柄不可恢复错误（poisoned），文档需重新打开。 */
  EngineHandleInvalid: 'TOOL_ENGINE_HANDLE_INVALID',
  /** 打开请求被客户端取消。 */
  Cancelled: 'TOOL_CANCELLED',
  /** 引用的文档标识不存在（或会话内无驻留文档）。 */
  DocNotFound: 'TOOL_DOC_NOT_FOUND',
  /** 搜索路径越界：不在允许根白名单内，或允许根未配置而整体禁用。 */
  PathForbidden: 'TOOL_PATH_FORBIDDEN',
  /** 文件代理不可用（未连接 / 拉起失败 / 超时 / 断线 / 协议不符）。 */
  ProxyUnavailable: 'TOOL_PROXY_UNAVAILABLE',
} as const;

export type ToolErrorCodeValue = (typeof ToolErrorCode)[keyof typeof ToolErrorCode];

/** 错误载荷：错误码与面向调用方的英文描述。 */
export interface ErrorPayload {
  error: {
    code: ToolErrorCodeValue;
    message: string;
  };
}

/**
 * 成功结果信封：文本内容块与结构化内容同源同值。
 *
 * 文本内容块供模型直接消费，结构化内容供客户端程序化处理；两者由同一对象
 * 派生，避免出现「模型看到的」与「程序读到的」不一致。
 */
export function successResult<T extends Record<string, unknown>>(payload: T) {
  return {
    content: [{ type: 'text' as const, text: JSON.stringify(payload) }],
    structuredContent: payload,
  };
}

/**
 * 错误结果信封：错误标记置位，错误码与英文描述同时进两个载体且同源。
 *
 * 工具层失败走这里（而非协议错误通道），以便模型读到失败内容并自行纠正。
 */
export function failureResult(code: ToolErrorCodeValue, message: string) {
  const payload: ErrorPayload = { error: { code, message } };
  return {
    isError: true as const,
    content: [{ type: 'text' as const, text: JSON.stringify(payload) }],
    structuredContent: payload,
  };
}

// ── 错误信封模式（出参模式的失败分支）──

/** 错误码取值集合：与上方 `ToolErrorCode` 的取值一一对应（zod 枚举需元组形态）。 */
export const ToolErrorCodeValues = Object.values(ToolErrorCode) as [
  ToolErrorCodeValue,
  ...ToolErrorCodeValue[],
];

/**
 * 错误信封形状：与 `failureResult` 的结构化内容一一对应。
 *
 * 错误码是调用方可按值分支的对外契约，故模式限定取值集合；描述为英文文本。
 */
export const errorEnvelopeSchema = z.object({
  error: z.object({
    code: z.enum(ToolErrorCodeValues),
    message: z.string(),
  }),
});

/**
 * 工具出参模式的统一组合：成功形状 ∪ 错误信封的任一匹配。
 *
 * 全部工具共用此组合（单点派生，不逐工具复制）：失败返回体自此符合声明
 * 模式，校验型客户端不再把工具失败误报为协议层错误。成功路径的校验语义
 * 不变——成功输出仍按传入的成功形状逐字段校验。
 */
export function withErrorEnvelope(success: z.ZodType) {
  return z.union([success, errorEnvelopeSchema]);
}
