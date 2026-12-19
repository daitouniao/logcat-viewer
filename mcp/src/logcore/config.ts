/**
 * 配置读取（design D2）。
 *
 * 配置文件位于部署目录下的 `config.json`，可选：缺失或无法解析时全部回落
 * 默认值（只记诊断，不影响服务端启动）。字段级非法时该字段单独回落，
 * 不牵连同文件的其它有效字段。
 */
import { readFileSync } from 'node:fs';
import { isAbsolute, join } from 'node:path';

/** 配置文件名（固定）。 */
export const CONFIG_FILE_NAME = 'config.json';

/**
 * 默认容量上限。
 *
 * 单条目上限沿用 core 的默认（1 GiB）；目录总量上限取 1 GiB，比 core 默认的
 * 4 GiB 明显更紧——MCP 侧的缓存是纯派生数据（侧车索引），重建代价只是重新
 * 扫一次日志，而 MCP 的典型用法是短命进程、偶发访问大日志。
 */
export const DEFAULT_ENTRY_LIMIT_BYTES = 1 << 30;
export const DEFAULT_DIR_LIMIT_BYTES = 1 << 30;

/**
 * 默认驻留文档数上限。
 *
 * 约束的是「会话内同时驻留」的文档数，与侧车缓存容量上限无关。驻留一份
 * 文档的列索引约为源文件体积的 0.75 倍，4 份已能覆盖「两份对比 + 临时打开」，
 * 再往上靠调用方显式 close 释放。
 */
export const DEFAULT_MAX_RESIDENT_DOCS = 4;

/** 配置文件可承载的取值（解析后的结果；未提供或非法时该键缺省）。 */
export interface McpConfig {
  /** 缓存目录覆盖（绝对路径）。 */
  cacheDir?: string;
  /** 单条目上限（字节）。 */
  entryLimitBytes?: number;
  /** 缓存目录总量上限（字节）。 */
  dirLimitBytes?: number;
  /** 会话同时驻留文档数上限（正整数；缺省 {@link DEFAULT_MAX_RESIDENT_DOCS}）。 */
  maxResidentDocs?: number;
  /** 图形界面宿主的设置文件路径（相对路径按配置目录解析）；显式提供才启用文件代理复用。 */
  settingsPath?: string;
}

/** 读取结果：取值与诊断信息（诊断写标准错误，不外露给调用方）。 */
export interface ConfigReadResult {
  config: McpConfig;
  /** 诊断信息（人类可读，含原因）；无异常时为空数组。 */
  diagnostics: string[];
}

/** 正整数校验：字节上限须为大于 0 的整数。 */
function isPositiveInteger(value: unknown): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value > 0;
}

/**
 * 读取并解析配置文件。
 *
 * 文件缺失或 JSON 无法解析 → 整体回落默认值 + 诊断；单个字段非法 → 该字段
 * 单独回落 + 诊断，其余字段照常采用。
 */
export function readConfig(configDir: string): ConfigReadResult {
  const file = join(configDir, CONFIG_FILE_NAME);
  let text: string;
  try {
    text = readFileSync(file, 'utf8');
  } catch {
    // 配置文件不存在是常态，不记诊断。
    return { config: {}, diagnostics: [] };
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch (error) {
    const detail = error instanceof Error ? error.message : String(error);
    return {
      config: {},
      diagnostics: [`MCP config file ${file} could not be parsed (${detail}); using defaults`],
    };
  }

  if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) {
    return {
      config: {},
      diagnostics: [`MCP config file ${file} is not a JSON object; using defaults`],
    };
  }

  const raw = parsed as Record<string, unknown>;
  const config: McpConfig = {};
  const diagnostics: string[] = [];

  const cacheDir = raw['cacheDir'];
  if (cacheDir !== undefined) {
    if (typeof cacheDir === 'string' && cacheDir !== '' && isAbsolute(cacheDir)) {
      config.cacheDir = cacheDir;
    } else {
      diagnostics.push(`MCP config field "cacheDir" must be a non-empty absolute path; ignored`);
    }
  }

  const entryLimit = raw['entryLimitBytes'];
  if (entryLimit !== undefined) {
    if (isPositiveInteger(entryLimit)) {
      config.entryLimitBytes = entryLimit;
    } else {
      diagnostics.push(`MCP config field "entryLimitBytes" must be a positive integer; ignored`);
    }
  }

  const settingsPath = raw['settingsPath'];
  if (settingsPath !== undefined) {
    if (typeof settingsPath === 'string' && settingsPath !== '') {
      config.settingsPath = settingsPath;
    } else {
      diagnostics.push(`MCP config field "settingsPath" must be a non-empty string; ignored`);
    }
  }

  const dirLimit = raw['dirLimitBytes'];
  if (dirLimit !== undefined) {
    if (isPositiveInteger(dirLimit)) {
      config.dirLimitBytes = dirLimit;
    } else {
      diagnostics.push(`MCP config field "dirLimitBytes" must be a positive integer; ignored`);
    }
  }

  const maxResidentDocs = raw['maxResidentDocs'];
  if (maxResidentDocs !== undefined) {
    if (isPositiveInteger(maxResidentDocs)) {
      config.maxResidentDocs = maxResidentDocs;
    } else {
      diagnostics.push(`MCP config field "maxResidentDocs" must be a positive integer; ignored`);
    }
  }

  return { config, diagnostics };
}
