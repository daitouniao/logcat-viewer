/**
 * ABI 自省绑定用例（可选符号与降级）。
 *
 * 通过真实 dll 构造绑定，再替换可选符号表覆盖缺失、非零返回与畸形负载三条降级路径；
 * dll 不存在时整组跳过。有效负载用例锁定字段映射与能力数组拷贝。
 */
import assert from 'node:assert/strict';
import { after, before, describe, it } from 'node:test';

import { reportAbiInfo, type AbiInfoSource } from '../src/logcore/abi-info.js';
import { LogcoreBinding, type AbiInfo } from '../src/logcore/binding.js';
import { resolveDllPath } from '../src/logcore/discovery.js';

const DLL_PATH = resolveDllPath().path;
const dllGate = DLL_PATH === null ? 'logcore.dll not found; ABI introspection tests require the library' : false;

type OptionalFns = Record<string, ((...args: unknown[]) => unknown) | undefined>;

let binding: LogcoreBinding | null = null;

function current(): LogcoreBinding {
  assert.ok(binding !== null, 'binding 未初始化');
  return binding;
}

function setOptional(name: string, fn: OptionalFns[string]): void {
  (current() as unknown as { optionalFns: OptionalFns }).optionalFns[name] = fn;
}

function fakeSource(info: AbiInfo | null): AbiInfoSource {
  return {
    dllPath: 'C:\\fake\\logcore.dll',
    dllSource: 'vendor',
    abiInfo: () => info,
  };
}

describe('ABI 自省绑定', { skip: dllGate }, () => {
  before(() => {
    binding = LogcoreBinding.load(DLL_PATH ?? undefined);
  });

  after(() => {
    binding?.shutdown();
  });

  it('abi_info_absent_degrades_to_legacy', () => {
    setOptional('abiInfo', undefined);
    assert.equal(current().abiInfo(), null);
  });

  it('abi_info_nonzero_rc_degrades', () => {
    setOptional('abiInfo', () => 13);
    assert.equal(current().abiInfo(), null);
  });

  it('abi_info_malformed_payload_degrades', () => {
    setOptional('abiInfo', (out) => {
      (out as unknown[])[0] = '{"abiVersion":"x"}';
      return 0;
    });
    assert.equal(current().abiInfo(), null);
  });

  it('abi_info_maps_valid_payload', () => {
    setOptional('abiInfo', (out) => {
      (out as unknown[])[0] = JSON.stringify({
        abiVersion: 1,
        engineVersion: '0.1.9-pre1',
        capabilities: ['crashKinds', 'timeRange'],
      });
      return 0;
    });
    assert.deepEqual(current().abiInfo(), {
      abiVersion: 1,
      engineVersion: '0.1.9-pre1',
      capabilities: ['crashKinds', 'timeRange'],
    });
  });

  it('encoding_override_capability_reports_four_branches', () => {
    // 有能力
    setOptional('abiInfo', (out) => {
      (out as unknown[])[0] = JSON.stringify({
        abiVersion: 1,
        engineVersion: '0.1.9-pre1',
        capabilities: ['crashKinds', 'encodingOverride'],
      });
      return 0;
    });
    assert.equal(current().encodingOverrideCapability(), 'supported');

    // 能力集可用但缺少标识
    setOptional('abiInfo', (out) => {
      (out as unknown[])[0] = JSON.stringify({
        abiVersion: 1,
        engineVersion: '0.1.9-pre1',
        capabilities: ['crashKinds', 'timeRange'],
      });
      return 0;
    });
    assert.equal(current().encodingOverrideCapability(), 'unsupported');

    // abiInfo 符号缺失：能力未知
    setOptional('abiInfo', undefined);
    assert.equal(current().encodingOverrideCapability(), 'unknown');

    // 调用失败 / 负载无法解析：能力未知
    setOptional('abiInfo', () => 13);
    assert.equal(current().encodingOverrideCapability(), 'unknown');
    setOptional('abiInfo', (out) => {
      (out as unknown[])[0] = '{"abiVersion":"x"}';
      return 0;
    });
    assert.equal(current().encodingOverrideCapability(), 'unknown');
  });

  it('dll 路径与来源可供诊断', () => {
    assert.equal(current().dllPath, DLL_PATH);
    assert.notEqual(current().dllSource, null);
  });
});

describe('ABI 自省诊断', () => {
  it('abi_info_legacy_diagnostic', () => {
    const lines: string[] = [];
    reportAbiInfo(fakeSource(null), (message) => lines.push(message));
    assert.equal(lines.length, 1);
    const line = lines[0]!;
    assert.match(line, /unavailable/);
    assert.match(line, /legacy build/);
    assert.match(line, /dll=.*logcore\.dll/);
    assert.match(line, /source=vendor/);
  });

  it('abi_info_diagnostic_fields', () => {
    const lines: string[] = [];
    reportAbiInfo(
      fakeSource({
        abiVersion: 1,
        engineVersion: '0.1.9-pre1',
        capabilities: ['crashKinds', 'timeRange'],
      }),
      (message) => lines.push(message),
    );
    assert.equal(lines.length, 1);
    const line = lines[0]!;
    assert.match(line, /abiVersion=1/);
    assert.match(line, /engineVersion=0\.1\.9-pre1/);
    assert.match(line, /capabilities=crashKinds,timeRange/);
  });
});
