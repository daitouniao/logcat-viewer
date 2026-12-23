/**
 * 能力面覆盖测试：引擎 ABI 能力 ↔ MCP 消费 / 豁免登记的核对。
 *
 * 背景：引擎的 ABI 能力标识（`ABI_CAPABILITIES`）随版本增长，MCP 只消费其中少数
 * （目前三处三态门控），其余作为过滤条件或符号直调。此前的核对靠人读 `cabi/src/lib.rs`，
 * 引擎新增能力而 MCP 未跟进时无人发现——本测试把这条链钉成断言。
 *
 * 覆盖：
 * - 引擎源码能力集与登记表一一对应（双向）：引擎新增能力未登记即失败，登记表遗留
 *   已删能力亦失败；
 * - 每条能力要么登记为「门控消费」（须附消费点），要么登记为「未消费」并给出理由；
 * - 登记表声称有门控的能力，`binding.ts` 内必须确有同名标识比对与 `<名>Capability()`
 *   方法（防止表格与实现背离）；
 * - 登记为「未消费」的能力不得反向存在门控实现；
 * - 引擎源码能力清单无重复且字典序（源侧承诺）；
 * - 有 dll 时：运行时自省能力集 ⊆ 登记表（实际启用的能力都有归属）。
 *
 * 处置口径：引擎新增能力时同批改本文件的登记表——接 MCP 就写门控并登记 `gate`，
 * 不接就登记 `exempt` 并写清为什么不接。
 */
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, it } from 'node:test';

import { LogcoreBinding } from '../src/logcore/binding.js';
import { resolveDllPath } from '../src/logcore/discovery.js';

const here = path.dirname(fileURLToPath(import.meta.url));
/** dist/test → dist → mcp → 仓库根。 */
const REPO_ROOT = path.resolve(here, '..', '..', '..');
const CABI_SOURCE = path.join(REPO_ROOT, 'crates', 'cabi', 'src', 'lib.rs');
const BINDING_SOURCE = path.resolve(here, '..', 'src', 'logcore', 'binding.js');

/** 门控型：MCP 侧以三态（supported / unsupported / unknown）分流行为。 */
interface GateCoverage {
  kind: 'gate';
  /** 消费点（人读）：哪个工具 / 哪条守卫用到它。 */
  consumer: string;
}

/** 豁免型：MCP 不按能力标识分流，须写清为什么不接。 */
interface ExemptCoverage {
  kind: 'exempt';
  note: string;
}

type Coverage = GateCoverage | ExemptCoverage;

/**
 * 引擎能力 → MCP 归属登记表。
 *
 * 键集必须与 `crates/cabi/src/lib.rs` 的 `ABI_CAPABILITIES` 完全一致（双向）。
 */
const CAPABILITY_COVERAGE: Record<string, Coverage> = {
  compressedOpen: {
    kind: 'exempt',
    note: '压缩包装载由 next UI 消费（压缩 change 的界面入口）；MCP 的 list 只装载普通文件与采集会话，无压缩包路径，故不按该标识分流',
  },
  contextWindow: {
    kind: 'gate',
    consumer: 'contextWindowCapability → context 工具的窗口取值守卫（能力不足时拒绝自定义窗口）',
  },
  crashKinds: {
    kind: 'exempt',
    note: '作为过滤条件 crashKinds 原样透传给引擎（search / rows / export / crashes / summarize），引擎侧判定，MCP 不做能力分流',
  },
  directoryScan: {
    kind: 'exempt',
    note: '目录扫描由 dirscan 工具消费，但守卫按符号齐备判定（binding.supportsDirScan：begin/poll/cancel/free 四件可选导出缺一即 TOOL_ENGINE_UNAVAILABLE），不按本 abi 能力标识做三态分流',
  },
  encodingOverride: {
    kind: 'gate',
    consumer: 'encodingOverrideCapability → 显式编码守卫（UTF-16 等非探测编码在无能力引擎上拒绝）',
  },
  exportFormats: {
    kind: 'gate',
    consumer: 'exportFormatsCapability → export 工具结构化选项守卫（仅 supported 放行非默认选项）',
  },
  queryAggregate: {
    kind: 'exempt',
    note: 'summarize 直接调用 queryAggregate 符号，缺符号时加载/调用即失败并给出明确错误，无三态门控',
  },
  queryCrashes: {
    kind: 'exempt',
    note: 'crashes 工具直接调用 queryCrashes 符号，缺符号时调用即失败，无三态门控',
  },
  rawSearch: {
    kind: 'exempt',
    note: 'search 的 raw 模式直接调用 rawSearch 符号，缺符号时调用即失败，无三态门控',
  },
  regexDiagnostics: {
    kind: 'exempt',
    note: '正则诊断随 search 响应由引擎侧携带，MCP 只透传，不按标识分流',
  },
  startupMaintain: {
    kind: 'exempt',
    note: '启动维护请求直接调用 maintain 符号（诊断能力降级由返回值判定），无三态门控',
  },
  timeRange: {
    kind: 'exempt',
    note: '作为过滤条件 timeRange 原样透传给引擎（search / rows / export / summarize），MCP 只做形状校验，不做能力分流',
  },
};

