# rgsearch 能否从 logcat 中拆出、并列提供 —— 探索

- 状态：待评审（探索结论，不含实施）
- 日期：2026-12-24
- 关联：待办「rgsearch 是否可以从 logcat 中拆出，并列提供」；规范 `openspec/specs/mcp/file-search/`、`openspec/specs/mcp/server-shell/`；无在途 change
- 验收结论：不适用（只做可行性盘点与方案对照，不实施）

> 口径：以当前 `master` 代码为事实来源，逐项核对 `mcp/src/` 的实际接线；无法由代码证实的判断显式标【推测】。
> 本文不替代 change：任何拆分都会动工具面与部署形态，实施前按标准流程建 OpenSpec change。

## 0 结论速览

`rgsearch` **在数据面上已经与 logcat 文档模型解耦**（不绑驻留文档、不要求先 `list` 打开），但**在运行面上与 logcat 同壳、同引擎**：它经 `LogcoreEngine.rawSearch` 调用 `logcore.dll` 的 raw-search 原语，复用同一份错误码族、结果信封、`tools/list` 描述面、诊断前缀与部署目录。

因此「拆出并列提供」有三个不同强度的落点：

- **甲 同壳按工具集分实例**：不新增产物，一个开关让同一 `dist` 能起「全量」与「仅检索」两种服务端，用户在 MCP 客户端注册两条即并列。**成本最小，但依赖仍是同一 `logcore.dll`。**
- **乙 同仓第二入口 + 独立包**：多一个 bin（只注册 `rgsearch` + `info`），可单独分发给「只要文件检索」的用户。**成本中等，需解决 `search.json` 落位与部署目录共享问题。**
- **丙 彻底独立（脱离 `logcore.dll`）**：自带 ripgrep 内核，成为与 logcat 无关的独立工具。**成本最大，等于新开一条产品线。**

拆分动机决定落点，这是本文最需要拍板的一点（见 §5 Q1）。

## 1 事实基线

### 1.1 已经解耦的部分

- **不绑定驻留文档**：`rgsearch` 的入参只有 `path` / `pattern` 与检索选项，无 `doc` 路由；工具描述明文写「completely independent of any open document」。规范 `mcp/file-search` 的 Purpose 同口径。
- **独立配置文件**：`search.json` 与 `config.json` 不同源，字段为 `allowRoots` / `defaultExcludes` / `timeoutMs`，逐调用热加载（`search-config.ts` 的 `loadSearchConfig`）。
- **独立允许根策略**：`assertPathAllowed` 做两步规范化校验，与文档打开路径的权限口径互不影响（`dirscan` 甚至明确不受 `allowRoots` 约束）。

### 1.2 仍然耦合的部分

| 耦合面 | 事实 | 代码位置 |
| --- | --- | --- |
| 引擎 | `rgsearch` 经 `engine.rawSearch(JSON.stringify(request))` 调 `logcore.dll` 的 raw-search 原语，**不是**外挂 `rg` 可执行文件 | `mcp/src/tools/rgsearch.ts` 的 `createRgsearchTool` |
| 进程与工具面 | 与 9 个日志数据工具、`dirscan`、`info` 在同一 `createAppServer` 里注册；工具集在进程生命周期内固定（`tools/list` 不声明 listChanged） | `mcp/src/server.ts` |
| 错误码族与信封 | `TOOL_PATH_FORBIDDEN` / `TOOL_FILE_NOT_FOUND` / `TOOL_FILE_UNREADABLE` / `TOOL_FAILED` / `TOOL_ENGINE_UNAVAILABLE` 与日志工具共用；`ToolError` + `withErrorEnvelope` 同一套 | `mcp/src/contract.ts`、`tool-error.ts` |
| 描述面与自述 | 描述一致性由 `tool-description-sync`、`filter-contract-align`、`capability-coverage` 等用例断言；`info` 自述把引擎运行时与检索工具写在同一份输出里 | `mcp/test/`、`mcp/src/tools/info.ts` |
| 配置落位推导 | `search.json` 缺省位置由模块目录上推两级（`dist` 父目录）得到；环境变量 `LOGCAT_MCP_SEARCH_CONFIG` 可覆盖 | `mcp/src/search-config.ts` 的 `defaultConfigPath` / `resolveConfigPath` |
| 部署 | 单一 `dist/` + `vendor/logcore.dll`；部署目标为 `logcat-mcp` 目录，冒烟脚本 `dev/smoke-deploy.mjs` 断言整份工具清单 | `mcp/README.md`、`dev/smoke-deploy.mjs` |
| 版本 | `logcat-mcp` 单包单版本，契约版本整体升级（如 0.10.0 marks 语义、0.11.0 dirscan） | `mcp/package.json`、`mcp/src/contract.ts` |

