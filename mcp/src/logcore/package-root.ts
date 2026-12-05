/**
 * 工程根定位（自模块位置向上找 `package.json`）。
 *
 * 构建产物在 `dist/` 下，直接数层数会随布局漂移；以清单为准。
 * 找不到时返回 null（例如产物被搬出工程目录的部署形态）。
 */
import { existsSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';

/** 自模块文件位置向上找 `package.json`（name 匹配）确定工程根。 */
export function findPackageRoot(startDir: string): string | null {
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
