# Proposal

## Why

rgsearch 待办挂账三条 P1：带 offset 分页时上下文行错位混入、GBK 等非 UTF-8 文本静默漏检（搜中文返回 0 无提示）、无路径允许根（可读系统任意文件，安全暴露）。同时搜索在服务端同步占用事件循环，长搜索期间其他工具调用（含 logcat 文档操作）全部无响应，且无任何超时机制，一次大目录扫描可无限期挂起。本变更一并收敛三条 P1 与阻塞/超时问题。

## What Changes

- **logcore（引擎）**
  - 修复 offset 跳过命中时上下文窗口错位：被跳过命中的前/后上下文不再混入相邻已上报命中，窗口条数严格等于 before/after 声明值。
  - 新增非 UTF-8 文本编码探测：非 BOM 非 UTF-8 文件做编码探测（GBK 优先），探测成功则转码搜索，命中标注来源编码；探测失败维持 rg 原始口径。**行为超出 ripgrep 原始口径，属增强而非对齐。**
  - 新增 `timeoutMs` 入参：引擎在检查点（文件边界、命中/上下文回调）自查耗时，到点停止扫描并返回已收集的部分结果，输出新增超时标志（软上限，最坏超出单个大文件的纯扫描时长）。
- **mcp（服务端）**
  - **BREAKING**：新增路径允许根（allowRoots）策略，来源为部署侧配置文件（逐调用热加载，改后重试即生效）；未配置或白名单为空时 rgsearch 整体禁用但保持工具注册，错误反馈为可自纠口径（禁用态含三要素指引、越界态附带允许根清单），不再默认允许任意路径。
  - 新增搜索配置文件（allowRoots / defaultExcludes / timeoutMs 三项），仓库随构建携带缺省模板，用户可编辑增减；defaultExcludes 注入为 rgsearch 的缺省 glob 排除（常见编译产物目录），timeoutMs 下发引擎 `timeoutMs`（缺省 20000）。
  - 搜索执行挪出事件循环（异步执行），搜索期间服务端照常响应其他工具调用；工具调用本身仍为同步 request/response，超时后返回部分结果并标注超时。
  - rgsearch 工具描述、入参注释与断言测试同步更新（新语义：允许根、缺省排除、超时部分结果、编码标注）。

## Capabilities

### New Capabilities

（无）

### Modified Capabilities

- `logcore/raw-search`：上下文窗口在分页跳过下的正确性；非 UTF-8 文件编码探测与转码搜索、命中编码标注；超时停止与部分结果语义（`timedOut` 标志）。
- `mcp/file-search`：路径允许根策略与未配置禁用；缺省排除注入；超时下发与部分结果透传；搜索不阻塞其他工具调用；配置文件来源契约；工具描述与参数注释随新语义更新并显式断言。

## Impact

- **代码**：`crates/core`（raw_search 状态机、编码探测、超时检查点）及其测试；`crates/cabi` 无 ABI 变更（入参经 JSON 下发）；`mcp/`（rgsearch 工具、配置加载、引擎调用异步化、e2e harness）。
- **契约面**：`logcore/raw-search` 与 `mcp/file-search` 两处 spec delta；rgsearch 入参/出参 schema 与工具描述文案同步。
- **部署**：部署目标须新增配置文件（含 allowRoots），现有部署若不带配置文件则 rgsearch 被禁用——冒烟步骤需更新（§2.7 流程）。
- **对外描述面（须同步核查 + 断言）**：rgsearch 工具标题与描述、`path`/`glob`/`maxHits` 等入参注释、mcp README 中 rgsearch 相关段落。

## Out of Scope（非目标）

- rgsearch / logcat 拆分多 worker、logcat 多文档（待办第 6 项，另行立项）。
- 客户端主动取消进行中的搜索（MCP request 级取消）；本次仅超时自停。
- logcat 查看器侧搜索、待办第 11 项采集语义。
- 引擎取消 API 的通用化（per-call token）；本次以入参超时满足，多 worker 时代再演进。