结论：**拆分不是「解耦代码」，因为耦合很浅；成本主要在分发形态、配置落位与测试/文档的复制面。**

## 2 三种拆分形态对照

### 甲 同壳按工具集分实例

做法：给 `createAppServer` 的 `ServerOptions` 增加工具集选择（如 `toolsets: 'all' | 'search'`），由环境变量（如 `LOGCAT_MCP_TOOLSETS`）或 `config.json` 键控制；入口不变。

| 维度 | 评估 |
| --- | --- |
| 改动面 | `server.ts` 一个选项 + 入口读环境变量 + 几条例例 + 文档一段 |
| 并列方式 | 客户端注册两条 MCP 条目，同一 `dist`、不同环境变量；工具名天然不冲突 |
| 依赖 | 仍是同一 `logcore.dll`（检索也依赖引擎），体积不变 |
| 风险 | 低。唯一新增风险是「两套工具面描述一致性」需要断言覆盖 |
| 不解决 | 想给「不需要日志能力」的用户一份轻量包（dll 仍必须带） |

### 乙 同仓第二入口 + 独立包元数据

做法：新增 `src/index-file-search.ts`（只注册 `rgsearch` + `info`），`package.json` 加第二个 bin；`search.json` 落位改为显式优先（如 `LOGCAT_SEARCH_CONFIG` 或独立部署目录），避免与主实例共用同名文件。

| 维度 | 评估 |
| --- | --- |
| 改动面 | 新入口、构建产物、部署脚本与冒烟、发布清单、两份 README、测试组织 |
| 并列方式 | 独立部署目录 + 独立 MCP 条目；可与 logcat-mcp 并列也可单独使用 |
| 依赖 | 仍需要 `logcore.dll` 与 `node_modules`（koffi / MCP SDK / zod） |
| 风险 | 中。`search.json` 落位推导依赖 `dist` 层级，独立部署后会指向新目录，需要显式化，否则老用户升级后「配置消失」 |
| 不解决 | 仍非「与 logcat 无关」的产品，只是可独立安装 |

### 丙 彻底独立（自带内核）

做法：新建独立工程，检索内核改用 `grep-searcher` / `grep-regex` 直接编译成自家 Node 原生模块或可执行文件，脱离 `logcore.dll`；错误码与输出契约自成一套或复用一份抽取出的共享契约包。

| 维度 | 评估 |
| --- | --- |
| 改动面 | 新工程、新构建链、新发布轨、新测试面、新文档；契约若共享则需抽公共包 |
| 并列方式 | 真正并列的两个产品，互不依赖 |
| 依赖 | 不再依赖 logcore，但需自行维护内核升级与跨平台产物 |
| 风险 | 大。核心风险是**两份实现长期漂移**（编码探测、glob 覆盖语义、超时部分结果等行为已在 `mcp/file-search` 固化为契约，重写等于重做一遍并保持字面一致） |
| 收益 | 唯一能整包替换（自带 `rg` 生态用户可零 logcat 依赖使用） |

## 3 关键约束与坑

