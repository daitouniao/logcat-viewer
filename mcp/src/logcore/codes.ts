import { ToolErrorCode } from '../contract.js';
import type { ToolErrorCodeValue } from '../contract.js';

/**
 * 引擎错误码数值表（`crates/core/src/error.rs`，码值一经发布不改）。
 * 本表只收绑定层用到的码；宿主侧不再自造第二套数值。
 */
export const EngineCode = {
  OK: 0,
  Busy: 1,
  Stopped: 2,
  Failed: 3,
  Closed: 4,
  InvalidState: 5,
  InvalidArg: 6,
  Internal: 7,
  ProxyLaunchTimeout: 10,
  ProxyDisconnect: 11,
  DirectOpenFailed: 12,
  NotFound: 13,
  UnsupportedFormat: 14,
  IoError: 15,
  ProxyLaunchFailed: 16,
  RegexInvalid: 17,
  SubstrInvalid: 18,
  Panic: 19,
  HandleInvalid: 20,
  DltDecodeFailed: 21,
  EntryNotSelected: 22,
  EntryNotFound: 23,
  EntryUnsupported: 24,
  ProxyNotConnected: 25,
  ProxyProtocolMismatch: 26,
} as const;

/** 引擎码名（排障与消息构造用）。 */
export function engineCodeName(code: number): string {
  for (const [name, value] of Object.entries(EngineCode)) {
    if (value === code) return name;
  }
  return 'UNKNOWN';
}

/** 引擎最后一次失败的 JSON 形状：`{code, params}`。 */
export interface EngineErrorInfo {
  code: number;
  params: Record<string, unknown>;
}

/**
 * 参数类失败的描述形态：字段名 + 引擎给出的约束原因原文（design D2）。
 *
 * 引擎已把失败归因到具体字段，字段名即工具入参名；原因原文由引擎所有
 * （含硬帽数值与比较口径），宿主不自造数值——原因缺失（不同代引擎产物）时
 * 降级为仅字段名。引擎原始错误码在宿主内部另行承载，不进描述。
 *
 * 结构化字段（`field`）随映射结果一并返回：需要按字段分流的位置（如导出
 * 受理守卫）读该字段，不再从描述文本反解。
 */
export function invalidArgumentMessage(field: string, reason?: string): string {
  if (reason === undefined || reason === '') return `Invalid argument: ${field}`;
  return `Invalid argument: ${field} (${reason})`;
}

/** 映射结果：对外错误码 + 描述 + 可选的结构化参数归属字段。 */
export interface MappedEngineError {
  code: ToolErrorCodeValue;
  message: string;
  /** 参数类拒绝的引擎归属字段（工具入参名）；非参数类失败缺省。 */
  field?: string;
}

/**
 * 「宿主与引擎不同代」的失败描述（design D2 / D3）。
 *
 * 三项缺一不可：实际加载的引擎产物路径（调用方据此自行修正）、宿主期望的
 * 页布局版本、该产物实际携带的版本。路径形态属实现选择，故只在此处成形，
 * 不写进规范。
 */
export function layoutVersionMismatchMessage(
  dllPath: string,
  expectedVersion: number,
  actualVersion: number,
): string {
  return (
    `Logcore engine layout version mismatch (engine: ${dllPath}; ` +
    `host expects page layout v${expectedVersion}, ` +
    `engine produced v${actualVersion})`
  );
}

/**
 * osError 渲染（码 15/12 通道共用）：引擎以 `raw_os_error()` 下发原始数字
 * （crates/core/src/error.rs），旧文本兼容字符串形态；两形态之外按未知兜底。
 */
export function renderOsError(value: unknown): string {
  if (typeof value === 'number') return `os error ${value}`;
  if (typeof value === 'string' && value !== '') return value;
  return 'unknown error';
}

