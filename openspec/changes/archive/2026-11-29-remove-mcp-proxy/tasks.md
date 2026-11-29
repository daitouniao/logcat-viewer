# Tasks: remove-mcp-proxy

- [x] 0.1. 在独立 git worktree 中实施本 change：分支 `wt/remove-mcp-proxy`（路径以 `git worktree list` 为准），目标分支 `master`。

## 1 代码删除

- [x] 1.1. 删除 `mcp/proxy/` 工程目录全部入库内容（`src/`、`test/`、`package.json`、`package-lock.json`、`tsconfig.json`、`config.example.json`；`dist/`、`node_modules/` 已忽略不属入库面）。验证：目录不存在，`git status` 显示对应删除。（已执行，工作目录连忽略产物一并清除）
- [x] 1.2. `.gitignore` 删除 `mcp/proxy/dist/`、`mcp/proxy/coverage/` 两条及「代理工程」注释行。验证：`git check-ignore mcp/proxy/dist` 不再命中。（已验证 exit=1）

## 2 CI 与文档同步

- [x] 2.1. `.github/workflows/ci.yml` 删除 `mcp-proxy` 作业整块（含「MCP 代理」注释行）。验证：yaml 内 `mcp-proxy` 零命中；其余作业不动。（已验证 grep 0 命中）
- [x] 2.2. `docs/BUILDING.md` 删除「MCP 代理（`mcp/proxy/`，Node）」一节。验证：文内 `mcp/proxy` 零命中（`logcore-test-proxy` / `fileproxy` 不在删除面，保留）。
- [x] 2.3. `docs/TESTING.md` 删除 §9「MCP 代理（Node，`mcp/proxy/`）」整节及推送前验证清单中 `mcp/proxy` 行。验证：文内 `mcp/proxy` / `mcp-proxy` 零命中。（实施注：原 §10「一句话速查」重编号为 §9，文内无外部引用受影响）
- [x] 2.4. `mcp/README.md` 删除「结构」一节的 `proxy/` 行。验证：文内 `proxy` 零命中。

## 3 验证与收口

- [x] 3.1. 全量验证：`npm --prefix mcp test` 全绿；`cargo test --workspace`（`--test-threads=1`，CI 同口径）无新增失败。口径如实报告（含跳过数）。（实测 2026-11-29：mcp **88 通过 / 0 失败 / 0 跳过**（dll 注入，Node 26.8.1）；cargo workspace **522 通过 / 0 失败**（38 + 484，exit 0））
- [x] 3.2. 入库文件零残留检查：`git grep -i -e "mcp/proxy" -e "mcp-proxy"` 仅允许命中 `openspec/changes/archive/` 与 `openspec/notes/archive/`（历史依据，方案 A 保留）。验证：无其他命中。（实测：apply 阶段唯一非归档命中 = `openspec/specs/mcp/proxy/spec.md` 本体——主规范按流程随 archive 才移除，属预期）
- [x] 3.3. 将 `wt/remove-mcp-proxy` 合入 `master`（归档前置任务）。
