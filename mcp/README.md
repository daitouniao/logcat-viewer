# logcat-mcp

logcat 的 MCP 服务端壳层：stdio 传输、契约信封（结果信封 + `TOOL_` 错误码族）、
自述工具与日志数据工具（`list` / `search` / `rows` / `context` / `export` / `marks` /
`crashes` / `summarize` / `close`），通用文件检索工具 `rgsearch`
（ripgrep 内核，任意路径 / 目录树的正则行级搜索，不绑定驻留文档——详见工具描述），
以及目录时间覆盖查询工具 `dirscan`（只读扫描目录回答「这批日志覆盖什么时间、
哪个文件在哪个时间段」，不打开文档、不装载文件——详见工具描述）。

`info` 自述除身份五项（服务端版本、协议版本、契约版本、能力集、传输形态）外，
还含引擎运行时信息（可用性、ABI 版本、引擎版本、引擎库路径与加载状态）与缓存
目录占用（路径与字节数）；调用不触发引擎加载，也不修改缓存。`close` 主动释放
驻留文档（幂等：无文档时 `closed:false` 成功返回；进行中的导出作业不受影响；
关闭时标记侧车同步落盘，失败 best-effort）。

## 会话文档模型（多档驻留）

一个会话内可同时驻留多份文档：

- **打开即驻留**：`list` 带路径打开后，既有文档不被释放；文档标识（`doc-N`）
  会话内单调递增、不复用。
- **活跃文档**：最近一次成功打开的文档；各文档访问工具的 `doc` 参数缺省即作用
  于它（显式引用其它文档只更新使用序，不改变活跃文档）。
- **容量与淘汰**：同时驻留数默认 4，可用 `config.json` 的 `maxResidentDocs`
  覆盖（正整数）。达到上限再打开新路径时，最久未被使用的文档被淘汰并释放其
  引擎句柄——淘汰静默完成（打开请求不会因此失败），被淘汰的标识随后返回
  `TOOL_DOC_NOT_FOUND`，`list` 可随时查看会话全景（每条带 `active` 标记）。
  新档构建期间引擎内会短暂多持一个句柄，内存峰值因此可达「上限 + 1 份索引」。
- **`close`**：携带 `doc` 只关该档、其余保留；省略则关活跃文档。关闭或淘汰后
  活跃文档变为剩余文档中最近打开者。
