/**
 * 工具集选择（change `mcp-toolset-split`）。
 *
 * 钉住三件事：取值解析与回落、仅检索实例的工具面与拒绝口径、工具集不影响
 * 自述结果字段集。子进程用例观测真实标准错误，进程内用例走最小客户端。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';

import { createServer, resolveToolset, TOOLSET_ENV } from '../src/server.js';
import { RawClient } from './helpers/raw-client.js';
import { request, startServer, type ServerProcess } from './helpers/server-process.js';

const ALL_TOOLS = [
  'close',
  'context',
  'crashes',
  'dirscan',
  'export',
  'info',
  'list',
  'marks',
  'rgsearch',
  'rows',
  'search',
  'summarize',
];

const SEARCH_TOOLS = ['info', 'rgsearch'];

/** 拉起进程内服务端并取工具清单。 */
async function listTools(options: Parameters<typeof createServer>[0]): Promise<string[]> {
  const server = createServer(options);
  const client = await RawClient.connect(server);
  await client.initialize();
  const response = await client.request('tools/list');
  await client.close();
  const tools = (response.result as { tools: Array<{ name: string }> }).tools;
  return tools.map((tool) => tool.name).sort();
}

/** 子进程：完成握手后取工具清单，返回进程以便读标准错误。 */
async function listToolsViaProcess(server: ServerProcess): Promise<string[]> {
  server.send(
    request(1, 'initialize', {
      protocolVersion: LATEST_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'toolset-test', version: '0.0.0' },
    }),
  );
  await server.waitForResponse(1);
  server.send({ jsonrpc: '2.0', method: 'notifications/initialized' });
  server.send(request(2, 'tools/list'));
  const listed = (await server.waitForResponse(2)).result as { tools: Array<{ name: string }> };
  return listed.tools.map((tool) => tool.name).sort();
}

describe('工具集取值解析', () => {
  it('未设置或空串等价全量', () => {
    assert.deepEqual(resolveToolset(undefined), { toolset: 'all', invalidValue: null });
    assert.deepEqual(resolveToolset(''), { toolset: 'all', invalidValue: null });
    assert.deepEqual(resolveToolset('  '), { toolset: 'all', invalidValue: null });
  });

  it('合法取值原样采用', () => {
    assert.deepEqual(resolveToolset('all'), { toolset: 'all', invalidValue: null });
    assert.deepEqual(resolveToolset('search'), { toolset: 'search', invalidValue: null });
    assert.deepEqual(resolveToolset(' search '), { toolset: 'search', invalidValue: null });
  });

  it('非法取值回落全量并回传原值供诊断', () => {
    assert.deepEqual(resolveToolset('docs'), { toolset: 'all', invalidValue: 'docs' });
    assert.deepEqual(resolveToolset('SEARCH'), { toolset: 'all', invalidValue: 'SEARCH' });
  });
});

describe('仅检索实例的工具面', () => {
  it('缺省实例注册全量工具', async () => {
    assert.deepEqual(await listTools({ serverVersion: '0.0.0-test' }), ALL_TOOLS);
  });

  it('仅检索实例只注册检索工具与自述工具', async () => {
    assert.deepEqual(await listTools({ serverVersion: '0.0.0-test', toolset: 'search' }), SEARCH_TOOLS);
  });

  it('仅检索实例调用日志数据工具返回 TOOL_NOT_FOUND 且不触碰引擎', async () => {
    const server = createServer({ serverVersion: '0.0.0-test', toolset: 'search' });
    const client = await RawClient.connect(server);
    await client.initialize();
    for (const name of ['list', 'search', 'rows', 'export', 'marks', 'crashes', 'summarize', 'close', 'dirscan']) {
      const response = await client.request('tools/call', { name, arguments: {} });
      const result = response.result as { isError?: boolean; structuredContent?: { error?: { code?: string } } };
      assert.equal(result.isError, true, `${name} 应被拒绝`);
      assert.equal(result.structuredContent?.error?.code, 'TOOL_NOT_FOUND', `${name} 错误码`);
    }
    await client.close();
  });

  it('仅检索实例的检索工具参数面与全量实例一致', async () => {
    const collect = async (options: Parameters<typeof createServer>[0]) => {
      const server = createServer(options);
      const client = await RawClient.connect(server);
      await client.initialize();
      const response = await client.request('tools/list');
      await client.close();
      const tools = (response.result as { tools: Array<Record<string, unknown>> }).tools;
      return tools.find((tool) => tool.name === 'rgsearch');
    };
    const all = await collect({ serverVersion: '0.0.0-test' });
    const search = await collect({ serverVersion: '0.0.0-test', toolset: 'search' });
    assert.deepEqual(search?.inputSchema, all?.inputSchema, '入参模式应逐字段一致');
    assert.deepEqual(search?.outputSchema, all?.outputSchema, '出参模式应一致');
    assert.equal(search?.description, all?.description, '描述应一致');
  });

  it('既有 includeDataTools:false 仍得到纯壳层（工具集不越权）', async () => {
    assert.deepEqual(
      await listTools({ serverVersion: '0.0.0-test', includeDataTools: false, includeInfoTool: false }),
      [],
    );
    assert.deepEqual(
      await listTools({ serverVersion: '0.0.0-test', includeDataTools: false, toolset: 'search' }),
      ['info'],
    );
  });
});

describe('工具集不影响自述结果字段集', () => {
  it('两种实例的 info 字段集合一致', async () => {
    const infoKeys = async (options: Parameters<typeof createServer>[0]) => {
      const server = createServer(options);
      const client = await RawClient.connect(server);
      await client.initialize();
      const response = await client.request('tools/call', { name: 'info', arguments: {} });
      await client.close();
      const result = response.result as { structuredContent: Record<string, unknown> };
      return Object.keys(result.structuredContent).sort();
    };
    const allKeys = await infoKeys({ serverVersion: '0.0.0-test' });
    const searchKeys = await infoKeys({ serverVersion: '0.0.0-test', toolset: 'search' });
    assert.deepEqual(searchKeys, allKeys);
  });
});

describe('工具集经环境变量生效（子进程）', () => {
  it('取值 search 时只注册检索工具，启动诊断写明生效工具集', async () => {
    const server = startServer({ [TOOLSET_ENV]: 'search' });
    try {
      assert.deepEqual(await listToolsViaProcess(server), SEARCH_TOOLS);
      assert.match(server.stderrText(), /toolset search/);
    } finally {
      server.kill();
    }
  });

  it('非法取值回落全量并输出回落诊断', async () => {
    const server = startServer({ [TOOLSET_ENV]: 'docs' });
    try {
      assert.deepEqual(await listToolsViaProcess(server), ALL_TOOLS);
      assert.match(server.stderrText(), /unknown LOGCAT_MCP_TOOLSET value "docs"/);
      assert.match(server.stderrText(), /toolset all/);
    } finally {
      server.kill();
    }
  });

  it('未设置时启动诊断写明全量', async () => {
    const server = startServer();
    try {
      assert.deepEqual(await listToolsViaProcess(server), ALL_TOOLS);
      assert.match(server.stderrText(), /toolset all/);
    } finally {
      server.kill();
    }
  });
});