/** 从引擎源码解析能力清单（`cabi/src/lib.rs` 的 `ABI_CAPABILITIES`）。 */
function engineCapabilities(): string[] {
  const source = readFileSync(CABI_SOURCE, 'utf8');
  const block = /const ABI_CAPABILITIES:\s*&\[&str\]\s*=\s*&\[([\s\S]*?)\];/.exec(source);
  assert.ok(block, `未能在 ${CABI_SOURCE} 找到 ABI_CAPABILITIES 常量`);
  const body = block[1] ?? '';
  const names = [...body.matchAll(/"([^"]+)"/g)].map((match) => match[1] ?? '');
  assert.ok(names.length > 0, 'ABI_CAPABILITIES 为空');
  return names;
}

/** 绑定层源码（编译产物，等价于 binding.ts 的可执行形状）。 */
function bindingSource(): string {
  assert.ok(existsSync(BINDING_SOURCE), `缺少绑定产物 ${BINDING_SOURCE}（先 npm run build）`);
  return readFileSync(BINDING_SOURCE, 'utf8');
}

const ENGINE_CAPABILITIES = engineCapabilities();

describe('能力面覆盖：引擎能力 ↔ MCP 归属', () => {
  it('登记表与引擎能力集一一对应（双向，无遗漏也无陈旧）', () => {
    const registered = Object.keys(CAPABILITY_COVERAGE).sort();
    const engine = [...ENGINE_CAPABILITIES].sort();

    const missing = engine.filter((name) => !registered.includes(name));
    assert.deepEqual(
      missing,
      [],
      `引擎新增能力未在 MCP 登记：${missing.join(', ')}；接 MCP 就写门控并登记 gate，不接就登记 exempt 并写理由`,
    );

    const stale = registered.filter((name) => !engine.includes(name));
    assert.deepEqual(stale, [], `登记表遗留引擎已删能力：${stale.join(', ')}`);
  });

  it('引擎能力清单无重复且字典序（源侧承诺的稳定形状）', () => {
    assert.equal(
      new Set(ENGINE_CAPABILITIES).size,
      ENGINE_CAPABILITIES.length,
      'ABI_CAPABILITIES 存在重复项',
    );
    assert.deepEqual(
      ENGINE_CAPABILITIES,
      [...ENGINE_CAPABILITIES].sort(),
      'ABI_CAPABILITIES 未按字典序排列',
    );
  });

  it('每条能力都有归属说明：门控须写消费点，豁免须写理由', () => {
    for (const [name, coverage] of Object.entries(CAPABILITY_COVERAGE)) {
      if (coverage.kind === 'gate') {
        assert.ok(
          coverage.consumer.trim().length >= 8,
          `${name} 登记为门控但未写清消费点`,
        );
      } else {
        assert.ok(
          coverage.note.trim().length >= 8,
          `${name} 登记为豁免但未写清理由`,
        );
      }
    }
  });

  it('门控型能力在绑定层确有同名标识比对与三态方法', () => {
    const source = bindingSource();
    for (const [name, coverage] of Object.entries(CAPABILITY_COVERAGE)) {
      if (coverage.kind !== 'gate') continue;
      assert.match(
        source,
        new RegExp(`includes\\(\\s*'${name}'\\s*\\)`),
        `${name} 登记为门控，但绑定层没有比对该标识`,
      );
      assert.match(
        source,
        new RegExp(`${name}Capability\\s*\\(`),
        `${name} 登记为门控，但绑定层缺少 ${name}Capability() 方法`,
      );
    }
  });

  it('豁免型能力不得反向存在门控实现（表与实现不得背离）', () => {
    const source = bindingSource();
    for (const [name, coverage] of Object.entries(CAPABILITY_COVERAGE)) {
      if (coverage.kind !== 'exempt') continue;
      assert.doesNotMatch(
        source,
        new RegExp(`${name}Capability\\s*\\(`),
        `${name} 登记为豁免，但绑定层已有 ${name}Capability() 门控：请改登记为 gate`,
      );
    }
  });
});

const DLL_PATH = resolveDllPath().path;
const dllGate =
  DLL_PATH === null ? 'logcore.dll not found; runtime capability coverage requires the library' : false;

describe('运行时能力集归属（引擎端到端）', { skip: dllGate }, () => {
  it('引擎实际启用的每项能力都在登记表内', () => {
    const binding = LogcoreBinding.load(DLL_PATH ?? undefined);
    try {
      const info = binding.abiInfo();
      assert.ok(info !== null, '运行动态库缺少 ABI 自省（或负载畸形）');
      const unregistered = info.capabilities.filter((name) => !(name in CAPABILITY_COVERAGE));
      assert.deepEqual(
        unregistered,
        [],
        `运行时能力未登记：${unregistered.join(', ')}`,
      );
    } finally {
      binding.shutdown();
    }
  });
});
