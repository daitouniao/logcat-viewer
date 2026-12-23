/**
 * 声明面（tools/list 的出参模式、入参属性描述、未知键拒绝）的契约测试。
 *
 * 覆盖：
 * - 列举结果携带出参模式，根为对象类型（任一匹配根下各分支均为对象），
 *   且与该工具声明的出参模式同源；
 * - 出参模式任一匹配含成功形状分支与错误信封分支，失败返回体过声明模式
 *   （mcp-blackbox-alignment：错误信封纳入出参模式）；
 * - 实际返回字段集 ⊆ 出参模式成功分支顶层属性集（条件性字段允许「模式有而
 *   结果无」）；
 * - 入参模式的每个属性携带非空描述；
 * - 全部已注册工具拒绝未声明入参键，错误码 TOOL_FAILED 且描述含键名；
 * - 出参模式转换失败时列举整体失败，而非静默跳过该工具。
 *
 * 引擎端到端部分需要真实 logcore.dll：找不到 dll 时跳过并计数（沿既有惯例）。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, appendFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, describe, it } from 'node:test';

import { LATEST_PROTOCOL_VERSION } from '@modelcontextprotocol/server';
import { z } from 'zod';

import { withErrorEnvelope } from '../src/contract.js';
import { createServer, createServerWithTools } from '../src/server.js';
import { contextInputSchema } from '../src/tools/context.js';
import { contextOutputSchema } from '../src/tools/context.js';
import { closeInputSchema, closeOutputSchema } from '../src/tools/close.js';
import { crashesInputSchema, crashesOutputSchema } from '../src/tools/crashes.js';
import { dirscanInputSchema, dirscanOutputSchema } from '../src/tools/dirscan.js';
import { exportInputSchema, exportOutputSchema } from '../src/tools/export.js';
import { infoInputSchema, infoOutputSchema } from '../src/tools/info.js';
import { listInputSchema, listOutputSchema } from '../src/tools/list.js';
import { marksInputSchema, marksOutputSchema } from '../src/tools/marks.js';
import { rgsearchInputSchema, rgsearchOutputSchema } from '../src/tools/rgsearch.js';
import { rowsInputSchema, rowsOutputSchema } from '../src/tools/rows.js';
import { searchInputSchema, searchOutputSchema } from '../src/tools/search.js';
import { summarizeInputSchema, summarizeOutputSchema } from '../src/tools/summarize.js';
import { RawClient } from './helpers/raw-client.js';
import { request, startServer, type ServerProcess } from './helpers/server-process.js';

const here = path.dirname(fileURLToPath(import.meta.url));

/** 供测试解析 dll 的查找链：环境变量 → 自工程根向上的开发树回退。 */
function resolveDllForTests(): string | null {
  const fromEnv = process.env.LOGCAT_LOGCORE_DLL;
  if (fromEnv !== undefined && fromEnv !== '') {
    return existsSync(fromEnv) ? fromEnv : null;
  }
  let dir = path.resolve(here, '..', '..');
  for (let depth = 0; depth < 8; depth += 1) {
    for (const profile of ['release', 'debug']) {
      const candidate = path.join(dir, 'logcore', 'target', profile, 'logcore.dll');
      if (existsSync(candidate)) return candidate;
    }
    const parent = path.dirname(dir);
    if (parent === dir) return null;
    dir = parent;
  }
  return null;
}

const DLL_PATH = resolveDllForTests();
const dllGate = DLL_PATH === null ? { skip: 'logcore.dll not found; engine e2e requires the library' } : {};

