import { Server } from '@modelcontextprotocol/server';
import { z } from 'zod';

import {
  errorEnvelopeSchema,
  failureResult,
  successResult,
  ToolErrorCode,
  withErrorEnvelope,
} from './contract.js';
import { reportDiagnostic } from './diagnostics.js';
import { DocumentManager } from './docs/manager.js';
import { LogcoreEngine } from './logcore/engine.js';
import { readFileProxySettings } from './logcore/file-proxy.js';
import {
  resolveStorageRoots as resolveStorageRootsDetailed,
} from './logcore/storage-roots.js';
import { ToolError } from './tool-error.js';
import type { ToolContext } from './tool-context.js';
import {
  buildInfoOutput,
  cacheDirUsage,
  infoInputSchema,
  infoOutputSchema,
  infoToolDescription,
  infoToolTitle,
} from './tools/info.js';
import { createListTool } from './tools/list.js';
import { createSearchTool } from './tools/search.js';
import { createRgsearchTool } from './tools/rgsearch.js';
import { createRowsTool } from './tools/rows.js';
import { createContextTool } from './tools/context.js';
import { createExportTool } from './tools/export.js';
import { createMarksTool } from './tools/marks.js';
import { createCrashesTool } from './tools/crashes.js';
import { createSummarizeTool } from './tools/summarize.js';
import { createCloseTool } from './tools/close.js';
import { createDirscanTool } from './tools/dirscan.js';
import { UNAVAILABLE_ENGINE_INFO } from './tools/info.js';

/** 服务端名称：出现在握手结果与工具描述中。 */
export const SERVER_NAME = 'logcat-mcp';

/**
 * 工具定义。
 *
 * 本壳层自带工具的注册机制；工具的输入与产出都带模式，由壳层在调用前后
 * 校验，校验不过一律以错误结果信封返回。
 */
export interface ToolDefinition {
  readonly name: string;
  readonly title: string;
  readonly description: string;
  readonly inputSchema: z.ZodType;
  readonly outputSchema: z.ZodType;
  handle(args: Record<string, unknown>, ctx?: ToolContext): Promise<unknown> | unknown;
}

/** 工具集取值：`all` = 全部已实现工具；`search` = 仅通用文件检索工具与自述工具。 */
export type Toolset = 'all' | 'search';

/** 工具集配置的环境变量名：部署与 MCP 客户端注册都通过环境变量传参。 */
export const TOOLSET_ENV = 'LOGCAT_MCP_TOOLSET';

/**
 * 解析工具集取值。
 *
 * 缺省（未设置或空串）与非法取值一律回落 `all`——宁可多注册，也不静默少注册；
 * 非法原值随结果回传，由入口写标准错误诊断（诊断不污染协议流）。
 */
export function resolveToolset(value: string | undefined): {
  toolset: Toolset;
  invalidValue: string | null;
} {
  const raw = typeof value === 'string' ? value.trim() : '';
  if (raw === '' || raw === 'all') {
    return { toolset: 'all', invalidValue: null };
  }
  if (raw === 'search') {
    return { toolset: 'search', invalidValue: null };
  }
  return { toolset: 'all', invalidValue: raw };
}

export interface ServerOptions {
  /** 服务端版本：取自工程自身的版本声明。 */
  serverVersion: string;
  /**
   * 是否注册自述工具。
   *
   * 置为 false 可得到一个零工具的服务端，用于验证「零工具注册时列举结果
   * 为空数组而非错误」这一注册机制的一般性。
   */
  includeInfoTool?: boolean;
  /**
   * 是否注册日志数据工具（list / search / rows）。
   *
   * 默认注册。测试可用 false 得到纯壳层服务端（引擎完全不被触碰）。
   */
  includeDataTools?: boolean;
  /**
   * 本次实例注册的工具集：缺省 `all`（全部已实现工具）。
   *
   * `search` 只注册通用文件检索工具与自述工具，且不建文档管理器、不解析
   * 存储根、不写缓存。既有 includeDataTools / includeInfoTool 优先于本项：
   * `includeDataTools: false` 仍得到纯壳层服务端。
   */
  toolset?: Toolset;
}

