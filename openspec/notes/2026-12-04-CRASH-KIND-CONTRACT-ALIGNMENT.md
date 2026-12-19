# 崩溃类别契约的三层分工与对齐核查

- 状态：**常驻参考**（不随 change 归档；所涉 change 全部归档后仍作为跨宿主对照依据保留）
- 日期：2026-12-04
- 关联：change `logcore-paging-crash-kind`（已归档）、`logcore-crash-kind-inheritance`（已归档）、`mcp-crash-kinds`（已归档）、`mcp-crash-stats`（已归档）
- 验收结论：不适用（本文为事实核查与决策记录，不实施）

> 本文记录代码与规范事实、已拍板决策、以及仍然开放的遗留项。三条线的对外契约互不覆盖。

## 1 三层分工（已拍板）

崩溃类别这件事被拆成三层，各由不同能力承担，**互不引用**：

```
第一层  引擎下发什么（core 判定，权威定义方）
        logcore/paging「崩溃摘要字段」
        整数编码：0 = Java / 1 = Native / 2 = ANR / 3 = Tombstone
        集合外编码 → 宿主按未知类别呈现，MUST NOT 拒绝该页或报错
        宿主 MUST 能获知原始编码；各编码含义固定，新增或调整须经规范变更
        ↓ 宿主按自己的表达层映射
第二层  宿主怎么表示（各宿主能力自行定义）
        MCP：mcp/log-access —— 行记录携带 crash（命名枚举）+ crashKind（数字）
              取值 java / native / anr / tombstone，未知为 unknown
        Next：界面本地化类别名 + 角标字母 + 主题令牌（Crash.Kind.* 本地化键）
第三层  分析面怎么用（MCP 专属）
        mcp/analysis —— crashes / summarize 两个工具的类别取值集合，
                       与第二层的行记录取值集合一致
```

**为何不互相引用（决策，L2 取「甲」）：** core 规范只定义引擎下发面，不规定宿主的表示形态；各宿主表达形态互不相同（机器可消费的英文枚举 vs 界面本地化显示名），强行拉齐反而耦合。跨宿主语义一致性由各自的对照表与单元测试守护，不靠规范互引。

**代价（须知情）：** 没有一句规范性约束说「MCP 的 `java` 必须是 core 的编码 0」。MCP 把 `java` 对到 1、Next 把 Java 对到 2，都不违反任何现有规范。守护手段是：core 侧的 `KIND_*` 常量 + 各宿主对照表的单元测试断言 + 本文的对照清单。

## 2 代码事实

| 事实 | 位置 |
| --- | --- |
| 引擎类别为裸常量（Rust 侧无枚举类型） | `crates/core/src/crash.rs`（`KIND_JAVA`=0 / `KIND_NATIVE`=1 / `KIND_ANR`=2 / `KIND_TOMBSTONE`=3） |
| 页数据随行下发类别字节、异常类型与包名 | `crates/core/src/page.rs`；侧车承载 `CrashEntry { kind: u8, … }`（`crates/core/src/sidecar.rs`） |
| MCP 自带布局解码器，解出 `crashKind` / `exception` / `pkg` | `mcp/src/logcore/layout.ts` |
| MCP 行记录组装把 `crashKind` 改名为对外 `crash`（裸数字），经 passthrough 透出 | `mcp/src/docs/manager.ts`；`mcp/src/tools/rows.ts` 的 `rowSchema` 为 passthrough |
| MCP 侧 FFI 为构造期全量绑定：缺一个导出即整个引擎不可用 | `mcp/src/logcore/binding.ts`（`lib.func(...)` 逐个解析，异常被捕获为「引擎不可用」）→ 全部数据工具降级 |
| Next 侧已有独立的类别枚举与映射 | `logcat-next/Next.App/Services/CrashBadge.cs`（`CrashBadgeKind` + `FromKind(byte?)` + 角标字母 + 主题令牌 + 本地化键） |

## 3 已拍板的决策

| 编号 | 议题 | 结论 | 落点 |
| --- | --- | --- | --- |
| D1 | 崩溃类别的对外表示形态 | `crash` 改命名枚举字符串 + 新增 `crashKind` 数字兼容字段 | change `mcp-crash-kinds` |
| D2 | 契约版本 | 不向后兼容 → `CONTRACT_VERSION` 由 `0.1.0` 递增为 `0.2.0`（工程版本不动） | change `mcp-crash-kinds` |
| D3 | 事实源落点 | **core 为权威**（类别定义与判定在 core），各宿主维护「编码 ↔ 展示名」对照表；不做反向引用 | change `mcp-crash-kinds` / `mcp-crash-stats` 的 design |
| D4 | 宿主未同步新增类别时怎么呈现 | 按未知类别呈现，且**不得自行推断**其含义；宿主同步后方可呈现含义 | change `logcore-crash-kind-inheritance` |
| D5 | 查询页 / 采集页是否明文继承取值集合 | 补明文（此前只有「与分页同构」的推导） | change `logcore-crash-kind-inheritance` |

## 4 继承链现状

```
logcore/paging（取值集合权威）
  ├─ logcore/query「结果分页」——页内容与未过滤分页同构
  ├─ logcore/capture-read「页内容与文本来源」——采集源页与文件源分页同构
  │    ├─ logcore/capture-promote「提升内容等价」——复用已定稿崩溃摘要
  │    └─ logcore/live-filter「采集查询读取语义」——与查询分页一致
  └─ （宿主表达层）mcp/log-access、next/log-view-rendering
```

`capture-promote` 与 `live-filter` 经同构链继承，无需另立条目。

## 5 仍开放的遗留

| 编号 | 遗留 | 说明 |
| --- | --- | --- |
| R1 | **crates 侧无枚举类型** | 类别仍是 `u8`，代码层无类型约束；枚举化属较大改动（改 `crates/`、跨 3+ 文件），另议 |
| R2 | **MCP 不宜调用新增的 core 名字函数** | MCP 的 FFI 为构造期全量绑定，一旦依赖新导出的 `logcore_crash_kind_name`，MCP 可用性即绑死引擎 dll 版本（两者独立分发）。因此 MCP 侧维持自有对照表 |
| R3 | **host 表达层无规范绑定** | 见 §1「代价」；靠对照表单元测试与本文守护 |
| R4 | **core 新增类别时宿主跟进无强制机制** | D4 只规定「未跟进时按未知呈现、不得推断」，未要求宿主同步；跟进靠各宿主 change 与测试 |
| R5 | **归档 change 的跳过痕迹** | change `logcore-paging-crash-kind` 的 `.openspec.yaml` 未标 design 跳过原因，事后无法从产物本身分辨「有意跳过」与「漏写」；归档产物不再维护，仅记录 |

## 6 变更时该同步什么

- **core 新增或调整崩溃类别** → 改 `crates/core/src/crash.rs` 的常量 → `logcore/paging` 规范走变更 → 各宿主对照表与单元测试同步 → 宿主规范里的取值集合同步。
- **MCP 改行记录字段形态** → 改 `mcp/log-access` 规范（走 change）→ `mcp-crash-kinds` 的契约 → `mcp/src/docs/manager.ts` 与 `mcp/src/tools/rows.ts` → 契约版本递增 → 描述断言。
- **Next 改类别名或角标** → 界面能力自身规范 → `logcat-next/Next.App/Services/CrashBadge.cs` → 本地化表。
