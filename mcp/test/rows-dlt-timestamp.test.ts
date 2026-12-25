/**
 * DLT 行记录的时间戳字段（change `dlt-columns-redefine` design D3/D11）。
 *
 * 服务端只需把解码结果映射为对外行记录：`timestamp` 字符串在位即下发、无值
 * 不下发；logcat 行形状保持既有契约不变。
 */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { presentRow } from '../src/docs/manager.js';
import { rowSchema } from '../src/tools/rows.js';

const DLT_ROW = {
  engineRow: 6,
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
  tsSecs: 1_311_688_847,
  tsMicros: 476_917,
  timestamp: '1311688847.476917',
  text: '2023-11-14 22:13:20.476917 [MGUL] [100] [77] [1] [MON] [CPUS] [log] [info] ready',
};

describe('rows：DLT 行时间戳', () => {
  it('时间戳在位时下发 秒.微秒 字符串', () => {
    const row = presentRow(DLT_ROW, 'Dlt');
    assert.equal(row['timestamp'], '1311688847.476917');
    assert.equal(row['line'], 6, '无物理行源取 0 基文档行号');
    rowSchema.parse({ ...row, marked: false });
  });

  it('时间戳无值（解码为 null）时缺省不下发', () => {
    const row = presentRow({ ...DLT_ROW, tsSecs: 0, tsMicros: 0, timestamp: null }, 'Dlt');
    assert.ok(!('timestamp' in row), '无时间的 DLT 行不应出现 timestamp 键');
    rowSchema.parse({ ...row, marked: false });
  });

  it('logcat 行不出现 timestamp', () => {
    const row = presentRow(
      {
        engineRow: 0,
        level: 4,
        pid: 1000,
        tid: 2000,
        tag: 'ExampleApp',
        text: 'routine event processed',
      },
      'Logcat',
    );
    assert.ok(!('timestamp' in row));
  });

  it('字段形状与宿主列显隐无关：DLT 字段恒下发', () => {
    // 服务端无界面；行记录不承担列显隐语义，缺省隐藏的列对应字段照常下发。
    const row = presentRow(DLT_ROW, 'Dlt');
    for (const key of ['ecu', 'session', 'mcnt', 'noar', 'type', 'subtype', 'apid', 'ctid', 'timestamp']) {
      assert.ok(key in row, `DLT 行应恒含字段 ${key}`);
    }
  });
});