/** info 工具的运行时自述来源：引擎门面与缓存目录；纯壳层时为 null。 */
interface InfoRuntimeSource {
  engine: LogcoreEngine | null;
  cacheDir: string | null;
}

/** 构造自述工具：产出需要读到协商后的协议版本与已声明的能力集，故持有 server 引用。 */
function createInfoTool(
  server: Server,
  serverVersion: string,
  runtime: InfoRuntimeSource = { engine: null, cacheDir: null },
): ToolDefinition {
  return {
    name: 'info',
    title: infoToolTitle,
    description: infoToolDescription,
    inputSchema: infoInputSchema,
    outputSchema: withErrorEnvelope(infoOutputSchema),
    handle: async () => {
      // 引擎自述不得触发加载：runtimeInfo 是纯解析面（spec 场景「自述不触发
      // 引擎加载」）；纯壳层服务端无存储根，引擎与缓存均如实降级。
      const engineInfo =
        runtime.engine !== null
          ? await runtime.engine.runtimeInfo()
          : UNAVAILABLE_ENGINE_INFO;
      const cache =
        runtime.cacheDir !== null
          ? await cacheDirUsage(runtime.cacheDir)
          : { path: '', bytes: null, available: false };
      return buildInfoOutput({
        serverVersion,
        protocolVersion: server.getNegotiatedProtocolVersion() ?? '',
        capabilities: server.getCapabilities() as Record<string, unknown>,
        engine: engineInfo,
        cache,
      });
    },
  };
}
/** 协议要求的工具输入模式形状：对象的 JSON Schema。 */
type InputJsonSchema = { [key: string]: unknown; type: 'object' };

/** 协议要求的工具出参模式形状：对象的 JSON Schema。 */
type OutputJsonSchema = { [key: string]: unknown; type: 'object' };

/**
 * 把工具输入模式转成协议要求的 JSON Schema。
 *
 * 协议要求工具输入模式是对象类型；本壳层的输入模式一律由 `z.object` 定义，
 * 转换后仍断言其类型为对象，不符合即视为编程错误而非静默降级。
 */
function toInputJsonSchema(schema: z.ZodType): InputJsonSchema {
  const json = z.toJSONSchema(schema) as { [key: string]: unknown; type?: string };
  if (json.type !== 'object') {
    throw new Error('Tool input schema must describe an object');
  }
  return { ...json, type: 'object' };
}

/**
 * 把工具出参模式转成协议要求的 JSON Schema。
 *
 * 与入参模式的转换同构（同一 `z.toJSONSchema` 路径 + 「根必须描述对象形状」
 * 断言），复用工具定义里已持有的出参模式对象，不引入第二套模式来源——避免
 * 「列举时给客户端看的形状」与「调用时校验用的形状」漂移。
 *
 * 出参模式自 0.4.0 起允许「成功形状 ∪ 错误信封」的任一匹配：zod union 序列化
 * 根为 anyOf 而非对象，此处补对象根类型并校验任一匹配的各分支均为对象——
 * 既满足协议「出参模式描述对象形状」的要求，又让新 era 客户端直接拿到精确
 * 声明，不触发 SDK 对非对象根的旧 era 声明包装（SEP-2106）。
 *
 * 转换失败属编程错误，直接抛出而非静默跳过该工具：工具条目缺出参模式会让
 * 客户端拿到残缺的声明面，静默降级比整体失败更难排查。
 */
function toOutputJsonSchema(schema: z.ZodType): OutputJsonSchema {
  const json = z.toJSONSchema(schema) as { [key: string]: unknown; type?: string };
  if (json.type === 'object') {
    return { ...json, type: 'object' };
  }
  const branches = (json as { anyOf?: unknown[] }).anyOf;
  if (
    !Array.isArray(branches) ||
    branches.length === 0 ||
    branches.some((branch) => (branch as { type?: string }).type !== 'object')
  ) {
    throw new Error('Tool output schema must describe an object');
  }
  return { ...json, type: 'object' as const };
}

