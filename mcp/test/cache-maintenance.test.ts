/**
 * 存储根与配置文件的单元用例（不依赖引擎 dll）。
 *
 * 覆盖 spec「缓存与配置的落位」「缓存容量上限」「配置文件的容错读取」：
 * 部署目录可用 / 不可用回退 / 临时目录恒在系统 temp、配置文件四种情形、
 * 以及缓存目录的取值优先级。
 */
import assert from 'node:assert/strict';
import { mkdtempSync, mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, describe, it } from 'node:test';

import {
  DEFAULT_DIR_LIMIT_BYTES,
  DEFAULT_ENTRY_LIMIT_BYTES,
  DEFAULT_MAX_RESIDENT_DOCS,
  readConfig,
} from '../src/logcore/config.js';
import {
  maintainDiagnostic,
  runStartupMaintain,
  type MaintainRunner,
} from '../src/logcore/maintain.js';
import { buildMaintainRequest } from '../src/logcore/maintain-request.js';
import {
  CACHE_DIR_ENV,
  resolveDeployDir,
  resolveStorageRoots,
} from '../src/logcore/storage-roots.js';

const tempRoots: string[] = [];

function tempRoot(prefix: string): string {
  const dir = mkdtempSync(path.join(tmpdir(), prefix));
  tempRoots.push(dir);
  return dir;
}

after(() => {
  for (const dir of tempRoots) {
    rmSync(dir, { recursive: true, force: true });
  }
});

describe('storage roots', () => {
  it('部署目录可写时缓存落在部署目录内，配置目录为部署目录本身', () => {
    const deploy = tempRoot('mcp-deploy-');
    const roots = resolveStorageRoots({ deployDir: deploy, env: {} });

    assert.equal(roots.cacheDir, path.join(deploy, 'cache'), '缓存目录取部署目录下的 cache 子目录');
    assert.equal(roots.configDir, deploy, '配置目录为部署目录本身');
    assert.equal(roots.cacheDirSource, 'deploy');
  });

  it('部署目录不可写时回退到用户应用数据目录下的同名缓存目录', () => {
    const deploy = tempRoot('mcp-deploy-ro-');
    const appData = tempRoot('mcp-appdata-');
    // 用只读文件占位父目录，使 mkdir 在其下失败。
    const blocked = path.join(deploy, 'cache');
    writeFileSync(blocked, 'not a directory');

    const roots = resolveStorageRoots({
      deployDir: deploy,
      env: { LOCALAPPDATA: appData },
    });

    assert.equal(roots.cacheDirSource, 'appdata', '不可写时回退到应用数据目录');
    assert.equal(roots.cacheDir, path.join(appData, 'logcat-mcp', 'cache'));
  });

  it('临时产物目录始终在系统临时目录下，与部署目录是否可写无关', () => {
    const deploy = tempRoot('mcp-deploy-temp-');
    const roots = resolveStorageRoots({ deployDir: deploy, env: {} });

    assert.ok(
      roots.tempDir.startsWith(path.resolve(tmpdir())),
      `临时产物目录应位于系统临时目录下，实际为 ${roots.tempDir}`,
    );
  });

  it('环境变量覆盖优先于部署目录', () => {
    const deploy = tempRoot('mcp-deploy-env-');
    const override = tempRoot('mcp-override-');
    const roots = resolveStorageRoots({
      deployDir: deploy,
      env: { [CACHE_DIR_ENV]: override },
    });

    assert.equal(roots.cacheDir, override, '环境变量覆盖优先');
    assert.equal(roots.cacheDirSource, 'env');
  });

  it('配置文件覆盖优先于部署目录', () => {
    const deploy = tempRoot('mcp-deploy-cfg-');
    const override = tempRoot('mcp-cfg-override-');
    writeFileSync(
      path.join(deploy, 'config.json'),
      JSON.stringify({ cacheDir: override }),
      'utf8',
    );

    const roots = resolveStorageRoots({ deployDir: deploy, env: {} });

    assert.equal(roots.cacheDir, override, '配置文件覆盖优先于部署目录');
    assert.equal(roots.cacheDirSource, 'config');
  });

  it('部署目录定位回退到构建产物的上上级目录', () => {
    const base = tempRoot('mcp-deploy-fallback-');
    const moduleDir = path.join(base, 'dist', 'src', 'logcore');
    mkdirSync(moduleDir, { recursive: true });

    const resolved = resolveDeployDir(moduleDir);

    assert.equal(resolved, path.join(base, 'dist'), '无清单时回退到 dist 的上级');
  });
});

