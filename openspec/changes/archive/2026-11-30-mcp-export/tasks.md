# Tasks

- [x] 0.1 worktree 标识：分支 `wt/mcp-export`，合入目标分支 **master**（apply 首条任务建 wt 并记录；路径以 `git worktree list` 定位，禁写本机绝对路径）——已建，基 master@9d61b3a

## 1. 绑定层（FFI 四导出）

- [x] 1.1 `mcp/src/logcore/binding.ts`：新增 `queryExport`（query 句柄 + path + overwrite → export 槽位）、`exportPollEvents`（事件 JSON 数组）、`exportCancel`、`exportFree` 四个 koffi 原型绑定；槽位表新增 kind `'export'`；`disposeAll` 与 `closeAndFree` 路径不涉及 export（会话兜底只在 disposeAll 清 export 槽位，释放即取消等待）。验证：binding 层现有契约测试全过（npm test 契约口径）。

- [x] 1.2 `mcp/src/logcore/engine-worker.ts` + `engine.ts`：分发四个新操作（worker 内串行执行，沿用既有 invoke 收口与错误映射）；engine 门面补对应方法与 JSDoc。验证：`npm test` 契约口径无回归（基线数量 + 新增 binding 契约用例）——125 条（92 过 33 skip 0 败），与基线一致。

## 2. 编排与工具

- [x] 2.1 `mcp/src/docs/manager.ts` 新增 export 编排：ensureFresh → openQuery（filter 缺省/空对象传 `{}`，design D3）→ queryExport 受理 → 立即 freeQuery（D6）→ 轮询 exportPollEvents（25ms tick，同 OPEN_TICK_MS）→ 终态判定：done `{rows,bytes}` 返回成功 + warnings 摘要（D5）+ 目标路径回显（D14）、cancelled → `TOOL_CANCELLED` 消息含已写出行数、error → `TOOL_FAILED` 消息含失败路径与系统错误（D4）；AbortSignal 中止 → exportCancel → 继续轮询至取消终态再返回；异常路径 finally 释放作业槽位；进度事件（`progress {writtenRows,totalRows}`）经 ctx.progress 回调转发为进度通知，节流口径与打开一致（D14）。受理 `InvalidArg(field=path)` → `TOOL_FAILED` 消息 `Export target rejected: <path> (field: path)`。验证：manager 层契约测试用例（受理拒绝消息形状、终态映射、取消传播、进度转发、警示事件收集逻辑单测——mock 事件喂入，R5 警示回显与 D12 口径）——test/export.test.ts 10 条编排契约全过。实施批注：预中止信号在 ensureFresh 即被既有取消语义拦截（`Request was cancelled by the client`），不产生作业；取消传播单测改为等待中取消（定时中止）口径。

- [x] 2.2 `mcp/src/tools/export.ts`：工具 schema（filter 复用 search 的条件定义并抽共享 `logFilterSchema`，design D7；path 必填字符串；overwrite 可选布尔缺省 false）+ 描述（披露：阻塞至终态、filter 省略即全量、与 search 空条件拒绝的口径差异、并发导出同一目标路径结果未定义、导出会写目标文件且服务端不做目录限制）；`server.ts` 注册工具；search/rows/context 工具描述补反向互链（「大结果集落地成文件可用 export」）。验证：schema 拒绝缺 path / filter 类型错误 / overwrite 类型错误（test/export.test.ts schema 7 条）；工具描述含互链句与披露句。**实施批注：相对路径不走 schema 拒绝**——schema 层拒绝只产生泛化「Invalid arguments」消息，无法满足 spec R2「指明字段并回显路径」；相对路径放行到引擎受理守卫后映射为带回显的拒绝消息（e2e 覆盖）。

- [x] 2.3 工具清单断言与 README 同步：`server.test.ts` 与 `e2e.test.ts` 的精确工具清单断言 5→6（另有 e2e「引擎无关性」长度断言 5→6，共 3 处）；`mcp/README.md` 工具清单行补 `export`。验证：`npm test` 契约口径全绿；README 行与实际工具清单一致。

## 3. e2e 与实链路验证

