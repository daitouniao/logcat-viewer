# Tasks: rgsearch-exclude-pattern

## 1. 实施位置

- [x] 1.1 直接在主工作树实施（用户当轮明确指示不使用 worktree）；目标分支 `master`，无需额外合入

## 2. 引擎（Rust）：入参、筛选与错误归属

- [x] 2.1 `RawSearchParams` 新增可选 `excludePattern`（camelCase 反序列化）；空串与主正则按同一参数错误口径拒绝；校验顺序为主正则在前、排除正则在后的确认点落在 `build_matcher` 调用处；验证：`cargo test -p logcore_core raw_search_exclude_pattern_empty_rejected` 与 `raw_search_exclude_pattern_primary_error_first` 通过
- [x] 2.2 排除 matcher 构造：与主 matcher 共用 `case` 与 `multiline` 参数，每次搜索编译一次（不逐文件构造）；验证：`cargo test -p logcore_core raw_search_exclude_pattern_case_shared` 通过
- [x] 2.3 剔除接线（设计的 D1/D3）：命中字节匹配排除正则时不推进 `global_index`、不调 `record_file_hit`、清 `pending_before`、置 `last_skipped` 后继续扫描；验证：`raw_search_exclude_pattern_filters_lines`、`raw_search_exclude_pattern_count_mode`、`raw_search_exclude_pattern_files_mode_skips_all_excluded`、`raw_search_exclude_pattern_does_not_consume_offset_or_cap`、`raw_search_exclude_pattern_context_not_attached` 全部通过
- [x] 2.4 多行与转码路径：多行命中按完整块判定（块内任一位置匹配即剔除）；GBK 转码文件按解码后文本判定且保留 `encoding` 标注；缺省不携带参数时行为与改动前一致；验证：`raw_search_exclude_pattern_multiline_block`、`raw_search_exclude_pattern_gbk_transcoded`、`raw_search_exclude_pattern_absent_unchanged` 通过
- [x] 2.5 错误归属键：排除正则语法非法时沿用 `REGEX_INVALID` 与既有诊断附注键，并额外携带归属键 `field`（值 `excludePattern`；主正则错误的键集与文案不变）；验证：`raw_search_exclude_pattern_invalid_regex_field` 通过，且既有正则诊断用例零改动仍绿

## 3. MCP：schema、透传与描述

- [x] 3.1 schema 新增 `excludePattern`（非空字符串、可选、带描述）；`rgsearchInputSchema` 仍为 strict 模式；同批更新 `rgsearch.test.ts` 里硬编码的参数名集合断言（新增一个键，漏改必红）；验证：`npm --prefix mcp test` 中参数名集合、strict 模式与「最小合法入参仍为 path + pattern」三条用例通过
- [x] 3.2 `handle` 透传 `excludePattern` 到引擎请求（未携带时不下发该键）；验证：`mcp/test/rgsearch.e2e.test.ts` 新增「带排除参数返回剔除后结果」用例通过
- [x] 3.3 描述按 design 的「描述情报点清单」四条收敛：参数描述写全三态统一、不占配额、口径共用（`case` 与多行整块）、错误归属；工具描述只加一句摘要并保留三条兜底；验证：`mcp/test/rgsearch.test.ts` 四条新增情报点断言全绿，且 `mcp/test/tool-description-sync.test.ts` 的既有 rgsearch 断言仍绿（新文案不得出现 1 基口径措辞）
- [x] 3.4 体积上限常量与主规范同步：`TOOL_DESC_LIMIT 3900 → 4100`、`TOTAL_DESC_LIMIT 6600 → 6900`（`PARAM_DESC_LIMIT` 保持 800）；验证：体积断言用例通过，实测工具 3784 / 新增参数 484 / 合计 6886（均在上限内）
- [x] 3.5 非法排除正则的对外文案：错误首行为 `Invalid regex (excludePattern): <原文>`，含位置与带指示符诊断；验证：e2e 用例断言错误码 `TOOL_FAILED` 且文案含 `Invalid regex (excludePattern)`

