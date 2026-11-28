import { existsSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

/** 引擎动态库文件名（win-x64 cdylib）。 */
const DLL_NAME = 'logcore.dll';

/** 引擎可用的显式指定途径：调用方传入路径 > 环境变量 > vendor 目录 > 开发树回退。 */
export type DllSource = 'explicit' | 'env' | 'vendor' | 'devtree';

export interface DllResolution {
  /** 解析到的绝对路径；全部落空时为 null。 */
  path: string | null;
  /** 命中的途径；未命中为 null。 */
  source: DllSource | null;
}

/**
 * 自模块文件位置向上找 `package.json`（name 匹配）确定工程根。
 *
 * 构建产物在 `dist/` 下，直接数层数会随布局漂移；以清单为准。
 * 找不到时返回 null（例如产物被搬出工程目录的部署形态）。
 */
function findPackageRoot(startDir: string): string | null {
  let dir = startDir;
  for (let depth = 0; depth < 8; depth += 1) {
    const candidate = join(dir, 'package.json');
    if (existsSync(candidate)) {
      try {
        const parsed = JSON.parse(readFileSync(candidate, 'utf8')) as { name?: string };
        if (parsed.name === 'logcat-mcp') {
          return dir;
        }
      } catch {
        // 清单损坏则继续向上，交给更外层判断。
      }
    }
    const parent = dirname(dir);
    if (parent === dir) return null;
    dir = parent;
  }
  return null;
}

/**
 * 解析引擎动态库路径（design D2）。
 *
 * 顺序镜像 C# `Next.Interop` 先例：显式路径 → 环境变量 `LOGCAT_LOGCORE_DLL`
 * → 工程内 `vendor/`（发布形态预留）→ 开发树回退（自工程根向上找
 * `logcore/target/{release,debug}`）。全部落空返回 null，由调用方决定降级。
 *
 * `explicit` 仅供测试接线与高级部署使用；常规进程不带参调用即可。
 */
export function resolveDllPath(explicit?: string): DllResolution {
  if (explicit !== undefined && explicit !== '') {
    return { path: explicit, source: 'explicit' };
  }

  const fromEnv = process.env.LOGCAT_LOGCORE_DLL;
  if (fromEnv !== undefined && fromEnv !== '') {
    return { path: fromEnv, source: 'env' };
  }

  const moduleDir = dirname(fileURLToPath(import.meta.url));
  const packageRoot = findPackageRoot(moduleDir);
  if (packageRoot !== null) {
    const vendor = join(packageRoot, 'vendor', DLL_NAME);
    if (existsSync(vendor)) {
      return { path: vendor, source: 'vendor' };
    }
  }

  // 开发树回退：自工程根（或模块目录，兜底）向上逐层找 Rust 产物目录。
  let dir = packageRoot ?? moduleDir;
  for (let depth = 0; depth < 8; depth += 1) {
    for (const profile of ['release', 'debug']) {
      const candidate = join(dir, 'logcore', 'target', profile, DLL_NAME);
      if (existsSync(candidate)) {
        return { path: candidate, source: 'devtree' };
      }
    }
    const parent = dirname(dir);
    if (parent === dir) break;
    dir = parent;
  }

  return { path: null, source: null };
}
