/**
 * 行记录对外形状（本 change 任务 10.1/10.2）：DLT 文档平铺八个字段并省略
 * pid/tid/tag，logcat 形状不变；新增过滤键参与有效性判定。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { presentRow } from '../src/docs/manager.js';
import { contextRowSchema, rowSchema } from '../src/tools/rows.js';
import { hasValidCondition } from '../src/tools/filter-condition.js';

const ENGINE_DLT_ROW = {
  engineRow: 0,
  level: 3,
  pid: -1,
  tid: -1,
  tag: null,
  ecu: 'MGUL',
  session: 100,
  mcnt: 77,
  noar: 1,
  type: 'log',
  subtype: 'info',
  apid: 'MON',
  ctid: 'CPUS',
  text: '2023-11-14 22:13:20.000000 [MGUL] ready',
};

const ENGINE_LOGCAT_ROW = {
  engineRow: 0,
  level: 4,
  pid: 1000,
  tid: 2000,
  tag: 'ExampleApp',
  text: 'routine event processed',
};

describe('行记录对外形状', () => {
  it('rows DLT shape', () => {
    const row = presentRow(ENGINE_DLT_ROW, 'Dlt');

    rowSchema.parse({ ...row, marked: false });
    assert.ok(!('pid' in row), 'DLT 行不输出 pid');
    assert.ok(!('tid' in row), 'DLT 行不输出 tid');
    assert.ok(!('tag' in row), 'DLT 行不输出 tag');
    assert.equal(row['ecu'], 'MGUL');
    assert.equal(row['session'], 100);
    assert.equal(row['mcnt'], 77);
    assert.equal(row['noar'], 1);
    assert.equal(row['type'], 'log');
    assert.equal(row['subtype'], 'info');
    assert.equal(row['apid'], 'MON');
    assert.equal(row['ctid'], 'CPUS');
    assert.equal(row['line'], 0, '引擎文档行 0 即对外行号 0（无物理行源口径）');
  });

  it('context DLT shape', () => {
    // context 与 rows 共用 presentRow，只少 marked 字段
    const row = presentRow(ENGINE_DLT_ROW, 'Dlt');

    contextRowSchema.parse(row);
    assert.ok(!('marked' in row));
    assert.ok(!('pid' in row));
    assert.equal(row['session'], 100);
  });

  it('presentRow logcat unchanged', () => {
    const row = presentRow(ENGINE_LOGCAT_ROW, 'Logcat');

    assert.deepEqual(row, {
      line: 0,
      level: 4,
      pid: 1000,
      tid: 2000,
      tag: 'ExampleApp',
      text: 'routine event processed',
    });
    for (const key of ['ecu', 'session', 'mcnt', 'noar', 'type', 'subtype', 'apid', 'ctid']) {
      assert.ok(!(key in row), `logcat 行不应出现 ${key}`);
    }
  });

  it('hasValidCondition 对新增键生效', () => {
    assert.equal(hasValidCondition({ ecus: { values: ['MGUL'] } }), true);
    assert.equal(hasValidCondition({ types: { values: ['log'] } }), true);
    assert.equal(hasValidCondition({ subtypes: { values: ['info'] } }), true);
    assert.equal(hasValidCondition({ apids: { values: ['MON'] } }), true);
    assert.equal(hasValidCondition({ ctids: { values: ['CPUS'] } }), true);
    assert.equal(hasValidCondition({ sessions: { values: [100] } }), true);
    assert.equal(hasValidCondition({ messageCounters: { values: [77] } }), true);
    assert.equal(hasValidCondition({ noars: { values: [1] } }), true);
    assert.equal(hasValidCondition({ ecus: { values: [] } }), false);
    assert.equal(hasValidCondition({ sessions: [] }), false);
  });
});
