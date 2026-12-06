import { existsSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { findPackageRoot } from './package-root.js';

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
 * 开发树回退的产物档位顺序（design D4）：调试档优先。
 *
 * 调试产物随每次 `cargo build` 更新，是本地开发的默认构建档；发布档是跨
 * change 复用的本地缓存目录，只有显式 `cargo build --release` 才更新，容易
 * 与当前源码不同代（引擎页布局版本升级而发布产物未重建时，宿主解码器与
 * 引擎不同代，数据访问直接失败）。
 */
export const DEVTREE_PROFILE_ORDER = ['debug', 'release'] as const;

/**
 * 开发树回退的目录遍历：从给定根目录逐层向上找产物目录，档位按
 * `DEVTREE_PROFILE_ORDER` 优先。
 *
 * 抽成独立函数是为了让「两档位并存时命中哪一档」可在用例中确定断言——
 * 直接走文件系统依赖真实产物布局，断言不可靠。
 *
 * @param roots 起点目录（工程根，兜底为模块目录）
 * @param exists 存在性判定（默认用文件系统；测试可注入）
 * @param maxDepth 向上查找的最大层数
 */
export function findDevtreeDll(
  roots: string[],
  exists: (candidate: string) => boolean = existsSync,
  maxDepth = 8,
): string | null {
  for (const root of roots) {
    let dir = root;
    for (let depth = 0; depth < maxDepth; depth += 1) {
      for (const profile of DEVTREE_PROFILE_ORDER) {
        const candidate = join(dir, 'logcore', 'target', profile, DLL_NAME);
        if (exists(candidate)) {
          return candidate;
        }
      }
      const parent = dirname(dir);
      if (parent === dir) break;
      dir = parent;
    }
  }
  return null;
}

/**
 * 解析引擎动态库路径（design D2）。
 *
 * 顺序镜像 C# `Next.Interop` 先例：显式路径 → 环境变量 `LOGCAT_LOGCORE_DLL`
 * → 工程内 `vendor/`（发布形态预留）→ 开发树回退（自工程根向上找
 * `logcore/target/{debug,release}`，调试档优先）。全部落空返回 null，
 * 由调用方决定降级。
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
  // 档位顺序：调试档优先（design D4，理由见 DEVTREE_PROFILE_ORDER）。
  const roots = packageRoot !== null ? [packageRoot, moduleDir] : [moduleDir];
  const devtree = findDevtreeDll(roots);
  if (devtree !== null) {
    return { path: devtree, source: 'devtree' };
  }

  return { path: null, source: null };
}
