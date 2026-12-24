# Proposal：mcp 工具集拆分（同壳按工具集分实例）

## Why

`rgsearch` 只做通用文件检索，与日志文档模型无关，但要和 9 个日志数据工具、`dirscan` 同处一个工具面。带来的实际代价是：只要用文件检索，就得连带装载整套日志工具的描述面，模型在「选哪个工具」上多付认知成本，用户也没法只暴露检索能力。

同一份 `dist` 增配一个工具集开关，即可让同一个部署目录按不同配置起「全量」与「仅检索」两个服务端实例，由客户端并列注册——不需要新产物、不改变默认行为、可随时回退。

## What Changes

- 服务端新增**工具集选择**：可配置为「全量」（缺省，行为与现在完全一致）或「仅检索」（只注册 `rgsearch` 与自述工具 `info`）。
- 配置来源为进程环境变量 `LOGCAT_MCP_TOOLSET`（部署与 MCP 客户端注册都通过环境变量传参），**不新增配置文件字段**；取值非法时回落到「全量」并在标准错误输出诊断，不阻断启动；正常启动也输出一行生效工具集，便于确认实例形态。
- 未在当前实例注册的工具，调用时按既有 `TOOL_NOT_FOUND` 口径拒绝；`tools/list` 只列当前实例实际注册的工具。
- `info` 自述不含工具清单，本次不扩展其字段；调用方以 `tools/list` 为准。
- **非目标（out of scope）**：
  - 不新增第二入口 / 第二部署产物（方案乙）；
  - 不脱离 `logcore.dll`（方案丙）；
  - 不改 `dirscan` 的归属（仍只在全量实例）；
  - 不改 `search.json` 的落位与语义，不改任何工具的参数面与结果形状。

## Capabilities

### New Capabilities

无。工具集选择是壳层的注册能力，并入既有壳层能力，不新立 capability。

### Modified Capabilities

- `mcp/server-shell`: 新增「按配置选择注册工具集」的需求——缺省全量、可配置为仅检索、非法取值回落缺省并诊断、未注册工具按 `TOOL_NOT_FOUND` 拒绝；并明确列举结果只反映当前实例已注册工具。

### 对外描述面同步核查（必须与行为同批更新）

- `rgsearch` 的工具标题与描述：说明它可单独成实例提供（不改变其检索语义文案）；
- `info` 的工具描述：说明自述不反映工具集、以 `tools/list` 为准（若该表述会误导）；
- `mcp/README.md`：补「并列注册」一节（两个实例、环境变量、部署根共用 `search.json`）；
- 描述断言测试：`tool-description-sync`、`server.test` / `e2e.test` 的全量清单断言，改为按工具集参数化，并为「仅检索实例」新增断言；用例条数变化时按数字联动口径同批更新 `docs/TESTING.md` 与双 README 徽章。
- 文档：`mcp/README.md`（并列注册一节）、仓库根 `README.md` / `README.zh-CN.md`（工具表与 `mcpServers` 示例）、`docs/BUILDING.md`（并列注册属新增部署动作）。

## Impact

- 代码：`mcp/src/server.ts`（工具集选择与注册分支）、`mcp/src/index.ts`（读环境变量入口）、`mcp/src/tools/rgsearch.ts` 与 `mcp/src/tools/info.ts`（描述文案）；
- 测试：`mcp/test/server.test.ts`、`e2e.test.ts`、`tool-schema-surface.test.ts`、`capability-coverage.test.ts`、`tool-description-sync.test.ts`，并新增工具集实例用例；
- 部署与冒烟：`mcp/dev/smoke-deploy.mjs` 的工具清单断言按实例参数化；
- 契约版本：向后兼容（缺省行为不变），不递增契约版本；
- 运行面：两个实例共用同一部署目录、同一 `vendor/logcore.dll`、同一 `search.json`；`cache/` 与临时产物按既有落位共用。
