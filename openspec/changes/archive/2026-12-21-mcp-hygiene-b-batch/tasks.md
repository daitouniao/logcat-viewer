# Tasks

## 0. 前置

- [x] 0.0 建立 apply 专用 worktree：分支 `wt/mcp-hygiene-b-batch`，目录按仓库规程置于仓库同级 `logcat-wt/mcp-hygiene-b-batch/`；worktree 标识以 `git worktree list` 输出为准（创建属 git 写操作，需当轮授权）

## 1. 过滤条件形状与列名校验

- [x] 1.1 `mcp/src/tools/filter-condition.ts` 新增共享容器形状校验：对象列 12 个（`pids`/`tids`/`tags`/`sessions`/`messageCounters`/`noars`/`ecus`/`apids`/`ctids`/`types`/`subtypes`/`msg`）、数组列 3 个（`levels`/`minutes`/`crashKinds`）、`timeRange` 必须对象、`markedOnly` 必须布尔；按固定列序取首个不合规项，数值列与字符串列示例分叉；验证：`filter-contract-align.test.ts` 新增「对象列裸数组被拒并含列名与示例」「文本列示例按文本列给出」「数组列传对象反向提示」「timeRange 传字符串被拒」「markedOnly 传非布尔被拒」「多列不合规点明首个」「形状合规的条件不被拒」七条用例通过
- [x] 1.2 同一模块新增顶层列名校验（已知键集合 = 15 个列键 + `timeRange` + `markedOnly`）：未知键以 `TOOL_FAILED` 拒绝并点明该键、列出可用列名，嵌套键与取值元素级仍交引擎；验证：`filter-contract-align.test.ts` 新增「未知列名被拒并列出可用列」用例通过（嵌套键路径无宿主校验，仍由引擎拒绝并保留原因）
- [x] 1.3 五个入口接线（`search.query`、`rows.filter`、`summarize.filter`、`marks.filter`、`export.filter`），位置在空条件判定之前、触碰引擎之前；同时把 `rows` / `summarize` 各自复制的 `z.record(...)` 改为复用 `search.ts` 的 `logFilterSchema`；验证：`filter-contract-align.test.ts` 的「五个入口在触碰引擎之前拒绝形状错误」用例（五个工具工厂 + 桩 manager，断言 manager 零调用）通过，`npm run build` 无类型错误
- [x] 1.4 五个入口的条件描述补「对象列需为 `{"values":[...]}` 对象形态、未知列名会被拒绝」一句，与校验逐字对齐；验证：`tool-description-sync.test.ts`、`tool-schema-surface.test.ts` 增补的文案断言通过

## 2. marks 的 written 语义

- [x] 2.1 `mcp/src/docs/manager.ts` 三条写入路径统一按动作前后引擎 `mark_count` 差值计算 `written`：`marksWrite`（单行）改为返回 `written`（工具层去掉硬编码 `1`，`clearMarks` 分支不产生该值）、`marksWriteRange`、`marksWriteByFilter` 各增一次写前读取；错误路径文案保留处理行数口径；验证：`marks.test.ts` 断言单行首次 =1、单行重复标记 =0、区间部分已标记只计新增、按条件重复批量 =0、按条件部分已标记只计新增、取消未标记行 =0，且各场景 `markedCount` 不变
- [x] 2.2 `marks.ts` 的工具描述与 `written` 字段注释改为实际变更行数口径；`mcp/README.md` 新增「`marks` 写入返回值语义」小节（含契约版本标注）；验证：`tool-description-sync.test.ts` 中 `written` 语义断言通过，README 小节与描述文案逐项对照一致

## 3. 契约版本递增

- [x] 3.1 `mcp/src/contract.ts` 的 `CONTRACT_VERSION` 由 `0.9.0` 改为 `0.10.0` 并补版本注释；同步 `contract.test.ts`、`server.test.ts`、`engine-parity.test.ts`、`e2e.test.ts` 四处断言；验证：四处断言全过，全仓检索无 `0.9.0` 残留（归档文档除外）

## 4. 描述面与功能一致性核对

- [x] 4.1 按仓库 mcp 变更规程逐项核对入参描述、示例文案与真实可接受形状（裸数组拒绝清单、`values` 对象放行清单、未知列黑名单、`written` 取值域），并核对列名清单与引擎 `FilterExpr` 字段一一对应；验证：核对清单逐项打勾并附在汇报，`tool-schema-surface.test.ts` 全过

## 5. 测试与构建收口

- [x] 5.1 worktree 内跑 `npm run build` 与 `npm test` 全量，如实报口径（含已知伪失败类别筛查）；验证：无新增失败
- [x] 5.2 用例数相对 `docs/TESTING.md` 记录有变化时同批更新该文档的 mcp 面数字；验证：文档数字与实跑结果一致

## 6. 部署与冒烟

- [x] 6.1 扩展 `mcp/dev/smoke-deploy.mjs`：新增形状错误文案、未知列名文案、重复标记 `written:0` 且 `markedCount` 不变三项断言；验证：脚本针对部署副本运行全 PASS
- [x] 6.2 按仓库 mcp 部署规程：先备份部署根 `dist/` 为 `dist.bak-YYYYMMDD`（同名已存在则追加时间后缀），再同步 worktree 构建产物并联跑 6.1 脚本；验证：冒烟全 PASS
- [x] 6.3 汇报备份位置、同步文件清单与冒烟结果；验证：汇报内容与实际备份目录、冒烟输出一致

## 7. 合入

- [x] 7.1 将 `wt/mcp-hygiene-b-batch` 合入目标分支 `master`；验证：合并后 `git log` 可见合并提交，master 上测试面保持全绿

## Workflow follow-up

- 用户验收通过后按指示归档：`openspec archive mcp-hygiene-b-batch`，同批清除该 change 的 worktree。
- 本 change 无独立探索笔记，无需同批归档笔记。
- 「需求文本 >500 字符」警告随主规范既有债务保留，如需清账另立拆分 change。
