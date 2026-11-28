# logcat-mcp

logcat 的 MCP 服务端壳层：stdio 传输、契约信封（结果信封 + `TOOL_` 错误码族）、
自述工具与日志数据工具（`list` / `search` / `rows`）。

## 本地开发

```bash
npm ci        # 按锁文件安装
npm run build # tsc 编译到 dist/
npm test      # 构建 + node --test 全量测试
```

### 引擎数据面（数据工具端到端）

数据工具经 koffi 驱动真实引擎（logcore.dll）。dll 发现顺序
（`src/logcore/discovery.ts`）：

1. 显式路径（测试接线用）
2. 环境变量 `LOGCAT_LOGCORE_DLL`
3. 工程内 `vendor/logcore.dll`（发布形态）
4. 开发树回退：自工程根向上找 `logcore/target/{release,debug}/logcore.dll`

本地开发的标准路径（与 CI 的 mcp 作业同口径）：

```bash
cargo build -p logcore                          # 仓库根执行，产物在 logcore/target/debug/
LOGCAT_LOGCORE_DLL=<仓库根>/logcore/target/debug/logcore.dll npm test
```

dll 缺失时：纯契约用例照常跑，引擎端到端用例跳过并计数（`log access e2e` /
`doc session lifecycle` / `open progress cancel` / `open cancel e2e` 系列带
dll 门控）。

### 验证性探针（dev/）

`dev/probe-cancel.mjs` / `dev/probe-concurrency.mjs`：以真实 dll 实测取消
语义与并发安全（design D8/D9 的实施批注依据）。用法：

```bash
npm run build
LOGCAT_LOGCORE_DLL=<dll 路径> node dev/probe-cancel.mjs <大于 100MB 的日志文件>
```

## 结构

- `src/` — 壳层本体；FFI 收敛在 `src/logcore/`（其余源码不触碰 koffi/dll）
- `test/` — node:test 用例；`helpers/server-process.ts` 以子进程拉起真实服务端
- `dev/` — 验证性探针与本地 harness（不入发布面）
- `proxy/` — 独立的聚合代理工程（`npm --prefix proxy test`）
