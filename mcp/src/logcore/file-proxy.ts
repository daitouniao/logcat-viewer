/**
 * 文件代理配置复用（change next-file-proxy / spec mcp/log-access）。
 *
 * 设置文件与图形界面宿主同源：读取 `next-settings.json` 的 `FileProxy` 节
 * （PascalCase，与 C# NextSettingsStore 一致）。发现顺序：
 * 环境变量 `LOGCAT_MCP_SETTINGS_FILE` → `config.json` 的 `settingsPath`
 * → `<用户应用数据目录>/logcat-next/next-settings.json`。
 * 每次打开读取，不缓存；缺失、不可读或损坏一律按关闭处理，绝不阻断打开。
 */
import { readFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { isAbsolute, join } from 'node:path';

import type { McpConfig } from './config.js';

/** 显式指定设置文件路径的环境变量。 */
export const FILE_PROXY_SETTINGS_ENV = 'LOGCAT_MCP_SETTINGS_FILE';

/** 与 core 的 PIPE_NAME_MAX_LEN 一致。 */
export const MAX_PIPE_NAME_LENGTH = 256;

/** 未配置拉起超时时的默认值（毫秒）。 */
export const DEFAULT_LAUNCH_TIMEOUT_MS = 5000;

export type FileProxyMode = 'off' | 'on' | 'auto';

/** 解析后的文件代理配置；关闭时其余字段无意义。 */
export interface FileProxySettings {
  mode: FileProxyMode;
  pipeName: string;
  launchFile: string;
  launchArgs: string[];
  launchTimeoutMs: number;
}

/** 关闭模式（缺失 / 损坏 / 未配置的兜底值）。 */
export const OFF_FILE_PROXY: FileProxySettings = {
  mode: 'off',
  pipeName: '',
  launchFile: '',
  launchArgs: [],
  launchTimeoutMs: DEFAULT_LAUNCH_TIMEOUT_MS,
};

/** 只认精确小写取值；其余（含大小写、空白变体与空值）一律回退关闭。 */
export function parseFileProxyMode(raw: unknown): FileProxyMode {
  if (raw === 'on') return 'on';
  if (raw === 'auto') return 'auto';
  return 'off';
}

/** 非空、不含路径分隔符、派生名（`<基础名>-<pid>`）不超长。 */
export function isValidPipeName(pipeName: unknown): pipeName is string {
  if (typeof pipeName !== 'string' || pipeName.trim() === '') return false;
  if (pipeName.includes('\\') || pipeName.includes('/')) return false;
  const pidDigits = String(process.pid).length;
  return pipeName.length <= MAX_PIPE_NAME_LENGTH - 1 - pidDigits;
}

/**
 * 参数模板分词：空白分隔，半角双引号内的空白不切分（引号剥除）。
 * `{pipe}` 占位符原样保留，由引擎替换（宿主不重复处理）。
 */
export function tokenizeLaunchArgs(template: unknown): string[] {
  if (typeof template !== 'string' || template.trim() === '') return [];
  const tokens: string[] = [];
  let current = '';
  let inQuotes = false;
  let hasContent = false;
  for (const ch of template) {
    if (ch === '"') {
      inQuotes = !inQuotes;
      hasContent = true;
      continue;
    }
    if (!inQuotes && /\s/.test(ch)) {
      if (hasContent || current !== '') {
        tokens.push(current);
        current = '';
        hasContent = false;
      }
      continue;
    }
    current += ch;
    hasContent = true;
  }
  if (hasContent || current !== '') tokens.push(current);
  return tokens;
}

/** 发现设置文件路径；固定位置兜底总是有值。 */
export function resolveSettingsFilePath(
  configDir: string,
  config: McpConfig,
  env: NodeJS.ProcessEnv = process.env,
): string {
  const explicit = env[FILE_PROXY_SETTINGS_ENV];
  if (typeof explicit === 'string' && explicit !== '') {
    return explicit;
  }
  const fromConfig = config.settingsPath;
  if (typeof fromConfig === 'string' && fromConfig !== '') {
    return isAbsolute(fromConfig) ? fromConfig : join(configDir, fromConfig);
  }
  const appData = env['LOCALAPPDATA'] ?? join(homedir(), 'AppData', 'Local');
  return join(appData, 'logcat-next', 'next-settings.json');
}

/** 解析设置文档（C# schema）；任何结构/类型异常都按关闭处理。 */
export function parseFileProxySettings(document: unknown): FileProxySettings {
  if (typeof document !== 'object' || document === null || Array.isArray(document)) {
    return OFF_FILE_PROXY;
  }
  const raw = (document as Record<string, unknown>)['FileProxy'];
  if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
    return OFF_FILE_PROXY;
  }
  const section = raw as Record<string, unknown>;
  const mode = parseFileProxyMode(section['Mode']);
  if (mode === 'off') return OFF_FILE_PROXY;

  const pipeName = section['PipeName'];
  if (!isValidPipeName(pipeName)) {
    // 配置不完整（开启/自动但缺合法管道名）一律按关闭处理。
    return OFF_FILE_PROXY;
  }
  const launchFile = typeof section['LaunchFile'] === 'string' ? section['LaunchFile'] : '';
  const timeout = section['LaunchTimeoutMs'];
  return {
    mode,
    pipeName,
    launchFile,
    launchArgs: tokenizeLaunchArgs(section['LaunchArgs']),
    launchTimeoutMs:
      typeof timeout === 'number' && Number.isInteger(timeout) && timeout > 0
        ? timeout
        : DEFAULT_LAUNCH_TIMEOUT_MS,
  };
}

/** 每次打开读取设置文件；缺失、不可读或解析失败按关闭处理（不抛错）。 */
export function readFileProxySettings(
  configDir: string,
  config: McpConfig,
  env: NodeJS.ProcessEnv = process.env,
): FileProxySettings {
  const file = resolveSettingsFilePath(configDir, config, env);
  try {
    return parseFileProxySettings(JSON.parse(readFileSync(file, 'utf8')));
  } catch {
    return OFF_FILE_PROXY;
  }
}

/** 设置 → 打开请求的 mode 与 proxy 节；关闭用固定占位形状（不随设置变化）。 */
export function toOpenRequestProxy(settings: FileProxySettings): {
  mode: 'Off' | 'On' | 'Auto';
  proxy: Record<string, unknown>;
} {
  if (settings.mode === 'off') {
    return {
      mode: 'Off',
      proxy: {
        pipeName: 'logcat-mcp-fileproxy',
        launchFile: 'logcat-mcp-fileproxy.exe',
        launchTimeoutMs: 3000,
      },
    };
  }
  const proxy: Record<string, unknown> = {
    pipeName: settings.pipeName,
    launchFile: settings.launchFile,
    launchTimeoutMs: settings.launchTimeoutMs,
  };
  if (settings.launchArgs.length > 0) {
    // 原始模板 tokens：{pipe} 替换与 --pipe 追加由引擎完成。
    proxy['launchArgs'] = settings.launchArgs;
  }
  return { mode: settings.mode === 'on' ? 'On' : 'Auto', proxy };
}
