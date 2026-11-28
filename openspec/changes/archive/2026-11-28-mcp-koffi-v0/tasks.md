# Tasks: mcp-koffi-v0

- [x] 0.1. 在仓库主分支拉出独立 worktree 实施本 change：分支 `wt/mcp-koffi-v0`（路径以 `git worktree list` 为准）。

## 1 绑定层

- [x] 1.1. `mcp/` 引入 koffi 依赖并在 `package.json` 锁定精确版本；`version` 填 `0.1.0`（修自述工具空版本串）；封装 dll 探测模块（显式路径 → 环境变量 `LOGCAT_LOGCORE_DLL` → `mcp/vendor/` → 开发树回退），全部落空返回可识别的「引擎不可用」错误对象（design D2）。测试名：`dll discovery` 系列用例。
- [x] 1.2. 封装 cabi 导出面（plan / commit / get_descriptor / row_count / open_query / query_row_count / page / query_page / cancel / close / free 系列 + take_last_error），全部以 koffi async 形态暴露；行号基准换算（对外 1 起始 ↔ 引擎偏移）在本层收口；句柄 poisoned 判定与 `TOOL_ENGINE_HANDLE_INVALID` 语义在本层收口（design D1、D4、D7）。
      实施修订（design D8 批注为准）：引擎错误 TLS（`logcore_take_last_error` 线程本地）使 koffi async 不可行，收敛为**专用 worker 线程 + 同步 FFI + 句柄槽位表**（`src/logcore/binding.ts` + `engine-worker.ts` + 门面 `engine.ts`）；行号换算落在 manager 的 `presentRow`（对外 1 起始，行号取引擎 `doc_row`）。
- [x] 1.3. 错误码映射表：cabi 错误族 → spec 冻结码（`TOOL_PATH_REQUIRED` / `TOOL_FILE_NOT_FOUND` / `TOOL_FILE_UNREADABLE` / `TOOL_FORMAT_UNSUPPORTED` / `TOOL_ENGINE_UNAVAILABLE` / `TOOL_ENGINE_HANDLE_INVALID` / `TOOL_CANCELLED` / `TOOL_DOC_NOT_FOUND`），未收录码与 Node 侧参数校验类失败（空条件、页超上限、`start=0`）归 `TOOL_FAILED`，引擎原文拼入描述；配纯契约单测（无 dll 必跑）：用例覆盖每个码值、fallback 与原文保留。测试名：`binding error map` 系列用例。
- [x] 1.4. 验证性探针（`mcp/dev/` 下 Node 脚本，经 1.1/1.2 的绑定驱动真实 dll）：① 取消语义实测——commit 中途调取消，验证 loader join 及时、内存释放、句柄转已关闭；② 并发实测——commit 期间并发查询无死锁、安全排队，**打开期间轮询 `get_progress` 无死锁**，跨进程并发打开同文件的 sidecar 独占失败路径。实测暴露引擎缺陷时登记后端需求（另立 change / issue），不在本 change 改 crates；仅当取消被证实不可用时启用 1 GiB 硬限兜底（`TOOL_FILE_TOO_LARGE`，spec 随批注补码值场景）。产出结论批注进 design D8/D9。
      结论（5M 行 / ~410 MB 样本实测，批注见 design D8/D9）：取消 join 33 ms、资源释放、无驻留、重开正常——**取消可用，硬限兜底不启用**；并发两相无死锁。登记引擎缺陷一枚：Opening 阶段取消的会话 dispose 后进程自然退出段错误（壳层以显式 `process.exit` 规避，不影响线上）。脚本：`dev/probe-cancel.mjs` / `dev/probe-concurrency.mjs`。

## 2 工具层

- [x] 2.1. 实现 `list` 工具：带路径时打开文档（先建后切，失败保留驻留文档；生成 `doc-<n>` 标识）并返回元信息（`docId` / `path` / `rowCount` / `encoding` / `identity` / `elapsedMs`）；不带路径时返回当前驻留文档（无则空数组）；入参校验（缺路径 → `TOOL_PATH_REQUIRED`）。测试名：`list tool` 系列用例。
- [x] 2.2. 实现 `search` 工具（仅 `mode=count`）：`doc` 可缺省（缺省取当前驻留文档；无驻留或引用不存在 → `TOOL_DOC_NOT_FOUND`）+ 完整镜像引擎过滤 JSON（`values` / `op` / `exclude` / `case` 原样透传），返回 `count` / `scannedRows` / `elapsedMs`、不含行文本；空条件（不含任何匹配条件）→ `TOOL_FAILED` 参数错误。测试名：`search count tool` 系列用例（含缺省 doc、空条件、排除与大小写不敏感用例）。
      用例落点：套 `search count tool`（契约）+ `log access e2e` 的计数口径用例（大小写不敏感缺省 / case=true 敏感 / exclude 列级取反，语义以 `crates/core/src/filter.rs` 为准）。
