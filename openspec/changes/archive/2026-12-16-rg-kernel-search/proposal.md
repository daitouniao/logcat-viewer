# Proposal — rg-kernel-search

## Why

MCP 面缺少通用文件检索能力：现有 `search` 工具只能查已打开文档的索引行，无法对文件系统任意路径做 ripgrep 级的行级正则搜索（递归目录、多文件、glob 过滤、上下文行）。ripgrep 搜索内核以库形式发布（`grep` crate 家族，Unlicense OR MIT，与本仓 Apache-2.0 兼容）。按用户拍板：**clone ripgrep 仓库到 logcat 同级目录，以 path 依赖接入，之后跟随上游 ripgrep 变更**，通过 MCP 暴露 rg 的原始检索能力，做一个通用检索工具。探索取证见 `openspec/notes/NOTE-RG-DLL.md`（探针已验证 cdylib + C ABI 调用链全通）。

## What Changes

- **引擎（logcore）新增通用行级搜索能力**：以路径（文件或目录）为输入，目录走递归遍历（rg 原始口径：尊重 ignore 规则、跳过隐藏文件，可开关），对多文件执行 Rust 正则行级搜索；命中结果携带**文件路径 + 1 基物理行号 + 原始行文本**（文件与行号映射），支持上下文行、结果上限与截断标志、大小写三模式（敏感/不敏感/智能，rg 口径）、多行匹配、glob 过滤（rg 原生口径：相对路径匹配，支持 `!` 排除模式）、结果三态（明细 / 精确计数 / 文件分布）与分页跳过。
- **依赖接入方式**：clone `BurntSushi/ripgrep` 到仓库同级 `ripgrep` 目录；`crates/core` 以相对路径 path 依赖 `grep-regex` / `grep-searcher` / `grep-walker`（随取 `grep-matcher` 传递依赖）。**上游跟进策略**：手动触发——用户发话后在 clone 中 `git pull` → 全量 rust 测试回归 → Cargo.lock 随提交刷新（不挂定时自动化）；path 依赖无版本号，pull 即生效，兼容性由测试面兜底。
- **cabi 新增导出**：`logcore_raw_search(params_json, out_json)`——不绑定任何文档句柄，独立通用入口；JSON 入参/出参，字符串沿既有 `logcore_free_string` 约定释放。
- **mcp 新增 `rgsearch` 通用检索工具**：入参 `path`（必填，文件或目录）/ `pattern` / `mode`（content 明细 / count 精确计数 / files 文件分布）/ `offset`（分页跳过）/ `glob` / `case` / `maxHits`（缺省 100）/ `before` / `after` / `multiline` / `hidden` / `noIgnore`，输出命中列表（文件路径 + 行号 + 文本 + 上下文）+ 截断标志 + 耗时；错误沿既有 error envelope 通道。**大结果对 agent 友好**：先 count 摸规模、再 files 看分布、glob 收窄后 offset 分页取明细；命中路径以相对起始路径呈现。
- **许可合规**：`THIRD-PARTY-NOTICES.md` 新增 Rust 引擎依赖声明（grep 家族，Unlicense OR MIT，按 MIT 选项履行：声明表 + 版权行 + 许可全文引用）。
- **构建链适配**：CI 与克隆者需先取得同级 ripgrep clone——ci.yml 加固定 rev checkout 步骤，构建文档写明前置条件（同级 clone 不入本仓 git，红线 #1/#2 均满足：clone 在仓库外、Cargo.toml 只写相对路径）。

### 已拍板决策记录（2026-12-16 评审）

- **存量 Rust 依赖声明缺口**：拍板 A——本 change 一并补齐全部引擎直接依赖声明（regex、aho-corasick、encoding_rs、flate2、tar、zip、sevenz-rust、serde、serde_json、arc-swap），不只声明 grep 家族；合规完整性优先。
- **上游 follow 节奏**：拍板手动执行（用户发话触发），起步不挂定时自动化；跑顺后可再议自动化。

## 非目标（Out of Scope）

- 行号 → 日志文档行的映射（命中只标物理文件与物理行号，不做解析折叠后的文档行号换算）。
- 替换或修改现有 `search` 工具的行为；不与已打开文档产生任何绑定。
- ripgrep 的统计面（`--stats`）、分页器、颜色输出、JSON 输出格式等 CLI 呈现特性。
- 对 ripgrep 源码的本地修改（同级 clone 保持上游原样，只 pull 不改）。

## Capabilities

### New Capabilities

- `logcore/raw-search`: 引擎通用行级正则搜索契约——路径受理（文件/目录递归，rg 原始遍历口径）、结果形状（文件路径 + 物理行号 + 原始行文本）、大小写三模式、多行匹配、结果上限与截断、上下文行、二进制与编码口径、非法参数与路径错误通道、只读边界。由 Rust 引擎（cabi 导出）执行。
- `mcp/file-search`: MCP 通用文件检索工具 `rgsearch` 的行为契约——参数形状与校验、错误 envelope、结果与截断透传、描述文案一致性。由 MCP 服务端执行。

### Modified Capabilities

（无。rgsearch 不绑定驻留文档，落位新 capability `mcp/file-search`，不动 `mcp/log-access` 既有需求。）

## Impact

- **代码**：`crates/core`（新模块 raw_search + Cargo.toml path 依赖）、`crates/cabi`（新导出 + lib.rs 文档注释）、`mcp/src/tools/rgsearch.ts` + 工具注册 + 描述断言测试。
- **依赖**：path 依赖指向同级 ripgrep clone（不入 git）；Cargo.lock 记录 path 源。
- **CI/构建**：`.github/workflows/ci.yml` rust 作业面加 ripgrep 固定 rev checkout；`docs/BUILDING.md` 写明同级 clone 前置。
- **许可**：THIRD-PARTY-NOTICES.md 新增 Rust 段（MIT 选项，Andrew Gallant / BurntSushi 版权行；MIT 全文已在 §5）。
- **构建/部署**：引擎改动 → debug + release 双档 dll 重建；mcp 部署沿 §2.7（备份 → 同步 → 冒烟含文案显式断言）+ vendor/logcore.dll 同步（注明 profile）。
- **文档**：mcp/README.md 工具清单、docs/TESTING.md 基线数字、docs/BUILDING.md 构建前置。
- **测试**：core / cabi / mcp 三面新增用例，基线数字随之上移。
