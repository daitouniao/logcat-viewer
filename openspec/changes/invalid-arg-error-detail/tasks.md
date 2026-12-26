# Tasks: invalid-arg-error-detail

## 1. 实施位置

- [x] 1.1 在独立 worktree 实施：标识 `invalid-arg-error-detail`（分支 `wt/invalid-arg-error-detail`，按 `git worktree list` 定位路径）；目标分支 `master`

## 2. 实现

- [x] 2.1 引擎校验拆分：`before` 与 `after` 各自独立校验，越界时错误归属字段分别为 `before` / `after`（不再合并为 `before/after`），原因文本保留硬帽数值 10
- [x] 2.2 宿主参数错误文案：参数类拒绝渲染为「字段名 + 引擎原因原文」；引擎未提供原因时降级为仅字段名；错误码保持 `TOOL_FAILED`
- [x] 2.3 导出受理守卫分流改为读取结构化字段，移除对 `Invalid argument: ` 前缀的字符串切片依赖
- [x] 2.4 `rgsearch` 工具描述与 `before` / `after` 入参描述写明前后各至多 10 行、两侧独立计算，并强调是上下文行数而非行号区间

## 3. 测试

- [x] 3.1 引擎单测：前置 11 拒绝且字段为 `before`、原因含 10；后置 11 拒绝且字段为 `after`；`before/after=10` 仍成功
- [x] 3.2 宿主单测：参数错误映射含字段与原因原文；原因键缺失时降级为仅字段名且不编造数值
- [x] 3.3 工具层单测：`before=11` / `after=11` 的用户可见错误分别含 `before` / `after` 与 `10`，且不含合并字段名
- [x] 3.4 描述断言：描述一致性测试新增「披露上限 10」断言；部署冒烟脚本同步新增检查项
- [x] 3.5 导出分流回归：`format` / `columns` 字段归属分流在文案变更后仍正确
- [x] 3.6 全量回归：Rust 串行、Next.Tests、旧版 C#（en-US）、MCP 全绿；用例数变化同批更新 `docs/TESTING.md` 与双 README（§3.3 联动）

## 4. 部署与收口

- [x] 4.1 `mcp` 变更按 §2.7 从 wt 构建部署到部署位并跑冒烟（备份原 `dist/`，核对描述与越界文案在位）
- [x] 4.2 `openspec validate invalid-arg-error-detail --strict` 通过
- [x] 4.3 wt 分支合入目标分支 `master`