- **新鲜度**：查询前按目标文档检查源文件变化，只重建该档（保留标识与打开
  先后），其余档与活跃指针不受影响。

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
  "dirLimitBytes": 1073741824,
  "maxResidentDocs": 4,
  "settingsPath": "<logcat-next 应用目录>/next-settings.json"
}
```

| 字段 | 含义 |
| --- | --- |
| `cacheDir` | 缓存目录覆盖（须为绝对路径） |
| `entryLimitBytes` | 单个缓存条目上限（正整数） |
| `dirLimitBytes` | 缓存目录总量上限（正整数） |
| `maxResidentDocs` | 会话同时驻留文档数上限（正整数，缺省 4）；与缓存容量上限无关 |
| `settingsPath` | 界面宿主设置文件路径（相对路径按配置目录解析）；显式提供才启用文件代理复用 |

环境变量 `LOGCAT_MCP_CACHE_DIR` 可覆盖缓存目录，优先级高于配置文件（测试隔离与多实例分目录用）。

启动维护：首次数据访问（打开文档）之前执行一次，对缓存目录做残留清理、损坏条目清理与
超限回收，同进程至多一次。结果与失败原因写标准错误（含状态、七项统计与耗时），
不向调用方返回错误，也不阻断数据访问。引擎未提供维护入口时跳过维护并继续提供服务。

## rgsearch 搜索配置（search.json）

`rgsearch`（通用文件检索）受独立配置文件约束，与上述 `config.json` 不同源：

- **落位**：部署根的 `search.json`（与 `dist/`、`vendor/` 平级）；环境变量
  `LOGCAT_MCP_SEARCH_CONFIG` 可指定其他路径（测试隔离用），优先级更高。
- **热加载**：每次搜索调用前重新读取——编辑保存即生效，无需重启服务端。
- **自动生成**：落位路径上没有配置文件时，服务端在进程内首次装载搜索策略时写出
  一份内置缺省（允许根为空，即仍为禁用态），供用户直接编辑。写出只尝试一次，
  失败（目录只读、权限不足）只写标准错误诊断，不阻断服务端与调用。环境变量显式
  指定的路径缺失时**不创建**文件——显式指定即由调用方负责。
- **升级不覆盖**：仓库与分发包都不再携带该配置文件，因此按目录拷贝升级不会覆盖
  用户已填写的 `allowRoots`；文件存在但不可读时服务端不改写它，按缺省口径继续并诊断。
- **BREAKING：未配置即禁用。** `allowRoots` 为空时 `rgsearch`
  整体禁用，每次调用返回 `TOOL_PATH_FORBIDDEN`；错误描述含自纠要素
  （禁用原因 / 配置文件落位与自动生成 / 重试即生效）。这是有意的安全默认：文件检索
  只能发生在显式授权的目录树内。

字段（单项非法时该字段单独回落缺省并写标准错误诊断，不牵连其它字段）。以下是
自动生成时写出的缺省内容：

```json
{
  "allowRoots": [],
  "defaultExcludes": ["node_modules/**", "target/**", "dist/**"],
  "timeoutMs": 20000
}
```

| 字段 | 含义 |
| --- | --- |
| `allowRoots` | 允许搜索的根目录清单（绝对路径；空 = 禁用）。所有搜索路径必须落在其中一个根内 |
| `defaultExcludes` | 缺省排除 glob（目录搜索时以 `!` 排除模式追加到调用方 glob，调用方无法解除；单文件路径不受影响）。缺省清单覆盖常见构建产物目录 |
| `timeoutMs` | 单次搜索时限（毫秒，正整数，缺省 20000）。软上限：超时即停止扫描并返回已收集的部分结果（`timedOut: true`） |

越界拒绝的错误描述附带当前允许根清单；符号链接指向白名单外同样被拒
（两步规范化：词法先行、白名单内再做文件系统规范化）。配置语义详见
`rgsearch` 工具描述（tools/list 可查）。

## 文件代理

`list` 打开文档时的文件代理默认关闭：只有显式提供设置文件路径时才复用界面宿主的文件代理设置，
MCP 不提供查询或修改代理配置的工具。设置文件发现顺序：环境变量 `LOGCAT_MCP_SETTINGS_FILE` →
`config.json` 的 `settingsPath` → 未显式提供即关闭（不读取任何隐式默认位置）。每次打开读取，不缓存；
缺失、不可读或配置项损坏一律按关闭处理，不阻断打开。

- 关闭：本地直读，文件不可读报既有文件错误；
- 开启：始终经代理读取；
- 自动：仅直读失败时转代理；可直读但判非文本的文件仍按格式错误拒绝。

代理失败（未连接、拉起失败、拉起超时、连接中断、协议不符）返回
`TOOL_PROXY_UNAVAILABLE`，描述为英文、回显请求路径且原因可辨，不伪装为文件不可读。
代理文档每次打开重新拉取；同一文档生命周期内的查询复用已装载内容、不依赖本地文件戳。

## marks 写入返回值语义（契约 0.10.0）

`marks` 的写入动作返回 `written` = **本次实际发生状态变化的行数**，等于动作前后文档标记总数的差值（单行、区间、按条件三条路径同口径）：

- 首次标记 / 首次取消标记：`written` 为实际变更行数（单行为 1）；
- 重复标记已标记行、重复取消未标记行：动词成功返回，`written` 为 `0`，`markedCount` 不变；
- 区间或条件命中集中部分行已处于目标状态时，只计真正变化的那部分行数；
- `clear` 与导航动作（`next` / `prev`）不携带该值（`null`）。

该语义在契约 `0.10.0` 起生效，替代此前「单行为 1、批量为目标行数」的口径；按 `written > 0` 判断是否真的写入的调用方无需再比对 `markedCount`。

## 目录时间范围查询（契约 0.11.0）

`dirscan` 只读扫描一个本地目录，回答「这批日志覆盖什么时间、哪个文件在哪个时间段」：返回目录整体时间范围与逐文件项（相对路径、类别、内容解析出的首末时间、容器 entry 清单与 entry 级范围），文本与 DLT 同一口径，容器按内容魔数识别。要点：

- **只读**：不打开文档、不装载文件、不建源句柄、不写盘写缓存，不影响驻留文档；
- **路径无白名单**：目录扫描与打开文档同为只读操作，不受 `rgsearch` 的 `allowRoots` 限制；路径不存在、指向文件或不可访问分别以 `TOOL_FILE_NOT_FOUND` / `TOOL_FAILED` / `TOOL_FILE_UNREADABLE` 拒绝；
- **限时返回**：`timeoutMs` 缺省 15000、上限 120000；到点或客户端取消按**部分结果**返回而非错误——已完成文件照常带时间，未上报候选项只给路径（`pending`，不含类别与时间），可缩小 `path` 重试或挑一个文件用 `list` 打开；结果置 `timedOut` / `cancelled`；
- **上限与截断**：`files` 上限 1000、`pending` 上限 500，超出置 `truncated`；
- **错误不扩散**：引擎缺目录扫描能力时以 `TOOL_ENGINE_UNAVAILABLE` 拒绝（不做逐文件打开降级）；单个文件或子目录的项级错误随项上报，不中断整体扫描。

## 工具集：并列注册（change `mcp-toolset-split`）

同一份 `dist` 可按工具集起两种实例，客户端并列注册即可同时拿到两套工具面：

- **全量（缺省）**：`LOGCAT_MCP_TOOLSET` 未设置或为 `all`——注册全部已实现工具，行为与此前一致。
- **仅检索**：`LOGCAT_MCP_TOOLSET=search`——只注册 `rgsearch` 与 `info`；日志数据工具调用返回
  `TOOL_NOT_FOUND`（不打开文档、不触碰引擎），且该实例不建文档管理器、不解析存储根、不写缓存
  （`info` 的缓存自述如实呈现不可用）。
- **非法取值**回落全量，并在标准错误输出诊断（`unknown LOGCAT_MCP_TOOLSET value ...`）；正常启动的
  诊断行会写明生效工具集（`toolset all` / `toolset search`）。
- 两个实例共用同一部署目录、同一 `vendor/logcore.dll` 与同一 `search.json`——**仅检索实例同样依赖
  引擎库**，检索能力来自引擎的 raw-search 原语，不是第二套 grep 实现。

并列注册示例（同一命令、不同工具集）：

```json
{
  "mcpServers": {
    "logcat": { "command": "node", "args": ["<部署目录>/dist/src/index.js"] },
    "logcat-search": {
      "command": "node",
      "args": ["<部署目录>/dist/src/index.js"],
      "env": { "LOGCAT_MCP_TOOLSET": "search" }
    }
  }
}
```

自检方法：对某实例调用 `tools/list`，返回的清单即真相；部署冒烟支持按实例断言
（`node dev/smoke-deploy.mjs <部署目录> --toolset search`）。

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
