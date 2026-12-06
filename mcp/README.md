# logcat-mcp

logcat 的 MCP 服务端壳层：stdio 传输、契约信封（结果信封 + `TOOL_` 错误码族）、
自述工具与日志数据工具（`list` / `search` / `rows` / `context` / `export` / `marks` /
`crashes` / `summarize`）。

## 缓存与配置落位

与同仓其它宿主一致，文件写在自身部署目录内：

| 项 | 落位 |
| --- | --- |
| 缓存目录 | `<部署目录>/cache`（部署目录不可写时回退 `%LOCALAPPDATA%\logcat-mcp\cache`） |
| 配置目录 | `<部署目录>`，可选配置文件 `config.json` |
| 临时产物目录 | `%TEMP%\logcat-mcp`（不随部署目录迁移） |

「部署目录」指承载 `package.json` 的目录（自模块位置向上定位，与 dll 发现同源判据）。

`config.json` 可选，缺失即用默认值；字段非法时该字段单独回落，不牵连其它字段：

```json
{
  "cacheDir": "D:\\logcat-mcp-cache",
  "entryLimitBytes": 1073741824,
  "dirLimitBytes": 1073741824
}
```

| 字段 | 含义 |
| --- | --- |
| `cacheDir` | 缓存目录覆盖（须为绝对路径） |
| `entryLimitBytes` | 单个缓存条目上限（正整数） |
| `dirLimitBytes` | 缓存目录总量上限（正整数） |

环境变量 `LOGCAT_MCP_CACHE_DIR` 可覆盖缓存目录，优先级高于配置文件（测试隔离与多实例分目录用）。

启动维护：首次数据访问（打开文档）之前执行一次，对缓存目录做残留清理、损坏条目清理与
超限回收，同进程至多一次。结果与失败原因写标准错误（含状态、七项统计与耗时），
不向调用方返回错误，也不阻断数据访问。引擎未提供维护入口时跳过维护并继续提供服务。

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
4. 开发树回退：自工程根向上找 `logcore/target/{debug,release}/logcore.dll`（调试档优先）

本地开发的标准路径（与 CI 的 mcp 作业同口径）：

```bash
cargo build -p logcore                          # 仓库根执行，产物在 logcore/target/debug/
LOGCAT_LOGCORE_DLL=<仓库根>/logcore/target/debug/logcore.dll npm test
```

**本地测试须显式指定引擎产物**：不带该变量时会走开发树回退，命中的产物可能与
当前源码不同代——发布档是跨 change 复用的本地缓存，只有显式 `cargo build --release`
才更新，而宿主解码器随源码升级（如引擎页布局版本变更），两者错代时数据访问直接失败。
回退已按「调试档优先」排序（调试产物随每次 `cargo build` 更新），但显式指定才是
确定口径。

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

`dev/smoke-deploy.mjs`：部署副本冒烟——以子进程拉起**部署目录**的服务端，
断言工具清单与关键描述在位，并用部署副本自带的引擎产物真实调用一次数据工具。
用于「部署后必须显式断言而不只看进程能起」的收口：

```bash
node dev/smoke-deploy.mjs <部署目录>
```

## 结构

- `src/` — 壳层本体；FFI 收敛在 `src/logcore/`（其余源码不触碰 koffi/dll）
- `test/` — node:test 用例；`helpers/server-process.ts` 以子进程拉起真实服务端
- `dev/` — 验证性探针与本地 harness（不入发布面）
