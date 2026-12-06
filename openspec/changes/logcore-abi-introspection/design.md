# Design

## Context

见 proposal.md 的 Why。现状：`crates/cabi/src/lib.rs` 只有业务导出与 `logcore_startup_maintain` 这类 JSON 出参，没有版本或能力自省；`mcp/src/logcore/binding.ts` 已把「必需符号」与「可选符号」分开，`startupMaintain` 走 `optionalFns`，符号缺失时只降级该项能力。MCP 的诊断统一经 `reportDiagnostic` 写标准错误。

## Goals / Non-Goals

**Goals:**

- 用一个可选导出，原子地给出 ABI 兼容版本、引擎版本与能力标识集合。
- MCP 在引擎首次加载后即可读取并记录这组信息；缺失时仅降级为「旧引擎、能力未知」。
- 新增导出不进入任何宿主的必需符号集，不抬高最低 dll 版本。

**Non-Goals:**

- 不改变任何既有导出的签名、返回形状或错误码。
- 不把引擎信息并入 MCP `info` 工具（会违反空壳的引擎无关性）。
- 不为 next / 旧 viewer 增加自省绑定或版本门控。

## Decisions

### 1. 单一可选导出，JSON 出参

- 新增 `logcore_abi_info(out_json: *mut *mut c_char) -> i32`：无入参、无句柄，走既有 `guard` + `into_c_string` + `logcore_free_string` 模式。
- 一次调用返回完整快照，避免「版本一个符号、能力一个符号」带来的两次调用不一致；也无需解析请求体。
- 备选：多个出参（版本号 + 能力 JSON 两符号）。被否决——两个符号都要各自处理可选性，且无法保证同一次构建快照一致。

### 2. 返回形状与能力标识

返回 JSON：

```json
{
  "abiVersion": 1,
  "engineVersion": "<workspace 版本>",
  "capabilities": ["crashKinds", "queryAggregate", "queryCrashes", "startupMaintain", "timeRange"]
}
```

- `abiVersion`：整数常量，首版为 1；仅在移除/改名既有导出、改变既有导出签名或既有能力标识语义时递增。新增导出或新增能力不递增。
- `engineVersion`：取 workspace 版本（`CARGO_PKG_VERSION`，构建期常量），仅用于诊断，不参与兼容判断；将其纳入发版同步需另立规则变更，本 change 不做。
- `capabilities`：本构建支持的增量能力标识，按字典序输出、无重复。首版固定为 `crashKinds`、`queryAggregate`、`queryCrashes`、`startupMaintain`、`timeRange`（camelCase，与公开 JSON 字段/能力名对齐）；`feed` / `stop` / `promote` 不列入首版，未来若视为可滞后增量能力再按只增不改追加。
- 能力列表是构建期常量：cdylib 无法在运行期枚举自身导出，逐符号试探也失去「一次握手」的意义。为防漂移，cabi 单测断言当前完整集合；每次新增导出或能力时，测试会强制一并更新该常量。
- 备选：以导出符号名作为能力标识。被否决——会把能力语义绑死在符号名上，后续拆并符号即破坏标识稳定性；规范要求标识稳定、只增不改。

### 3. MCP 以可选符号接入并写诊断

- `binding.ts` 的 `optionalFns` 增加 `abiInfo`，构造期 `tryBind('int32_t logcore_abi_info(_Out_ LogcoreStr *out_json)')`；`LogcoreBinding` 保留 `resolveDllPath` 返回的路径与来源，供诊断读取；同步更新文件头注释中的可选符号清单。
- 新增 `AbiInfo` 类型与 `abiInfo(): AbiInfo | null`：符号缺失、调用返回非零、解析失败或字段类型不符一律返回 `null`；返回非零时消费一次最近失败记录，避免污染后续调用；任何情况下不抛异常，也不使 `load` 失败。
- `engine-worker.ts` 的 `load` 在绑定成功后调用一次 `abiInfo()`：
  - 可用：`reportDiagnostic` 记录 dll 路径与解析来源、ABI 版本、引擎版本与能力列表；
  - 不可用：`reportDiagnostic` 记录「引擎未提供 ABI 自省，按旧构建处理，能力未知」；
  - 自省调用或诊断输出异常不得使 `load` 失败。
- 不改任何工具的 schema、描述或结果；诊断只写标准错误，符合现有通道分工。
- 本 change 的 MCP 不设最低 ABI 版本、不按版本拒绝引擎；`abiVersion` 仅进入诊断。兼容校验留给后续 change，避免把「可观测」扩大成「强制升级」。
- 备选：在 `LogcoreBinding` 构造器内直接调用。被否决——构造器当前只做符号绑定，把调用放到 worker 的 `load` 便于统一错误处理与诊断输出，也避免构造失败语义被自省调用污染。

### 4. 不触碰其它宿主

- next 与旧 viewer 的绑定表不新增该符号；新增符号是增量，不会让它们的既有硬绑失败。
- 后续 R7 等新导出进入 MCP 时，继续走 `optionalFns`；能力标识与该次新增同步补入常量与测试。

## Test Strategy

- cabi：锁定首版能力集合（完全相等、字典序、无重复）、首版版本值、空出参错误路径，以及「调用不改变状态/事件」。
- MCP：binding 覆盖符号缺失、非零返回与畸形负载；worker 的旧引擎降级诊断经可注入 fake binding 覆盖；真实 dll e2e 覆盖在位诊断写标准错误。
- 部署冒烟必须出现自省诊断；出现旧构建降级说明视为部署未生效。

## Risks / Trade-offs

- [能力常量与真实导出漂移] → cabi 单测锁定完整集合；新增能力必须同批改常量，评审时可见。
- [旧 dll 无自省，仍只能看到「能力未知」] → 这是兼容性下限；至少不再靠字符串探针猜测版本，且诊断会明确标注旧构建。
- [dll 返回畸形 JSON] → MCP 解析失败按「自省不可用」降级并记录，不影响启动与既有工具。
- [ABI 版本号被误用为功能开关] → 规范明确能力标识用于能力判断、版本只用于兼容校验；设计不提供按版本猜能力的路径。
- [engineVersion 与产品版本漂移] → 本 change 明确取 workspace 版本；发版同步 Cargo.toml 需另行规则变更，评审时可见。

## Migration Plan

- 无数据迁移；新增符号为增量 ABI，旧 dll 与新 MCP、新 dll 与旧宿主都可组合运行。
- 回滚即回退该 change 的提交；MCP 的自省调用在符号缺失时本就是降级路径。

## Open Questions

无。engineVersion 的发版同步问题按独立规则变更处理，不在本 change 内。
