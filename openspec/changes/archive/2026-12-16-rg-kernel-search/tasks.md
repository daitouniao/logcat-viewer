# Tasks — rg-kernel-search

## 1. 依赖与许可

- [x] 1.1 实施位置：用户拍板（2026-12-16）不走 worktree，主工作树直接实施；2.3 wt 约定与 7.2 wt 合入相应豁免，本条勾选 = 拍板已记录
- [x] 1.2 clone `BurntSushi/ripgrep` 到仓库同级 `ripgrep/` 目录（上游原样，不本地修改；记录接入时 HEAD rev 供 ci.yml 固定）；`crates/core/Cargo.toml` 以相对路径 path 依赖 `grep-regex` / `grep-searcher` / `grep-walker`（指向同级 clone 的 crates 子目录）；`cargo tree` 验证 regex / regex-automata / regex-syntax 无同族版本分裂（design D10），Cargo.lock 更新
- [x] 1.3 `THIRD-PARTY-NOTICES.md` 新增 Rust 引擎依赖段：grep 家族（grep-regex / grep-searcher / grep-walker / grep-matcher）按 MIT 选项声明（版权行 + 许可列 + 随 dll 分发标注）；一并补齐存量引擎直接依赖声明（regex、aho-corasick、encoding_rs、flate2、tar、zip、sevenz-rust、serde、serde_json、arc-swap——2026-12-16 评审拍板 A）

## 2. 引擎实现（core + cabi）

- [x] 2.1 core 新增 raw_search 模块：params/out 结构（path/pattern/mode/offset/glob/case/maxHits/before/after/multiline/hidden/noIgnore → 三态输出：hits[path+line+text+上下文]/count+filesMatched/files 分布 + truncated + elapsedMs）、上限硬帽常量（命中 1000、上下文 10、offset 宽松上限 10^6，拒绝式；content 限命中条数、files 限文件数、count 不适用；count/files 忽略 before/after，design D7/D11）、walker 配置（rg 缺省口径 + hidden/noIgnore 开关 + glob 集合【相对路径匹配 + `!` 排除优先，rg `-g` 同源】+ 按文件名排序产出的确定性遍历，design D5）、searcher 配置（行号 + lossy + binary quit + multi_line + 大小写三模式，design D4/D6）、路径错误码（起始路径不存在/不可读，命名对齐 error.rs 现风格）、相对路径呈现（分隔符统一 `/`）与全局命中序（遍历序 + 行升序）。测试：`raw_search_single_file_hit` / `raw_search_dir_recursive_multi_file` / `raw_search_relative_paths` / `raw_search_relative_path_separator` / `raw_search_ignore_default_respected` / `raw_search_no_ignore_flag` / `raw_search_hidden_default_skipped` / `raw_search_hidden_flag` / `raw_search_path_missing_rejected` / `raw_search_unreadable_file_skipped` / `raw_search_within_file_ascending` / `raw_search_physical_line_no_remap` / `raw_search_empty_result_ok` / `raw_search_glob_filter` / `raw_search_glob_exclude_pattern` / `raw_search_single_file_filter_semantics` / `raw_search_case_default_sensitive` / `raw_search_case_insensitive` / `raw_search_case_smart` / `raw_search_multiline_cross_line` / `raw_search_multiline_full_match_text` / `raw_search_multiline_default_off` / `raw_search_max_hits_truncates_across_files` / `raw_search_max_hits_invalid_rejected` / `raw_search_count_exact_total` / `raw_search_count_files_matched` / `raw_search_count_cap_not_applied` / `raw_search_files_distribution` / `raw_search_files_order_traversal` / `raw_search_files_capped_truncates` / `raw_search_context_ignored_in_count_files` / `raw_search_offset_skip_across_files` / `raw_search_offset_beyond_total_empty` / `raw_search_offset_ignored_in_count_files` / `raw_search_offset_cap_rejected` / `raw_search_context_window` / `raw_search_context_boundary` / `raw_search_context_not_counted` / `raw_search_context_invalid_rejected` / `raw_search_binary_skipped` / `raw_search_utf16_and_lossy` / `raw_search_invalid_regex_rejected` / `raw_search_open_doc_unaffected`
- [x] 2.2 cabi 导出 `logcore_raw_search(params_json, out_json) -> i32`（无句柄，design D3）：JSON 解析、错误码映射（参数错 / 路径错 / 正则无效）、`logcore_free_string` 出参约定、lib.rs 文档注释。测试：`cabi_raw_search_roundtrip` / `cabi_raw_search_modes` / `cabi_raw_search_invalid_json` / `cabi_raw_search_error_codes` / `cabi_raw_search_path_error`
- [x] 2.4 单文件过滤参数探针取证：以同级 ripgrep clone 的 rg 实测显式单文件路径下 glob / hidden / noIgnore 的实际行为，取证记录归 `openspec/notes/NOTE-RG-DLL.md` 附录，按结果定稿 2.1 的 `raw_search_single_file_filter_semantics` 断言口径（spec 场景已按「与 rg 原始行为一致」落契）
- [x] 2.3 引擎双档重建：debug + release 各建，确认两档 dll 均为新版（mcp e2e harness release 优先、discovery.ts debug 优先，档位过期即版本错配）

