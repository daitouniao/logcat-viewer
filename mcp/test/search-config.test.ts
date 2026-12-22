/**
 * rgsearch 搜索配置装载契约测试（change `rgsearch-config-bootstrap`，不依赖引擎）。
 *
 * 覆盖：缺省配置内置且写出内容与回落值同源、文件缺失时自动写出（进程内每路径
 * 一次）、既有文件不被改写、存在但不可读时不写出不改写、写出失败不阻断、
 * 环境变量显式指定路径缺失时不创建文件。
 */
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, mkdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { describe, it } from 'node:test';

import {
  BUILTIN_DEFAULT_EXCLUDES,
  DEFAULT_SEARCH_TIMEOUT_MS,
  loadSearchConfig,
  loadSearchConfigFrom,
  serializeBuiltinDefaultConfig,
} from '../src/search-config.js';

/** 内置缺省的期望值（与实现同源比对，不做字面量复制以外的推断）。 */
function expectedDefaults(): {
  allowRoots: string[];
  defaultExcludes: string[];
  timeoutMs: number;
} {
  return {
    allowRoots: [],
    defaultExcludes: [...BUILTIN_DEFAULT_EXCLUDES],
    timeoutMs: DEFAULT_SEARCH_TIMEOUT_MS,
  };
}

/** 临时目录 + 清理（每个用例独立落位，避免触碰开发树）。 */
function withTempDir(run: (dir: string) => void): void {
  const dir = mkdtempSync(join(tmpdir(), 'logcat-mcp-searchcfg-'));
  try {
    run(dir);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

/** 捕获标准错误通道输出（诊断只走 stderr 的契约口径）。 */
function captureStderr(run: () => void): string {
  const original = process.stderr.write;
  let captured = '';
  process.stderr.write = ((chunk: unknown) => {
    captured += String(chunk);
    return true;
  }) as typeof process.stderr.write;
  try {
    run();
  } finally {
    process.stderr.write = original;
  }
  return captured;
}

describe('rgsearch 搜索配置装载', () => {
  it('文件缺失时写出内置缺省，写出内容与回落值一致', () => {
    withTempDir((dir) => {
      const file = join(dir, 'search.json');
      const config = loadSearchConfigFrom(file, { writeWhenMissing: true });

      assert.equal(existsSync(file), true, '缺失时应写出配置文件');
      assert.deepEqual(config, expectedDefaults(), '装载结果取内置缺省');
      assert.equal(readFileSync(file, 'utf8'), serializeBuiltinDefaultConfig(), '写出内容与内置缺省同源');
      assert.deepEqual(JSON.parse(readFileSync(file, 'utf8')), expectedDefaults(), '写出内容三键齐全');
    });
  });

  it('同一路径进程内只写一次：删除后不再重新生成', () => {
    withTempDir((dir) => {
      const file = join(dir, 'search.json');
      loadSearchConfigFrom(file, { writeWhenMissing: true });
      assert.equal(existsSync(file), true);

      rmSync(file);
      const config = loadSearchConfigFrom(file, { writeWhenMissing: true });
      assert.equal(existsSync(file), false, '进程内不重复写出');
      assert.deepEqual(config, expectedDefaults());
    });
  });

  it('既有配置文件不被改写，按用户取值生效', () => {
    withTempDir((dir) => {
      const file = join(dir, 'search.json');
      const original = `${JSON.stringify({ allowRoots: [dir], timeoutMs: 1234 }, null, 2)}\n`;
      writeFileSync(file, original, 'utf8');

      const config = loadSearchConfigFrom(file, { writeWhenMissing: true });
      assert.equal(readFileSync(file, 'utf8'), original, '既有文件字节不变');
      assert.deepEqual(config.allowRoots, [dir], '按用户填写的允许根生效');
      assert.equal(config.timeoutMs, 1234);
      assert.deepEqual(config.defaultExcludes, BUILTIN_DEFAULT_EXCLUDES, '缺项回落内置排除清单');
    });
  });

  it('文件存在但不可读：不写出、不改写，按缺省继续并诊断', () => {
    withTempDir((dir) => {
      const file = join(dir, 'search.json');
      // 同名目录：存在但读取抛错，用于覆盖「存在但不可读」分支。
      mkdirSync(file);

      let config = expectedDefaults();
      const stderr = captureStderr(() => {
        config = loadSearchConfigFrom(file, { writeWhenMissing: true });
      });

      assert.equal(statSync(file).isDirectory(), true, '既有条目保持原状（未被写出覆盖）');
      assert.deepEqual(config, expectedDefaults(), '按内置缺省继续');
      assert.match(stderr, /could not be read/, 'stderr 点明读取失败');
    });
  });

  it('写出失败不阻断：按缺省继续并诊断', () => {
    withTempDir((dir) => {
      const file = join(dir, 'absent-subdir', 'search.json');

      let config = expectedDefaults();
      const stderr = captureStderr(() => {
        config = loadSearchConfigFrom(file, { writeWhenMissing: true });
      });

      assert.equal(existsSync(file), false);
      assert.deepEqual(config, expectedDefaults(), '不抛错，按缺省执行');
      assert.match(stderr, /could not write the built-in default config/, 'stderr 点明写出失败');
    });
  });

  it('环境变量显式指定的路径缺失时不创建文件', () => {
    withTempDir((dir) => {
      const file = join(dir, 'absent.json');
      const previous = process.env['LOGCAT_MCP_SEARCH_CONFIG'];
      process.env['LOGCAT_MCP_SEARCH_CONFIG'] = file;
      try {
        const config = loadSearchConfig();
        assert.equal(existsSync(file), false, '显式指定路径不自动创建');
        assert.deepEqual(config, expectedDefaults());
      } finally {
        if (previous === undefined) {
          delete process.env['LOGCAT_MCP_SEARCH_CONFIG'];
        } else {
          process.env['LOGCAT_MCP_SEARCH_CONFIG'] = previous;
        }
      }
    });
  });

  it('非法 JSON 回落缺省并诊断', () => {
    withTempDir((dir) => {
      const file = join(dir, 'search.json');
      writeFileSync(file, '{ not json', 'utf8');

      let config = expectedDefaults();
      const stderr = captureStderr(() => {
        config = loadSearchConfigFrom(file, { writeWhenMissing: true });
      });

      assert.deepEqual(config, expectedDefaults());
      assert.equal(readFileSync(file, 'utf8'), '{ not json', '非法内容不被改写');
      assert.match(stderr, /not valid JSON/);
    });
  });
});
