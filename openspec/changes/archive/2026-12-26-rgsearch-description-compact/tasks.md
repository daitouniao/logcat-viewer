# Tasks: rgsearch-description-compact

## 1. 实施位置

- [x] 1.1 与基座 change 共用同一 worktree：标识 `invalid-arg-error-detail`（分支 `wt/invalid-arg-error-detail`，按 `git worktree list` 定位路径）。原因：本 change 的描述依赖 `invalid-arg-error-detail` 尚未提交的改动（上下文上限披露），另建 wt 会缺该基座；合入顺序：先 `wt/invalid-arg-error-detail` → `master`，再本 change 的改动 → `master`

## 2. 描述压缩

- [x] 2.1 重写 `rgsearch` 工具描述为分段短句：按 design 情报点清单归属，只留跨参数/流程性情报与三处摘要（上下文上限 10、无 `context` 参数、maxHits 100/1000），体积 ≤ 2400 字符
- [x] 2.2 重写 12 个参数描述：各自取值域与细则，去掉与工具描述重复的叙述；单个 ≤ 700 字符（`glob` 从 1075 收到 ≤ 700）
- [x] 2.3 逐字保留 design D3 列出的短语锚点，确保既有断言与部署冒烟继续生效

## 3. 测试

- [x] 3.1 情报点断言：按 design 清单把 `rgsearch.test.ts` 的逐句断言改为表驱动「情报点 → 宽松正则」，清单每条至少一条断言
- [x] 3.2 体积上限断言：工具描述 ≤ 3800、单参数 ≤ 800、合计 ≤ 6600（实测 3602 / 2620 / 6222；超限即红）
- [x] 3.3 参数面不变断言：参数名集合、类型与必填性、输出模式与压缩前一致（防止「顺手改了 schema」）
- [x] 3.4 `tool-description-sync.test.ts` 保留既有锚点断言并补体积上限；`mcp/dev/smoke-deploy.mjs` 的描述与越界文案检查项保持有效
- [x] 3.5 全量回归：MCP 全量（引擎 e2e 启用）零失败零跳过；用例数变化同批更新 `docs/TESTING.md` 与双 README

## 4. 部署与收口

- [x] 4.1 从 wt 构建部署到部署位并跑冒烟（`--toolset all` 与 `--toolset search` 两个实例面），核对新描述与越界文案在位
- [x] 4.2 `openspec validate rgsearch-description-compact --strict` 通过
- [x] 4.3 前置：`wt/invalid-arg-error-detail` 已合入 `master`；本分支（`wt/invalid-arg-error-detail`，本 change 与之共用）合入 `master`
