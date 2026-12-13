# Tasks

- [x] 0.0 实施位置：**主树直改，不建 worktree**（用户 2026-12-13 当轮指令，覆盖 §2.3 worktree 约定）；6.1 的合入任务随之改为「主树复核 + commit（需当轮授权）」。本 change 全程主树实施，无 worktree/分支清理项。

## 1 close 工具

- [x] 1.1 manager 关闭编排方法：入既有 `openQueue` 互斥队列（装载进行中调用排队到装载完成后执行，不取消打开）；持锁清驻留引用 → `closeAndFree` 释放句柄；无驻留文档幂等返回；引擎与进程不卸载。单测覆盖「有文档关闭」「无文档幂等」「关闭后 rows/search 走既有无文档错误通道」「关闭后重新打开正常」「打开进行中调用 close 排队且打开正常返回」「导出作业进行中关闭作业照常完成」（E1 探针已取证引擎 Arc 所有权，用例固化宿主侧行为）。验证：npm test 相应用例全绿。
- [x] 1.2 `close` 工具定义与注册：标题与描述（面向模型说明何时调用：长会话释放驻留文档；写明幂等语义与「关闭时标记侧车同步落盘、失败 best-effort 可能丢失最近标记」口径），入参空对象，出参含 `closed` 布尔（宿主受理口径）；接入工具注册清单；工具清单数断言 9→10 同步更新。验证：npm test 全绿（含描述断言用例）。

## 2 截断字段声明

- [x] 2.1 `rowSchema` 显式声明 `truncated`（boolean，仅截断行在位）与 `originalLength`（正整数，仅截断行在位），保持 `.passthrough()` 与既有截断行为、上限、描述文案零变化；`contextRowSchema` 派生自动获得。验证：npm test 全绿。
- [x] 2.2 声明面一致性断言：工具列举的 outputSchema JSON 含两字段（rows 与 context 各一断言）；截断行返回含两字段、未截断行不含 `truncated` 字段（夹具造超长行）。验证：npm test 全绿。

## 3 info 自述扩展

- [x] 3.1 info 出参与构造扩展：新增 `engine`（available / abiVersion / engineVersion / dllPath / loaded）与 `cache`（path / bytes / available）两对象字段；engine 可用性取 dll 发现链解析与既有 abiInfo 绑定（不触发引擎加载，不可用时其余字段降级 null），cache 为只读目录遍历字节和，目录不可访问时 available:false 且不使调用失败。验证：npm test 全绿。
- [x] 3.2 info 描述与断言：工具描述补引擎运行时与缓存占用自述口径；单测覆盖「未加载态如实呈现」「引擎库解析失败降级 available:false」「缓存不可用降级」「调用后引擎仍未加载」；描述断言用例同步。验证：npm test 全绿。

## 4 契约版本与描述面

- [x] 4.1 契约版本 `0.4.0` → `0.5.0`：contract.ts 常量与相关版本断言用例同步；确认无其他版本字面量残留（grep 核对）。验证：npm test 全绿。
- [x] 4.2 对外描述面核查：`close` 标题/描述、`rows`/`context` 描述截断表述与声明面一致、`info` 描述新口径、README 与工具说明中工具清单与 info 字段表述同批修正；逐项以描述断言固化（§2.7 规则）。验证：npm test 描述断言全绿 + grep 关键句在位。

## 5 收口验证

- [x] 5.1 全量测试：mcp 全量（npm test，e2e 启用口径）；主仓受影响面核对（本 change 不触 C#/Rust，核对零改动声明即可）。验证：npm test 全绿（沙箱受限用例沿既有口径委托用户终端复跑）。
- [x] 5.2 MCP 部署与冒烟：备份部署副本 `dist.bak-YYYYMMDD` → 同步 wt 构建产物 → 冒烟（工具清单 10 个齐全 + close/info 描述关键句断言 + close 冒烟调用）。验证：冒烟通过，报告备份位置与同步清单。
- [x] 5.3 规范与笔记收口：核对 delta 与实现一致（含描述面核查规则）；本 change 归档时同批归档相关笔记（如无则记「无」）。验证：`openspec validate` 通过。

## 6 收口

- [x] 6.1 主树复核与提交：复核关键用例与 `openspec validate`；commit 需当轮授权（主树直改，无 wt 合入步骤）。
