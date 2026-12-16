# NOTE-RG-DLL —— ripgrep 内核以 DLL 形式接入 MCP 的可行性探索

日期：2026-12-15。状态：探索完成，未立项。

## 结论

**可行，且不需要 clone ripgrep 仓库。** ripgrep 的搜索内核本就以库形式发布在 crates.io（`grep` crate 家族，仓库即 ripgrep master 的 `crates/` 子目录）：

- `grep-regex` 0.1.15、`grep-searcher` 0.1.18（2026-11-23 仍在发版，活跃维护）
- facade crate `grep` 0.4.2
- MSRV 1.96（本仓库工具链锁 1.99.1，满足）
- 许可 Unlicense OR MIT，可商用

## 探针实测（已跑通）

位置 `.tmp-test/rg-probe/`（gitignored）。cdylib + C ABI，暴露 `rgp_search(path, pattern, max_matches) -> char*`（JSON 行数组）+ `rgp_free`：

- 内部用 `RegexMatcher` + `SearcherBuilder` + 自定义 `Sink` 收集命中行（带行号、支持 max_matches 提前停止）。
- release 构建 **2.16 MB**（strip symbols），依赖 grep-regex/grep-searcher 及其传递依赖（regex-automata 等）。
- Python ctypes 加载调用实测通过：正则 `error: \w+` 命中 3/5 行，JSON 解析正确，内存释放正常。

## 与本仓库的接入路径

自然落点是现有 Rust 引擎链：`crates/core`（引擎）→ `crates/cabi`（C ABI → logcore.dll）→ `mcp/`（Node + koffi 加新工具）。两条路线：

1. **依赖接入（推荐）**：在 cabi/core 里 `cargo add grep-searcher grep-regex`，新增导出函数（如按文件/按内存块的正则搜索），MCP 侧加新工具（如 `rgsearch`）。无新外部进程、部署零变化（dll 已随 mcp vendor 同步）。
2. **clone/vendor**：仅当需要改源码或离线供应链审计才必要；目前 crates.io 拉依赖即可，clone 属多余动作。

## 备选路线（未选）

- **spawn rg.exe 子进程**：实现最简（MCP 里 child_process），但引入外部二进制分发问题（部署目录、版本、PATH），与本仓"引擎进 dll"的既有架构不一致。

## ripgrep 内核能带来的增益（相对自研搜索）

- regex 引擎的 literal 预过滤、SIMD、懒 DFA——大文件场景显著快于朴素逐行正则。
- `Searcher` 自带：行号、上下文行（before/after）、多行匹配开关、二进制检测、自动 UTF-16 转码、mmap 决策。
- `grep-walker` 可选：目录级递归搜索（对 B2 目录时间轴/多文件工作区是现成积木）。

## 猜测/未验证项（显式标注）

- 【猜测】dll 体积增量对 logcore 现有部署影响：独立 2.16MB，合入 logcore 后增量应相近量级，未实测合并后体积。
- 【猜测】与 logcore 现有搜索功能（MCP `search` 工具）的功能重叠度、替换/并存关系——需看 core 现有实现再定。
- grep 家族 0.1.x 属 0.x 版本，API 有微调风险，但该项目多年保持 0.1.x 演进，破环概率低。

## 后续（若立项）

走标准流程：propose 一个 change（改 cabi/core 公开 ABI + mcp 加工具，满足较大改动清单）。注意 §2.7：mcp 部署、schema 与文案核对、引擎 dll 双 profile 重建都要跟上。

## 附录：用户拍板修订（2026-12-16）

用户决策推翻本笔记两处结论：① 接入形态定为 **clone ripgrep 仓库到 logcat 同级 `ripgrep/` 目录 + 相对路径 path 依赖**（非 crates.io 版本依赖），此后跟随上游变更（pull → 全量回归 → Cargo.lock 刷新）；② 能力面定为 **通用检索工具**——目录递归（grep-walker）、多文件、命中携带文件路径 + 物理行号映射、rg 原始口径（ignore/隐藏/二进制/glob/case 三模式/多行），不绑定已打开文档。本笔记正文「clone 属多余」「仅文档内搜索」的表述以本附录为准。落地 change：`openspec/changes/rg-kernel-search/`。

## 附录二：2.4 探针取证结果（2026-12-16，rg HEAD 3e85c6c148fd）

单文件显式路径下过滤参数的 rg 原始行为（实测）：
- **glob：不过滤**——`rg needle -g '*.txt' a.log` 照搜（无论 glob 匹配与否）。
- **hidden：照搜**——显式传 `.hid` 文件正常搜索。
- **ignore：照搜**——显式传被 .ignore 排除的文件正常搜索（与 rg 文档「显式路径参数总是被搜索」一致）。
- 结论：单文件输入完全绕过 glob/hidden/noIgnore，实现（单文件直搜分支）与 rg 一致，`raw_search_single_file_filter_semantics` 断言落「glob 不匹配仍命中」。

实现侧踩坑记录：
- **encoding_rs 的 UTF_16LE.encode 不可作编码目标**：对 UTF_16LE 调 `encode()` 静默 fallback 输出 UTF-8 字节。构造 UTF-16 测试文件必须手写（`encode_utf16()` + `to_le_bytes()`）。测试文件 = FF FE BOM + UTF-8 体时，BOM 嗅探按 UTF-16 解码成乱码 → 必然 0 命中（曾误判为 binary detection / searcher 配置问题，二分定位两小时）。
- **上游结构变化**：ripgrep 当前 HEAD 已无 `grep-walker` crate（walker 能力并入 `ignore`）；依赖落点改为 grep-regex / grep-searcher / ignore 三件，glob 过滤用 ignore 的 OverrideBuilder（rg `-g` 同源实现）。
- grep-regex 内部 HIR `.utf8(false)`：含无效 UTF-8 字节的行仍可命中 ASCII 部分，无效字节以替换形式呈现——spec「编码与替换呈现」场景由 searcher 默认行为满足，无需额外配置。
- **多行命中 text 口径校准**：SinkMatch::bytes() = 匹配覆盖的完整行块（rg --multiline 输出口径），非精确匹配 span。spec 措辞已按此校准（「完整匹配文本」→「匹配覆盖的完整行块」）。
