/**
 * dll 发现顺序测试（`dll discovery` 系列，design D2）。
 *
 * 纯契约层用例，不依赖真实 dll 存在：优先级与回退形态在这里钉死。
 */
import assert from 'node:assert/strict';
import { join } from 'node:path';
import { describe, it } from 'node:test';

import { DEVTREE_PROFILE_ORDER, findDevtreeDll, resolveDllPath } from '../src/logcore/discovery.js';

describe('dll discovery', () => {
  it('显式路径优先于一切', () => {
    const resolution = resolveDllPath('C:\\some\\explicit\\logcore.dll');
    assert.deepEqual(resolution, {
      path: 'C:\\some\\explicit\\logcore.dll',
      source: 'explicit',
    });
  });

  it('显式路径优先于环境变量', () => {
    const previous = process.env.LOGCAT_LOGCORE_DLL;
    process.env.LOGCAT_LOGCORE_DLL = 'C:\\some\\env\\logcore.dll';
    try {
      const resolution = resolveDllPath('C:\\explicit\\logcore.dll');
      assert.equal(resolution.source, 'explicit');
    } finally {
      if (previous === undefined) {
        delete process.env.LOGCAT_LOGCORE_DLL;
      } else {
        process.env.LOGCAT_LOGCORE_DLL = previous;
      }
    }
  });

  it('环境变量命中的是 env 途径', () => {
    const previous = process.env.LOGCAT_LOGCORE_DLL;
    process.env.LOGCAT_LOGCORE_DLL = 'C:\\some\\env\\logcore.dll';
    try {
      const resolution = resolveDllPath();
      assert.deepEqual(resolution, {
        path: 'C:\\some\\env\\logcore.dll',
        source: 'env',
      });
    } finally {
      if (previous === undefined) {
        delete process.env.LOGCAT_LOGCORE_DLL;
      } else {
        process.env.LOGCAT_LOGCORE_DLL = previous;
      }
    }
  });

  it('空环境变量视同未设置', () => {
    const previous = process.env.LOGCAT_LOGCORE_DLL;
    process.env.LOGCAT_LOGCORE_DLL = '';
    try {
      const resolution = resolveDllPath();
      assert.notEqual(resolution.source, 'env');
    } finally {
      if (previous === undefined) {
        delete process.env.LOGCAT_LOGCORE_DLL;
      } else {
        process.env.LOGCAT_LOGCORE_DLL = previous;
      }
    }
  });

  it('开发树回退命中 release 或 debug 产物，全落空则优雅返回 null', () => {
    // 本用例钉的是显式/环境变量之后的最后一级回退，须自行排除环境变量。
    const previous = process.env.LOGCAT_LOGCORE_DLL;
    delete process.env.LOGCAT_LOGCORE_DLL;
    try {
      const resolution = resolveDllPath();
      if (resolution.path === null) {
        assert.equal(resolution.source, null);
      } else {
        assert.equal(resolution.source, 'devtree');
        assert.match(resolution.path, /logcore[\\/]target[\\/](release|debug)[\\/]logcore\.dll$/);
      }
    } finally {
      if (previous === undefined) {
        delete process.env.LOGCAT_LOGCORE_DLL;
      } else {
        process.env.LOGCAT_LOGCORE_DLL = previous;
      }
    }
  });

  it('开发树回退在两档位产物并存时命中调试档（design D4）', () => {
    // 调试产物随每次 `cargo build` 更新，发布档是跨 change 复用的本地缓存，
    // 容易与当前源码不同代——回退须优先取调试档。
    const root = 'C:\\fake\\repo';
    const existing = new Set([
      join(root, 'logcore', 'target', 'debug', 'logcore.dll'),
      join(root, 'logcore', 'target', 'release', 'logcore.dll'),
    ]);
    const found = findDevtreeDll([root], (candidate) => existing.has(candidate));
    assert.equal(found, join(root, 'logcore', 'target', 'debug', 'logcore.dll'));
  });

  it('开发树回退仅有发布档产物时命中发布档', () => {
    const root = 'C:\\fake\\repo';
    const release = join(root, 'logcore', 'target', 'release', 'logcore.dll');
    const found = findDevtreeDll([root], (candidate) => candidate === release);
    assert.equal(found, release);
  });

  it('开发树回退档位顺序为调试档优先', () => {
    assert.deepEqual([...DEVTREE_PROFILE_ORDER], ['debug', 'release']);
  });

  it('开发树回退自根目录逐层向上查找', () => {
    // 产物目录不在起点时，须向上找到含 `logcore/target` 的祖先目录。
    const root = 'C:\\fake\\repo\\sub\\dir';
    const target = join('C:\\fake\\repo', 'logcore', 'target', 'debug', 'logcore.dll');
    const found = findDevtreeDll([root], (candidate) => candidate === target);
    assert.equal(found, target);
  });
});