## 4. 契约与文档

- [x] 4.1 逐条核对 spec delta 与实现：`logcore/raw-search` 的两条 ADDED 需求、`mcp/file-search` 的 ADDED 与两条 MODIFIED，每一条需求都有对应用例或断言；验证：核对清单逐条勾掉，缺一即补
- [x] 4.2 用例数变化时同批更新 `docs/TESTING.md` 与双 README 的测试数字/徽章；验证：rust core 1211→1223、合计 1289→1301、mcp 559→561、README 总数 3,935/3,944→3,963 已同步（Rust 行原有 1283 漂移一并收敛到 1301）
- [x] 4.3 按 proposal 的对外描述面逐项核对并记录结论：`mcp/README.md`（不枚举工具参数）、双 README（未描述该参数）、`docs/BUILDING.md`（已含引擎动态库同步步骤，例行动作）、cabi 的通用搜索入口注释（只指向 spec，不枚举参数）——四项均无需改动；验证：四项结论写进汇报，若发现描述漂移则补改
- [x] 4.4 写探索笔记 `openspec/notes/RGSEARCH-EXCLUDE-PATTERN.md`：三层排除的能力现状、lookaround 不可用的取证、筛选点唯一、描述预算实测数字、四项决策记录；验证：文件存在且内容不含本机绝对路径，归档时同批移入 `openspec/notes/archive/`

## 5. 测试

- [x] 5.1 Rust：`cargo test -p logcore_core raw_search` 全过（80/80，新增 12 条），既有用例零回归
- [x] 5.2 MCP：`npm --prefix mcp test` 全量过（561/561，零跳过；新增 2 条 e2e），含描述断言与引擎 e2e
- [x] 5.3 push 前置（`bash scripts/ci-check.sh`）：本轮不推送，故未执行；已在汇报中如实标注「全量 Rust 串行受沙箱删除语义伪失败影响未验证」，推送前须在普通终端补跑，全绿才可 push

## 6. 部署与冒烟（wt 内构建，apply 完成后即部署）

- [x] 6.1 备份部署目标 `dist/` 为 `dist.bak-YYYYMMDD`（同名追加时间后缀），备份 `vendor/logcore.dll`；验证：两份备份存在（`dist.bak-20261226-1304`、`logcore.dll.bak-20261226-1304`）
- [x] 6.2 同步主工作树内 `npm run build` 产物到部署目标 `dist/`，同步 `logcore/target/release/logcore.dll` 到 `vendor/logcore.dll`；验证：部署位 rgsearch.js 含 4 处 `excludePattern`，vendor dll 时间戳为本次 release 构建（2026-12-26 13:03，4,854,784 B）
- [x] 6.3 部署冒烟：① 工具清单含 `excludePattern` 且描述文案在位；② 带排除正则的真实搜索返回剔除后结果（三态各验一次）；③ 非法排除正则返回 `TOOL_FAILED` 且文案含 `excludePattern`；验证：`--toolset all` 与 `--toolset search` 两轮冒烟全通过（三态在引擎用例覆盖，冒烟验 content + 错误归属）

## 7. 收口

- [x] 7.1 `openspec validate rgsearch-exclude-pattern --strict` 通过
- [x] 7.2 不使用 worktree：直接在主工作树实施并落在 `master`，无分支合入动作（用户当轮明确指示）
- [x] 7.3 确认工作区改动与 tasks 一致（无任务外改动），清理临时取证残留；验证：`git status` 只剩本次任务相关改动

## Workflow follow-up

- 用户明确说「验收通过」后，另等「可以归档」指令再执行 `openspec archive rgsearch-exclude-pattern`（归档与 worktree 清除同批）。
- 归档前确认 tasks 全部关闭且 wt 已合入 `master`。
