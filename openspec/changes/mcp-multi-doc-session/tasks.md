# Tasks

## 0. 实施前置

- [x] 0.1 在独立 worktree 中实施：分支 `wt/mcp-multi-doc-session`，标识 `mcp-multi-doc-session`，路径以 `git worktree list` 定位；确认主工作树干净、wt 内 `npm --prefix mcp ci` 安装完成（验证：`git status` 无未预期改动，且 wt 内 `npm --prefix mcp test` 基线全绿）

## 1. 配置项与接线

- [x] 1.1 `maxResidentDocs` 配置：在 `mcp/src/logcore/config.ts` 增字段（正整数且 ≥1，缺省 4；非法值记诊断并回落缺省）；在既有配置读取用例中补「合法值采纳 / 0 / 负数 / 非整数回落」四类断言（验证：`npm --prefix mcp test` 通过）
- [x] 1.2 配置透传：`mcp/src/logcore/storage-roots.ts` 与 `mcp/src/server.ts` 把 `maxResidentDocs` 传入文档管理器构造（验证：新增构造参数的断言用例，或经全量测试覆盖服务端装配路径）

## 2. 会话文档模型

- [x] 2.1 单槽改文档表：`mcp/src/docs/manager.ts` 用「文档表 + 活跃标识 + 单调使用序号」取代单槽；`openInner` 先建后入表，条目超上限时按最久未使用淘汰（不淘汰刚加入者，打开失败不淘汰任何档）（验证：新增用例覆盖「两档并存」「超限淘汰最久未用」「打开新路径失败不淘汰」）
- [x] 2.2 标识解析收口：新增按标识解析驻留文档的入口（缺省取活跃），把 `rows` / `count` / `window` / `resolve` / `marksWrite` / `marksNavigate` / `export` / `aggregate` / `crashes` 改为作用于解析出的文档（验证：未知或已淘汰标识返回 `TOOL_DOC_NOT_FOUND`；两档并存时各取各的内容）
- [x] 2.3 活跃文档与使用序：打开成功（含同路径复用）置为活跃并更新使用序；显式标识引用只更新使用序、不改变活跃（验证：多档会话中不携带标识的查询始终作用于最近打开的文档）
- [x] 2.4 新鲜度与收尾：源文件变化重建只作用于解析出的文档并保留其标识；会话收尾关闭全部驻留文档（验证：改写 A 后查询 A 反映新内容、B 不受影响；收尾后无残留句柄）
- [x] 2.5 淘汰不打断导出作业：确认导出作业在文档被淘汰后继续推进（验证：既有导出用例扩一条「作业进行中淘汰其来源文档仍产出完整结果」）
- [x] 2.6 测试夹具支持多档：假引擎 `plan` 改为每次递增分配 slot，并记录 `closeAndFree` 的 slot 序列（验证：两档用例中两次 `plan` 得到不同 slot，淘汰断言可定位到具体 slot）
- [x] 2.7 审计并改写既有单档假设断言：逐一核对「打开新路径即替换旧档」「关闭作用于完成后的驻留文档」等既有用例的预期（验证：`npm --prefix mcp test` 全绿且无用例仍在断言旧语义）

## 3. `list` 工具

- [x] 3.1 `mcp/src/tools/list.ts`：无 `path` 返回全部驻留文档（最近打开在前），有 `path` 时先打开/复用再返回会话全景；每条元信息带 `active` 布尔且会话内恰一条为真（验证：`mcp/test/log-access.test.ts`、`list-encoding.test.ts` 增两档用例，断言排序、标识稳定与活跃标记唯一）

## 4. `close` 工具

- [x] 4.1 `mcp/src/tools/close.ts`：入参增可选 `doc`；省略关活跃并保留其余，指定只关该档，未知标识返回 `TOOL_DOC_NOT_FOUND`，无驻留文档仍幂等 `closed:false`；关闭后活跃切换到剩余最近打开者（验证：`mcp/test/close-info.test.ts` 补四条对应用例）

## 5. 八个带 `doc` 的访问工具

- [x] 5.1 删除工具层自写的当前文档比对，改为把 `doc` 原样透传给管理器（`search` / `rows` / `context` / `marks` / `export` / `crashes` / `summarize`）（验证：每个工具至少一条两档用例，断言携带 B 的标识取到 B 的行/命中/元信息，缺失标识取活跃档）

## 6. 描述面同步与断言

- [x] 6.1 工具描述与字段说明：`list` / `close` 描述与八个工具的 `doc` 字段说明改为「缺省作用于活跃文档（会话内最近打开的文档）」，并写明容量上限与淘汰口径；相关模块头注释同步（验证：`mcp/test/tool-description-sync.test.ts` 增断言，覆盖多文档、活跃文档与淘汰文案，且旧「当前驻留文档」表述不再出现）
- [x] 6.2 `mcp/test/tool-schema-surface.test.ts`：断言 `close` 的 `doc` 为可选字符串、`list` 出参每项含 `active` 布尔、其余工具 `doc` 形状不变（验证：该用例通过）
- [x] 6.4 契约版本递增：`mcp/src/contract.ts` 改 `0.9.0`，同步 `info` 自述断言与 `mcp/README.md` 的契约版本标注（验证：`info` 用例断言新版本，检索确认旧版本串无残留）
- [x] 6.3 `mcp/README.md`：改写单文档语义段落（多档驻留、`maxResidentDocs` 配置、`close` 按标识关闭），检索确认 MCP 段落无「单文档」残留（验证：README 段落审阅 + 全量测试通过）

## 7. 全量回归与部署冒烟

- [x] 7.1 全量测试：`npm --prefix mcp test`（按 `docs/TESTING.md` 指向引擎 dll）全绿，记录主 run 用例数与新增数（验证：输出摘要，零失败零跳过）
- [x] 7.2 部署：按既有部署约定备份部署目标的 `dist/`，同步 worktree 内 `npm run build` 产物，冒烟断言工具清单齐全 + 多文档描述文案在位（验证：备份目录存在、冒烟脚本全 PASS）
- [x] 7.3 手工场景：一次会话打开两份日志 → `list` 返回两项 → 交替查询两份内容 → `close` 其中一份 → 另一份继续可用、被关闭标识返回 `TOOL_DOC_NOT_FOUND`（验证：会话日志对照）

## 8. 文档收尾

- [x] 8.1 `docs/TESTING.md`：mcp 面用例数按 7.1 实测同步（验证：文档数字与实测一致）
- [x] 8.2 `openspec/notes/2026-12-06-MCP-CAPABILITY-BACKLOG.md`：C2 状态与本卡 Q1 结论更新为「已立项实施（change `mcp-multi-doc-session`）」（验证：笔记段落可检索到新状态）
- [x] 8.3 `openspec validate mcp-multi-doc-session`（严格模式会因沿用既有超长需求文本报 2 条 WARNING，非错误）（验证：普通校验通过且无 ERROR）

## 9. 合入

- [ ] 9.1 `git merge wt/mcp-multi-doc-session` 合入目标分支 `master`（归档前置；git 写操作需当轮授权）（验证：`git branch --contains` 可见该提交、wt 分支工作树无未提交改动）

## Workflow follow-up

- 用户明确指示归档后，执行 `openspec archive mcp-multi-doc-session -y`，同批清除该 change 的 worktree。
