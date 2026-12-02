# Tasks

## 1. 准备

- [x] 1.1 建 worktree：分支 `wt/mcp-tool-docs-sync`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施

## 2. 描述文案与断言更新

- [x] 2.1 `mcp/src/tools/list.ts` 与 `mcp/src/tools/rows.ts`：按 design D2 / D7 口径替换旧句——list 移除 "marks are read-only here"，标记来源改为"打开时从侧车恢复 + 本会话经 `marks` 工具写入"，`markedCount` 措辞改为当前总数口径；rows 移除 "written by a desktop shell session — this server never writes marks"（同口径）；顺手对齐 list 输出模式 `markedCount` 字段注释（D7）；断言落点为 marks 测试的既有描述断言组：新增两工具正向关键句断言 + 反向断言（不得再出现 `never writes marks` / `read-only here`，与该组对 search 的既有反向断言同款）；验证：`npm run build` 通过、对应断言用例通过
- [x] 2.2 `mcp/src/tools/marks.ts`：按 design D3 / D7 补持久化事实句——写入即时生效且只及标记集不改日志文件、持久化由引擎异步落盘承担、写入后稍候即可跨会话恢复、落盘为尽力而为且失败不作为写入错误上报；不写具体毫秒数；末句 "Use 'list' for the open-time restored mark count" 改为当前总数口径；同步更新描述断言；验证：`npm run build` 通过、对应断言用例通过
- [x] 2.3 `mcp/src/tools/search.ts` 标题与 `mcp/src/tools/export.ts` 描述：search 标题 `Count matching log rows` 改为覆盖查询与定位语义的新标题（与描述 "Query log rows…" 一致），export 按 design D4 补空结果集行为句（命中 0 行时创建 0 字节目标文件并成功返回）与导出前计数引导（`list` 查 `markedCount` / `search` 计数）；分别更新标题与描述断言；验证：`npm run build` 通过、对应断言用例通过
- [x] 2.4 `mcp/src/tools/search.ts` 描述按 design D8 补列范围事实：`msg` 条件只匹配正文（message 列）、tag 用 `tags` 条件搜；`case` 缺省 `false` 即默认大小写不敏感；同步在 marks 测试既有断言组补两条正向断言（`message body` / `case-insensitive by default` 关键句）；验证：`npm run build` 通过、对应断言用例通过

## 3. 回归

- [x] 3.1 全量回归：`npm test` 全量通过并报告口径数字（对比基线 167，mcp-marks-resolve 归档后口径，无新增失败）；确认 C# 侧无波及（本 change 未触 C# 代码，`dotnet test` 可选抽验）

## 4. 收口

- [x] 4.1 wt 合入目标分支：`git merge wt/mcp-tool-docs-sync` 合入 master（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`，本 change 未动 Rust 代码仍须全绿）；验证：master 上 `npm test` 通过、合入提交在位

## Workflow follow-up

- 归档后同步部署副本（MCP dist 为 JS 侧产物，引擎 dll 不变）：备份 → 同步 → 冒烟须显式断言部署副本中新文案在位（design D6，不再只做工具清单冒烟），可回滚；部署副本同步属 change 外动作，随归档指令一并确认。
