/**
 * 宿主与引擎不同代时的可定位失败（design D1 / D2 / D3 / D5）。
 *
 * 覆盖三段，各段各担一件事：
 * - 页解码处的版本判定与失败构造：`logcore-layout.test.ts`；
 * - 失败到错误码与描述的映射：`logcore-error-map.test.ts`；
 * - 服务端层面的行为——数据工具失败时自述工具照常、会话存活：本文件。
 *
 * 本文件不依赖真实 dll：不同代的失败按「宿主侧解码器发现页头版本不符 →
 * 构造带路径与双版本号的失败 → 归 TOOL_ENGINE_HANDLE_INVALID」这条既定链路
 * 注入，注入的失败与真实链路产生的失败同码同形（同一构造函数
 * `layoutVersionMismatchMessage` 与同一错误码），故此处断言的正是真实链路
 * 在服务端的表现。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import { z } from 'zod';

import type { Server } from '@modelcontextprotocol/server';

import { ToolErrorCode } from '../src/contract.js';
import { layoutVersionMismatchMessage } from '../src/logcore/codes.js';
import { VERSION } from '../src/logcore/layout.js';
import { createServerWithTools, type ToolDefinition } from '../src/server.js';
import { ToolError } from '../src/tool-error.js';
import {
  buildInfoOutput,
  infoInputSchema,
  infoOutputSchema,
  infoToolDescription,
  infoToolTitle,
} from '../src/tools/info.js';
import { RawClient } from './helpers/raw-client.js';

/** 假想的引擎产物路径（形态与真实路径一致，便于断言路径确实出现在描述里）。 */
const ENGINE_PATH = 'D:\\fake\\repo\\logcore\\target\\release\\logcore.dll';

/** 引擎产物实际携带的页布局版本（与宿主期望版本不同，即「不同代」）。 */
const ACTUAL_VERSION = 1;

/** 自述工具（与壳层内建实现同形：产出依赖协商后的协议版本）。 */
function createInfoTool(server: Server): ToolDefinition {
  return {
    name: 'info',
    title: infoToolTitle,
    description: infoToolDescription,
    inputSchema: infoInputSchema,
    outputSchema: infoOutputSchema,
    handle: () =>
      buildInfoOutput({
        serverVersion: '0.0.0-test',
        protocolVersion: server.getNegotiatedProtocolVersion() ?? '',
        capabilities: server.getCapabilities() as Record<string, unknown>,
        engine: { available: false, abiVersion: null, engineVersion: null, dllPath: null, loaded: false },
        cache: { path: '', bytes: null, available: false },
      }),
  };
}

/**
 * 数据工具：模拟引擎产物与宿主不同代时的失败。
 *
 * 失败形态与真实链路一致——错误码 `TOOL_ENGINE_HANDLE_INVALID`，描述由
 * `layoutVersionMismatchMessage` 生成（含产物路径与双方版本号）。
 */
function createMismatchedRowsTool(): ToolDefinition {
  return {
    name: 'rows',
    title: 'Read log rows',
    description: 'Read rows from the open document.',
    inputSchema: z.object({ start: z.number().optional() }).strict(),
    outputSchema: z.object({ rows: z.array(z.unknown()) }).strict(),
    handle: () => {
      throw new ToolError(
        ToolErrorCode.EngineHandleInvalid,
        layoutVersionMismatchMessage(ENGINE_PATH, VERSION, ACTUAL_VERSION),
      );
    },
  };
}

describe('宿主与引擎不同代', () => {
  it('数据工具返回可定位失败，自述工具仍正常、会话存活', async () => {
    const server = createServerWithTools(
      (srv) => [createInfoTool(srv), createMismatchedRowsTool()],
      { serverVersion: '0.0.0-test' },
    );
    const client = await RawClient.connect(server);
    await client.initialize();

    // 数据工具失败：错误码与描述三项齐备（路径 + 期望版本 + 实际版本）。
    const failed = await client.request('tools/call', { name: 'rows', arguments: { start: 1 } });
    assert.equal(failed.error, undefined);
    const failure = (failed.result as { structuredContent: { error: { code: string; message: string } } })
      .structuredContent;
    assert.equal(failure.error.code, 'TOOL_ENGINE_HANDLE_INVALID');
    assert.match(failure.error.message, /logcore\.dll/);
    assert.match(failure.error.message, new RegExp(`v${VERSION}`));
    assert.match(failure.error.message, new RegExp(`v${ACTUAL_VERSION}`));

    // 自述工具照常返回：五项字段齐备。
    const info = await client.request('tools/call', { name: 'info', arguments: {} });
    assert.equal(info.error, undefined);
    const output = (info.result as { structuredContent: Record<string, unknown> }).structuredContent;
    assert.equal(output.transport, 'stdio');
    assert.equal(output.contractVersion, '0.11.0');
    assert.equal(output.serverVersion, '0.0.0-test');
    assert.ok(typeof output.protocolVersion === 'string');
    assert.ok(output.capabilities !== undefined);

    // 会话存活：失败之后再调自述工具、再列举工具，均照常。
    const again = await client.request('tools/call', { name: 'info', arguments: {} });
    assert.equal(again.error, undefined);
    assert.equal(
      ((again.result as { structuredContent: Record<string, unknown> }).structuredContent).transport,
      'stdio',
    );

    const listed = await client.request('tools/list');
    assert.equal(listed.error, undefined);
    const tools = (listed.result as { tools: Array<Record<string, unknown>> }).tools;
    assert.deepEqual(
      tools.map((tool) => tool?.name).sort(),
      ['info', 'rows'],
    );

    await client.close();
  });
});