/** 已注册工具名（按工具集合，不锁死顺序）。 */
const REGISTERED_TOOLS = [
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

/** 工具名 → 其声明的出参模式（用于「列举与声明同源」的核对）。 */
const DECLARED_OUTPUT_SCHEMAS: Record<string, z.ZodType> = {
  close: closeOutputSchema,
  context: contextOutputSchema,
  crashes: crashesOutputSchema,
  dirscan: dirscanOutputSchema,
  export: exportOutputSchema,
  info: infoOutputSchema,
  list: listOutputSchema,
  marks: marksOutputSchema,
  rgsearch: rgsearchOutputSchema,
  rows: rowsOutputSchema,
  search: searchOutputSchema,
  summarize: summarizeOutputSchema,
};

/** 工具名 → 其声明的入参模式（用于「属性都有描述」的核对）。 */
const DECLARED_INPUT_SCHEMAS: Record<string, z.ZodType> = {
  context: contextInputSchema,
  crashes: crashesInputSchema,
  export: exportInputSchema,
  info: infoInputSchema,
  list: listInputSchema,
  marks: marksInputSchema,
  rgsearch: rgsearchInputSchema,
  rows: rowsInputSchema,
  search: searchInputSchema,
  summarize: summarizeInputSchema,
};

interface JsonSchema {
  type?: string;
  properties?: Record<string, { description?: string }>;
  additionalProperties?: unknown;
  anyOf?: JsonSchema[];
}

/**
 * 任一匹配根下取「成功形状」分支（不含 error 属性的对象分支）。
 *
 * 出参模式自 0.4.0 起为「成功形状 ∪ 错误信封」；无任一匹配（直根对象）时
 * 原样返回，兼容直根断言。
 */
function successBranch(schema: JsonSchema): JsonSchema {
  const branches = schema.anyOf;
  if (!Array.isArray(branches)) return schema;
  const success = branches.find((branch) => !(branch.properties && 'error' in branch.properties));
  assert.ok(success, '出参模式任一匹配缺成功形状分支');
  return success;
}

/** 任一匹配根下取「错误信封」分支；无任一匹配时返回 null。 */
function errorBranch(schema: JsonSchema): JsonSchema | null {
  const branches = schema.anyOf;
  if (!Array.isArray(branches)) return null;
  return branches.find((branch) => branch.properties && 'error' in branch.properties) ?? null;
}

interface ListedTool {
  name: string;
  inputSchema: JsonSchema;
  outputSchema: JsonSchema;
}

/** 列举已注册工具并取回条目。 */
async function listTools(): Promise<ListedTool[]> {
  const server = createServer({ serverVersion: '0.0.0-test' });
  const client = await RawClient.connect(server);
  await client.initialize();
  const response = await client.request('tools/list');
  const tools = (response.result as { tools: ListedTool[] }).tools;
  await client.close();
  return tools;
}

// ── 引擎端到端夹具 ──

let fixtureDir: string;
let fixturePath: string;

before(() => {
  fixtureDir = mkdtempSync(path.join(tmpdir(), 'logcat-mcp-schema-test-'));
  fixturePath = path.join(fixtureDir, 'fixture.log');
  const lines: string[] = [];
  for (let n = 1; n <= 20; n += 1) {
    const stamp = `10-08 00:00:${String(n).padStart(2, '0')}.000`;
    lines.push(`${stamp} 1000 2000 I TestTag: ANR event ${n}`);
  }
  appendFileSync(fixturePath, `${lines.join('\n')}\n`, 'utf8');
});

after(() => {
  if (fixtureDir !== undefined) {
    rmSync(fixtureDir, { recursive: true, force: true });
  }
});

async function initialize(server: ServerProcess, id: number): Promise<void> {
  server.send(
    request(id, 'initialize', {
      protocolVersion: LATEST_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'schema-surface-test-client', version: '0.0.0' },
    }),
  );
  await server.waitForResponse(id);
  server.send({ jsonrpc: '2.0', method: 'notifications/initialized' });
}

interface ToolResult {
  isError?: boolean;
  structuredContent: Record<string, unknown>;
}

async function callTool(
  server: ServerProcess,
  id: number,
  name: string,
  args: Record<string, unknown>,
  timeoutMs = 15000,
): Promise<ToolResult> {
  server.send(request(id, 'tools/call', { name, arguments: args }));
  const response = await server.waitForResponse(id, timeoutMs);
  return (response.result ?? {}) as ToolResult;
}