## 3. 构建链适配

- [x] 3.1 `.github/workflows/ci.yml` rust 作业面：加 ripgrep 固定 rev checkout 到作业的仓库同级路径（rev = 1.2 记录值），保证 CI 可复现
- [x] 3.2 `docs/BUILDING.md` 写明构建前置：先 clone ripgrep 到仓库同级 `ripgrep/`（附指向与 rev 说明）

## 4. mcp 工具面

- [x] 4.1 新增 `src/tools/rgsearch.ts`：strict zod schema（path/pattern/mode/offset/glob/case/maxHits/before/after/multiline/hidden/noIgnore，缺省 maxHits=100，design D8/D11）、`withErrorEnvelope`、path 直传引擎（无 doc 路由）、三态输出形状（content/count/files）、引擎错误透传（路径错 / 引擎不可用降级）；注册进工具清单。测试：`rgsearch_schema_strict` / `rgsearch_dir_recursive_output` / `rgsearch_single_file_output` / `rgsearch_relative_path_output` / `rgsearch_glob_passthrough` / `rgsearch_case_modes` / `rgsearch_mode_count` / `rgsearch_mode_files` / `rgsearch_offset_passthrough` / `rgsearch_multiline_context_passthrough` / `rgsearch_param_validation` / `rgsearch_truncated_passthrough` / `rgsearch_path_error_passthrough` / `rgsearch_engine_unavailable_degraded`
- [x] 4.2 描述与 schema 一致性断言：工具标题、描述文案（Rust 正则语法口径、物理行号不重映射警示、rg 遍历口径、case 三模式缺省、maxHits 缺省 100、取值域、大结果工作流「先 count 摸规模 → files 看分布 → glob 收窄 → offset 分页」）入显式断言测试，`rgsearch_description_assertions`
- [x] 4.3 e2e：koffi 驱动真实引擎（release 档 dll）走 rgsearch 目录递归全链路（content 明细 + count 精确计数两形态）+ 发现链回退验证沿用既有 harness；测试口径计入 mcp 基线

## 5. 文档与基线

- [x] 5.1 `mcp/README.md` 工具清单补 rgsearch（一行 + 指向工具描述）；`docs/TESTING.md` 基线数字上移（rust core / cabi / mcp）
- [x] 5.2 核查对外描述面无漂移：rgsearch 工具描述与标题、schema 字段注释、mcp/README 行、（若主 README 提及 MCP 工具数则同步）；逐项以 4.2 断言覆盖，不得只靠人工核对

## 6. 测试收口

- [x] 6.1 rust 面：core + cabi 串行全过（已知 §3.7 伪失败类别如实报口径）
- [x] 6.2 mcp 面：全量过 + 回退 1 条过，报口径数字
- [x] 6.3 cs / next 面：本 change 不涉其代码，确认基线无回归（口径照 docs/TESTING.md）

## 7. 部署与收尾

- [x] 7.1 按 §2.7 部署：备份 `dist.bak-YYYYMMDD` → wt 内 `npm run build` 同步 → `vendor/logcore.dll` 同步（注明来源 profile）→ 冒烟：工具清单含 rgsearch + 4.2 描述断言 + 真实调用 rgsearch（目录递归 content 与 count 两形态样例）
- [x] 7.2 wt 合入豁免（用户拍板不走 worktree，主工作树直接实施于当前分支）；本条勾选 = 实施分支状态经用户确认
