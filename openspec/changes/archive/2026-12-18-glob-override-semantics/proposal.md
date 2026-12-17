# Proposal

## Why

引擎的 glob 过滤行为已实测确认与 ripgrep 完全一致（白名单 glob 覆盖 ignore 与隐藏项判定，是 rg 自身声明的原生语义），**不存在行为缺陷**；但现有契约与工具描述没有把这一语义说全：引擎侧规格只写了「白名单 glob 覆盖 ignore 规则」，漏掉隐藏项同样被覆盖，MCP 工具描述只讲「排除优先」，未告知调用方白名单 glob 会覆盖 ignore 与隐藏规则、且此时 `hidden` / `noIgnore` 对被匹配文件失效。结果是调用方（含 agent）据此形成错误预期，误报缺陷。取证与结论见探索笔记 `openspec/notes/2026-12-17-NOTE-GLOB-OVERRIDE.md`。

本 change 不改引擎行为，只把「契约写全 + 描述写明 + 用例钉住」，使行为与 rg 口径在规范、描述、测试三处一致可查。

## What Changes

- **引擎行为不变**：`crates/core/src/raw_search.rs` 的 glob 过滤实现不改动，仍为 ripgrep 口径（`OverrideBuilder` + 遍历器 override，与 rg 自身实现同构）。
- **规格补全（logcore/raw-search）**：在「glob 文件过滤」需求中补明白名单 glob 同时覆盖隐藏项判定，并新增对应场景；同时把原文「排除模式优先于包含模式」精确化为「同一文件被多个模式命中时以靠后的模式为准」（ripgrep 实测口径，行为不变、表述变准），并补两个方向的场景。
- **规格补全（mcp/file-search）**：在工具描述口径要求中增列 MUST 项——工具描述须写明白名单 glob 覆盖 ignore 与隐藏项规则、该覆盖对 `hidden` / `noIgnore` 入参的影响、同一文件被多个模式命中时以靠后的模式为准、以及用靠后的排除模式收窄的写法。
- **对外描述面修订**（与 §2.7 一致性核查面）：
  - `mcp/src/tools/rgsearch.ts`：`glob` 参数描述与工具总描述补写上述口径；
  - `crates/core/src/raw_search.rs`：glob 处的实现注释补一句「白名单 glob 覆盖 ignore 与隐藏项判定、同一文件以靠后的模式为准（rg 原生口径）」，避免后人误判为缺陷。
- **回归用例**：Rust 侧补三条用例钉住语义（白名单 glob 下隐藏文件与被 ignore 排除的文件参与搜索；仅否定 glob 时二者均不参与；同一文件被多个模式命中时以靠后者为准），防止后续误改。
- **描述断言**：MCP 侧补描述断言，固化新增文案口径。
- **文档数字联动**：Rust 与 MCP 用例数变动后，同批更新 `docs/TESTING.md` 当前基线表（用例数一变即更新，不等打 tag）。

范围与非目标：

- **范围内**：规格 delta、工具与文档描述修订、回归与描述断言用例。
- **非目标（out of scope）**：不引入「严格模式 / glob 不覆盖 ignore」等偏离 rg 口径的新参数或新行为（属产品口径变更，须另立 change）；不改引擎 glob 实现；不改缺省排除注入机制；不改 `hidden` / `noIgnore` 入参本身的语义；不在 `mcp/README.md` 另写一份 glob 语义（该文件已声明配置语义以工具描述为准），避免同一语义两处维护。

## Capabilities

### New Capabilities

无。

### Modified Capabilities

- `logcore/raw-search`：修改「glob 文件过滤」需求——补明白名单 glob 覆盖隐藏项判定、仅否定 glob 不覆盖、后置排除模式优先的契约与场景。
- `mcp/file-search`：修改「搜索结果与错误通道」需求——工具描述 MUST 项增列白名单 glob 覆盖 ignore 与隐藏项的口径及其对 `hidden` / `noIgnore` 的影响与收窄写法。

## Impact

- 规格：`openspec/specs/logcore/raw-search/spec.md`、`openspec/specs/mcp/file-search/spec.md`（经本 change 归档时合并）。
- MCP：`mcp/src/tools/rgsearch.ts`（参数描述、工具总描述）。
- 引擎：`crates/core/src/raw_search.rs`（仅注释）、`crates/core/src/raw_search_tests.rs`（新增用例）。
- 测试：`mcp/test/rgsearch.test.ts`（描述断言）。
- 文档：`docs/TESTING.md`（当前基线表用例数）。
- 无新增依赖、无公开 API 变更、无数据模型变更；`mcp/` 变更按 §2.7 走部署冒烟核对。
