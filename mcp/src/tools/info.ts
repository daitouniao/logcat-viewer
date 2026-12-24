import { z } from 'zod';
import { readdir, stat } from 'node:fs/promises';
import { join } from 'node:path';

import { CONTRACT_VERSION, TRANSPORT } from '../contract.js';
import type { EngineRuntimeInfo } from '../logcore/engine.js';

/**
 * 自述工具的结果模式。
 *
 * 五项固定字段（服务端版本、协议版本、契约版本、能力集、传输形态）外，
 * mcp-hygiene-close-schema-info 增补引擎运行时自述与缓存目录占用自述。
 */
export const infoOutputSchema = z.object({
  /** 服务端版本：取自工程自身的版本声明；本刀不发布，故为空串。 */
  serverVersion: z.string(),
  /** 协议版本：与握手协商出的协议版本一致。 */
  protocolVersion: z.string(),
  /** 契约版本：语义化版本串。 */
  contractVersion: z.string(),
  /** 能力集：服务端声明的能力。 */
  capabilities: z.record(z.string(), z.unknown()),
  /** 传输形态：固定为标准输入输出。 */
  transport: z.literal(TRANSPORT),
  /** 引擎运行时自述：可用性、ABI 版本、引擎版本、dll 路径解析结果与加载状态。 */
  engine: z.object({
    /** 引擎库路径解析成功；解析失败时其余字段降级为 null（不编造取值）。 */
    available: z.boolean(),
    /** ABI 版本；未加载或自省不可用（旧构建缺导出）时为 null。 */
    abiVersion: z.number().int().nullable(),
    /** 引擎版本；未加载或自省不可用时为 null。 */
    engineVersion: z.string().nullable(),
    /** 引擎库路径解析结果；解析失败为 null。 */
    dllPath: z.string().nullable(),
    /** 引擎库当前是否已加载（自述调用不触发加载）。 */
    loaded: z.boolean(),
  }),
  /** 缓存目录自述：落位路径与当前占用字节数（只读遍历）。 */
  cache: z.object({
    /** 缓存目录路径；无存储根（纯壳层服务端）时为空串。 */
    path: z.string(),
    /** 占用字节数；目录不可访问时为 null。 */
    bytes: z.number().int().nonnegative().nullable(),
    /** 目录可访问且统计成功。 */
    available: z.boolean(),
  }),
});

export type InfoOutput = z.infer<typeof infoOutputSchema>;

/** 自述工具的标题与描述：面向模型的说明文本。 */
export const infoToolTitle = 'logcat MCP server info';

/**
 * 自述工具的描述：模型据此判断何时调用。
 *
 * 本工具不读取任何日志文件、不产出任何日志数据，只回吐服务端自身的身份、
 * 契约信息、引擎运行时状态与缓存目录占用，用于确认连接可用、契约版本为何、
 * 引擎库来自哪里，以及缓存磁盘开销。调用不会触发引擎加载，也不会修改缓存。
 */
export const infoToolDescription =
  'Report this MCP server\'s identity and runtime state: server version, negotiated ' +
  'protocol version, contract version, declared capabilities, transport, engine ' +
  'runtime info (availability, ABI version, engine version, engine library path and ' +
  'whether it is loaded) and cache directory usage (path and bytes). Use it to verify ' +
  'the connection is healthy, learn which contract version you are talking to, or ' +
  'check the engine library and cache disk usage. It reads no log data, does not load ' +
  'the engine, and never modifies the cache. It does not enumerate the registered tools: ' +
  'call tools/list for the tool set of this instance, which may be a search-only subset.';

/** 自述工具的输入模式：无需入参。 */
export const infoInputSchema = z.object({}).strict();

/** 缓存目录占用统计：只读递归遍历（不跟随符号链接），不可访问时降级。 */
export async function cacheDirUsage(dir: string): Promise<{
  path: string;
  bytes: number | null;
  available: boolean;
}> {
  let bytes = 0;
  const walk = async (current: string): Promise<void> => {
    const entries = await readdir(current, { withFileTypes: true });
    for (const entry of entries) {
      if (entry.isSymbolicLink()) continue;
      const child = join(current, entry.name);
      if (entry.isDirectory()) {
        await walk(child);
      } else if (entry.isFile()) {
        bytes += (await stat(child)).size;
      }
    }
  };
  try {
    await walk(dir);
    return { path: dir, bytes, available: true };
  } catch {
    return { path: dir, bytes: null, available: false };
  }
}

/** 构造自述工具的产出对象。 */
export function buildInfoOutput(input: {
  serverVersion: string;
  protocolVersion: string;
  capabilities: Record<string, unknown>;
  engine: InfoOutput['engine'];
  cache: InfoOutput['cache'];
}): InfoOutput {
  return {
    serverVersion: input.serverVersion,
    protocolVersion: input.protocolVersion,
    contractVersion: CONTRACT_VERSION,
    capabilities: input.capabilities,
    transport: TRANSPORT,
    engine: input.engine,
    cache: input.cache,
  };
}

/** 纯壳层（无数据工具）时的引擎自述降级形态：不解析、不加载。 */
export const UNAVAILABLE_ENGINE_INFO: EngineRuntimeInfo = {
  available: false,
  abiVersion: null,
  engineVersion: null,
  dllPath: null,
  loaded: false,
};
