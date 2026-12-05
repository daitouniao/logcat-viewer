/**
 * 存储根解析（design D1）。
 *
 * 与同仓其它宿主一致：文件写在自身部署目录内。缓存目录优先取部署目录下的
 * `cache/` 子目录，该位置不可写时回退到用户应用数据目录下的同名目录；
 * 配置目录为部署目录本身；临时产物目录固定在系统临时目录下（不随部署目录
 * 迁移——core 的维护会顺带清 `%TEMP%` 下的采集残留）。
 *
 * 解析结果在进程内缓存一次：同一次运行内保持稳定，不因后续目录变化而改变。
 */
import { mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { readConfig, type McpConfig } from './config.js';
import { findPackageRoot } from './package-root.js';

/** 缓存目录的环境变量覆盖（测试隔离与多实例分目录用）。 */
export const CACHE_DIR_ENV = 'LOGCAT_MCP_CACHE_DIR';

/** 用户应用数据目录下的缓存目录名（兜底落位）。 */
const APP_DATA_DIR_NAME = 'logcat-mcp';

/** 缓存目录的来源（诊断用）。 */
export type CacheDirSource = 'env' | 'config' | 'deploy' | 'appdata';

/** 存储根：缓存、配置、临时产物三处落位。 */
export interface StorageRoots {
  /** 缓存目录：侧车与维护的落点。 */
  cacheDir: string;
  /** 配置目录：承载 `config.json` 的部署目录。 */
  configDir: string;
  /** 临时产物目录：固定在系统临时目录下。 */
  tempDir: string;
  /** 缓存目录的来源（诊断用）。 */
  cacheDirSource: CacheDirSource;
  /** 配置文件取值（容量上限等）。 */
  config: McpConfig;
  /** 诊断信息（配置文件解析问题等）。 */
  diagnostics: string[];
}

/** 探测目录是否可写：建目录 + 写探针文件；失败即视为不可写。 */
export function isWritableDir(dir: string): boolean {
  try {
    mkdirSync(dir, { recursive: true });
    const probe = join(dir, `.write-probe-${process.pid}`);
    writeFileSync(probe, '');
    rmSync(probe, { force: true });
    return true;
  } catch {
    return false;
  }
}

/**
 * 部署目录定位：承载 `package.json` 的目录。
 *
 * 判据与 dll 发现同源（`package-root.ts`）；找不到清单时回退到构建产物的
 * 上上级目录（`dist/src/…` → 工程根），保证解析不依赖清单存在。
 */
export function resolveDeployDir(moduleDir: string): string {
  const packageRoot = findPackageRoot(moduleDir);
  if (packageRoot !== null) return packageRoot;
  return dirname(dirname(moduleDir));
}

/**
 * 解析存储根。
 *
 * 缓存目录的取值优先级：环境变量覆盖 → 配置文件覆盖 → 部署目录下的
 * `cache/`（可写时）→ 用户应用数据目录下的同名目录。
 */
export function resolveStorageRoots(
  options: { deployDir?: string; env?: NodeJS.ProcessEnv } = {},
): StorageRoots {
  const env = options.env ?? process.env;
  const moduleDir = dirname(fileURLToPath(import.meta.url));
  const deployDir = options.deployDir ?? resolveDeployDir(moduleDir);

  const { config, diagnostics } = readConfig(deployDir);

  const fromEnv = env[CACHE_DIR_ENV];
  const fromConfig = config.cacheDir;

  let cacheDir: string;
  let cacheDirSource: CacheDirSource;
  if (typeof fromEnv === 'string' && fromEnv !== '') {
    cacheDir = fromEnv;
    cacheDirSource = 'env';
  } else if (typeof fromConfig === 'string' && fromConfig !== '') {
    cacheDir = fromConfig;
    cacheDirSource = 'config';
  } else {
    const deployCache = join(deployDir, 'cache');
    if (isWritableDir(deployCache)) {
      cacheDir = deployCache;
      cacheDirSource = 'deploy';
    } else {
      const appData = env['LOCALAPPDATA'] ?? tmpdir();
      cacheDir = join(appData, APP_DATA_DIR_NAME, 'cache');
      cacheDirSource = 'appdata';
    }
  }

  return {
    cacheDir,
    configDir: deployDir,
    tempDir: join(tmpdir(), APP_DATA_DIR_NAME),
    cacheDirSource,
    config,
    diagnostics,
  };
}
