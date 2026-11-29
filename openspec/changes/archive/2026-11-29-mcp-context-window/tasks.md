# Tasks

## 1. 准备

- [x] 1.1 建立本 change 的实施 worktree：分支 `wt/mcp-context-window`，目录按仓库约定落在仓库同级 `logcat-wt/mcp-context-window/`（本条只登记标识，路径以 `git worktree list` 为准）

## 2. 服务端实现（mcp/）

- [x] 2.1 新增 `src/tools/context.ts`：`context` 工具（入参 `doc?`/`anchor`/`before?`/`after?`，校验与错误通道按 design D1/D3；输出形状按 design D4），导出 input/output schema、标题与英文描述
- [x] 2.2 `DocumentManager` 新增窗口读取路径：区间换算（design D3 clamp）+ 按引擎单次页上限分批调用既有 `page` 并顺序拼接，行记录复用 `presentRow`；不新增引擎 FFI
- [x] 2.3 服务端注册 `context` 工具并接入工具列举；`rows` 工具描述末尾补 `context` 互链指引（design D5）；`mcp/README.md` 工具清单补一行；确认自述工具契约版本不递增（design D6）

## 3. 测试

- [x] 3.1 契约用例（无 dll 也可跑，沿用 `log-access.test.ts` 风格）：锚点缺失 / 非整数 / 为 0 / 负数 / 超总行数返回 `TOOL_FAILED`；`before`/`after` 为负数或超 `MAX_PAGE_ROWS` 返回 `TOOL_FAILED`；无驻留文档与不存在 doc 标识返回 `TOOL_DOC_NOT_FOUND`；schema 拒绝非整数参数
- [x] 3.2 引擎端到端用例（dll 门控，沿用 e2e 门控模式）：对称窗口含锚点行；缺省 before/after 为 50；头部收缩（窗口前界 = 1）；尾部收缩（窗口后界 = 总行数）；`before`/`after` 传 0 单侧不取行、两侧均 0 只返回锚点行；窗口内超长行截断且带标记；窗口行号升序连续且 `windowStart`/`windowEnd` 为收缩后真值
- [x] 3.3 全量测试：`mcp/` 跑 `npm test`（含既有用例无回归）；仓库根按测试口径跑受影响面测试并记录数字（口径见 docs/TESTING.md）

## 4. 收口

- [x] 4.1 更新工具描述与 README 校对（工具清单、行为描述与 spec 一致）；自检 diff 无任务外改动
- [x] 4.2 wt 合入目标分支：`git merge wt/mcp-context-window` 合入 **master**（归档前置条件，归档前须勾选关闭）