/**
 * 引擎错误映射（design D5）：码归一、原文保留。
 *
 * - 文件系统与格式类映射到 spec 冻结的专用码，描述保留引擎给的 path/format。
 * - 句柄类（状态错、已关闭、内部 panic）归 `TOOL_ENGINE_HANDLE_INVALID`：
 *   句柄不可再信任，文档需重新打开。
 * - 其余（未知码、参数类、子串拒绝、代理类）一律归 `TOOL_FAILED`。
 * - 正则拒绝单独一支（design D8）：专用形态给出 pattern 原文、出错位置与
 *   带指示符的诊断原文，不套用通用失败前缀。
 * - 参数类拒绝另有一条口径（design D2/D3）：引擎已把失败归因到具体字段时，
 *   描述指明该字段名，且不外露引擎原始错误码；无字段归属时沿用既有文案。
 * - DLT 解码失败（码 21，params {offset}）与容器 entry 三码（22–24，
 *   `mcp-hygiene-a-batch` D5）为本表补全：21 归 `TOOL_FAILED`（解码失败非
 *   「文件不可读」）；23 语义等同目标不存在，归 `TOOL_FILE_NOT_FOUND`；
 *   22/24 归 `TOOL_FAILED` 并携带 entry/kind 与原因。
 */
export function mapEngineError(info: EngineErrorInfo | null): MappedEngineError {
  if (info === null) {
    return {
      code: ToolErrorCode.Failed,
      message: 'Logcore operation failed (no error detail available)',
    };
  }

  const params = info.params ?? {};
  const path = typeof params.path === 'string' ? params.path : '';
  const codeName = engineCodeName(info.code);

  switch (info.code) {
    case EngineCode.NotFound:
      return {
        code: ToolErrorCode.FileNotFound,
        message: `Log file not found: ${path || '(unknown path)'}`,
      };
    case EngineCode.IoError:
    case EngineCode.DirectOpenFailed: {
      const osError = renderOsError(params.osError);
      return {
        code: ToolErrorCode.FileUnreadable,
        message: `Log file is not readable: ${path || '(unknown path)'} (${osError})`,
      };
    }
    case EngineCode.UnsupportedFormat: {
      const format = typeof params.format === 'string' ? params.format : 'unknown';
      return {
        code: ToolErrorCode.FormatUnsupported,
        message: `Input is not a supported text log (format: ${format})`,
      };
    }
    case EngineCode.ProxyNotConnected: {
      const pipe = typeof params.pipeName === 'string' ? params.pipeName : 'unknown';
      return {
        code: ToolErrorCode.ProxyUnavailable,
        message: `File proxy is not connected (pipe: ${pipe})`,
      };
    }
    case EngineCode.ProxyLaunchFailed: {
      const exe = typeof params.proxyPath === 'string' ? params.proxyPath : 'unknown';
      const osError = typeof params.osError === 'number' ? params.osError : 'unknown';
      return {
        code: ToolErrorCode.ProxyUnavailable,
        message: `File proxy launch failed (executable: ${exe}, os error ${osError})`,
      };
    }
    case EngineCode.ProxyLaunchTimeout:
      return {
        code: ToolErrorCode.ProxyUnavailable,
        message: 'File proxy launch timed out',
      };
    case EngineCode.ProxyDisconnect: {
      const reason = typeof params.reason === 'string' ? `: ${params.reason}` : '';
      return {
        code: ToolErrorCode.ProxyUnavailable,
        message: `File proxy connection interrupted${reason}`,
      };
    }
    case EngineCode.ProxyProtocolMismatch: {
      const pipe = typeof params.pipeName === 'string' ? params.pipeName : 'unknown';
      const reason = typeof params.reason === 'string' ? `; ${params.reason}` : '';
      return {
        code: ToolErrorCode.ProxyUnavailable,
        message: `File proxy protocol mismatch (pipe: ${pipe}${reason})`,
      };
    }
    case EngineCode.InvalidState:
    case EngineCode.Closed:
    case EngineCode.Internal:
    case EngineCode.Panic:
    case EngineCode.HandleInvalid:
      return {
        code: ToolErrorCode.EngineHandleInvalid,
        message: `Logcore handle is no longer usable (engine code ${info.code} ${codeName}); reopen the document`,
      };
    case EngineCode.RegexInvalid: {
      // 正则拒绝的专用形态（design D8）：指出出错 pattern 原文、给出位置
      // （字节偏移 + 行列号）并附上带指示符的诊断原文；不以通用失败前缀掩盖
      // 定位信息。诊断附注键缺失（引擎不同代）时降级为不含位置的形态。
      const reason = typeof params.reason === 'string' ? params.reason : 'syntax';
      const pattern = typeof params.diagnosticPattern === 'string' ? params.diagnosticPattern : '';
      const diagnostic = typeof params.diagnostic === 'string' ? params.diagnostic : '';
      const offset = typeof params.diagnosticOffset === 'number' ? params.diagnosticOffset : null;
      const line = typeof params.diagnosticLine === 'number' ? params.diagnosticLine : null;
      const column = typeof params.diagnosticColumn === 'number' ? params.diagnosticColumn : null;
      const valueIndex = typeof params.index === 'number' ? params.index : null;
      // 归属字段（change rgsearch-exclude-pattern）：仅排除正则的错误携带 `field`
      // （值 `excludePattern`），主正则错误不带该键、首行文案与既往逐字一致。
      const field = typeof params.field === 'string' ? params.field : '';
      const lines: string[] = [];
      if (field !== '') {
        lines.push(`Invalid regex (${field}): ${pattern}`);
      } else {
        lines.push(pattern === '' ? 'Invalid regex' : `Invalid regex: ${pattern}`);
      }
      if (valueIndex !== null) lines.push(`Value index: ${valueIndex}`);
      lines.push(`Reason: ${reason}`);
      if (offset !== null && line !== null && column !== null) {
        lines.push(`Position: byte offset ${offset} (line ${line}, column ${column})`);
      }
      if (diagnostic !== '') lines.push(diagnostic);
      return { code: ToolErrorCode.Failed, message: lines.join('\n') };
    }
    case EngineCode.DltDecodeFailed: {
      const offset = typeof params.offset === 'number' ? params.offset : null;
      return {
        code: ToolErrorCode.Failed,
        message:
          offset === null
            ? 'DLT decode failed'
            : `DLT decode failed at byte offset ${offset}`,
      };
    }
    case EngineCode.EntryNotSelected: {
      const kind = typeof params.kind === 'string' ? params.kind : 'unknown';
      return {
        code: ToolErrorCode.Failed,
        message: `Container open was compressed without an entry selection (container kind: ${kind})`,
      };
    }
    case EngineCode.EntryNotFound: {
      const entry = typeof params.entry === 'string' ? params.entry : '(unknown entry)';
      return {
        code: ToolErrorCode.FileNotFound,
        message: `Container entry not found: ${entry}`,
      };
    }
    case EngineCode.EntryUnsupported: {
      const entry = typeof params.entry === 'string' ? params.entry : '(unknown entry)';
      const reason = typeof params.reason === 'string' ? `: ${params.reason}` : '';
      return {
        code: ToolErrorCode.Failed,
        message: `Container entry is not supported (${entry})${reason}`,
      };
    }
    default: {
      const field = typeof params.field === 'string' ? params.field : '';
      if (field !== '') {
        // 参数类拒绝：字段归属 + 引擎原因原文，不外露引擎原始错误码
        // （design D2；原因缺失时降级为仅字段名）。
        const reason = typeof params.reason === 'string' ? params.reason : '';
        return {
          code: ToolErrorCode.Failed,
          message: invalidArgumentMessage(field, reason),
          field,
        };
      }
      const reason =
        typeof params.reason === 'string' ? `: ${params.reason}` : ` (engine code ${info.code} ${codeName})`;
      return { code: ToolErrorCode.Failed, message: `Logcore operation failed${reason}` };
    }
  }
}
