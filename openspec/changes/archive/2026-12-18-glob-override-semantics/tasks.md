# Tasks

## 1. worktree 与基线

- [x] 1.1 按用户当轮指令**不使用 worktree**，直接在 `master` 分支实施：确认主工作树在开工前干净、无未提交改动，当前分支为 `master`（本条取代常规的独立 worktree 约定）
- [x] 1.2 跑基线并记录用例数：Rust 侧 `cargo test --workspace -- --test-threads=1`（**必须串行**，与 CI 同口径）；MCP 侧 `npm --prefix mcp test`；验证：两侧全绿并记下基线用例数，作为后续「无新增失败」的对照

## 2. 引擎侧：实现注释与行为回归用例

- [x] 2.1 在 glob 过滤处补实现注释：白名单 glob 命中后 ignore 规则与隐藏项判定对该文件不再生效（rg 原生口径）；同一文件被多个模式命中时以靠后的模式为准；仅否定模式时不覆盖上述判定；验证：diff 中仅注释行，行为零改动
- [x] 2.2 新增 Rust 用例 `raw_search_glob_whitelist_overrides_hidden_and_ignore`：白名单 glob 下，隐藏文件与被目录内 ignore 规则排除的文件均参与搜索并产生命中；验证：该用例通过
- [x] 2.3 新增 Rust 用例 `raw_search_glob_negate_only_keeps_hidden_and_ignore_excluded`：仅含 `!` 排除模式时，隐藏文件与被 ignore 排除的文件均不产生命中；验证：该用例通过，且与 2.2 一并通过
- [x] 2.4 新增 Rust 用例 `raw_search_glob_last_pattern_wins`：同一文件被包含与排除两种模式命中时以靠后者为准（排除在前、包含在后时包含胜出；顺序反转时排除胜出）；验证：该用例通过，与 2.2、2.3 一并通过

## 3. MCP 描述面修订与断言

- [x] 3.1 修订 `rgsearch` 的 `glob` 参数描述：写明白名单 glob 覆盖 ignore 规则与隐藏项判定、该覆盖使隐藏项开关与无视 ignore 开关对被匹配文件不再生效、同一文件被多个模式命中时以靠后的模式为准、以及以靠后的排除模式收窄命中范围的写法；验证：描述文案与引擎实际判定链逐项对得上
- [x] 3.2 修订 `rgsearch` 工具总描述：补入同一口径的英文锚点措辞（对齐 ripgrep 官方措辞，含覆盖 ignore 逻辑与模式顺序靠后优先两点），并给出「包含模式 + 靠后排除模式」的一行收窄示例；验证：总描述与参数描述口径一致、无重复冗余
- [x] 3.3 在 MCP 描述断言测试中新增用例，断言新增锚点、模式顺序口径与靠后排除收窄写法在位；验证：该断言用例通过，且既有描述断言全部仍绿

## 4. 文档数字联动

- [x] 4.1 同步 `docs/TESTING.md` §0 当前基线表的用例数：Rust 侧随 2.2–2.4 增 3 条、MCP 侧随 3.3 增 2 条，数字一变即更新（不等打 tag）；验证：基线表数字与实际跑测输出一致；并确认两份 README 的徽章与用例数行为 C# 面口径，本 change 未动 C# 用例故**不改 README**

## 5. 一致性核对、部署与收口验证

- [x] 5.1 逐项核对 `rgsearch` 的入参 schema（必填/可选、类型、取值域）与描述文案同实际功能一致，核对结果以显式断言固化；验证：核对清单逐项过，断言用例全绿
- [x] 5.2 构建并部署：执行 `npm --prefix mcp run build` 取其 `dist/` 作为部署来源；先备份部署目标的 `dist/` 为 `dist.bak-YYYYMMDD`（已存在同名备份时追加时间后缀，不覆盖），再同步构建产物；Rust 侧本 change 仅注释改动、产物无行为差异，仍按 §2.7 同步 `logcore.dll`（来源 profile 须在汇报中注明）；验证：备份位置与同步文件清单可报出，dll 来源 profile 已注明
- [x] 5.3 部署后冒烟：工具清单齐全、参数 schema 与新增描述锚点（覆盖 ignore 逻辑、模式顺序靠后优先）在位、既有工具不受影响；验证：冒烟结果逐项通过，异常时回滚即还原备份目录
- [x] 5.4 收口验证跑 CI 同口径全量：在**本机普通终端**执行 `bash scripts/ci-check.sh`（Rust 串行 UT、主仓 C# Release en-US、Next.Tests、MCP 含发现链回退），与 CI 流水线四作业面一致；沙箱内结果不作依据（已知伪失败类别）；验证：四个面全绿、无新增失败，测试数字与 4.1 已更新的一致

## 6. 合入与归档前收口

- [x] 6.1 实施内容直接在 `master` 上（按用户指令未使用 worktree，故无 wt 合入动作）：确认提交后 `master` 已含全部实施改动、无冲突残留、工作树干净
- [x] 6.2 归档前核对：`logcore/raw-search` 的 glob 需求全文与全部场景在归档合并后未被削减（含新增的顺序语义场景），`mcp/file-search` 的描述口径增列项在位；验证：逐条比对归档结果与本 change 的规格 delta

## 实施记录

- **未使用 worktree**：按用户当轮指令直接在 `master` 实施（授权语：「不使用 worktree，完成后直接归档，commit，清理」）。
- **Rust 全量**：`cargo test --workspace -- --test-threads=1` → core **1165** + cabi **76** = **1241 过 / 2 ignored**（基线 1162+76=1238，本 change +3）。
- **MCP 全量**：`npm --prefix mcp test` → **424/424 零跳过**（基线 422，本 change +2）。
- **沙箱注意**：Rust 侧夹具目录建在 `%TEMP%` 会被沙箱拒绝（`testutil.rs:25` PermissionDenied，同批 63 条同因伪失败）；须把 `TEMP`/`TMP` 指向仓库内 `.tmp-test-temp` 后重跑，口径与本机普通终端一致。
- **部署**：备份 `dist.bak-20261218`（152 文件）；同步 `dist/` 152 文件；`vendor/logcore.dll` 同步自 `logcore/target/release/logcore.dll`（**release profile**，本次仅注释改动，产物无行为差异）。
- **部署冒烟**：一次性脚本 `.tmp-test/smoke-glob-override.mjs`（不入库）17 项断言全过——工具清单齐全、`rgsearch` 描述与入参描述含覆盖锚点与顺序口径，且用部署副本的引擎实测：白名单 glob 命中 3 个文件（含隐藏文件与被 `.ignore` 排除文件）、仅否定模式只命中 1 个、排除在前时包含胜出、包含在前时排除胜出。
- **CI 同口径**：`bash scripts/ci-check.sh` → rust PASS(75s) / cs PASS(82s) / next PASS(32s) / mcp PASS(75s)，总墙钟 94s，全绿。
- **文档联动**：`docs/TESTING.md` 三处基线数字更新（§0 表 rust 1241 / mcp 424、§6 详细段、§7 mcp 主 run）；两份 README 徽章与用例数行为 C# 面口径，本 change 未动 C# 用例，不改。

## Workflow follow-up

- 归档：本 change 验收通过、且上列任务全部关闭（含 6.1）后，由用户明确指示时执行 `openspec archive glob-override-semantics`，并同批归档对应探索笔记、清除 worktree。
- 待办系统条目更正：外部待办中已被证伪的那条描述，其更正方式待维护者确认，不在本 change 任务内。
