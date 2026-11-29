# Design

纯删除型 change，无新实现。只记删除面与决策依据。

## D1. 删除形态 = 整工程移除，不做「标记废弃」

理由：代理在本仓库无其他消费方（`mcp/` 本体不依赖它；koffi-v0 的 tasks 4.2 曾用 proxy e2e 做兼容验证，属单向引用、已归档）。保留死工程只会让 CI 作业空转、文档口径持续漂移。git 历史天然可回溯，无需 placeholder。

## D2. spec 移除 = 整条 capability REMOVED

`mcp/proxy` 的 9 条需求全部随本 change 撤销，capability 目录随 archive 从 `openspec/specs/mcp/` 消失。不做部分保留：剩余模块 `server-shell` / `log-access` 与代理无契约耦合（代理只按通用 MCP 客户端语义连上游，`logcat-mcp` 对它只是普通上游）。

## D3. 文档同步面（已核实在磁盘）

- `docs/BUILDING.md`：§「MCP 代理（`mcp/proxy/`，Node）」整节删除。
- `docs/TESTING.md`：§9「MCP 代理（Node，`mcp/proxy/`）」整节删除；「推送前验证清单」中 `mcp/proxy` 行删除。
- `mcp/README.md`：「结构」一节 `proxy/` 行删除。
- `.github/workflows/ci.yml`：`mcp-proxy` 作业整块删除（含注释行）。
- `.gitignore`：`mcp/proxy/dist/`、`mcp/proxy/coverage/` 两条及所属注释行删除。

排除项：TESTING.md / BUILDING.md 中的 `fileproxy`、`logcore-test-proxy.exe` 是无关模块（C# 文件代理、Rust 测试对端），不在删除面内。

## D4. 验证口径

纯删除不引入行为变化，验证 = ①删除后 `npm --prefix mcp test` 全绿（确认 `mcp/` 本体不受影响）；②`cargo test --workspace` 无新增失败（本 change 不碰 Rust，防误删）；③`git grep -i "mcp/proxy\|mcp-proxy"` 在入库文件内零残留（archive 目录除外）。

## Open Questions

无（决策项见 proposal，默认方案 A：归档 change 与笔记保留不清理）。