/**
 * 会话状态守卫：未完成握手时拒绝请求。
 *
 * 协议层错误走 JSON-RPC 错误通道（非法请求），与工具层失败（带错误标记的
 * 结果）分流。SDK 本身不拦截未握手的工具调用，故由本壳层显式拒绝。
 */
function requireInitialized(server: Server): void {
  if (server.getNegotiatedProtocolVersion() === undefined) {
    throw Object.assign(new Error('Server not initialized'), { code: -32600 });
  }
}

/**
 * 按给定工具集创建服务端。
 *
 * 工具列举与工具调用的处理器由本壳层自带，不依赖 SDK 的高层封装：
 * 这样「零工具时列举为空」与「未注册工具返回 TOOL_NOT_FOUND」两条契约
 * 由本层直接掌控，不受 SDK 内部默认行为影响。
 */
export function createServerWithTools(
  toolFactory: (server: Server) => ToolDefinition[],
  options: { serverVersion: string },
): Server {
  const server = new Server({ name: SERVER_NAME, version: options.serverVersion });

  // 工具集在服务端建好之后才构造：工具产出可能需要读服务端自身的协商结果
  // （如协议版本与能力集），故以工厂形式延迟求值。
  const tools = toolFactory(server);

  // 只声明工具能力，且不声明「工具列表可变更」通知——本壳层的工具集在
  // 进程生命周期内不变。资源与提示能力一律不声明。
  server.registerCapabilities({ tools: { listChanged: false } });

  server.setRequestHandler('tools/list', async () => ({
    tools: tools.map((tool) => ({
      name: tool.name,
      title: tool.title,
      description: tool.description,
      inputSchema: toInputJsonSchema(tool.inputSchema),
      outputSchema: toOutputJsonSchema(tool.outputSchema),
    })),
  }));

  server.setRequestHandler('tools/call', async (request, extra) => {
    requireInitialized(server);

    const { name, arguments: args } = request.params;
    const tool = tools.find((candidate) => candidate.name === name);
    if (!tool) {
      return failureResult(ToolErrorCode.NotFound, `Tool not found: ${name}`);
    }

    const parsed = tool.inputSchema.safeParse(args ?? {});
    if (!parsed.success) {
      // 参数类失败须可定位到字段（server-shell spec）：附上各条校验失败的
      // 字段路径与预期，避免模型只拿到一句无法定位入参的通用文案。
      const detail = parsed.error.issues
        .map((issue) => `${issue.path.join('.') || '(root)'}: ${issue.message}`)
        .join('; ');
      return failureResult(ToolErrorCode.Failed, `Invalid arguments for tool: ${name} (${detail})`);
    }

    // 进度令牌门禁：客户端请求携带令牌才提供进度回调（协议要求）。
    // 取消信号：SDK 2.4 把每请求的 AbortController 挂在 extra.mcpReq.signal
    // 上（notifications/cancelled 触发 abort），不在 extra 顶层。
    const progressToken = (request.params._meta as { progressToken?: unknown } | undefined)
      ?.progressToken;
    const reqSignal =
      (extra as { mcpReq?: { signal?: AbortSignal } }).mcpReq?.signal ??
      new AbortController().signal;
    const throttle = { lastSent: 0 };
    const ctx: ToolContext = {
      signal: reqSignal,
      ...(progressToken !== undefined
        ? {
            progress: (stage: string, value: number, total: number | null) => {
              // 节流归并：装载循环的进度事件可能按块密集产生，逐条转发会
              // 洪泛协议流（design D9）；间隔实施定，取 150ms。
              const now = Date.now();
              if (now - throttle.lastSent < 150) return;
              throttle.lastSent = now;
              void server
                .notification({
                  method: 'notifications/progress',
                  params: {
                    progressToken,
                    progress: value,
                    ...(total !== null ? { total } : {}),
                    ...(stage !== '' ? { message: stage } : {}),
                  },
                })
                .catch(() => undefined);
            },
          }
        : {}),
    };

    let output: unknown;
    try {
      output = await tool.handle(parsed.data as Record<string, unknown>, ctx);
    } catch (error) {
      // 带码失败（ToolError）原样进错误信封；其余异常归泛 TOOL_FAILED，
      // 不向外泄漏服务端内部细节。
      const envelope =
        error instanceof ToolError
          ? failureResult(error.code, error.message)
          : failureResult(ToolErrorCode.Failed, `Tool failed: ${name}`);
      // 防御性自校验：错误信封形状须与声明模式一致（spec：失败返回体符合
      // 出参模式）。漂移属编程错误，照常返回信封让调用方拿到失败原因，
      // 同时向标准错误报告以暴露漂移。
      const drift = errorEnvelopeSchema.safeParse(envelope.structuredContent);
      if (!drift.success) {
        reportDiagnostic(
          `error envelope drifted from its schema for tool ${name}: ${drift.error.message}`,
        );
      }
      return envelope;
    }

    const validated = tool.outputSchema.safeParse(output);
    if (!validated.success) {
      return failureResult(
        ToolErrorCode.Failed,
        `Tool output does not match its declared schema: ${name}`,
      );
    }

    return successResult(validated.data as Record<string, unknown>);
  });

  return server;
}

