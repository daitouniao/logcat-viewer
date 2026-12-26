/**
 * 引擎专用 worker 线程入口。
 *
 * 全部 FFI 调用都在本线程同步执行（最近失败记录是引擎的线程本地存储，
 * 必须与失败调用同线程才能取到；见 binding.ts 头注）。主线程经消息传递
 * 请求操作，句柄留在本线程的槽位表内，宿主侧只见槽位号。
 */
import { parentPort } from 'node:worker_threads';

import { reportAbiInfo } from './abi-info.js';
import { EngineOpError, EngineUnavailableError, LogcoreBinding, type SlotId } from './binding.js';

interface RequestMessage {
  id: number;
  op: string;
  args?: Record<string, unknown>;
}

interface ResponseError {
  kind: 'unavailable' | 'engine' | 'internal';
  code?: string;
  message: string;
  engineCode?: number;
}

type ResponseMessage = { id: number; ok: true; value: unknown } | { id: number; ok: false; error: ResponseError };

let binding: LogcoreBinding | null = null;

function dispatch(op: string, args: Record<string, unknown> | undefined): unknown {
  if (op === 'load') {
    if (binding === null) {
      const loaded = LogcoreBinding.load(args?.['dllPath'] as string | undefined);
      binding = loaded;
      try {
        reportAbiInfo(loaded);
      } catch {
        // 自省诊断失败不得使引擎加载失败。
      }
    }
    return null;
  }
  if (binding === null) {
    throw new EngineUnavailableError('Logcore engine is not loaded');
  }

  const a = args ?? {};
  switch (op) {
    case 'plan':
      return binding.plan(a['requestJson'] as string);
    case 'commit':
      binding.commit(a['slot'] as SlotId);
      return null;
    case 'closeAndFree':
      binding.closeAndFree(a['slot'] as SlotId);
      return null;
    case 'abiInfo':
      // 自述用：仅读取已加载绑定的自省结果；binding 为 null 时上方统一抛
      // 不可用（不拉起加载，spec：info 自述不得触发引擎加载）。
      return binding.abiInfo();
    case 'cancelAndFree':
      binding.cancelAndFree(a['slot'] as SlotId);
      return null;
    case 'pollEvents':
      return binding.pollEvents(a['slot'] as SlotId);
    case 'getProgress':
      return binding.getProgress(a['slot'] as SlotId);
    case 'getDescriptor':
      return binding.getDescriptor(a['slot'] as SlotId);
    case 'rowCount':
      return binding.rowCount(a['slot'] as SlotId);
    case 'markCount':
      return binding.markCount(a['slot'] as SlotId);
    case 'markBits':
      return binding.markBits(a['slot'] as SlotId, a['start'] as number, a['count'] as number);
    case 'mark':
      binding.mark(a['slot'] as SlotId, a['row'] as number);
      return null;
    case 'unmark':
      binding.unmark(a['slot'] as SlotId, a['row'] as number);
      return null;
    case 'clearMarks':
      binding.clearMarks(a['slot'] as SlotId);
      return null;
    case 'nextMark':
      return binding.nextMark(a['slot'] as SlotId, a['anchor'] as number);
    case 'prevMark':
      return binding.prevMark(a['slot'] as SlotId, a['anchor'] as number);
    case 'page':
      return binding.page(a['slot'] as SlotId, a['start'] as number, a['count'] as number);
    case 'context':
      return binding.context(
        a['slot'] as SlotId,
        a['anchor'] as number,
        a['before'] as number,
        a['after'] as number,
      );
    case 'openQuery':
      return binding.openQuery(a['slot'] as SlotId, a['filterJson'] as string);
    case 'queryRowCount':
      return binding.queryRowCount(a['querySlot'] as SlotId);
    case 'queryResolve':
      return binding.queryResolve(a['querySlot'] as SlotId, a['docRow'] as number);
    case 'queryPage':
      return binding.queryPage(a['querySlot'] as SlotId, a['start'] as number, a['count'] as number);
    case 'queryPageBackward':
      return binding.queryPageBackward(a['querySlot'] as SlotId, a['end'] as number, a['count'] as number);
    case 'freeQuery':
      binding.freeQuery(a['querySlot'] as SlotId);
      return null;
    case 'queryAggregate':
      return binding.queryAggregate(
        a['querySlot'] as SlotId,
        a['requestJson'] as string,
      );
    case 'queryCrashes':
      return binding.queryCrashes(
        a['querySlot'] as SlotId,
        a['requestJson'] as string,
      );
    case 'rawSearch':
      return binding.rawSearch(a['requestJson'] as string);
    case 'queryExport':
      return binding.queryExport(
        a['querySlot'] as SlotId,
        a['path'] as string,
        a['overwrite'] as boolean,
      );
    case 'queryExportWithOptions':
      return binding.queryExportWithOptions(
        a['querySlot'] as SlotId,
        a['requestJson'] as string,
      );
    case 'exportPollEvents':
      return binding.exportPollEvents(a['jobSlot'] as SlotId);
    case 'exportCancel':
      binding.exportCancel(a['jobSlot'] as SlotId);
      return null;
    case 'exportFree':
      binding.exportFree(a['jobSlot'] as SlotId);
      return null;
    case 'dirScanSupported':
      return binding.supportsDirScan;
    case 'beginDirScan':
      return binding.beginDirScan(a['root'] as string);
    case 'pollDirScan':
      return binding.pollDirScanEvents(a['jobSlot'] as SlotId);
    case 'cancelDirScan':
      binding.cancelDirScan(a['jobSlot'] as SlotId);
      return null;
    case 'freeDirScan':
      binding.freeDirScan(a['jobSlot'] as SlotId);
      return null;
    case 'disposeAll':
      binding.disposeAll();
      return null;
    case 'startupMaintain':
      return binding.startupMaintain(a['requestJson'] as string);
    case 'encodingOverrideCapability':
      return binding.encodingOverrideCapability();
    case 'contextWindowCapability':
      return binding.contextWindowCapability();
    case 'exportFormatsCapability':
      return binding.exportFormatsCapability();
    case 'shutdown':
      binding.shutdown();
      return null;
    default:
      throw new Error(`Unknown engine op: ${op}`);
  }
}

function fail(error: unknown): ResponseError {
  if (error instanceof EngineUnavailableError) {
    return { kind: 'unavailable', message: error.message };
  }
  if (error instanceof EngineOpError) {
    return {
      kind: 'engine',
      code: error.mapped.code,
      message: error.mapped.message,
      ...(error.mapped.field !== undefined ? { field: error.mapped.field } : {}),
      engineCode: error.engineCode,
    };
  }
  return {
    kind: 'internal',
    message: error instanceof Error ? error.message : String(error),
  };
}

parentPort?.on('message', (message: RequestMessage) => {
  let response: ResponseMessage;
  try {
    response = { id: message.id, ok: true, value: dispatch(message.op, message.args) };
  } catch (error) {
    response = { id: message.id, ok: false, error: fail(error) };
  }
  parentPort?.postMessage(response);
});
