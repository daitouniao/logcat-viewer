# Tasks

## 1. 引擎绑定层补绑

- [x] 1.1 建 worktree：分支 `wt/mcp-marks-resolve`，worktree 标识即该分支名（路径以 `git worktree list` 定位），本次 apply 全部在该 worktree 实施
- [x] 1.2 `mcp/src/logcore/binding.ts` 补绑 6 个导出：`logcore_mark` / `logcore_unmark` / `logcore_clear_marks`（SourceHandle 单参）、`logcore_next_mark` / `logcore_prev_mark`（SourceHandle + anchor + out int64）、`logcore_query_resolve`（QueryHandle + doc_row + out int64）；签名与缺省 out 语义按 design D6；验证：`npm run build` 通过，绑定单元测试覆盖 out 指针缺省值与错误码优先语义
- [x] 1.3 binding 层单测：导航与 resolve 的 `-1` 无结果 / 错误码映射断言（mock 句柄形态沿用既有 binding 测试模式）；验证：`npm test` 对应用例通过

## 2. marks 工具实现

- [x] 2.1 `mcp/src/tools/marks.ts`：输入 schema（`doc` 缺省驻留、`action: mark|unmark|clear|next|prev`、`row` / `anchor` 可选）、行号 1 基↔引擎 0 基换算（design D3）、缺省锚点按方向归一（next 传引擎 -1、prev 传引擎总行数，design D7）、显式整数锚点透传、无结果返回 `row: null`（design D4）、写入与导航结果均含当前标记总数 `markedCount`（design D10）；验证：`npm run build` 通过
- [x] 2.2 `marks` 工具注册到工具清单（server.ts / index.ts 的工具表与描述文案），同步 `mcp/README.md` 的工具清单表述（加 `marks`），描述注明「导航基于当前标记集」「写入只及标记集不改日志文件」；验证：工具清单测试断言新工具与描述关键句在位，README 与工具表一致
- [x] 2.3 marks 契约单测：覆盖 spec 场景——标记/取消/清空幂等、行号 0 / 负数 / 越界 / 非整数拒绝（`TOOL_FAILED`）、清空空集成功、导航缺省锚点、导航无结果、锚点非法拒绝、`TOOL_DOC_NOT_FOUND`；验证：`npm test` 新增用例全过
- [x] 2.4 marks 引擎降级契约单测：引擎缺失 → `TOOL_ENGINE_UNAVAILABLE`、无驻留文档（装载未完成同口径）→ `TOOL_DOC_NOT_FOUND`、句柄不可恢复 → `TOOL_ENGINE_HANDLE_INVALID`（映射沿用既有口径，见 design D5 兜底说明）；验证：`npm test` 新增用例通过

## 3. search resolve 模式

- [x] 3.1 `mcp/src/tools/search.ts` 增 `mode: 'resolve'`：复用 `logFilterSchema` 与有效条件校验（空条件拒绝口径与 count 一致）、锚点缺省 0、结果 `{ row: number | null, count: number } + 概况`（design D10）、不返回行文本；验证：`npm run build` 通过
- [x] 3.2 resolve 契约单测：覆盖 spec 场景——锚点即结果行、锚点居间取距离最近者、等距取行号较小者、缺省锚点取首结果、负数锚点与越界锚点按 clamp 语义不拒绝、空结果集返回 `row: null`、空条件拒绝、非整数锚点拒绝、不返回行文本、`TOOL_DOC_NOT_FOUND`；验证：`npm test` 新增用例全过
- [x] 3.3 更新 `search` 工具描述：移除「v0 仅支持 count」「this server never writes marks」表述，改为引导 marks 写入与 resolve 定位的组合链路（design D8）；验证：描述断言测试更新并通过

## 4. 语义联动与集成验证

- [x] 4.1 markedOnly 联动核查：标记写入后 `rows`（markedOnly 过滤 + 行记录标记字段）与 `search`（markedOnly 计数）即时反映变更——契约单测以内存侧标记桩验证可见性链路；验证：既有 markedOnly 用例回归通过 + 新增联动用例通过
- [x] 4.2 e2e（`LOGCAT_LOGCORE_DLL` 指向引擎时启用）：真实引擎上跑 marks 写入→导航→markedOnly 读取→resolve 定位全链路，含侧车持久化后重开恢复的冒烟断言（落盘为异步，重开前须轮询等待或显式留窗，见 design Risks）；验证：`npm test` 全量通过并报告口径数字（对比基线 153，mcp-export 归档后口径，无新增失败）
- [x] 4.3 全量回归：`npm test` 全量 + `dotnet test`（确认 C# 侧无波及）两口径各跑一次并报告数字；验证：全绿或无新增失败

## 5. 收口

- [x] 5.1 wt 合入目标分支：`git merge wt/mcp-marks-resolve` 合入 master（合入前按 CI 口径跑 `cargo build` + `bash scripts/run-tests-en-us.sh`，与 push 前置验证同一命令集，本 change 未动 Rust 代码仍须全绿）；验证：master 上 `npm test` 通过、合入提交在位

## Workflow follow-up

- 归档后同步部署副本（MCP dist 为 JS 侧产物，引擎 dll 不变），冒烟通过后再交付；沿用 11-29 / 11-30 惯例，可回滚。
- 部署副本同步属 change 外动作，随归档指令一并确认。