describe('config file', () => {
  it('配置文件缺失时沿用默认值且不记诊断', () => {
    const deploy = tempRoot('mcp-cfg-missing-');
    const result = readConfig(deploy);

    assert.deepEqual(result.config, {}, '缺失时不产生取值');
    assert.deepEqual(result.diagnostics, [], '缺失是常态，不记诊断');
  });

  it('合法取值被全部采用', () => {
    const deploy = tempRoot('mcp-cfg-valid-');
    writeFileSync(
      path.join(deploy, 'config.json'),
      JSON.stringify({
        cacheDir: 'C:\\cache\\mcp',
        entryLimitBytes: 1024,
        dirLimitBytes: 2048,
      }),
      'utf8',
    );

    const result = readConfig(deploy);

    assert.equal(result.config.cacheDir, 'C:\\cache\\mcp');
    assert.equal(result.config.entryLimitBytes, 1024);
    assert.equal(result.config.dirLimitBytes, 2048);
    assert.deepEqual(result.diagnostics, []);
  });

  it('内容无法解析时整体回落默认值并记诊断', () => {
    const deploy = tempRoot('mcp-cfg-broken-');
    writeFileSync(path.join(deploy, 'config.json'), '{ not json', 'utf8');

    const result = readConfig(deploy);

    assert.deepEqual(result.config, {}, '无法解析时整体回落');
    assert.equal(result.diagnostics.length, 1, '记一条诊断');
    assert.match(result.diagnostics[0] ?? '', /could not be parsed/);
  });

  it('单字段非法时该字段单独回落，其余字段照常采用', () => {
    const deploy = tempRoot('mcp-cfg-partial-');
    writeFileSync(
      path.join(deploy, 'config.json'),
      JSON.stringify({ cacheDir: 'relative/path', entryLimitBytes: 4096, dirLimitBytes: 0 }),
      'utf8',
    );

    const result = readConfig(deploy);

    assert.equal(result.config.cacheDir, undefined, '相对路径不采用');
    assert.equal(result.config.entryLimitBytes, 4096, '合法字段照常采用');
    assert.equal(result.config.dirLimitBytes, undefined, '非正整数不采用');
    assert.equal(result.diagnostics.length, 2, '两个非法字段各记一条诊断');
  });

  it('默认上限取既定值', () => {
    assert.equal(DEFAULT_ENTRY_LIMIT_BYTES, 1 << 30);
    assert.equal(DEFAULT_DIR_LIMIT_BYTES, 1 << 30);
    assert.equal(DEFAULT_MAX_RESIDENT_DOCS, 4, '驻留文档数缺省上限');
  });

  it('maxResidentDocs：合法值采纳，0 / 负数 / 非整数回落并记诊断', () => {
    const accepted = tempRoot('mcp-cfg-docs-valid-');
    writeFileSync(path.join(accepted, 'config.json'), JSON.stringify({ maxResidentDocs: 2 }), 'utf8');
    const ok = readConfig(accepted);
    assert.equal(ok.config.maxResidentDocs, 2, '合法正整数照常采用');
    assert.deepEqual(ok.diagnostics, []);

    for (const invalid of [0, -1, 2.5, '3']) {
      const deploy = tempRoot('mcp-cfg-docs-invalid-');
      writeFileSync(
        path.join(deploy, 'config.json'),
        JSON.stringify({ maxResidentDocs: invalid, entryLimitBytes: 512 }),
        'utf8',
      );
      const result = readConfig(deploy);
      assert.equal(result.config.maxResidentDocs, undefined, `${String(invalid)} 不采用`);
      assert.equal(result.config.entryLimitBytes, 512, '非法字段不牵连同文件其它字段');
      assert.equal(result.diagnostics.length, 1);
      assert.match(result.diagnostics[0] ?? '', /maxResidentDocs/);
    }
  });
});

describe('maintain runner', () => {
  const input = { cacheDir: 'C:\\cache', tempDir: 'C:\\temp' };

  it('维护请求携带本次运行的目录，缺省上限不写入', () => {
    const request = JSON.parse(buildMaintainRequest(input.cacheDir, input.tempDir)) as Record<
      string,
      unknown
    >;

    assert.equal(request['cacheDir'], input.cacheDir);
    assert.equal(request['tempDir'], input.tempDir);
    assert.equal('entryLimitBytes' in request, false, '缺省上限不写入请求');
    assert.equal('dirLimitBytes' in request, false, '缺省上限不写入请求');
  });

  it('配置文件覆盖的上限写入维护请求', () => {
    const request = JSON.parse(
      buildMaintainRequest(input.cacheDir, input.tempDir, {
        entryLimitBytes: 1024,
        dirLimitBytes: 2048,
      }),
    ) as Record<string, unknown>;

    assert.equal(request['entryLimitBytes'], 1024);
    assert.equal(request['dirLimitBytes'], 2048);
  });

  it('引擎缺少维护入口时跳过维护且不抛错', async () => {
    const runner: MaintainRunner = { startupMaintain: async () => null };

    const outcome = await runStartupMaintain(runner, input);

    assert.equal(outcome.kind, 'skipped');
    assert.match(maintainDiagnostic(outcome), /skipped/, '诊断说明跳过原因');
  });

  it('维护调用失败时收敛为失败结果且不抛错', async () => {
    const runner: MaintainRunner = {
      startupMaintain: async () => {
        throw new Error('engine refused');
      },
    };

    const outcome = await runStartupMaintain(runner, input);

    assert.equal(outcome.kind, 'failed');
    assert.match(maintainDiagnostic(outcome), /failed.*engine refused/, '诊断含失败原因');
  });

  it('维护成功时结果含各项统计', async () => {
    const runner: MaintainRunner = {
      startupMaintain: async () => ({
        status: 'Ok',
        removedCorrupt: 1,
        removedTempWrites: 2,
        removedOrphans: 3,
        skippedInUse: 4,
        evicted: 5,
        kept: 6,
        freedBytes: 7,
      }),
    };

    const outcome = await runStartupMaintain(runner, input);

    assert.equal(outcome.kind, 'performed');
    const diagnostic = maintainDiagnostic(outcome);
    assert.match(diagnostic, /startup maintain Ok/);
    assert.match(diagnostic, /removedCorrupt=1/);
    assert.match(diagnostic, /removedTempWrites=2/);
    assert.match(diagnostic, /removedOrphans=3/);
    assert.match(diagnostic, /skippedInUse=4/);
    assert.match(diagnostic, /evicted=5/);
    assert.match(diagnostic, /kept=6/);
    assert.match(diagnostic, /freedBytes=7/);
  });
});
