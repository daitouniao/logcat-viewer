# Design — rg-kernel-search

## Context

引擎侧既有搜索形态是「索引行 + 列条件过滤」（`query.rs` / `filter.rs`，MCP `search` 工具面）；文件系统路径上没有通用 grep 通道。探索笔记 `openspec/notes/NOTE-RG-DLL.md` 已取证：ripgrep 搜索内核以 `grep` crate 家族发布（crates.io 与仓库 `crates/` 子目录同源），探针以 cdylib + C ABI + ctypes 调用全通，release 独立体积 2.16 MB。cabi 既有约定：JSON 出参 `out_json: *mut *mut c_char` + `logcore_free_string` 释放；错误沿 i32 返回码 + `logcore_take_last_error`。用户拍板：clone ripgrep 到仓库同级、path 依赖接入、跟随上游变更、提供 rg 原始检索能力（递归/多文件/文件行号映射）。

## Goals / Non-Goals

**Goals:**
- core 以 path 依赖接入同级 ripgrep clone 的 `grep-regex` / `grep-searcher` / `grep-walker`，提供路径级通用行级搜索（递归、多文件、glob、上下文行、大小写三模式、多行、上限截断）
- cabi 独立导出（不绑定文档句柄），复用既有 JSON 与错误约定
- mcp 暴露 `rgsearch` 通用检索工具，schema/描述/错误通道与既有工具同构
- 上游跟进策略落地：pull → 回归 → Cargo.lock 刷新；CI 与克隆者前置可复现

**Non-Goals:**
- 不做行号→文档行映射；不动现有 `search` 工具；不绑驻留文档
- 不做 rg 的 CLI 呈现特性（stats/颜色/pager/JSON 输出格式）
- 不本地修改 ripgrep 源码（clone 保持上游原样）

## Decisions