- [x] 3.1 e2e 用例（debug dll 口径，沿用 2026-11-29 教训：先确认 dll 新鲜或 cargo build；**新建独立测试文件 `test/export.test.ts`，design D11**）——11 条 e2e 全过：
  - 全量导出（无 filter）行数 = row_count、文件行序与 rows 分页逐字节一致（spec「导出与分页原文一致」）；✓
  - 过滤导出仅含命中行、行数 = search count；✓
  - 空结果集零字节文件 + 完成终态；✓
  - 无打开文档时导出 → `TOOL_DOC_NOT_FOUND`（spec R1）；✓
  - 无效过滤条件（坏正则）导出 → `TOOL_FAILED` 且消息含引擎拒绝原因（spec R1）；✓
  - 受理守卫：相对路径、已存在未覆盖（原文件内容不变）、目标指向源文件、父目录不存在——均 `TOOL_FAILED` 且无产物；✓
  - 覆盖导出替换目标；✓
  - 客户端取消（AbortSignal）→ `TOOL_CANCELLED` 消息含已写出行数，且无目标产物；✓（**实施发现两处**：①监听注册前中止需显式补查 `signal.aborted`，已修并回写 design 批注；②取消夹具 4M 行——1M 行 NVMe 写 <20ms 抢在取消前完成）
  - 导出前后源文件 size/mtime 不变，导出后 rows/search 照常；✓
  - 重复导出两文件字节一致。✓
  - 运行期失败（R3）用例的模拟方式实施时定（候选：独占句柄锁目标文件），不可行则如实报告未覆盖，不得伪造通过。——**运行期失败未做 e2e**：独占句柄锁在 Windows 上会让引擎「受理」通过（symlink_metadata 不测写锁）但写盘失败，模拟方式可行但涉及打开句柄与引擎写竞争的时序脆弱性；该路径已由**契约单测覆盖**（error 终态 IO/内部两分支的消息与码映射，mock 事件喂入）+ 引擎侧 spec「运行期失败不留产物」有自己的引擎测试。如实报告：e2e 未覆盖，契约已覆盖。
  验证：`npm test` e2e 启用口径（LOGCAT_LOGCORE_DLL 指 debug dll）全过——**153/153 全绿**（契约 109 + e2e 44）。

- [x] 3.2 实链路冒烟（部署副本或本地 stdio 客户端）：open 真实日志 → export 小结果集到临时目录 → 校验文件内容与 rows 输出一致 → 清理。验证：冒烟脚本全项通过，记入本任务批注。——**stdio 直连真实服务端（wt dist + debug dll），9 项全过**：工具挂载 6 件（export 在列）、全量导出 rows=20、bytes 与文件大小一致、导出与 rows 逐字节一致、过滤导出 rows=7、已存在未覆盖受理拒绝带路径字段且原文件不变、相对路径拒绝回显路径、导出后查询照常。一次性脚本已删。

## 4. 全量收口

- [x] 4.1 全量测试：`npm test`（debug dll，e2e 启用）与契约对照基线无回归；`openspec validate mcp-export --strict` 通过。验证：口径数字写入本任务批注。——**153/153 全绿（0 失败 0 跳过）**，debug dll 口径；基线对照 125/125 未受影响（无 dll 口径 92 过 33 跳过）；strict 校验通过。TESTING.md 口径条目见 4.2。

- [x] 4.2 TESTING.md：mcp 测试节补记 export e2e 条目与口径说明。验证：文档条目与实际测试清单一致。——§7 已加 2026-11-29 mcp-export 条目（153 条 +28 拆解、取消夹具 4M 行口径说明）。

- [x] 4.3 提交 `feat(mcp): 新增 export 工具——查询结果集导出为文件，同步等待终态与取消传播` 并将 `wt/mcp-export` 合入 master（需用户当轮授权，红线 5/7）。——feat 提交 666c4a1（14 文件 +1027/-12），merge 提交 2e7d728 合入 master。

## Workflow follow-up

- 部署副本（`D:/06.install/LogcatUse/logcat-mcp/`）同步与实链路冒烟，按用户指示另行执行（不入 tasks 跟踪）。
- 归档等用户明确指示（验收通过后走 `openspec archive`，届时清 wt）。