/**
 * 创建带生命周期收口的服务端（入口脚本用）。
 *
 * 默认注册自述工具与日志数据工具（list / search / rows）；数据工具经
 * 惰性引擎加载（design D1：壳层启动不触碰引擎），引擎不可用时数据工具
 * 返回 `TOOL_ENGINE_UNAVAILABLE`，自述工具与会话不受影响。`dispose`
 * 释放会话打开的全部文档与句柄（spec 生命周期语义）。
 */
export interface AppServer {
  server: Server;
  dispose(): Promise<void>;
}

export function createAppServer(options: ServerOptions): AppServer {
  let dispose: () => Promise<void> = async () => {};
  const toolset: Toolset = options.toolset ?? 'all';
  const server = createServerWithTools((srv) => {
    const tools: ToolDefinition[] = [];
    let runtime: InfoRuntimeSource = { engine: null, cacheDir: null };
    if (options.includeDataTools !== false) {
      const engine = new LogcoreEngine();
      if (toolset === 'search') {
        // 仅检索实例：只注册检索工具，不建文档管理器、不解析存储根、不写缓存。
        tools.push(createRgsearchTool(engine));
        runtime = { engine, cacheDir: null };
      } else {
        const roots = resolveStorageRootsDetailed();
        for (const diagnostic of roots.diagnostics) {
          reportDiagnostic(diagnostic);
        }
        reportDiagnostic(
          `cache dir ${roots.cacheDir} (source: ${roots.cacheDirSource}), config dir ${roots.configDir}`,
        );
        const manager = new DocumentManager(
          engine,
          roots.tempDir,
          roots.cacheDir,
          {
            entryLimitBytes: roots.config.entryLimitBytes,
            dirLimitBytes: roots.config.dirLimitBytes,
          },
          // 每次打开读取设置（不缓存），与界面宿主同源（design D9）。
          () => readFileProxySettings(roots.configDir, roots.config),
          // 驻留文档数上限（config.json maxResidentDocs；缺省由管理器取默认值）。
          roots.config.maxResidentDocs,
        );
        dispose = () => manager.dispose();
        runtime = { engine, cacheDir: roots.cacheDir };
        tools.push(
          createListTool(manager),
          createSearchTool(manager),
          createRowsTool(manager),
          createContextTool(manager),
          createCloseTool(manager),
          createExportTool(manager),
          createMarksTool(manager),
          createCrashesTool(manager),
          createSummarizeTool(manager),
          createRgsearchTool(engine),
          createDirscanTool(engine),
        );
      }
    }
    if (options.includeInfoTool !== false) {
      tools.push(createInfoTool(srv, options.serverVersion, runtime));
    }
    return tools;
  }, options);
  return { server, dispose };
}

/** 创建服务端（测试用；不暴露收口句柄）。 */
export function createServer(options: ServerOptions): Server {
  return createAppServer(options).server;
}
