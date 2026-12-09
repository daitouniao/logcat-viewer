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
 * 参数类失败的描述形态：指明出错的字段名，不外露引擎原始错误码（design D3）。
 *
 * 引擎已把失败归因到具体字段，字段名即工具入参名；对外只给字段指向，
 * 与导出受理守卫既有的拒绝文案口径一致。引擎原始错误码在宿主内部另行承载。
 */
export function invalidArgumentMessage(field: string): string {
  return `Invalid argument: ${field}`;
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
 * 引擎错误映射（design D5）：码归一、原文保留。
 *
 * - 文件系统与格式类映射到 spec 冻结的专用码，描述保留引擎给的 path/format。
 * - 句柄类（状态错、已关闭、内部 panic）归 `TOOL_ENGINE_HANDLE_INVALID`：
 *   句柄不可再信任，文档需重新打开。
 * - 其余（未知码、参数类、正则/子串拒绝、代理类）一律归 `TOOL_FAILED`。
 * - 参数类拒绝另有一条口径（design D2/D3）：引擎已把失败归因到具体字段时，
 *   描述指明该字段名，且不外露引擎原始错误码；无字段归属时沿用既有文案。
 */
export function mapEngineError(info: EngineErrorInfo | null): {
  code: ToolErrorCodeValue;
  message: string;
} {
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
      const osError = typeof params.osError === 'string' ? params.osError : 'unknown error';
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
    default: {
      const field = typeof params.field === 'string' ? params.field : '';
      if (field !== '') {
        // 参数类拒绝：透出字段归属，不外露引擎原始错误码（design D2/D3）。
        return { code: ToolErrorCode.Failed, message: invalidArgumentMessage(field) };
      }
      const reason =
        typeof params.reason === 'string' ? `: ${params.reason}` : ` (engine code ${info.code} ${codeName})`;
      return { code: ToolErrorCode.Failed, message: `Logcore operation failed${reason}` };
    }
  }
}
