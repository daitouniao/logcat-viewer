# Tasks

## 1. 准备

- [x] 1.1 在 change 专属的独立 git worktree 中实施本 change：分支 `wt/mcp-error-field-mapping`，工作树路径以 `git worktree list` 定位（不写本机绝对路径）；验证：`git worktree list` 能看到该分支，主工作树保持干净
- [x] 1.2 取测试基线：在 worktree 内执行 `npm test`（mcp 包，`npm run build && node --test "dist/test/*.test.js"`），记录通过/失败条数；验证：基线失败数为已知集合且与主分支一致，无新增失败

## 2. 错误映射层实现

- [x] 2.1 按 design D1/D2/D3 改 `mcp/src/logcore/codes.ts` 的错误映射兜底分支：字段归属存在时输出形如 `Invalid argument: row` 的文案（含字段名，**不含引擎错误码的名称或数值**）；无字段归属时沿用既有文案逐字不变；验证：带字段的错误文案含该字段名且不含引擎码字样，无字段归属的错误文案与改前逐字一致
- [x] 2.2 同步 `mcp/src/logcore/codes.ts` 顶部与映射函数的字段注释：在既有「码归一、原文保留」口径旁补写「字段归属透出」；验证：注释与 design D1–D3 一致，无过期描述
- [x] 2.3 按 design D1/D7 改打开阶段的错误映射（`mcp/src/docs/manager.ts` 的引擎错误事件映射）：字段归属存在时同样输出形如 `Invalid argument: <字段名>` 的文案（不外露引擎码），无字段归属时沿用其既有文案（打开失败需重开的提示保留）；把该处的兜底文案构造提取为可单测的纯函数；验证：提取后打开阶段的既有错误文案断言仍全部通过

## 3. 测试

- [x] 3.1 改 `mcp/test/logcore-error-map.test.ts`：在既有用例「参数类与过滤拒绝归 TOOL_FAILED 并保留 reason」基础上，补「参数类拒绝带字段归属时文案指明该字段名、且不携带引擎原始错误码」的断言，并保留「无字段归属时沿用既有兜底文案」的断言；验证：该文件全部用例通过
- [x] 3.2 改 `mcp/test/marks.test.ts` 的用例「标记/取消/清空全链路：幂等、可见性、越界拒绝与文件不变」：对行号超出总行数被拒的断言补「错误描述指明行号字段」；验证：该用例通过，且既有的行号非法（0/负数/非整数）被拒断言不受影响
- [x] 3.3 回归复核既有断言（改动不得波及既有文案）：① 正则/子串拒绝的文案逐字等于既有形态；② 导出受理守卫的拒绝文案仍是其自有文案、不带引擎码；③ 工具层拒绝路径仍不泄漏引擎原始 InvalidArg；验证：上述三处既有断言全部通过，且 `mcp` 包全量测试无新增失败
- [x] 3.4 为打开阶段的错误映射补映射层单测：字段归属存在时文案含字段名且不含引擎码，无字段归属时沿用既有文案；验证：该单测通过

## 4. 全量验证与部署

- [x] 4.1 在 worktree 内执行 `npm test`（mcp 包全量），口径见 `docs/TESTING.md`；验证：相对基线无新增失败，失败项全部落在已知跳过类别内
- [x] 4.2 按仓库部署规范从 worktree 构建产物并同步到**仓库规范记载的 MCP 部署目标目录**：先备份原产物目录再覆盖；冒烟验证显式断言新文案在位（用越界行号请求触发参数类拒绝，断言错误描述含字段名且不含引擎码），不是只看进程能起；验证：备份存在、同步文件清单明确、冒烟断言通过。对外发版的解包落地由发版流程负责，不在本任务范围
- [x] 4.3 文档数字联动：本 change 新增用例后，`docs/TESTING.md` 的 MCP 用例数须同批更新为实测值（README 徽章为 C# 主仓口径，不受影响，不动）；验证：`docs/TESTING.md` 记录的 MCP 用例数与 `npm test` 实测条数一致

## 5. 收口

- [x] 5.1 将 worktree 分支 `wt/mcp-error-field-mapping` 合入目标分支 `master`；验证：`master` 上 `npm test` 仍无新增失败
- [x] 5.2 核对 change 内的规格 delta 与实现一致：归档前确认 `mcp/server-shell` 与 `mcp/marks` 两条新增需求均已由测试覆盖；验证：每条需求至少对应一个通过的场景断言
- [x] 5.3 确定关联探索笔记在归档时的处置：开放问题归属矩阵笔记还服务其他尚未实现的条目，**本 change 归档时不归档该笔记**（留在 `openspec/notes/`），并在归档汇报中写明该笔记的后续归档时机；验证：归档后该笔记仍在 `openspec/notes/` 且内容未被冻结

## Workflow follow-up

- 用户明确指示后执行 `openspec archive mcp-error-field-mapping`（需 tasks 全部关闭且 `wt/mcp-error-field-mapping` 已合入 `master`）。
- 归档时同批清除该 change 的 worktree（`git worktree remove`）。
- 归档时**不**归档关联探索笔记（开放问题归属矩阵）：该笔记仍服务于其他尚未实现的条目，留在 `openspec/notes/` 继续维护，待其余条目各自归档时再处理。
