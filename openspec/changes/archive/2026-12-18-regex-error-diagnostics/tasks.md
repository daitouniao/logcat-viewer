# Tasks

> 本次 apply 在独立 git worktree `wt/regex-error-diagnostics` 中实施（路径以 `git worktree list` 定位）。目标分支：`master`。

## 1. Rust 引擎：错误模型与附注键

- [x] 1.1 在 `crates/core/src/error.rs` 新增正则诊断附注键常量（诊断文本 + 字节 offset + line + column），与 `REGEX_ERROR_INDEX_KEY` 并列；验证：`REGEX_INVALID` 的 `param_keys` 仍为 `["reason"]`，新增键不出现在该表中
- [x] 1.2 在 `crates/core/src/error.rs` 扩展 `regex_invalid` 之类的构造路径，使其可携带附注键；验证：既有 `crates/core/src/filter_regex_tests.rs` 中 `reason` 四值（`syntax` / `too_long` / `too_many` / `too_size`）与 `index` 断言仍成立

## 2. Rust 引擎：过滤路径诊断

- [x] 2.1 在 `crates/core/src/filter.rs` 中把 `regex_syntax::parse` 的错误由整体丢弃改为提取 kind / span / Display 并写入诊断附注键；验证：新增用例「语法非法时 `reason == "syntax"` 且携带诊断附注键，offset / line / column 对应调用方提交的原文」
- [x] 2.2 验证 `crates/core/src/query.rs` 既有 `reason == "syntax"` 断言仍成立，且该路径下非语法类拒绝不带诊断附注键；验证：新增用例「规模类拒绝只带 `reason`（及 `index`），不带诊断附注键」
- [x] 2.3 验证多条正则条件时诊断定位到出错的那一条；验证：新增用例「含多条正则、第 k 条非法时，诊断附注键的 `index` 指向第 k 条且位置对应第 k 条的原文」

## 3. Rust 引擎：原始搜索路径诊断

- [x] 3.1 在 `crates/core/src/raw_search.rs` 中把 `grep-regex` 的错误长文本从 `reason` 移出，`reason` 改为语义枚举，长文本与位置写入诊断附注键；验证：既有 `crates/core/src/raw_search_tests.rs` 中 `params.contains_key("reason")` 断言改为断言 `reason == "syntax"`
- [x] 3.2 在 `crates/core/src/raw_search.rs` 中于 `grep-regex` 拒绝之后调用 `regex_syntax::parse` 重算诊断，保证位置以**调用方提交的原文**为基准；验证：新增用例「pattern `[unclosed` 的诊断 offset 指向用户原文内出错字符，不指向引擎包装形态 `(?:...)`」
- [x] 3.3 验证诊断重算不改变既有接受集：搜索路径仍接受 `(?-u:\W)`；验证：新增用例「`(?-u:\W)` 在原始搜索路径不被拒绝」（引擎判定权威不变）

## 4. Rust 引擎：ABI 能力位

- [x] 4.1 在 `crates/cabi/src/lib.rs` 的 `ABI_CAPABILITIES` 新增 `regexDiagnostics`；验证：能力位查询返回该条目，既有 10 项不变

## 5. MCP 服务端：专用错误形态

- [x] 5.1 在 `mcp/src/logcore/codes.ts` 的 `mapEngineError` 增加引擎码 17（`REGEX_INVALID`）分支，输出 `Invalid regex` + pattern 原文 + 字节 offset + 行列号 + caret 诊断块；验证：新增测试断言错误码为 `TOOL_FAILED`、描述含原文与位置、且**不以** `Logcore operation failed: ` 通用前缀开头
- [x] 5.2 验证计数查询（`search` / `rows` / `summarize` 的过滤条件通道）同样走该专用形态；验证：新增测试断言非法正则条件被拒时描述含 pattern 原文与位置
- [x] 5.3 在 `mcp/src/contract.ts` 将 `CONTRACT_VERSION` 由 `0.7.0` 改为 `0.8.0`，并同步 `mcp/test/contract.test.ts`、`server.test.ts`、`engine-parity.test.ts`、`e2e.test.ts` 中 4 处 `'0.7.0'` 断言；验证：`mcp/test` 全绿

## 6. MCP 服务端：能力协商与工具描述

- [x] 6.1 在 MCP 侧按 ABI 能力位 `regexDiagnostics` 协商：引擎具备该能力时请求并渲染诊断，不具备时降级为通用文案；验证：新增测试覆盖「能力位缺失时错误仍为 `TOOL_FAILED` 且降级文案可用」
- [x] 6.2 在 `mcp/src/tools/rgsearch.ts` 与 `mcp/src/tools/search.ts` 的工具描述与 pattern / msg 参数描述中写明正则语法口径与错误形态；验证：新增断言检视描述文本包含口径说明，且与实际参数形状一致

## 7. 测试与验证

- [x] 7.1 跑 Rust 串行 UT（口径见 `docs/TESTING.md`）：受影响模块全过 + 全量无新增失败；验证：core 1171 + cabi 76 = 1247 过 / 2 ignored（串行口径）
- [x] 7.2 跑 `mcp/test` 全量；验证：428/428 全过、零跳过（引擎 e2e 启用）
- [x] 7.3 跑 CI 同口径四作业面（`bash scripts/ci-check.sh`）：rust / cs / next / mcp 全 PASS，确认契约版本递增未波及其他面；验证：汇总「全绿 ✔」
- [x] 7.4 更新 `docs/TESTING.md` 的测试数字（rust 1241 → 1247、mcp 424 → 428）；README 徽章只承载 C# 用例数（935，未变），无需改；验证：数字与实际测试结果一致

## 8. 部署与交付

- [x] 8.1 部署 MCP：将 wt 内 `npm run build` 产出的 `dist/` 备份原 `dist/` 为 `dist.bak-YYYYMMDD` 后同步到部署目标 `logcat-mcp/`；验证：备份 `dist.bak-20261218-203730`（152 文件）存在，同步 152 文件、无陈旧文件、关键文件哈希一致
- [x] 8.2 部署 MCP 后做冒烟验证：工具清单齐全 + 关键文案断言在位（非法正则专用形态的实际返回）；验证：冒烟 14 项全 PASS（工具清单 11 项齐全、rgsearch 与计数两条专用形态断言、合法正则未回归）
- [x] 8.3 部署 Rust 引擎：同步 `logcore/target/release/logcore.dll` 到部署目标 `vendor/logcore.dll`，并在汇报中注明来源 profile；验证：SHA256 与 wt 构建产物一致（原 dll 备份为 `logcore.dll.bak-20261218-203807`）
- [x] 8.4 wt 合入目标分支 `master`（`git merge wt/regex-error-diagnostics`）；验证：合并无冲突且 `git log` 可见该变更（提交 `9c06787`）

## Workflow follow-up

- 归档本 change（用户明确指示后执行 `openspec archive regex-error-diagnostics`，并同批归档关联探索笔记、清除 worktree）。
- 归档前须确认 tasks 全部关闭且 wt 已合入 `master`。
