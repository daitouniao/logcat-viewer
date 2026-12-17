# NOTE-GLOB-OVERRIDE —— 包含型 glob 覆盖 ignore / hidden 的语义取证

日期：2026-12-17。状态：探索完成，方向已定（方向 A：行为不动，补齐契约与描述），待立项为 change。

## 结论

**「包含型 glob 意外放宽过滤」不是缺陷。** 白名单 glob 覆盖 ignore 规则与隐藏项判定，是 ripgrep 明确声明并实测可见的原生语义；本仓库引擎与 rg 同构，无行为偏差。需要补的是**契约表述**与**工具描述**，不是代码行为。

## 一、ripgrep 官方口径

`rg --help` 原文（vendored ripgrep 源码树编译出的真实 `rg.exe`）：

> `-g GLOB, --glob=GLOB`
> Include or exclude files and directories for searching that match the given glob. **This always overrides any other ignore logic.** Multiple glob flags may be used. Globbing rules match .gitignore globs. Precede a glob with a `!` to exclude it… If multiple globs match a file or directory, the glob given later in the command line takes precedence.

要点三条：

1. glob **总是覆盖**其它 ignore 逻辑；
2. 多个 glob 同时命中时，**命令行靠后的优先**；
3. `!` 前缀为排除。

因此「`--glob` 不应改变 hidden / ignore 行为」这一预期与 rg 官方口径相反。

## 二、探针实测（事实依据）

被测对象：vendored ripgrep 源码树（仓库同级目录 `ripgrep/`，本仓库 `crates/core` 以 path 依赖引用其 `crates/`）编译出的真实 `rg.exe`。

探测目录内容（临时目录，非仓库内）：

| 文件 | 说明 |
| --- | --- |
| `a.txt` | 普通文件 |
| `.hidden.txt` | 隐藏文件（点开头） |
| `ignored.txt` | 被同目录 `.ignore` 排除 |
| `gitignored.txt` | 被同目录 `.gitignore` 排除 |

实测结果：

| 调用 | 命中文件 |
| --- | --- |
| `rg -g '*.txt'` | `a.txt`、`.hidden.txt`、`ignored.txt`、`gitignored.txt`（全部命中） |
| `rg -g '!b.txt'` | `a.txt`、`gitignored.txt`（隐藏 / ignore 规则照常生效） |
| `rg`（无 glob） | `a.txt`、`gitignored.txt` |

说明：

- 白名单 glob 命中时，隐藏文件与被 `.ignore` 排除的文件**都参与搜索**；
- 只有否定 glob 时，不存在白名单，隐藏 / ignore 规则照常生效——这正是「同一参数两种语义」的来源，rg 同样如此；
- `gitignored.txt` 在无 glob 时仍被命中，因 ignore crate 默认 `require_git=true`，非 git 仓库内 `.gitignore` 不生效；此点与 rg 一致，非本仓库偏差。

## 三、机制（vendored `ripgrep/crates/ignore` 判定链）

```
路径 p 到达
   |
   v
Override::matched(p)                     crates/ignore/src/overrides.rs
   |-- 命中白名单 glob ---------------> Match::Whitelist
   |                                        |
   |                                        v
   |                              Ignore::matched() 提前返回
   |                              （先于 ignore 规则判定）  dir.rs
   |                                        |
   |                                        v
   |                              隐藏判定被跳过
   |                              （hidden 仅在 match 为 None 时生效）
   |                                        |
   |                                        v
   |                          文件被搜索（即便 hidden / 被 .ignore 排除）
   |
   |-- 有白名单但未命中 -------------> Match::Ignore  -> 文件被排除
   |-- 仅否定 glob -------------------> Match::None   -> 继续走 ignore / hidden 判定
```

关键两处源码事实：

- `crates/ignore/src/overrides.rs`：`matched()` 在存在白名单且路径未命中时返回 `Match::Ignore`（非匹配即排除）；命中则返回 `Match::Whitelist`。
- `crates/ignore/src/dir.rs`：`Ignore::matched()` 先判 override，命中即返回，不进入 ignore 规则；隐藏判定只在 override 与 ignore 规则都未命中时才施加。