describe('列举返回出参模式', () => {
  it('每个已注册工具条目含根为对象的出参模式，任一匹配含成功与错误两分支', async () => {
    const tools = await listTools();

    assert.deepEqual(tools.map((tool) => tool.name).sort(), REGISTERED_TOOLS);
    for (const tool of tools) {
      assert.ok(tool.outputSchema, `${tool.name} 缺出参模式`);
      assert.equal(tool.outputSchema.type, 'object');
      const success = successBranch(tool.outputSchema);
      assert.ok(success.properties, `${tool.name} 的出参模式成功分支缺顶层属性集`);
      assert.ok(Object.keys(success.properties).length > 0);
      const error = errorBranch(tool.outputSchema);
      assert.ok(error, `${tool.name} 的出参模式缺错误信封分支`);
      assert.ok(error.properties && 'error' in error.properties, `${tool.name} 的错误信封分支缺 error 属性`);
    }
  });

  it('列举的出参模式与该工具声明的出参模式同源（成功形状 ∪ 错误信封）', async () => {
    const tools = await listTools();

    for (const tool of tools) {
      const declared = z.toJSONSchema(
        withErrorEnvelope(DECLARED_OUTPUT_SCHEMAS[tool.name] as z.ZodType),
      ) as JsonSchema;
      assert.deepEqual(
        tool.outputSchema,
        { ...declared, type: 'object' },
        `${tool.name} 的出参模式与声明不一致`,
      );
    }
  });

  it('行记录对象保留透传语义（允许附加属性），不被静默裁剪', async () => {
    const tools = await listTools();
    const rows = tools.find((tool) => tool.name === 'rows');
    const context = tools.find((tool) => tool.name === 'context');

    for (const tool of [rows, context]) {
      const rowSchema = successBranch(tool?.outputSchema ?? {}).properties?.['rows'];
      assert.ok(rowSchema, `${tool?.name} 的出参模式缺 rows 属性`);
      const items = (rowSchema as unknown as { items?: JsonSchema }).items;
      assert.ok(items, `${tool?.name} 的行记录模式缺 items`);
      // 透传语义在 JSON Schema 上表现为「允许附加属性」——不是被裁剪成封闭对象。
      assert.notEqual(items.additionalProperties, false);
    }
  });
});

describe('入参模式的属性描述', () => {
  it('每个已注册工具的每个入参属性都有非空描述', async () => {
    const tools = await listTools();

    for (const tool of tools) {
      const properties = tool.inputSchema.properties ?? {};
      for (const [name, property] of Object.entries(properties)) {
        assert.ok(
          typeof property.description === 'string' && property.description.length > 0,
          `${tool.name}.${name} 缺非空描述`,
        );
      }
    }
  });

  it('自述工具无入参属性，转换后仍为合法对象模式', async () => {
    const tools = await listTools();
    const info = tools.find((tool) => tool.name === 'info');

    assert.equal(info?.inputSchema.type, 'object');
    assert.deepEqual(info?.inputSchema.properties, {});
  });

  it('描述文本为中文，且与工具描述散文不重复跨参数用法引导', async () => {
    const tools = await listTools();

    for (const tool of tools) {
      const properties = tool.inputSchema.properties ?? {};
      for (const [name, property] of Object.entries(properties)) {
        const description = property.description ?? '';
        // 用法引导是跨参数的句式（「先用 X 再 Y」），不应出现在属性级描述里。
        assert.doesNotMatch(
          description,
          /先.{0,8}再|然后|组合使用/,
          `${tool.name}.${name} 的描述混入了跨参数用法引导`,
        );
      }
    }
  });
});

