# Proposal: remove-mcp-proxy

## Why

维护者实测结论（2026-11-29）：MCP 聚合代理（`mcp/proxy/`，spec `mcp/proxy`）不好用。目标工作流已经变了——MCP 功能验证改为**真实 agent（MCP 客户端）直接连接 `logcat-mcp`**，不再经代理聚合。代理维护的配置层、生命周期、命名空间聚合、管理页面一整层在此工作流下无消费者，保留即死代码 + 持续的 CI 与文档维护负担。

代理的价值前提（「一个 Agent 要同时接多个 stdio MCP、客户端只支持配一个 stdio 命令」）与当前实际用法不符：主流客户端均已支持多 MCP 配置，单机场景下聚合层的组织价值不成立。

## What Changes

- **删除** Node 工程 `mcp/proxy/`（源码、测试、示例配置、锁文件、编译产物忽略规则）。
- **删除** `.github/workflows/ci.yml` 的 `mcp-proxy` 作业（上游工程不存在后该作业必红）。
- **移除** 规范能力 `mcp/proxy`（整条 REMOVED，9 条需求全部撤销；随 archive 从 `openspec/specs/` 移除该 capability 目录）。
- **同步文档**：`docs/BUILDING.md` 删「MCP 代理」一节；`docs/TESTING.md` 删 §9「MCP 代理」及推送前验证清单中的对应行；`mcp/README.md` 删 `proxy/` 结构行。
- `.gitignore` 中 `mcp/proxy/dist/`、`mcp/proxy/coverage/` 两条锚定规则一并删除。

## Out of Scope

- **不改动** `mcp/` 服务端本体（`logcat-mcp`）与 `mcp/server-shell`、`mcp/log-access` 规范。
- **不回改** 已归档的 change `mcp-proxy`、`mcp-koffi-v0` 与探索笔记 `openspec/notes/archive/2026-11-27-MCP-PROXY-V0.md`（历史依据，保留原样）。
- 不清理用户配置目录（`%APPDATA%\logcat\mcp-proxy\` 等）的残留运行配置——属本机数据，不入仓库职责。
- 不在本 change 内做「真实 agent 直连 logcat-mcp」的验证基建；直连验证按维护者口径自行开展，发现问题另立 change。
- 不动 `logcore-test-proxy.exe`（Rust 测试对端）与 fileproxy 相关内容——名字含 proxy 但与 MCP 代理无关。

## Capabilities

###  `mcp/proxy`（REMOVED，整能力）

9 条需求全部移除：上游配置与持久化 / 上游生命周期与状态 / 工具聚合与命名空间 / 内置管理工具 / 调用路由与错误语义 / 上游调用的时限与取消 / 管理页面与访问控制 / 下游传输形态限定为标准输入输出 / 进程退出时的资源释放与通道纪律。

## 决策项

**原因**：归档 change 与探索笔记是否随本 change 一并清理。
**方案**：A. 保留（历史可追溯，符合「archive 只进不改」惯例）；B. 一并删除（仓库瘦身，但丢失契约演进记录）。
**偏向**：A——archive 目录是归档面，本仓库此前从未删除归档 change；瘦身收益小、追溯成本高。