1. **引擎是硬依赖**：甲/乙 的「独立」只是分发独立，检索能力仍来自 `logcore.dll`；把它说成「拆出 logcat」会误导用户。若目标是轻量，必须先接受 dll 随包。
2. **`search.json` 落位是拆分的第一风险点**：现推导基于 `dist` 的父目录，独立部署目录一变，用户历史配置就「不见了」。乙形态必须显式化路径（环境变量或固定文件名）。
3. **描述面断言会一起搬**：`tool-description-sync` / `capability-coverage` 现在按「整份工具清单」断言；多实例后要么参数化断言集，要么按工具集分支，否则拆完 CI 必红。
4. **部署冒烟口径**：`dev/smoke-deploy.mjs` 断言整份清单，乙形态需要按实例参数化。
5. **与待办「before/after 总调错」正交**：那条是参数语义与文案问题（`before`/`after` 是上下文行数，不是行号区间），无论拆不拆都要修；不要把它当成拆分理由。

## 4 与既有决策的关系

- 不触碰 `mcp/server-shell` 的「采集只属图形界面」边界，也不涉及「跨文件聚合与多源时间对齐」的既有否决项——`rgsearch` 是纯文件行检索，与两者无关。
- `dirscan` 同样落在「不绑驻留文档」的只读面，但它是日志目录时间覆盖查询，语义上属于 logcat 域；拆分时**不建议**与 `rgsearch` 一起拆（除非目标就是「只读文件工具箱」）。

## 5 待拍板问题

> 写法：原因 / 方案 / 偏向。未获明确回复前保持现状。

**Q1 拆分动机是什么？（决定甲/乙/丙）**
- 原因：三种形态成本相差一个量级，而动机不同则最优解不同。
- 方案：
  - 甲动机 = 「工具太多，agent 选错工具」→ 只要减噪，同壳分实例即可；
  - 乙动机 = 「有人只要文件检索，不想装日志工具」→ 第二入口 + 独立部署；
  - 丙动机 = 「做成与 logcat 无关的通用检索产品」→ 自带内核。
- 偏向：**甲**。当前没有任何「非 logcat 用户」的事实证据，减噪收益可立即验证且可回滚；乙/丙可在甲落地后按真实反馈再升级。

**Q2 「并列提供」具体指客户端注册两个 MCP 服务端，还是一个服务端暴露两组工具？**
- 原因：这决定是否需要第二入口与第二份部署产物。
- 方案：
  - 甲 客户端并列两条 MCP 条目（同 `dist`、不同环境变量）；
  - 乙 一个服务端内保留全部工具，仅靠描述分组；
  - 丙 两条独立部署目录。
- 偏向：**甲**（工具命名空间隔离彻底，且不要求用户理解工具集分组）。

**Q3 检索是否允许继续依赖 `logcore.dll`？**
- 原因：若不允许，直接进入丙，等于新开产品线；若允许，甲/乙 的成本可控。
- 方案：允许（甲/乙）／不允许（丙）。
- 偏向：**允许**。编码探测、glob 覆盖、超时部分结果等行为已在规范中固化，重写内核要逐条复刻，收益与成本不成比例。

## 6 若选甲的落地轮廓（供后续 change 参考，非实施）

1. `ServerOptions` 增加工具集选择，默认「全量」保持现状行为不变；
2. 入口读环境变量（如 `LOGCAT_MCP_TOOLSETS`），非法值按缺省并写 stderr 诊断；
3. `tools/list` 只列该实例实际注册的工具，`info` 自述如实反映工具集；
4. 测试：同一份用例按工具集参数化；新增「仅检索实例不含日志工具」「全量实例行为不变」两条断言；
5. 文档：`mcp/README.md` 补「并列注册」一节；部署冒烟按实例断言清单。

## 7 下一步

- 待 Q1–Q3 有明确回复后，再决定是否建 change（甲可一个小 change；乙/丙需设计与发布链评估）。
- 与本议题正交但更急的：修 `before`/`after` 参数语义与描述（待办原话「agent 总调错」），建议先做。