describe('未知入参键的拒绝', () => {
  it('全部已注册工具携带未声明键均返回 TOOL_FAILED 且描述含键名', async () => {
    const server = createServer({ serverVersion: '0.0.0-test' });
    const client = await RawClient.connect(server);
    await client.initialize();

    for (const name of REGISTERED_TOOLS) {
      const response = await client.request('tools/call', {
        name,
        arguments: { defNotAKey: 'x' },
      });
      const result = response.result as {
        isError?: boolean;
        structuredContent: { error?: { code?: string; message?: string } };
      };

      assert.equal(result.isError, true, `${name} 未拒绝未知键`);
      assert.equal(result.structuredContent.error?.code, 'TOOL_FAILED', `${name} 的错误码不符`);
      assert.match(
        result.structuredContent.error?.message ?? '',
        /defNotAKey/,
        `${name} 的错误描述未指明未声明键名`,
      );
      // 不产生部分结果：错误信封只含 error 一项。
      assert.deepEqual(Object.keys(result.structuredContent), ['error']);
      // 失败返回体符合该工具声明的出参模式（mcp-blackbox-alignment：错误信封
      // 纳入出参模式；校验型客户端以此为准，不再把失败误报为协议层错误）。
      const declared = DECLARED_OUTPUT_SCHEMAS[name];
      assert.ok(
        withErrorEnvelope(declared as z.ZodType).safeParse(result.structuredContent).success,
        `${name} 的错误返回体不符合其声明的出参模式`,
      );
    }
    await client.close();
  });

  it('未知键被拒时不执行该工具的任何处理', async () => {
    let executed = false;
    const server = createServerWithTools(
      () => [
        {
          name: 'strict-probe',
          title: 'strict-probe',
          description: 'strict input probe',
          inputSchema: z.object({ known: z.string().optional() }).strict(),
          outputSchema: z.object({ ok: z.boolean() }),
          handle: () => {
            executed = true;
            return { ok: true };
          },
        },
      ],
      { serverVersion: '0.0.0-test' },
    );
    const client = await RawClient.connect(server);
    await client.initialize();

    await client.request('tools/call', { name: 'strict-probe', arguments: { unknownKey: 1 } });

    assert.equal(executed, false);
    await client.close();
  });
});

describe('多文档会话的声明面（mcp-multi-doc-session）', () => {
  interface ObjectSchemaJson {
    properties?: Record<string, { type?: string; description?: string }>;
    required?: string[];
  }

  function asObjectSchema(schema: z.ZodType): ObjectSchemaJson {
    return z.toJSONSchema(schema) as ObjectSchemaJson;
  }

  it('close 的 doc 为可选字符串，list 出参每条含 active 布尔', () => {
    const closeJson = asObjectSchema(closeInputSchema);
    assert.equal(closeJson.properties?.['doc']?.type, 'string', 'close.doc 声明为字符串');
    assert.equal(
      (closeJson.required ?? []).includes('doc'),
      false,
      'close.doc 必须可选（单文档调用方零改参）',
    );

    const listJson = z.toJSONSchema(listOutputSchema) as {
      properties?: {
        docs?: { items?: { properties?: Record<string, unknown>; required?: string[] } };
      };
    };
    const item = listJson.properties?.docs?.items;
    assert.ok(item?.properties?.['active'], 'list 出参项须声明 active');
    assert.ok((item?.required ?? []).includes('active'), 'active 为必填字段');
    const activeSchema = item?.properties?.['active'] as { type?: string } | undefined;
    assert.equal(activeSchema?.type, 'boolean', 'active 声明为布尔');
  });

  it('其余八个工具的 doc 入参形状不变（可选字符串）', () => {
    const docSchemas: Record<string, z.ZodType> = {
      search: searchInputSchema,
      rows: rowsInputSchema,
      context: contextInputSchema,
      marks: marksInputSchema,
      export: exportInputSchema,
      crashes: crashesInputSchema,
      summarize: summarizeInputSchema,
    };
    for (const [name, schema] of Object.entries(docSchemas)) {
      const json = asObjectSchema(schema);
      assert.equal(json.properties?.['doc']?.type, 'string', `${name}.doc 仍为字符串`);
      assert.equal((json.required ?? []).includes('doc'), false, `${name}.doc 仍为可选`);
    }
  });
});

