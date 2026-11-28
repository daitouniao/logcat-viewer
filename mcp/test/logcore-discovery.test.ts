/**
 * dll 发现顺序测试（`dll discovery` 系列，design D2）。
 *
 * 纯契约层用例，不依赖真实 dll 存在：优先级与回退形态在这里钉死。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { resolveDllPath } from '../src/logcore/discovery.js';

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
});
