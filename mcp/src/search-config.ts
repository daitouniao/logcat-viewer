/**
 * rgsearch 搜索配置（change `rgsearch-robustness`）。
 *
 * 配置文件 `search.json` 落位于部署根（dist 的父目录，与 dist/、vendor/ 平级），
 * 由用户编辑维护；逐调用热加载（编辑保存即生效，无需重启服务端）。
 * 允许根未配置或为空 → rgsearch 整体禁用（BREAKING，见 proposal）。
 * 单项取值非法时逐项回落缺省并经标准错误输出诊断，不致启动或调用失败。
 */
import { existsSync, readFileSync, realpathSync, statSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

import { ToolError } from './tool-error.js';
import { ToolErrorCode } from './contract.js';

/** 缺省超时（毫秒）：配置缺项或非法时的回落值。 */
export const DEFAULT_SEARCH_TIMEOUT_MS = 20_000;

/**
 * 内置缺省排除模式（rg glob 口径，常见编译产物目录）。
 * 配置缺项或非法时回落到此清单；用户可在配置文件中增减覆盖。
 */
export const BUILTIN_DEFAULT_EXCLUDES = [
  'node_modules/**',
  'target/**',
  'dist/**',
  'build/**',
  'bin/**',
  'obj/**',
  'out/**',
  '.git/**',
  '.svn/**',
  '.hg/**',
  '.idea/**',
  '.vs/**',
  '__pycache__/**',
  '*.pyc',
];

/** rgsearch 服务端策略配置（每次调用重新读取）。 */
export interface SearchConfig {
  /** 允许根白名单（空 = rgsearch 整体禁用）。 */
  allowRoots: string[];
  /** 缺省排除模式列表（注入目录形态搜索的 glob 排除）。 */
  defaultExcludes: string[];
  /** 搜索超时时限（毫秒），随每次搜索下发给引擎。 */
  timeoutMs: number;
}

/**
 * 内置缺省策略（design D1）：自动写出的文件内容与各项回落值都取自这里，
 * 避免「写出来的」与「回落到的」两套定义漂移。
 */
function defaultConfig(): SearchConfig {
  return {
    allowRoots: [],
    defaultExcludes: [...BUILTIN_DEFAULT_EXCLUDES],
    timeoutMs: DEFAULT_SEARCH_TIMEOUT_MS,
  };
}

/** 序列化内置缺省配置（固定键序、两空格缩进、尾换行，design D4）。 */
export function serializeBuiltinDefaultConfig(): string {
  return `${JSON.stringify(defaultConfig(), null, 2)}\n`;
}

/** 逐项校验辅助：数组元素全为非空字符串时返回过滤后的副本，否则 null。 */
function stringArray(value: unknown): string[] | null {
  if (!Array.isArray(value)) return null;
  const items = value.filter((v): v is string => typeof v === 'string' && v.length > 0);
  return items.length === value.length ? items : null;
}

/** 单条诊断到标准错误（server-shell 契约：诊断只走 stderr，不污染协议流）。 */
function diagnostic(message: string): void {
  process.stderr.write(`[logcat-mcp] search.json: ${message}\n`);
}

/** 解析并校验配置对象：非法项逐项回落缺省并诊断（design D5）。 */
function parseConfig(raw: unknown): SearchConfig {
  const config: SearchConfig = {
    allowRoots: [],
    defaultExcludes: BUILTIN_DEFAULT_EXCLUDES,
    timeoutMs: DEFAULT_SEARCH_TIMEOUT_MS,
  };
  if (typeof raw !== 'object' || raw === null) {
    diagnostic('content is not a JSON object; all search policy falls back to defaults');
    return config;
  }
  const obj = raw as Record<string, unknown>;

  const allowRoots = stringArray(obj['allowRoots']);
  if (allowRoots !== null) {
    config.allowRoots = allowRoots;
  } else {
    // 数组缺失按「未配置」口径（禁用）；类型不符则逐项诊断后按空处理。
    if (obj['allowRoots'] !== undefined) {
      diagnostic('"allowRoots" is not an array of non-empty strings; treated as empty (rgsearch disabled)');
    }
    config.allowRoots = [];
  }

  const excludes = stringArray(obj['defaultExcludes']);
  if (excludes !== null) {
    config.defaultExcludes = excludes;
  } else {
    if (obj['defaultExcludes'] !== undefined) {
      diagnostic('"defaultExcludes" is not an array of non-empty strings; built-in exclusion list used');
    }
  }

  const timeout = obj['timeoutMs'];
  if (typeof timeout === 'number' && Number.isFinite(timeout) && timeout > 0) {
    config.timeoutMs = timeout;
  } else {
    if (timeout !== undefined) {
      diagnostic('"timeoutMs" must be a positive number; default timeout used');
    }
  }
  return config;
}

/** 缺省落位：部署根（dist 父目录）的 `search.json`。 */
function defaultConfigPath(): string {
  // 本模块编译产物位于 dist/src/（或 ts 源 src/）：dist 根 = dist/src 的父目录，
  // 部署根 = dist 根的父目录（search.json 与 dist/、vendor/ 平级）。
  const moduleDir = dirname(fileURLToPath(import.meta.url));
  const distRoot = dirname(moduleDir);
  const deployRoot = dirname(distRoot);
  return join(deployRoot, 'search.json');
}

/** 生效路径解析：环境变量显式指定优先，否则回落到部署根缺省落位。 */
function resolveConfigPath(): { file: string; explicit: boolean } {
  const fromEnv = process.env['LOGCAT_MCP_SEARCH_CONFIG'];
  if (fromEnv !== undefined && fromEnv !== '') {
    return { file: fromEnv, explicit: true };
  }
  return { file: defaultConfigPath(), explicit: false };
}

/** 已尝试过自动写出的路径（进程内每路径至多一次，design D2）。 */
const bootstrapAttempted = new Set<string>();

/**
 * 缺失时写出内置缺省配置（design D2/D3/D5）。
 *
 * 每路径只尝试一次，且只写不存在的文件：`wx` 旗标保证绝不覆盖已存在文件；
 * 写出失败只输出诊断并按缺省继续，不阻断服务端启动或调用。
 */
function bootstrapConfigFile(file: string): void {
  if (bootstrapAttempted.has(file)) return;
  bootstrapAttempted.add(file);
  try {
    writeFileSync(file, serializeBuiltinDefaultConfig(), { encoding: 'utf8', flag: 'wx' });
    diagnostic(`no config file found; wrote the built-in defaults to ${file}`);
  } catch (error) {
    // 并发下文件刚被创建：不覆盖，也不算写出失败。
    if ((error as NodeJS.ErrnoException).code === 'EEXIST') return;
    const detail = error instanceof Error ? error.message : String(error);
    diagnostic(`could not write the built-in default config (${detail}); continuing with built-in defaults`);
  }
}

/** 按指定路径装载配置；`writeWhenMissing` 决定文件不存在时是否写出内置缺省。 */
export function loadSearchConfigFrom(
  file: string,
  options: { writeWhenMissing?: boolean } = {},
): SearchConfig {
  if (!existsSync(file)) {
    if (options.writeWhenMissing === true) bootstrapConfigFile(file);
    return defaultConfig();
  }

  let text: string;
  try {
    text = readFileSync(file, 'utf8');
  } catch (error) {
    // 存在但不可读（design D7）：不写出、不改写，按缺省口径继续并诊断。
    const detail = error instanceof Error ? error.message : String(error);
    diagnostic(`file exists but could not be read (${detail}); using built-in defaults without touching the file`);
    return defaultConfig();
  }

  let raw: unknown;
  try {
    raw = JSON.parse(text);
  } catch {
    diagnostic('file is not valid JSON; all search policy falls back to defaults (rgsearch disabled)');
    return defaultConfig();
  }
  return parseConfig(raw);
}

/** 读取搜索配置（每次 rgsearch 调用调用一次；读取/解析失败按未配置口径）。 */
export function loadSearchConfig(): SearchConfig {
  const { file, explicit } = resolveConfigPath();
  // 环境变量属显式指定：进程不向调用方指定的位置创建文件（design D3）。
  return loadSearchConfigFrom(file, { writeWhenMissing: !explicit });
}

/** Windows 路径比对统一小写（大小写不敏感文件系统）。 */
function normForCompare(p: string): string {
  return process.platform === 'win32' ? p.toLowerCase() : p;
}

/** target 是否落在 root 内（含 root 本身；词法形态比对）。 */
function insideRoot(target: string, root: string): boolean {
  const t = normForCompare(target);
  const r = normForCompare(root);
  return t === r || t.startsWith(r.endsWith(sep) ? r : r + sep);
}

function disabledMessage(): string {
  return (
    'rgsearch is disabled because no search allow-roots are configured (this is not a path or pattern error). ' +
    'To enable it, edit the search config file "search.json" at the server deployment root (next to the dist directory) ' +
    'and set "allowRoots" to a list of directory paths that searches may access, then retry the same call - ' +
    'configuration changes take effect immediately without restarting the server. ' +
    'If that file does not exist yet, the server writes a default one there when it first loads the configuration ' +
    '(its "allowRoots" is empty, so the tool stays disabled until you fill it in).'
  );
}

function deniedMessage(pathInput: string, allowRoots: string[]): string {
  return (
    `path "${pathInput}" is outside the configured search allow-roots [${allowRoots.join(', ')}]. ` +
    'Pick a path inside one of the listed roots, or edit "allowRoots" in the search config file ' +
    '"search.json" at the server deployment root - changes take effect on retry without restarting the server. ' +
    'The server creates that file with built-in defaults when it is missing.'
  );
}

/**
 * 允许根两步规范化校验（design D4）：
 * 第一步词法规范化（解析相对段）后与白名单比对——越界在触碰文件系统之前拒绝
 * （避免通过错误差异探测白名单外路径的存在性）；第二步仅对白名单内的目标做
 * 文件系统规范化（解析符号链接与真实大小写）再比对一次，防白名单内链接逃逸。
 * 目标不存在时跳过第二步，交由引擎按 NOT_FOUND 口径报错。
 */
export function assertPathAllowed(pathInput: string, config: SearchConfig): void {
  if (config.allowRoots.length === 0) {
    throw new ToolError(ToolErrorCode.PathForbidden, disabledMessage());
  }
  const target = resolve(pathInput);
  const rootsResolved = config.allowRoots.map((r) => resolve(r));
  const rootsReal = config.allowRoots.map((r) => {
    try {
      return realpathSync(r) as string;
    } catch {
      return null; // 白名单根不存在：保留词法形态比对（后挂目录场景）。
    }
  });

  const lexicallyAllowed =
    rootsResolved.some((r) => insideRoot(target, r)) ||
    rootsReal.some((r) => r !== null && insideRoot(target, r));
  if (!lexicallyAllowed) {
    throw new ToolError(ToolErrorCode.PathForbidden, deniedMessage(pathInput, config.allowRoots));
  }

  let targetReal: string | null = null;
  try {
    targetReal = realpathSync(target) as string;
  } catch {
    targetReal = null;
  }
  if (targetReal !== null) {
    const realAllowed =
      rootsReal.some((r) => r !== null && insideRoot(targetReal as string, r)) ||
      rootsResolved.some((r) => insideRoot(targetReal as string, r));
    if (!realAllowed) {
      throw new ToolError(ToolErrorCode.PathForbidden, deniedMessage(pathInput, config.allowRoots));
    }
  }
}

/** 路径是否为目录（不可达或不存在返回 null，交由引擎错误口径处理）。 */
export function statIsDirectory(pathInput: string): boolean | null {
  try {
    return statSync(pathInput).isDirectory();
  } catch {
    return null;
  }
}