describe('出参模式转换失败的收敛', () => {
  it('出参模式根非对象时列举整体失败，而非静默跳过该工具', async () => {    const server = createServerWithTools(
      () => [
        {
          name: 'bad-output',
          title: 'bad-output',
          description: 'output schema root is not an object',
          inputSchema: z.object({}),
          // 根类型非对象：转换后的断言应把它当作编程错误抛出。
          outputSchema: z.string() as unknown as z.ZodType,
          handle: () => 'not-an-object',
        },
      ],
      { serverVersion: '0.0.0-test' },
    );
    const client = await RawClient.connect(server);
    await client.initialize();

    const response = await client.request('tools/list');

    assert.ok(response.error, '列举应整体失败');
    assert.equal(response.result, undefined);
    await client.close();
  });
});

describe('实际返回字段集 ⊆ 出参模式顶层属性集（引擎端到端）', () => {  it('各工具调用成功的结构化内容字段集被出参模式覆盖', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);

      server.send(request(2, 'tools/list'));
      const listed = await server.waitForResponse(2);
      const listedTools = (listed.result as { tools: ListedTool[] }).tools;
      const schemaOf = (name: string): JsonSchema => {
        const found = listedTools.find((tool) => tool.name === name);
        assert.ok(found, `列举结果缺 ${name}`);
        return found.outputSchema;
      };

      // 打开夹具文档。
      server.send(request(3, 'tools/call', { name: 'list', arguments: { path: fixturePath } }));
      await server.waitForResponse(3);

      const cases: Array<{ tool: string; args: Record<string, unknown>; id: number }> = [
        { tool: 'info', args: {}, id: 10 },
        { tool: 'list', args: {}, id: 11 },
        { tool: 'search', args: { query: { msg: { values: ['ANR'] } } }, id: 12 },
        { tool: 'search', args: { query: { msg: { values: ['ANR'] } }, mode: 'resolve' }, id: 13 },
        { tool: 'rows', args: { count: 5 }, id: 14 },
        { tool: 'context', args: { anchor: 3 }, id: 15 },
        { tool: 'marks', args: { action: 'clear' }, id: 16 },
        { tool: 'export', args: { path: path.join(fixtureDir, 'out.txt') }, id: 17 },
      ];

      for (const item of cases) {
        server.send(request(item.id, 'tools/call', { name: item.tool, arguments: item.args }));
        const response = await server.waitForResponse(item.id, 30000);
        const result = (response.result ?? {}) as ToolResult;
        assert.notEqual(result.isError, true, `${item.tool} 调用失败：${JSON.stringify(result.structuredContent)}`);

        const declared = Object.keys(successBranch(schemaOf(item.tool)).properties ?? {});
        const actual = Object.keys(result.structuredContent);
        for (const field of actual) {
          assert.ok(declared.includes(field), `${item.tool} 的实际返回字段 ${field} 未被出参模式覆盖`);
        }
      }
    } finally {
      server.kill();
    }
  });

  it('过滤条件对象内的未知列键由引擎侧拒绝，错误码同为 TOOL_FAILED 且不返回部分结果', { ...dllGate, timeout: 60000 }, async () => {
    const server = startServer({ LOGCAT_LOGCORE_DLL: DLL_PATH ?? '' });
    try {
      await initialize(server, 1);

      server.send(request(3, 'tools/call', { name: 'list', arguments: { path: fixturePath } }));
      await server.waitForResponse(3);

      server.send(request(4, 'tools/call', { name: 'search', arguments: { query: { notAColumn: { values: ['x'] } } } }));
      const response = await server.waitForResponse(4, 30000);
      const result = (response.result ?? {}) as {
        isError?: boolean;
        structuredContent: { error?: { code?: string; message?: string } };
      };

      assert.equal(result.isError, true);
      assert.equal(result.structuredContent.error?.code, 'TOOL_FAILED');
      // 不返回部分结果：错误信封只含 error 一项，不含 count 等计数字段。
      assert.deepEqual(Object.keys(result.structuredContent), ['error']);
      // 失败返回体过该工具声明的出参模式（错误信封纳入出参模式的行为级核对）。
      assert.ok(
        withErrorEnvelope(searchOutputSchema as z.ZodType).safeParse(result.structuredContent)
          .success,
        'search 的错误返回体不符合其声明的出参模式',
      );
    } finally {
      server.kill();
    }
  });
});