- [x] 2.3. 实现 `rows` 工具（双模式分页读行）：`doc` 可缺省（语义同 `search`）；无 `filter` 时对文档行号翻页（`logcore_page`），携带 `filter` 时对命中行集翻页（`open_query` + `logcore_query_page`）；`start` 缺省自首行、负数由 Node 层换算为正 start（引擎拒绝负 start：文档模式用 rowCount、命中模式用 hitCount 换算，`-N` = 自倒数第 N 行起取至多 count 行）、`0` → `TOOL_FAILED` 参数错误；`count` 缺省 500、上限 2000（超限 → `TOOL_FAILED` 拒绝）；返回结构化行记录（`line` 取引擎 `doc_row`、`level` / `pid` / `tid` / `tag` 等引擎字段如实透传、`text` 消息文本超上限截断并带 `truncated` / `originalLength`）+ `start` / `returned` / `hitCount`（仅 filter 模式）/ `elapsedMs`。测试名：`rows tool` 系列用例（含缺省 doc、缺省页、负起始尾读、命中集分页、超上限、超长消息截断、结构化字段断言用例）。
      实施实测修订（design D7 行号口径一致）：`query_page` 为**文档行号锚点**语义（返回 `docRow ≥ start` 的命中行，非序号分页），filter 模式的负 `start` 按 hitCount 换算为锚点。
- [x] 2.4. 文档复用与失效行为：同路径重开返回一致元信息与相同文档标识；打开新路径失败保留驻留文档；源文件变化后重建；会话退出先关文档再走壳层既有退出路径。测试名：`doc session lifecycle` 系列用例。
- [x] 2.5. 打开过程可干预：打开期间定时轮询引擎进度并节流归并为协议进度通知（仅当请求携带进度令牌）；处理客户端取消（`notifications/cancelled`）→ 调引擎取消 → 以 `TOOL_CANCELLED` 错误收场、资源释放、无文档驻留、会话存活（design D9 + 探针 1.4 结论）。测试名：`open progress cancel` 系列用例。
      实施契约修正（design D9 批注 ② 为准）：SDK 2.4 依协议对已取消请求不发送响应，`TOOL_CANCELLED` 为壳层内部收场码，协议面可观察行为 = 无响应 + 会话存活；spec 场景措辞随批注调整。

## 3 端到端与降级

- [x] 3.1. 有 dll 的端到端用例：以仓库内小样本日志走「打开 → 元信息 → 子串计数（含大小写不敏感与排除）→ 分页读行（缺省页 / 负起始尾读 / 命中集分页，且命中集分页结果与计数一致）→ 查询前后文件不变」全链（覆盖 spec 各场景）；dll 缺失时跳过并显式报告跳过数。测试名：`log access e2e` 系列用例。
      实施注：样本为测试内脚本生成的确定性夹具（仓库 testdata 既有文件过大：38 MB / 1 GB，不适合作常规用例样本）；dll 缺失时以 node:test 的 skip 计数呈现。
- [x] 3.2. 降级用例：无 dll 环境下 `list` / `search` / `rows` 返回 `TOOL_ENGINE_UNAVAILABLE`，会话存活、`info` 正常。测试名：`engine unavailable degradation` 用例。
      实施注：引擎触达面只有「打开」（无驻留时 search / rows 先以 `TOOL_DOC_NOT_FOUND` 拒绝，不触引擎），降级断言落在打开路径 + 会话存活 + info 正常。
- [x] 3.3. 打开取消端到端：大样本（脚本生成）打开中途取消 → `TOOL_CANCELLED`、无文档驻留、会话存活、同路径重开正常。测试名：`open cancel e2e` 用例。
      实施注：按 D9 批注 ② 的修正口径断言（取消后无响应 + 无驻留 + 会话存活 + 重开正常）。

## 4 CI 与收尾

- [x] 4.1. CI 的 mcp 作业增加 `cargo build -p logcore` 步骤，经环境变量指向 `logcore/target` 产物，作业超时预算同步上调；本地验证「cargo build → npm test 全绿」的开发路径写入 `mcp/` 的说明文档。
      落点：`.github/workflows/ci.yml` mcp 作业（`cargo build -p logcore` + `LOGCAT_LOGCORE_DLL` 指向 debug 产物，超时 10 → 20 分钟）；开发路径写入 `mcp/README.md`。
- [x] 4.2. 全量验证：`npm --prefix mcp test`（含跳过数口径声明）+ `npm --prefix mcp/proxy test`（本 change 扩 logcat-mcp 工具面，proxy e2e 以其为真实上游，确认聚合与端到端断言对新工具面兼容）+ `cargo test --workspace` 无新增失败；契约版本标识按 server-shell 规则评估是否递增（新增工具与进度取消均为向后兼容，预期不递增，如评估为需递增则在此说明理由并同步）。
      结果（2026-11-28，worktree 内实测）：`mcp` 88 通过 / 0 失败 / 0 跳过（dll 经环境变量注入；dll 缺失时引擎端到端以 skip 计数呈现，纯契约用例不受影响）；`mcp/proxy` 74 通过 / 0 失败（依赖以 `npm ci` 安装后）；`cargo test --workspace`（`--test-threads=1`，CI 同口径）无新增失败。契约版本评估：`list` / `search` / `rows` 为纯新增工具、进度通知与取消均为增量能力、既有 `info` 与信封契约不变——**向后兼容，`CONTRACT_VERSION` 维持 `0.1.0` 不递增**。
- [x] 4.3. 将 `wt/mcp-koffi-v0` 合入主分支（默认主分支；归档前置任务）。
