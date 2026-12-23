/**
 * 依赖与源码层面的引擎无关性检查。
 *
 * 「不依赖日志引擎」不能只靠行为测试反推——依赖清单里多一个引擎绑定、
 * 源码里多一处引擎调用，都是行为测试看不见的耦合。故此处直接查清单与源码。
 */
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, it } from 'node:test';

const here = path.dirname(fileURLToPath(import.meta.url));
const projectRoot = path.resolve(here, '..', '..');
const srcRoot = path.join(projectRoot, 'src');

/** 递归列出源文件。 */
function listSourceFiles(dir: string): string[] {
  const files: string[] = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      files.push(...listSourceFiles(full));
    } else if (entry.name.endsWith('.ts')) {
      files.push(full);
    }
  }
  return files;
}

describe('依赖清单的绑定面收敛', () => {
  const manifest = JSON.parse(
    fs.readFileSync(path.join(projectRoot, 'package.json'), 'utf8'),
  ) as {
    dependencies?: Record<string, string>;
    devDependencies?: Record<string, string>;
  };

  it('FFI 绑定只有 koffi，且按精确版本锁定', () => {
    const all = { ...(manifest.dependencies ?? {}), ...(manifest.devDependencies ?? {}) };
    const bindings = Object.keys(all).filter((name) =>
      /logcat\.exe|logcore|ffi|koffi|native|rust|node-pty|ref-napi/i.test(name),
    );

    assert.deepEqual(bindings, ['koffi'], '引擎 FFI 绑定只允许 koffi');
    assert.equal(all['koffi'], '3.3.8');
  });

  it('SDK 与模式校验库按精确版本锁定', () => {
    const deps = manifest.dependencies ?? {};
    assert.equal(deps['@modelcontextprotocol/server'], '2.4.0');
    assert.equal(deps.zod, '4.6.7');
    for (const version of Object.values(deps)) {
      assert.doesNotMatch(version, /[\^~><*]/, '依赖应锁定精确版本');
    }
  });

  it('不引入 lint 框架与格式化工具', () => {
    const all = { ...(manifest.dependencies ?? {}), ...(manifest.devDependencies ?? {}) };
    const lintTools = Object.keys(all).filter((name) =>
      /eslint|prettier|biome|standard|oxlint|stylelint/i.test(name),
    );

    assert.deepEqual(lintTools, []);
  });
});

describe('源码的引擎与文件系统访问收敛', () => {
  /**
   * 文件系统访问白名单（相对 src/）：
   * - version.ts：只读工程自身清单的版本字段；
   * - logcore/discovery.ts：解析 logcore.dll 的落点（显式路径/环境变量/vendor/开发树）；
   * - logcore/package-root.ts：定位承载 package.json 的工程根（部署目录）；
   * - logcore/config.ts：读取部署目录下的可选配置文件；
   * - logcore/file-proxy.ts：读取界面宿主的设置存储（与 C# schema 同源）；
   * - logcore/storage-roots.ts：解析缓存/配置/临时产物落点，并探测目录可写性；
   * - docs/manager.ts：源文件 stat（size/mtimeMs 身份比对，只读）。
   * - tools/info.ts：缓存目录占用的只读遍历（info 自述，mcp-hygiene-close-schema-info）。
   * - search-config.ts：读取 rgsearch 允许根/排除/超时配置文件 search.json，并在文件缺失时写出内置缺省（越界路径 stat 探测）。
   * - tools/dirscan.ts：目录扫描的路径预检（stat）与超时候选路径的只读枚举（readdir，不读内容、不跟随符号链接；mcp-query-surface-batch）。
   * 其余源码不得触碰文件系统——IO 一律经引擎或上述入口。
   */
  const fsAllowlist = new Set([
    'version.ts',
    'tools/info.ts',
    'tools/dirscan.ts',
    'logcore/discovery.ts',
    'logcore/package-root.ts',
    'logcore/config.ts',
    'logcore/file-proxy.ts',
    'logcore/storage-roots.ts',
    'docs/manager.ts',
    'search-config.ts',
  ]);

  it('文件系统访问只出现在白名单入口', () => {
    const files = listSourceFiles(srcRoot);
    assert.ok(files.length > 0);

    for ( const file of files) {
      const text = fs.readFileSync(file, 'utf8');
      const relative = path.relative(srcRoot, file).replace(/\\/g, '/');
      const usesFs = /from ['"]node:(fs|fs\/promises)['"]/.test(text);

      if (!usesFs) {
        continue;
      }
      assert.ok(
        fsAllowlist.has(relative),
        `${relative} 引用了 node:fs，但不在白名单内（IO 必须收敛到引擎或白名单入口）`,
      );
    }
  });

  it('版本读取处仍然只读工程清单', () => {
    const text = fs.readFileSync(path.join(srcRoot, 'version.ts'), 'utf8');
    assert.doesNotMatch(text, /koffi|ffi|dlopen/i);
    assert.match(text, /'package\.json'/);
    const literals = [...text.matchAll(/'([^']*\.[A-Za-z0-9]+)'/g)].map((m) => m[1] ?? '');
    for (const literal of literals) {
      assert.equal(literal, 'package.json');
    }
  });

  it('koffi 与 dll 引用只出现在 logcore 模块内', () => {
    for (const file of listSourceFiles(srcRoot)) {
      const relative = path.relative(srcRoot, file).replace(/\\/g, '/');
      const text = fs.readFileSync(file, 'utf8');
      const inLogcoreModule = relative.startsWith('logcore/');

      if (inLogcoreModule) {
        continue;
      }
      // logcore 模块之外不得直接触碰 FFI 或引擎 dll；引擎交互只经 facade。
      assert.doesNotMatch(
        text,
        /\bkoffi\b|dlopen|logcore\.dll|LoadLibrary/i,
        `${relative} 不应直接引用 FFI 绑定（引擎访问须经 src/logcore facade）`,
      );
    }
  });

  it('源码不读取引擎产出的日志数据文件', () => {
    for (const file of listSourceFiles(srcRoot)) {
      const text = fs.readFileSync(file, 'utf8');
      assert.doesNotMatch(text, /\.log['"`]/, `${path.basename(file)} 不应读取日志文件`);
    }
  });
});
