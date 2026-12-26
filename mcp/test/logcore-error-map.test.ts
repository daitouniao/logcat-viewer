/**
 * 错误码映射表测试（`binding error map` 系列，design D5 / spec 错误通道）。
 *
 * 纯契约层用例（无 dll 必跑）：每个 spec 冻结码的触发路径、fallback
 * 与「码归一、原文保留」在这里钉死。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { ToolErrorCode } from '../src/contract.js';
import {
  EngineCode,
  engineCodeName,
  layoutVersionMismatchMessage,
  mapEngineError,
} from '../src/logcore/codes.js';
import { openEngineErrorMessage } from '../src/docs/manager.js';

describe('binding error map', () => {
  it('文件缺失映射 TOOL_FILE_NOT_FOUND，描述回显路径', () => {
    const mapped = mapEngineError({ code: EngineCode.NotFound, params: { path: 'C:\\logs\\a.log' } });
    assert.equal(mapped.code, ToolErrorCode.FileNotFound);
    assert.match(mapped.message, /C:\\logs\\a\.log/);
  });

  it('IO 错误映射 TOOL_FILE_UNREADABLE，保留 osError', () => {
    const mapped = mapEngineError({
      code: EngineCode.IoError,
      params: { path: 'C:\\logs\\a.log', osError: 'Access is denied. (os error 5)' },
    });
    assert.equal(mapped.code, ToolErrorCode.FileUnreadable);
    assert.match(mapped.message, /Access is denied/);
    assert.match(mapped.message, /C:\\logs\\a\.log/);
  });

  it('直开失败与 IO 错误同归 TOOL_FILE_UNREADABLE', () => {
    const mapped = mapEngineError({
      code: EngineCode.DirectOpenFailed,
      params: { path: 'C:\\logs\\a.log', osError: 'os error 2' },
    });
    assert.equal(mapped.code, ToolErrorCode.FileUnreadable);
  });

  it('osError 为引擎原始数字时按 os error N 渲染（mcp-hygiene-a-batch D5）', () => {
    const mapped = mapEngineError({
      code: EngineCode.IoError,
      params: { path: 'C:\\logs\\a.log', osError: 32 },
    });
    assert.equal(mapped.code, ToolErrorCode.FileUnreadable);
    assert.match(mapped.message, /os error 32/);
    assert.doesNotMatch(mapped.message, /unknown error/);
  });

  it('DLT 解码失败（码 21）归 TOOL_FAILED 并携带字节偏移', () => {
    const mapped = mapEngineError({ code: EngineCode.DltDecodeFailed, params: { offset: 4096 } });
    assert.equal(mapped.code, ToolErrorCode.Failed);
    assert.match(mapped.message, /DLT decode failed at byte offset 4096/);
  });

  it('容器 entry 三码（22-24）按语义分流', () => {
    const notSelected = mapEngineError({ code: EngineCode.EntryNotSelected, params: { kind: 'zip' } });
    assert.equal(notSelected.code, ToolErrorCode.Failed);
    assert.match(notSelected.message, /zip/);
    const notFound = mapEngineError({ code: EngineCode.EntryNotFound, params: { entry: 'logs/a.log' } });
    assert.equal(notFound.code, ToolErrorCode.FileNotFound);
    assert.match(notFound.message, /logs\/a\.log/);
    const unsupported = mapEngineError({
      code: EngineCode.EntryUnsupported,
      params: { entry: 'logs/a.log', reason: 'encrypted' },
    });
    assert.equal(unsupported.code, ToolErrorCode.Failed);
    assert.match(unsupported.message, /encrypted/);
  });

  it('格式不支持映射 TOOL_FORMAT_UNSUPPORTED，保留 format', () => {
    const mapped = mapEngineError({ code: EngineCode.UnsupportedFormat, params: { format: 'binary' } });
    assert.equal(mapped.code, ToolErrorCode.FormatUnsupported);
    assert.match(mapped.message, /binary/);
  });

  it('句柄类（状态错、已关闭、内部 panic）归 TOOL_ENGINE_HANDLE_INVALID', () => {
    for (const code of [EngineCode.InvalidState, EngineCode.Closed, EngineCode.Internal]) {
      const mapped = mapEngineError({ code, params: {} });
      assert.equal(mapped.code, ToolErrorCode.EngineHandleInvalid, `engine code ${code}`);
    }
  });

  it('后台 panic 与作废码归 TOOL_ENGINE_HANDLE_INVALID', () => {
    for (const code of [EngineCode.Panic, EngineCode.HandleInvalid]) {
      const mapped = mapEngineError({ code, params: {} });
      assert.equal(mapped.code, ToolErrorCode.EngineHandleInvalid, `engine code ${code}`);
      assert.match(mapped.message, new RegExp(`engine code ${code}`));
    }
    assert.equal(EngineCode.Panic, 19);
    assert.equal(EngineCode.HandleInvalid, 20);
    assert.equal(engineCodeName(19), 'Panic');
    assert.equal(engineCodeName(20), 'HandleInvalid');
  });

  it('参数类与过滤拒绝归 TOOL_FAILED 并保留 reason', () => {
    for (const code of [EngineCode.InvalidArg, EngineCode.Busy, EngineCode.Failed, EngineCode.Stopped]) {
      const mapped = mapEngineError({ code, params: {} });
      assert.equal(mapped.code, ToolErrorCode.Failed, `engine code ${code}`);
    }
    const regex = mapEngineError({ code: EngineCode.RegexInvalid, params: { reason: 'bad pattern' } });
    assert.equal(regex.code, ToolErrorCode.Failed);
    assert.match(regex.message, /bad pattern/);
    const substr = mapEngineError({ code: EngineCode.SubstrInvalid, params: { reason: 'empty value' } });
    assert.equal(substr.code, ToolErrorCode.Failed);
    assert.match(substr.message, /empty value/);
  });

  it('未知码走 fallback 归 TOOL_FAILED', () => {
    const mapped = mapEngineError({ code: 999, params: {} });
    assert.equal(mapped.code, ToolErrorCode.Failed);
    assert.match(mapped.message, /UNKNOWN/);
  });

  it('不同代的失败描述含产物路径与双方版本号（design D3）', () => {
    const message = layoutVersionMismatchMessage(
      'D:\\repo\\logcore\\target\\release\\logcore.dll',
      2,
      1,
    );
    assert.match(message, /D:\\repo\\logcore\\target\\release\\logcore\.dll/);
    assert.match(message, /v2/);
    assert.match(message, /v1/);
  });

  it('不同代的失败码为 TOOL_ENGINE_HANDLE_INVALID', () => {
    // 与既有「引擎句柄不可再信任」同码：不同代即引擎侧不可恢复地不符预期，
    // 调用方按该码走「重新加载引擎」的处理路径。
    assert.equal(ToolErrorCode.EngineHandleInvalid, 'TOOL_ENGINE_HANDLE_INVALID');
  });

  it('无错误详情（take_last_error 为空）归 TOOL_FAILED', () => {
    const mapped = mapEngineError(null);
    assert.equal(mapped.code, ToolErrorCode.Failed);
  });

  it('代理五类失败归 TOOL_PROXY_UNAVAILABLE 且原因可辨', () => {
    const notConnected = mapEngineError({ code: 25, params: { pipeName: 'pipe-a' } });
    assert.equal(notConnected.code, ToolErrorCode.ProxyUnavailable);
    assert.match(notConnected.message, /not connected/);
    assert.match(notConnected.message, /pipe-a/);

    const launchFailed = mapEngineError({ code: 16, params: { proxyPath: 'C:\\proxy.exe', osError: 2 } });
    assert.equal(launchFailed.code, ToolErrorCode.ProxyUnavailable);
    assert.match(launchFailed.message, /launch failed/);
    assert.match(launchFailed.message, /C:\\proxy\.exe/);

    const timeout = mapEngineError({ code: 10, params: {} });
    assert.equal(timeout.code, ToolErrorCode.ProxyUnavailable);
    assert.match(timeout.message, /timed out/);

    const disconnected = mapEngineError({ code: 11, params: { reason: '代理连接中断' } });
    assert.equal(disconnected.code, ToolErrorCode.ProxyUnavailable);
    assert.match(disconnected.message, /connection interrupted/);

    const mismatch = mapEngineError({ code: 26, params: { pipeName: 'pipe-b', reason: '代理协议版本不匹配' } });
    assert.equal(mismatch.code, ToolErrorCode.ProxyUnavailable);
    assert.match(mismatch.message, /protocol mismatch/);
    assert.match(mismatch.message, /pipe-b/);
  });

  it('参数类拒绝带字段归属时，描述指明该字段且不外露引擎原始错误码', () => {
    const mapped = mapEngineError({ code: EngineCode.InvalidArg, params: { field: 'row' } });
    assert.equal(mapped.code, ToolErrorCode.Failed);
    assert.match(mapped.message, /row/, '描述须指明出错的字段名');
    assert.doesNotMatch(mapped.message, /InvalidArg/i, '不得泄漏引擎原始错误码');
    assert.doesNotMatch(mapped.message, /engine code/i, '不得泄漏引擎原始错误码');
  });

  it('参数类拒绝带原因时，描述含字段名与引擎原因原文（含约束数值）', () => {
    const mapped = mapEngineError({
      code: EngineCode.InvalidArg,
      params: { field: 'before', reason: 'must not exceed 10' },
    });
    assert.equal(mapped.code, ToolErrorCode.Failed);
    assert.equal(mapped.message, 'Invalid argument: before (must not exceed 10)');
    assert.equal(mapped.field, 'before', '结构化字段须随映射结果返回');
    assert.doesNotMatch(mapped.message, /InvalidArg|engine code/i);
  });

  it('参数类拒绝缺原因（不同代引擎）时降级为仅字段名，不编造数值', () => {
    const mapped = mapEngineError({ code: EngineCode.InvalidArg, params: { field: 'after' } });
    assert.equal(mapped.code, ToolErrorCode.Failed);
    assert.equal(mapped.message, 'Invalid argument: after');
    assert.equal(mapped.field, 'after');
    assert.doesNotMatch(mapped.message, /\d/, '不得自行编造约束数值');
  });

  it('参数类拒绝原因键为空串时同样降级为仅字段名', () => {
    const mapped = mapEngineError({
      code: EngineCode.InvalidArg,
      params: { field: 'mode', reason: '' },
    });
    assert.equal(mapped.message, 'Invalid argument: mode');
  });

  it('非参数类失败不携带结构化字段', () => {
    const mapped = mapEngineError({ code: EngineCode.NotFound, params: { path: 'C:\\logs\\a.log' } });
    assert.equal(mapped.field, undefined);
  });

  it('无字段归属的失败沿用既有兜底文案', () => {
    const mapped = mapEngineError({ code: EngineCode.InvalidArg, params: {} });
    assert.equal(mapped.code, ToolErrorCode.Failed);
    assert.equal(mapped.message, 'Logcore operation failed (engine code 6 InvalidArg)');
  });

  it('正则语法拒绝走专用形态：pattern 原文 + 位置 + 诊断原文，且不套通用前缀', () => {
    const mapped = mapEngineError({
      code: EngineCode.RegexInvalid,
      params: {
        reason: 'syntax',
        diagnosticPattern: '(abc',
        diagnosticOffset: 0,
        diagnosticLine: 1,
        diagnosticColumn: 1,
        diagnostic: 'regex parse error:\n    (abc\n    ^\nerror: unclosed group',
      },
    });
    assert.equal(mapped.code, ToolErrorCode.Failed);
    assert.match(mapped.message, /Invalid regex: \(abc/, '须指出出错 pattern 原文');
    assert.match(mapped.message, /byte offset 0/, '须给出字节偏移');
    assert.match(mapped.message, /line 1, column 1/, '须给出行列号');
    assert.match(mapped.message, /\^/, '须含带指示符的诊断原文');
    assert.doesNotMatch(mapped.message, /Logcore operation failed/, '不得套通用失败前缀');
  });

  it('过滤路径的多条正则拒绝形态带出错取值索引', () => {
    const mapped = mapEngineError({
      code: EngineCode.RegexInvalid,
      params: {
        reason: 'syntax',
        index: 2,
        diagnosticPattern: 'a(b',
        diagnosticOffset: 1,
        diagnosticLine: 1,
        diagnosticColumn: 2,
        diagnostic: 'regex parse error:\n    a(b\n     ^\nerror: unclosed group',
      },
    });
    assert.equal(mapped.code, ToolErrorCode.Failed);
    assert.match(mapped.message, /Value index: 2/);
    assert.match(mapped.message, /Invalid regex: a\(b/);
  });

  it('诊断附注键缺失（引擎不同代）时降级为不含位置的形态，且仍为 TOOL_FAILED', () => {
    const mapped = mapEngineError({ code: EngineCode.RegexInvalid, params: { reason: 'syntax' } });
    assert.equal(mapped.code, ToolErrorCode.Failed);
    assert.match(mapped.message, /Invalid regex/);
    assert.match(mapped.message, /syntax/);
    assert.doesNotMatch(mapped.message, /byte offset/);
  });
});

describe('open engine error message', () => {
  it('打开阶段的字段归属：指明字段且不外露引擎码', () => {
    const message = openEngineErrorMessage(EngineCode.InvalidArg, { field: 'options.tempDir' });
    assert.match(message, /options\.tempDir/, '描述须指明出错的字段名');
    assert.doesNotMatch(message, /InvalidArg/i, '不得泄漏引擎原始错误码');
    assert.doesNotMatch(message, /engine code/i, '不得泄漏引擎原始错误码');
  });

  it('打开阶段无字段归属：沿用既有文案与重开提示', () => {
    const message = openEngineErrorMessage(EngineCode.InvalidArg, {});
    assert.equal(message, 'Logcore failed during load (engine code 6); reopen the document');
  });

  it('打开阶段字段归属带原因时同样给出原因原文', () => {
    const message = openEngineErrorMessage(EngineCode.InvalidArg, {
      field: 'options.encoding',
      reason: 'unknown encoding name',
    });
    assert.equal(message, 'Invalid argument: options.encoding (unknown encoding name)');
  });
});