## 四、与本仓库实现的同构比对

本仓库：`crates/core/src/raw_search.rs` 的目录形态分支。

| 环节 | ripgrep | 本仓库 | 是否一致 |
| --- | --- | --- | --- |
| Override 构建 | `OverrideBuilder::new(cwd)` | `OverrideBuilder::new(搜索起始根)` | 根不同（有意，spec 已声明按相对起始路径匹配） |
| 逐条加入 glob | `builder.add(glob)` | `overrides.add(g)` | 一致 |
| 挂到遍历器 | `.overrides(self.globs.clone())` | `walk.overrides(overrides)` | 一致 |
| 隐藏开关 | `.hidden(!self.hidden)` | `walk.hidden(!params.hidden)` | 一致 |
| ignore 开关 | `.ignore(!no_ignore_dot)` 等 | `noIgnore` 时关 `ignore / git_ignore / git_global / git_exclude / parents` | 一致（rg 的 `--no-ignore` 语义） |
| 显式文件路径 | 路径参数覆盖 glob 与 ignore 规则 | 单文件形态直搜，glob 不适用 | 一致 |

结论：同一套原语、同一段调用链，**hidden / ignore 覆盖行为无偏差**。

## 五、真实缺口（三处）

1. **规格缺 hidden 那一半**：`openspec/specs/logcore/raw-search/spec.md` 的「glob 文件过滤」需求只写了白名单 glob 覆盖 ignore 规则对该文件的排除，未提隐藏项同样被覆盖；现有场景亦未覆盖该行为。契约不完整。

2. **工具描述对调用方有误导**：`mcp/src/tools/rgsearch.ts` 的 `glob` 参数描述与工具总描述只讲「排除优先」，未说明白名单 glob 覆盖 ignore 与 hidden 规则，也未说明此时 `hidden` / `noIgnore` 两个入参对被匹配文件失效（白名单短路在其之前）。对 agent 调用方这是最容易踩的坑。

3. **逃生通道存在但未文档化**：rg 口径下「既用白名单又排除特定文件」靠**后置排除 glob 优先**表达：

   ```
   rg -g '*.txt' -g '!.hidden.txt' -g '!ignored.txt'
   ```

   本仓库 MCP 层已支持（调用方 glob 按序追加，服务端缺省排除再追加于其后）。能力不缺，缺的是文档。

## 六、方向选择

| 方向 | 内容 | 代价 / 风险 |
| --- | --- | --- |
| **A（已定）** | 行为不动；修订 `rgsearch` 工具描述；补 raw-search spec delta（白名单 glob 覆盖隐藏项的表述与场景）；Rust 侧补回归用例钉住该语义 | 只动描述、规格与测试；把「误报」转成「契约补全」 |
| B（未采纳） | 引入偏离 rg 的严格 glob 模式 | 与 raw-search「与 ripgrep 原始 glob 口径一致」的契约直接冲突，须显式改契约；破坏 rg 心智模型；应按新功能走完整 change |
| C（未采纳） | 仅标记误报，不动文档 | 描述误导仍在，后续调用方继续踩同一坑 |

**已定方向：A。** 行为已与 rg 一致，缺的是「契约与描述把 rg 的真实语义说全」。

## 七、待立项范围（propose 阶段）

- change：只含 spec delta（`logcore/raw-search` 补 glob 覆盖 hidden 的表述与场景、并将原文「排除模式优先于包含模式」精确化为靠后优先）+ 必要的描述修订任务；
- tasks 含：MCP `rgsearch` 参数描述与工具总描述修订、Rust 回归用例三条（白名单 glob 下 hidden / ignore 文件被纳入；仅否定 glob 时不纳入；同一文件被多个模式命中时以靠后者为准）、按 §2.7 的 schema 与描述一致性核对任务、部署冒烟验证；
- 行为不变，故不涉及引擎语义改动。

## 八、待办条目的更正

待办 API 分组 logcat 中「P1 — 行为缺陷：包含型 glob 意外放宽过滤」一条，其「偏离 rg 标准（`--glob` 不应改变 hidden / ignore 行为）」的判定经实测证伪。待办系统写入方式未确认，本次不擅自改写，留待维护者处理。