- **D1 依赖来源 = 同级 clone + 相对路径 path 依赖（用户拍板）**。clone `BurntSushi/ripgrep` 到仓库同级 `ripgrep/` 目录；`crates/core/Cargo.toml` 以相对路径引用（自 `crates/core` 向上三级，如 `../../../ripgrep/crates/regex`）。clone 不入本仓 git（在仓库外，红线 #1 天然满足）；Cargo.toml 只写相对路径（红线 #2 满足）。**可复现性代价与对策**：克隆 logcat 仓库的人与 CI 都需先取得同级 ripgrep——`ci.yml` rust 作业加固定 rev 的 ripgrep checkout 步骤（rev 取接入时上游 HEAD，记入 ci.yml），`docs/BUILDING.md` 写明构建前置。备选「git 依赖 + Cargo.lock 锁 rev」被否：用户明确要本地 clone 形态（本地可审计源码、可离线构建、follow 节奏自主）。
- **D2 上游跟进策略**：path 依赖无版本号，clone 内 `git pull` 即切换上游状态；follow 节奏 = **手动触发（用户拍板）**——用户发话后执行 pull → 全量 rust 测试（core + cabi 串行）→ mcp 冒烟 → Cargo.lock 变更随提交入库，起步不挂定时自动化。上游 0.1.x API 长期稳定，break 风险低；一旦 break 由测试面拦截、按需适配。
- **D3 ABI 独立入口，不绑句柄**：`logcore_raw_search(params_json, out_json) -> i32`，无 handle 参数——搜索作用域是文件系统路径，与已打开文档无状态耦合。同步一次调用（对齐 page/context 风格），不走轮询 job：结果有 maxHits 硬帽、输出有界（count 形态输出 O(1)）。params 含 `mode` / `offset`（agent 友好输出面见 D11）。
- **D4 大小写三模式映射**：sensitive → matcher 的 case_insensitive(false) 且关 smart_case；insensitive → case_insensitive(true)；smart → 开 smart_case。缺省 sensitive（rg 原始口径；与 filter 的 `case:false` 缺省不同源，各自保持与上游/既有契约一致，互不牵连）。
- **D5 遍历口径**：`grep-walker` 的 WalkBuilder 缺省 = rg 原始口径（尊重 .gitignore/.ignore/.rgignore、跳过隐藏）；`hidden` / `noIgnore` 入参分别开启对应开关。glob 过滤用 walker 内建的 glob 集合（rg `-g` 同源实现）：模式按相对路径匹配、`!` 前缀排除且排除优先，规格原生白拿。**确定性手段 = WalkBuilder 按文件名排序产出**（单线程只是不并发，不等于顺序确定）。**单文件输入的过滤参数适用性**（glob/hidden/noIgnore 是否作用于显式路径）rg 行为不易从文档断言，实施期探针取证后按取证结果定稿测试断言（spec 场景已按「与 rg 原始行为一致」落契，取证记录归探索笔记）。
- **D6 二进制与多行**：searcher 开 `binary_detection(quit(0))`——二进制文件静默跳过（rg 缺省行为）；`multi_line(bool)` 直通 multiline 入参。编码由 searcher 自带 BOM 探测 + lossy 呈现。
- **D7 硬帽拒绝式**：引擎常量硬帽（命中 1000、上下文行 10、offset 宽松上限 10^6——防 agent 误传超大值引发长时间空扫描），越帽与非法值一律参数错误拒绝，不静默钳制（沿既有「超限拒绝」风格）。截断计数跨文件累计。
- **D8 mcp 工具沿 search.ts 模式**：zod strict schema + `withErrorEnvelope`；无 doc 路由（path 直传引擎）；`maxHits` 缺省 = 100（引擎硬帽仍 1000，agent 友好缺省，理由见 D11）；描述文案英文风格沿现有工具，含 Rust 正则语法、物理行号不重映射、rg 遍历口径与大结果工作流的警示。描述断言测试固化（§2.7 教训）。
- **D9 许可合规走 MIT 选项**：grep 家族 Unlicense OR MIT 对 Apache-2.0 均兼容；NOTICES 按 MIT 选项声明（版权行 Andrew Gallant / BurntSushi；MIT 全文 §5 已有）。决策项已拍板（2026-12-16）：顺路补齐全部存量引擎直接依赖声明，不只 grep 家族。
- **D10 regex 版本族验证前置**：grep-regex 与核心现有 `regex 1.13` 可能版本族交叉；接入后 `cargo tree` 确认无同族多版本分裂，有分裂则锁版本收敛。
- **D11 agent 友好输出面**：结果三态 `mode`（content 明细 / count 精确计数 / files 文件分布）+ `offset` 分页 + 相对路径呈现 + 工具缺省 `maxHits` 100。理由：agent 上下文 token 经济——count 输出 O(1) 让 agent 先摸规模（全量扫描换精确总数，rg `--count` 同口径），files 分布表引导 glob 收窄，offset 配合确定性遍历序小口取明细；全量明细只烧 token 不添信息。三态下 maxHits 语义各归其位：content 限命中条数、files 限文件数、count 不适用（否则总数失真）。配套口径：count/files 形态忽略 before/after（容错友好，agent 固定参数集换 mode 不报错）；files 分布列表按遍历产出顺序；相对路径分隔符统一 `/`（agent 友好，避免 `\` 转义噪音）；多行命中 text = 完整匹配文本（内嵌换行转义）；校验职责单一权威——mcp 只校形状与类型，取值域硬帽由引擎判定并透传错误。工作流文案写进工具描述并以断言固化。

## Risks / Trade-offs

- **可复现性前置**：构建从「clone 即可」变为「clone + 同级 ripgrep」；CI 与 BUILDING 文档兜底（D1），属于用户拍板形态的既定代价。
- **上游 pull 引入行为漂移**：rg 遍历/匹配缺省语义可能随上游演进微调；测试断言以 spec 场景为准，漂移会被场景测试拦截。
- dll 体积增量约 1~2 MB：可接受。
- 大目录同步调用阻塞 koffi 调用线程：maxHits 硬帽限输出不限扫描时长；count/files 形态同样全量扫描（输出小但时间不省）；超大目录最坏耗时可观测（elapsedMs 返回），与 page 同口径不另做超时包装。
