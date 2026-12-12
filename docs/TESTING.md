# 单元测试与覆盖率实操指南

> 最后更新：2026-12-12
> 本文是「怎么把测试跑起来、覆盖率怎么出」的**唯一操作入口**。
> 有效性审计（变异测试）见 [`UT-AUDIT.md`](UT-AUDIT.md)。
> **CI 语言环境陷阱**（本地全绿、推送就红）见 §3.4。

## 0. 当前基线（2026-11-29）

| 项         | 值                                                           |
| ---------- | ------------------------------------------------------------ |
| 用例数     | **932**（931 + `logcore-capture-promote` 新增 1：采集停止后提升的 FFI 集成用例） |
| 行覆盖率   | 94.26% (2,677 / 2,840)——随结构重组于 2026-11-08 重新采样 |
| 分支覆盖率 | 88.64% (1,460 / 1,647)——同上，同一批采集                     |
| 方法覆盖率 | 92.77% (295 / 318，判据「方法内 ≥1 行命中」)——同上，同一批采集 |
| 统计口径   | 仅 Services + Models（UI 与设备/系统集成层已排除，见 §4）；主体已迁 `logcat-uicore/` |

> 2026-12-12 **next-row-context-menu**：新壳日志区行右键菜单——菜单项按目标行取值与门控每次打开重建
> （复制两项带选中行数、按此 tag / PID / TID 过滤、标记 / 取消标记、查看完整记录；留白右键只留复制两项且不改选择）；
> 右键位置决定目标行，键盘唤出按锚点 → 选择集首行 → 视口首行解析，解析不出或记录未就绪不打开；
> 过滤动作整段替换该维度文本并清除该维度排除开关，其余条件与组合方式 / 大小写不动，沿用防抖自动生效。
> Next.Tests 885 → **905**（+20：`RowMenuLayoutTests` 13——菜单顺序 / 取值缺失隐藏 / 门控置灰 / 分隔符无悬空 /
> 复制行数 / 键盘目标回退 / 过滤改写三项；`RowMenuTargetTests` 4——标签非空、进程线程非负、负进程号隐藏、
> 取值原样；`MainViewModelMarkTests` +2——菜单读标记状态与页快照兜底；`LocalizationTests` +1——菜单键双语在位）。
> 实测 Next.Tests **900/900**（排除 `FileProxyIntegrationTests` 5 条，Debug，`TEMP`/`TMP` 指向仓库内
> `.tmp-test/temp`，退出码 0、7 s）；该 5 条在上一轮含全量的 904 条口径中已通过，同轮 1 条既有并行抖动
> `MainViewModelReloadTests.StopsAfterReloadFailure` 单跑 448 ms 通过（收尾挂死按 §3.6 处理）；
> 主仓 `logcat.Tests` **932** 维持（本 change 不动主仓）；覆盖率未重采。
>
> 2026-12-10 **next-filter-selection-pin**：过滤切换选中行钉屏——套用 / 清除过滤时选中行存活则保持选中并钉回原屏幕偏移，被滤掉则转移最近存活行（平距取前），区间选择收敛单行；无选中维持页首定位；打开 / 重载文件仍清空选择。采集跟随与选择互斥：恢复跟随（勾选「跟随」开关或滚动回底）清空选择集合，选中暂停跟随沿用，停止采集提升为文件视图后「跟随」开关复位未勾选。Next.Tests 835 → **858**（+23：`FilterAnchorTests` 新建 7——选中行锚点换算、无选中页首、页未就绪退化三类；`FilterStateTests` +7——锚点滚动目标、收敛目标与偏移透传；`SelectionTests` +4——手势收敛到指定行；`CaptureSelectionFollowTests` +5——恢复跟随清空选择、采集暂停态过滤收敛钉回、清除恢复、提升复位）。收口修 1 个真 bug：锚点解析把 `Resolve` 返回的文档行号误当命中视图行号下发（命中视图两轴不同，文档行号常大于命中数 → 收敛目标指向结果集之外，实测表现为过滤后选中被取消）；改为取锚点页 `FirstOrd`（页头首行结果集序号），用例期望同步改为视图行语义。实测 Next.Tests **858/858**（zh 区域 Debug，wt 内 debug dll）、主仓 `logcat.Tests` **932/932**（Release，wt 目录）；README 双语 Esc 快捷键行同步（清除过滤保留选中）；覆盖率未重采。
> 2026-12-10 **next-filter-favorites**：新壳过滤收藏（Tag / 正文 / APID / CTID 四类）。收藏随语言、主题、
> 最近文件、列宽、文件代理配置同文件同节保存（`Favorites` 节，读取容错：坏条目 / 坏维度键不影响其他设置与其它维度）；
> 收藏值整段保存（不按空白拆分）、单条 ≤200 标量、每类 ≤60 条（新增置最前、超限淘汰最旧）、大小写不敏感去重且保留原始大小写；
> Tag 与正文复用既有选项浮层，APID / CTID 各加 18 DIP 悬浮收藏钮与仅含收藏区的浮层；应用收藏写回输入并收浮层、回焦置尾；
> 清空走既有模态确认；反馈走状态栏并带维度名。
> Next.Tests 合并后 **885**（+25，全在 `FilterFavoritesTests`——设置层容错读写与归一化 / 切换 / 长度上限 / 按类清空 /
> 会话内降级 23 条，另加双语文案键在位与经 `LocalizationService` 键取值各 1 条）。实测 Next.Tests **885/885**
> （含 `FileProxyIntegration` 5 条；zh 区域 Debug，`TEMP`/`TMP` 指向仓库内 `.tmp-test/temp`，否则导出类用例
> 写临时文件会卡住；`dotnet test` 收尾挂死按 §3.6 处理，trx 已完整写出）；主仓 `logcat.Tests` **932** 维持
> （本 change 不动主仓）；覆盖率未重采。
>
> 2026-12-09 **V0.2.0-pre4 发版验证**（master，Release）：主仓 `logcat.Tests` **932/932**（en-US）；Next.Tests **830/830**（排除 `FileProxyIntegrationTests`）+ `FileProxyIntegration` **5/5** 单独验证；MCP **328/328**（引擎 e2e 启用，0 跳过）；Rust 串行 **core 1053 + cabi 70**（2 ignored）。包 `logcat-V0.2.0-pre4-win-x64-fd.zip`（19 MB / 1286 文件）解压冒烟 4/4：9 工具齐全、打开 274 万行真实日志取行、engineVersion=0.2.0。覆盖率未重采。
> 发版前修正 `LivePageProvider_GrowsTotal` 用例竞态：先让数据源增长再通知供给（补后缀是异步取页，源未增长时会取到空页且不再重试）。
>
> 2026-12-09 **next-capture-selection-follow**：采集期选择保持与暂停跟随（实时计数刷新不再清空行选择；
> 选中记录暂停跟随并联动「跟随」开关，清空选择不自动恢复）。Next.Tests 823 → **828**（+5：`CaptureSelectionFollowTests`——
> 实时计数刷新不重复发供给通知、条件切换与清除过滤仍替换供给、启动中与运行中选中暂停跟随、非采集态与停止收尾不动作）。
> 实测 Next.Tests **828/828**、主仓 `logcat.Tests` **932/932**（均 zh 区域 Debug；wt 内按开发树路径补 debug dll
> 与 logcore-test-proxy 后全绿）；构建 0 错误，15 条警告均为 master 既有（本 change 零新增）；覆盖率未重采。
>
> 2026-12-09 **mcp-file-proxy-opt-in**：MCP 文件代理默认关闭、显式路径才启用（移除 `%LOCALAPPDATA%` 隐式回退；模块头注释、README 发现顺序与示例、`list` 工具描述及断言同步）；next 文件代理对话框无配置时默认选中自动、初始不展示校验错误（初始模式抽纯函数 `InitialMode`）。
> MCP 实测 **327/327**（引擎 e2e 启用，0 跳过）；Next.Tests **830/830**（排除 `FileProxyIntegrationTests`，Debug 与 Release 各一遍；828 → 835 总用例，+7 全在 `FileProxyConfigTests`——无配置默认自动 1 条、按保存模式 6 条），`FileProxyIntegration` **5/5** 单独验证（沙箱内 `dotnet test` 退出挂死按 §3.6 处理）；主仓 C# 未改动，基线 **932** 维持；覆盖率未重采。
>
> 2026-12-09 **dlt-version-align**：DLT 标准头版本位不再校验（对齐官方 dlt-viewer「未知版本默认按 v1 布局继续」口径；此前版本位 ≠1 的文件整份判损坏跳过、rows 0）。Rust 串行 **core 1051 → 1053**（+2：`version_bits_not_validated_produces_row` 真实样本形态 htyp=0x15、`version_bits_two_records_advance` 版本 0/1 相邻记录推进；既有 `diag_layer_reason_for_v0_header` 按新口径改造为 `diag_v0_header_decodes_without_layer`）、cabi **70** 不变；主仓代码零改动，932/932 维持；MCP 引擎 dll 已同步部署并冒烟（9 工具齐全 + 打开 64 万行文件成功）；覆盖率未重采。
>
> 2026-12-09 **next-storage-root-unify**：持久化根统一应用所在目录（用户应用数据目录退出候选，不可写降级仅会话内并在状态栏明示探测失败原因）。Next.Tests 817 → **823**（+6：`StorageRootTests` 改写为单一候选语义并新增候选列表 / 原因摘要 / 纯函数性 3 条，`StorageNoticeTests` 新增 5 条——降级明示置位、三类原因文案、无摘要省略、双语切换刷新；`CacheDirTests` 桩适配新探测签名）。实测 Next.Tests **818/818**（含受影响类 13/13 与引擎 e2e；`FileProxyIntegration` 5 条为既有用例、不引用本次改动面，wt 环境启动外部代理进程卡住未验证；**2026-12-09 复核：主树与 wt 实测 5/5 通过，前提是 TMP/TEMP 指向仓库内可写目录并具备测试代理产物**）；主仓代码零改动，基线 **932/932** 维持；覆盖率未重采。
>
> 2026-12-09 **next-file-proxy**：next 文件代理（三态设置与设置对话框、经外部代理装载、拉取进度 0–50 / 50–100、
> ≥1 GB 确认、五类错误本地化文案、渠道状态栏、代理文档监测豁免）+ MCP 复用同源设置（每次打开读取、
> 代理文档每次打开重拉、错误通道映射、契约 0.3.0）+ 引擎错误细分（新增 25 `PROXY_NOT_CONNECTED`、
> 26 `PROXY_PROTOCOL_MISMATCH`；`proxy.launchFile` 允许空串表示手动接入）。
> Next.Tests 实测 **817/817**（HEAD 724 → +93：新增 `FileProxy*` 六类 67 条——模式解析 / 请求形状 /
> 渠道文案 / 进度映射 / 超大文件门控 / 监测豁免 / 引擎测试代理端到端，另扩展设置 / 进度 / 本地化 /
> I18n 既有类 26 条；Debug 与 Release 各跑一遍）。MCP 实测 **327/327**（引擎 e2e 启用，0 跳过；
> 新增设置发现与代理打开用例 20 条）。主仓 **932/932**（en-US Release 全绿；`SourceAcquireConfigSnapshotIT`
> 按空 `launchFile` 新契约调整断言，用例数不变）。Rust 串行 **core 1051 + cabi 70**（另 2 条 `#[ignore]`；
> `cargo test --workspace -- --test-threads=1`；默认并行仍有代理 / 装载类伪失败，须串行）。覆盖率未重采。
> 2026-12-06 **next-filter-time-crash**：next 过滤行新增时间区间与崩溃类别条件（「仅看标记」同区高级条件入口 + 面板，
> 面板关闭统一生效 / Esc 放弃 / 采集态时间输入禁用 / 清除过滤联动清空）。
> Next.Tests 595 → **630**（+35，全在 `FilterAdvancedConditionsTests`：端点校验 11 条——双端 / 单端 / 两端空省略 /
> 空白修剪 / 格式非法含年份与分隔符错（并标记出错端）/ 取值域含闰秒 60 接受与越界拒绝 / 倒置拒绝标记区间 / 等端点合法；
> 崩溃类别 3 条——多选升序、空集与 null 不提交、越界去重归一；组合与等价 3 条——与正文 / PID 共存、IsEmpty 含新字段、
> SameAs 逐字段；控制器 5 条——非法不发查询、合法随载荷提交并回填已生效值、清除联动清空、仅时间未空 Clear 非 Unchanged、
> Reset（装载 / 采集清空路径）清空；视图模型 2 条——条件往返随载荷提交、RestoreAppliedAdvanced 放弃未生效修改）。
> 实测 Next.Tests **630/630**（zh 区域，wt 内 cargo build debug dll；wt 初跑 52 条失败为缺引擎 dll 级联，
> dll 就位后全绿，含 I18nLeakFixTests 与既有过滤 / 本地化 / 采集过滤全类）。Rust / MCP 未改动；覆盖率未重采。
> 2026-12-06 **next-export-result-set**：Next UI「导出当前结果集」接入 core 带选项导出
> （`logcore_query_export_with_options` 可选绑定 + `SupportsExportFormats` 能力标记；选项对话框
> format/columns/gzip；结果集导出走 core 作业事件轮询）。Next.Tests 595 → **624**（+29：
> `ResultSetExportInteropTests` 8 条——能力标记、默认文本与旧导出逐字节一致、CSV 列选择 + gzip 往返、
> 非法列受理拒绝、空结果集 0 字节、runner 完成释放临时查询、取消无产物；`MainViewModelResultSetExportTests`
> 21 条——结果集门控矩阵（无文档 / 装载 / 采集 / 导出中，不依赖标记与选择）、选项与保存取消零副作用、
> 旧引擎请求面只含 Text、默认文件名 `_result`/`_filtered` + 格式扩展名 + `.gz`、InvalidArg 字段原因键
> 映射、导出中过滤 / 打开 / 三导出入口联动门控与终态恢复、取消反馈；另在既有 `LocalizationTests`
> 键清单登记 19 个导出键双语在位）。实测 Next.Tests **624/624**（zh 区域全绿，wt 内 debug dll）、
> 主仓 **932/932** 全绿。Rust / MCP 未改动；覆盖率未重采。

> 2026-12-06 **next-capture-temp-in-app-dir**：采集临时产物改到持久化根下 `temp/`（便携布局），
> 并修采集失败收尾：启动受理阶段引擎失败立即失败回到空闲（不再「假采集中」后丢内容），
> 停止失败且无采集文件时返回 `Aborted` 而不复制不存在的文件；失败态保留源路径供「另存为 / 重试恢复」。
> Next.Tests 707 → **712**（+5：`CaptureControllerTests` 3 条——受理期引擎错误快速失败并释放句柄、
> 无采集文件时 Aborted 且不提升、有采集文件时保留 Failed 供兜底；`FilterRowInputWidthTests` 2 条——
> 过滤行条件输入显式 `MinWidth=0`（主题默认 64 撑宽窄列造成覆盖）、序号列最小宽度须容纳行首区
> 「仅看标记 + 高级条件入口」不压分钟输入）。序号列最小宽 53 → 68（行首区约占 58 DIP + 内边距），
> 低于该值的旧记录装载时按最小值截断，相关夹具与断言同步。
> 实测 Next.Tests **712** 条（并行全量：新用例全过，本轮仅既有并行抖动 `LivePageProvider_GrowsTotal` 等
> 单条超时，单跑均通过）；Next 过滤行控件坐标经 UI Automation 复核为逐列无缝相接、行首区与分钟输入不再相交。
> Rust / MCP 未改动；覆盖率未重采。

> 2026-12-06 **logcore-collect-crash-filter**：采集查询接受崩溃条件，尾部按前瞻窗口延迟判定、定稿（含已排空源）补判。
> Rust UT 961 → **987**（+26，全在 core：`source_tests` 新增 27 条、删除 1 条旧的「拒绝崩溃条件」断言——3 条接受/空集/越界、
> 3 条实时崩溃预筛、2 条水位延迟与窗口递增、4 条回填截断/已定稿源/停止后全量、2 条定稿与失败/关闭路径、2 条结果集升序与非崩溃尾部、
> 5 条事件（含定稿事件先于 stopped）、2 条采集与文件源一致性；cabi 用例数不变，仍 64）。
> 实测串行 `--workspace` **core 923 + cabi 64**（2 ignored）全绿；Next.Tests 复跑确认既有采集/文件查询未回归
> （`ViewportTests.JumpToTailRendersTailRows` 并行跑出现一次抖动，单跑通过）；主仓 C# / MCP 未改动，沿用既有基线未复跑；覆盖率未重采。

> 2026-12-06 **logcore-utf16-encoding**：UTF-16LE/BE 编码判定、归一、行切分、侧车键与标记复验。
> Rust UT 923 → **957**（+34，全在 core：`encoding` 11 条——四轴取值、BOM/无 BOM 判定、窗口尾部截断与奇偶对齐、
> 方向冲突、控制字符阈值、UTF-32 BOM、归一与孤立代理；`probe` 净 +3 条——BOM/无 BOM 放行、伪宽字符与 UTF-32 拒收
> （替换 1 条旧的「UTF-16 即二进制」断言）；`segment` 7 条——LE/BE 代码单元切行、CRLF、BOM 偏移、
> 行首 `U+FEFF`、奇数尾字节、分块一致；`request` 1 条；`sidecar` 2 条方向键与 golden 向量；
> `source_tests` 9 条——描述符、页与相邻行、BOM 与 CRLF、中文子串、UTF-16 标记写读、编码轴变化复验、重编码不恢复；
> `export` 1 条 UTF-16 导出与页一致）。
> 串行实测 **core 957 passed + 2 ignored / cabi 64 passed**（`--test-threads=1`，TEMP 指向仓库内可写目录）。
> C# / Next / MCP 代码未改动，沿用既有基线未复跑；覆盖率未重采。运行 `marks_` 过滤组时
> `marks_persist_debounce_coalesces` 出现一次计时抖动，单跑通过，与本次改动无关。

> 2026-12-06 **logcore-export-formats**：结构化导出与 gzip。Rust UT 新增 **27** 条（core 23：选项校验 3 条
> ——非法格式、未知/重复/空列选择、文本格式拒绝列选择；默认文本回归 2 条；CSV 3 条——表头与行、RFC 4180
> 转义含 CR/LF、空结果仅表头；JSON Lines 3 条——对象与类型、键顺序、空结果零字节；列选择 3 条——缺省全列、
> 子集顺序、与分页行逐值一致；缺失元数据 1 条；DLT 十一列 2 条；gzip 6 条——文本/CSV 往返、完成字节、
> 警示按压缩后字节、取消与失败不残留；cabi 4 条——新入口缺省等价旧入口、`gzip` 非布尔与非法/未知字段
> 请求拒绝、能力标识 `exportFormats`）。串行实测 **core 887 passed + 2 ignored / cabi 62 passed**
> （`--test-threads=1`，TEMP 指向仓库内可写目录；默认 TEMP 下磁盘故障用例会因 `PermissionDenied` 失败）。
> C# / Next / MCP 未改动，沿用既有基线未复跑；覆盖率未重采。

> 2026-12-06 **logcore-crash-context**：上下文窗口一次读取原语。Rust UT 922 → **934**（+12：core 10——
> `page` 7 条窗口区间/边界/参数/总行数上限/与分页逐字节一致与崩溃字段，`source_tests` 3 条仅 Loaded、
> 采集三态拒绝、读失败不返回部分窗口；cabi 2 条——`logcore_context` 页布局与 `contextWindow` 能力标识）。
> 串行实测 **core 874 passed + 2 ignored / cabi 60 passed**（默认 TEMP 下个别磁盘故障用例受环境
> `PermissionDenied` 影响；显式指定可写 TEMP 后全绿）。
> MCP 全量实测 **256/256**（引擎 e2e 启用，+3：能力可用走原语、不可用分批兜底、两路径对拍）。
> 主仓 C# / Next 未改动，沿用既有基线未复跑；覆盖率未重采。
> 2026-12-06 **next-core-alignment**：next 接入 core 能力自省、显式编码覆盖与记录上下文窗口。
> Next.Tests 595 → **642**（+47：`EngineCapabilitiesTests` 8 条——能力齐全 / 缺 encodingOverride /
> 缺 contextWindow / 形状不符四态解析 / Unknown 实例 / 真 dll 实测两能力支持；`OpenEncodingRequestTests`
> 12 条——Auto 省略与缺省参数、四个显式编码写 `options.encoding`、options 形状、编码标签未知值不显示与
> 双语后缀；`RecordContextReaderTests` 5 条——默认 10/10 窗口、行号升序 1 基、锚点高亮、空窗口可用、
> 失败降级不可用；`EncodingGateTests` 10 条——编码入口三态门控、上下文读取器三态缺位、装载完成态状态栏
> 编码段追加、非装载态不追加、语言切换键在位、编码键双语在位；`ExplicitEncodingOpenIT` 7 条——GBK /
> UTF-16LE / UTF-16BE 显式装载与回执编码、Auto 装载、上下文 21 行锚点高亮、首末行收缩、越界空页；
> 既有 3 条状态栏精确断言改 StartsWith + 含编码段）。实测 Next.Tests **642/642**（wt 内 release dll，
> TMP 重定向）；主仓 C# / Rust / MCP 未改动。覆盖率未重采。
>
> 2026-12-06 **next-filter-boundary-align**：过滤行输入框左端由「列文本起点」改对齐「列起点（列边界）」，
> 与列头分隔线上下连续（分隔线在列边界，旧口径错开 8px 显形）。`FilterRowLayout.PlaceFor` 去内边距参数、
> 正文框宽度改用 `ColumnLayout.MessageWidth`；删除 `ComputeInputWidth` 及 `FilterRowLayoutTests`（-3），
> Next.Tests **598 → 595**（合并后口径）；受影响 FilterRow / ColumnLayout 类 26/26 全绿，主树全量 TMP 重定向后
> 562 过 + 9 条沙箱「删工作区目录」类伪失败（既有基线，非回归）。Rust / MCP 未改动；覆盖率未重采。

> 2026-12-06 **next-file-change-reload**：Next.Tests 574 → **598**（+24：`FileChangeMonitorTests` 9 条——戳判定（增长 / 等长改写 / 截断 / 删除改名 / 无变化）、单次提示、Dispose 停止、重启新基线、删除提示后停止；`MainViewModelReloadTests` 14 条——装载后启动监测、换文件 / 采集 / 关闭 / 重载失败停止、代次与路径校验、确认整份重载、取消静默、重载重置过滤、重载失败既有文案、手动重载门控三条；`LocalizationTests` +1——文件变更键双语在位）。实测 Next.Tests **598/598**（zh 区域全绿，wt 内 debug dll）、主仓 en-US **932/932**（Release 脚本口径）。Rust / MCP 未改动；交叉复跑发现 **Rust core 并发全量下 10–14 条 spawn / pipe / 磁盘类用例环境敏感互踩（单跑全过，串行 865/866 + 1 条偶发单跑全过）**，与本 change 无关（`crates/` 零改动），待后续单独排查；cabi 58/58。覆盖率未重采。
>
> 2026-12-06 **logcore-encoding-detection**：编码判定由「仅头部窗口」改为「头/中/尾三窗口采样」并新增
> 显式编码覆盖。Rust UT 907 → **922**（+15：core 13——`encoding` 6 条多窗口与边界截断、`request` 3 条
> `options.encoding` 解析、`source_tests` 4 条覆盖与采集/DLT 不受影响；cabi 2 条——能力标识与描述符编码轴）。
> 串行实测 `--workspace` **core 864 + cabi 58**（2 ignored）。MCP 全量实测 **253/253**（引擎 e2e 启用，
> 本 change 新增 4：能力查询四分支、plan 透传与能力不足拒绝、显式编码端到端）。主仓 C# / Next 未改动，
> 沿用既有基线未复跑；覆盖率未重采。
>
> 2026-12-06 **page-batch-read-and-row-guard**：Rust UT 842 → **851**（+9，全在 core：`page` 4 条——文件源连续页、稀疏结果集与采集态连续页、采集查询结果集按连续段批量读，逐行内容与既有对照一致；`source_tests` 5 条——每句柄行数上限覆盖隔离、超限装载拒绝、超限采集提升拒绝、失败语义不呈现截断行数且页不可读、正常规模页读取不受守卫影响；cabi 用例数不变）。实测串行 `--workspace` **core 851 + cabi 52**（2 ignored）；主仓 en-US **932** 为 dotnet 口径，本 change 未触 C# / Next / MCP，沿用既有基线未复跑；覆盖率未重采。
>
> 2026-12-06 **logcore-abi-introspection**：Rust UT 903 → **907**（+4，全在 cabi：
> `abi_info_reports_version_and_capabilities`、`abi_info_rejects_null_out`、
> `abi_info_capabilities_match_expected`、`abi_info_does_not_change_state_or_events`；
> 新增 C ABI 导出 `logcore_abi_info`，首版 `abiVersion=1`，能力集固定为
> `crashKinds` / `queryAggregate` / `queryCrashes` / `startupMaintain` / `timeRange`）。
> 串行实测 **907/907**（core 851 + cabi 56，2 ignored）；C# / Next 未改动；MCP 侧 +8（见 §7）。
>
> 2026-12-06 **next-stats-crash-panel**：Next.Tests 479 → **505**（+26：`StatsInteropTests` 3 条——四维聚合 roundtrip、崩溃类别越界拒绝、非法维度拒绝；`StatsQueryTests` 4 条——口径载荷传递与请求形状、全量口径空条件、成功 / 失败路径句柄释放、解析容错；`StatsPanelVmTests` 12 条——维度切换重取、级别字母映射、截断提示、缺失项独立呈现、空态与失败占位重试、latest-wins 丢弃过期结果、口径标注、崩溃清单列与总数、缺失字段留空、类别多选筛选、未知编码呈现原始编码、未知编码不可筛选；`StatsGateTests` 7 条——入口逐态门控、口径版本随过滤生效 / 清除递增、全量与过滤视图定位、无文档定位提示、文档挂载触发口径版本、统计文案键双语在位）。实测 Next.Tests **512/512**（zh 区域全绿；总数含此前归档 change 未及登记的增量，如 next-drag-drop-open 的 5 条）；互操作 roundtrip 前置 cargo build 的 debug dll。MCP 未改动；覆盖率未重采。
>
> 2026-12-06 **dlt-full-columns**：DLT 十一列全链路。Rust UT 807 → **842**（+35，全在 core：DLT 规范行/元数据、页布局 v2、十一列列集与八个过滤维度；cabi 用例数不变，仅按 v2 页头/行宽更新断言）；Next.Tests 479 → **500**（+21：页 v2 解码、DLT 列渲染与双语列名、DLT 过滤条件/过滤行对齐、DLT 装载十一列）；MCP 184 → **221**（+37：页解码 v2、行记录 DLT 形状、描述面断言）。实测串行 Rust **core 842 / cabi 52**（2 ignored）、合并后 Next **526/526**（含并行变更 next-stats-crash-panel 的用例）、MCP **221/221**（引擎 e2e 启用）、主仓 en-US **932/932** 全绿；覆盖率未重采。
>
> 2026-12-05 **logcore-capture-marks**：Rust UT 807 → **817**（+10：`state` 1 条——采集三态七种标记操作逐态放行；`source_tests` 9 条——启动集合为空、已发布行数越界与未发布行拒绝、追加不改已标记行号、批量位读反映实时、采集查询页标记恒未标记、清空重开 / 失败丢弃、提升保留且不写 `.lcm`；同时把采集态「标记仍拒」的既有断言改为放行）。Next.Tests 474 → **479**（+5：`CaptureAvailabilityTests` 采集期标记可切换、仅看标记仍禁用、按实时标记位渲染、全量视图导航可用 / 过滤视图拒绝、提升后标记保留）。实测 Rust **817 passed**（2 ignored，已知跳过类别）、Next.Tests **479/479**、主仓 en-US **932/932** 全绿；MCP 未改动；覆盖率未重采。
>
> 2026-12-05 **next-ui-polish**：Next.Tests 457 → **474**（+17：`LogRowLevelColorTests` 3 条整行级别色决策与双主题 token；`CaptureSelectionPaintTests` 4 条页未就绪选中绘制决策；`RecentFilesMenuTests` 2 条显示上限 120 与规模上限不变；`SaveAsMenuPlacementTests` 3 条另存为 File 菜单绑定与工具栏零入口；`DevicePickerLayoutTests` 1 条设备列表宽度与右对齐；`CaptureFilterCountTests` 4 条采集切过滤计数复位、只增不减、Applied 不回写与文件视图边界）。实测 Next.Tests **474/474**、主仓 en-US **932/932** 全绿；覆盖率未重采。
>
> 2026-12-05 **mcp-error-field-mapping**：只动 MCP 侧，MCP 用例 180 → **184**（+4，全在 MCP：错误映射
> 字段归属 2 条——参数类拒绝带字段时描述指明字段且不外露引擎原始错误码、无字段时沿用既有兜底文案；
> 打开阶段错误映射 2 条——字段归属同上、无字段时沿用「打开失败需重开」文案）。真实引擎 e2e 断言同步
> 2 处（标记越界拒绝与行号非法均须指明行号字段）。全量实测 MCP **184/184**（引擎 e2e 启用，0 跳过）。Rust UT 与
> C# / Next 用例数均不变——本 change 未触 core 与 C# 侧（沿用 2026-12-05 基线，本次未复跑）。
>
> 2026-12-05 **logcore-crash-filter**：Rust UT 773 → **789**（+16，全在 core：`filter` 12 条——
> 解析/越界/空集合/全选非恒等/单类/多类/全选/与 pid 组合/无崩溃/分块/GBK；`source_tests` 4 条——
> 采集拒绝与空集合放行、文件源查询命中、停止提升后查询命中）。MCP 用例 **180/180**（本 change +3：
> export 描述新增断言 1 条、真实引擎 e2e 2 条）。主仓 en-US **932/932**、Next.Tests **410/410** 均复跑全绿；
> 覆盖率未重采。
>
> 2026-12-04 **next-capture-live-filter**：Next.Tests 382 → **401**（+19：`LogcoreEventTests` 2 条
> `filter_appended` 三字段与未知类型忽略；`CaptureEventPollingTests` 3 条按批轮询、计数更新与多批不积累；
> `FilterPageProviderLiveTests` 3 条命中增长后续取、缓存页有效与文档行数更新；
> `CaptureFilterBehaviorTests` 9 条释放后开启、失败回落全量、计数更新不重置耗时、采集期 1 s 防抖与门控、
> 命中视图行数、切换中状态文案与双语键；`CaptureSelectionTests` 2 条追加不清选择、整体替换清选择；
> 另 `CaptureAvailabilityTests` 1 条门控断言由「采集期过滤禁用」改为「可用但仅看标记禁用」）。
> 全量实测 Next **401/401**、主仓 `logcat.Tests` en-US **932/932** 全绿，无跳过；覆盖率未重采。
>
> 2026-12-04 **next-clear-logcat**：Next.Tests 382 → **391**（+9：`ClearLogFlowTests` 7 条——取消确认零副作用、
> 确认后丢弃清缓冲重开、清缓冲失败仍继续采集、重开失败回到未打开、采集态门控放开、非采集态不弹确认、
> 双语键在位；`ClearDiscardTests` 2 条——关闭即丢弃无提升、停流阶段失败不设备清缓冲并提示未完成；
> 另 `CaptureAvailabilityTests` 1 条门控断言由「采集中清空禁用」改为「可用」）。全量实测 Next **391/391**，
> 主仓 `logcat.Tests` en-US **932/932** 全绿，无跳过；覆盖率未重采。
>
> 2026-12-04 **合入 master 后复验**：两 change 叠加后在同一工作树复跑，Next.Tests **410/410**
> （382 + 19 + 9）、主仓 `logcat.Tests` en-US **932/932** 全绿，无跳过；覆盖率未重采。

> 2026-12-04 **next-export-rows**：Next.Tests 351 → **382**（+31：`RowSetExportContentTests` 4 条内容契约
> ——多段区间按行序写出、原文逐字节一致、续行内部换行保留、无页头列名 BOM、空区间零字节文件；
> `RowSetExportOutcomeTests` 5 条——取数失败整体失败、短页计失败、取消中途不留产物、覆盖失败保留原目标、
> 替换后取消不回退；`RowExportProgressTests` 3 条——每块回调终值等于总行数、节流确定性约束、零间隔全放行；
> `MarkedRowExportSourceTests` 4 条——跨页连续无缺行、乱序拒绝、原生异常与空页拒绝；
> `ViewRowExportSourceTests` 2 条——视图区间升序写出、取数失败整体失败；
> `MainViewModelExportGateTests` 6 条——无标记 / 无选中、标记启用、装载中置灰与恢复、采集态置灰、
> 导出中门控矩阵与终态复位、取消中途清理；
> `MainViewModelExportFlowTests` 6 条——markedOnly 查询落盘并释放句柄、开查询失败提示、
> 选择区间快照所见即所得、取消对话框静默、默认文件名后缀、无文档静默返回；
> `LocalizationTests` +1——导出键双语在位）。全量实测 Next **382/382**、主仓 `logcat.Tests` **932/932**，
> 均无跳过；主仓覆盖率未重采。

> 2026-12-03 **mcp-encoding-desc-fix**：只动 MCP 侧，MCP 用例数 167 → **168**（+1：GBK 日志端到端
> ——编码标识如实上报 `Gbk`、正文归一为可读中文且无替换字符、中文子串在 GBK 源上可命中）。
> 全量实测 **168/168**（引擎 e2e 启用）。本 change 未触 C# / Rust 代码，主仓 en-US 与 Next.Tests
> 口径不变（沿用 2026-12-03 基线，本次未复跑 C# 侧）；主仓覆盖率未重采。

> 2026-12-03 **dlt-log-format**：本 change 只动 Rust core，C# / Next / MCP 用例数均不变——
> 主仓 en-US **932/932**、Next.Tests **316/316**、MCP `npm test` **167/167**（引擎 e2e 启用）全绿。
> Rust 侧 730 → **770**（见 §6）；Rust 侧另登记 2 条 `#[ignore]`（合成解码探针与双进程活性锁实机
> 验证，`--ignored` 单跑）。主仓覆盖率未重采。

> 2026-12-02 **logcore-capture-promote**：主仓 C# 931 → **932**（+1：`SourceAcquirePromoteIT`——运行中
> 提升被拒、停止后提升成功、提升后行数与分页可用、重复提升被拒）。全量实测 en-US **932/932**，
> 0 警告 0 错误；主仓覆盖率未重采；Rust 侧用例见 §6。

> 2026-12-03 **next-adb-capture**：Next.Tests 316 → **351**（+35：`CaptureInteropTests` 4 条请求形状与命令、
> `CaptureIntegrationTests` 2 条真实 core 预推分页与停止提升查询、`AdbServiceTests` 5 条在线枚举 / server 自愈 /
> 逐行取流与取消、`LivePageProviderTests` 4 条行数增长 / 512 页淘汰 / 短页不越界 / 尾页增长保内容、
> `FollowScrollTests` 4 条贴底 / 上滚 / 回底 / 滚轮暂停、`CaptureControllerTests` 5 条状态机串行化 / 原地提升 /
> 零行收尾、`CaptureFileTests` 5 条兜底复制与另存为、`CaptureAvailabilityTests` 6 条采集期可用性与最近文件）。
> 全量实测 Next **351/351**、主仓 `logcat.slnx` **932/932**，均无跳过；主仓覆盖率未重采。
> 采集期实时过滤的宿主接入顺延至后续 change，采集期间过滤入口禁用。

> 2026-12-01 **next-log-crash-badges**：Next.Tests 277 → **297**（+20：`PageDecodeTests` 4 条崩溃位/类别/
> 异常与包名解码、`CrashBadgeTests` 3 条类别到角标与令牌映射、`CrashBadgeRenderTests` 3 条渲染决策与
> 标记共存、`CrashDetailTests` 5 条详情信息区/占位/语言切换与退订、`ColumnLayoutTests` 3 条角标槽位与
> 列宽不迁移、`ThemeTokenTests` 1 条五类崩溃令牌、`FilterPageProviderTests` 1 条命中页崩溃字段）。
> 全量实测主仓 `logcat.slnx` **931/931**、Next **297/297**，无跳过。主仓覆盖率未重采。

> 2026-11-30 **next-filter-auto-apply**：Next.Tests 264 → **277**（+13：`FilterStateTests`——防抖间隔
> 300 ms、到时触发一次、连续输入合并、回车/显式清除/装载重置/禁用挂起取消、查询中文本可编辑而级别
> 与仅看标记禁用、查询结束（成功或失败）按最新输入补生效一次、同条件不重建）。
> 全量实测主仓 `logcat.slnx` **931/931**、Next **277/277**，无跳过。主仓覆盖率未重采。

> 2026-11-29 **logcore-export**：主仓 C# 口径不变，仍 **931/931**；Next.Tests 229 → **235**
> （+6：`LogcoreExportTests`——过滤结果逐行写盘、事件以 done 收尾、取消不留文件、拒绝已存在目标、
> 声明覆盖、源关闭后仍可导出）。全量实测主仓 **931/931**、Next **235/235**，无跳过。主仓覆盖率未重采；
> Rust 侧用例与覆盖率见 §6。

> 2026-11-29 **next-structured-filter**：Next.Tests 235 → **264**（+29：`FilterConditionsTests` 17 条
> 覆盖级别码/全选未启用、数值去重排序与越界、载荷省略默认键、等价判定；`FilterStateTests` 12 条
> 覆盖结构化载荷、空正文+级别、全选清除、非法字段不查询、同条件不重建、清除/重置与 VM 错误字段）。
> 全量实测主仓 **931/931**、Next **264/264**，无跳过。主仓覆盖率未重采；Rust 侧用例与覆盖率见 §6。

> 2026-11-29 **rust-core-marks-persist**：930 → **931**（+1：`LogcoreBindingTests` 新增
> `WarningEventParsesKindAndParams`，六类事件解析用例同步把 warning 纳入形状断言）。
> 全量实测 Debug **931/931**、en-US **931/931**，无跳过；Next.Tests 146 → **147**
> （+1：`Next.Tests` 同型 warning 解析用例）。覆盖率未重采。

> 2026-11-29 **V0.1.9 稳定版发版分支合回**：923 → **930**（+7：预发布分支的
> `StatBarProbeTests` 4 条与 `SidecarEquivalenceTests` 零命中装载 3 条；同批并入的
> 还有零命中装载视图绑定修复与状态栏诊断探针插桩）。全量实测：总计 **930**、通过 922、
> 失败 8——全部为 `Directory.Delete` 类 IDE 沙箱已知伪失败（见 §3.5，CI 无沙箱不受影响）。
> 覆盖率未重采。

> 2026-11-24 **rust-core-query-handle**：915 → **923**（+8：`LogcoreQueryIT` 经 FFI 的 IT——
> 过滤结果、按文档行起页、向上翻页、尾部跳转、定位、源关闭后读取、非法条件归因、页尾与空页）。
> 全量实测 **923/923**，无跳过。C# 覆盖率**未重采**（表内 94.26% / 88.64% / 92.77% 仍是
> 2026-11-08 口径）；Rust 侧用例与覆盖率见 §6。

> 2026-11-22 **修复过期 IT**：`SourceAcquireFailureIT.Direct_sniff_failure_falls_back_to_proxy_without_events`
> 断言的是 reject-unsupported-format 之前的旧契约（Auto 嗅探非文本转代理），已按现契约改写为
> `Direct_non_text_is_rejected_without_proxy`——同步返回 `UNSUPPORTED_FORMAT`、`format=Binary`、
> 不连代理。用例数不变（**915**），全量实测 **915/915**，无跳过。

> 2026-11-21 **rust-core-paging-read**：902 → **915**（+13：`LogcoreBindingTests` 新增
> `BindingPageLimitConstantTests` 1 条——`MAX_PAGE_ROWS` 与 core 常量对拍；新增
> `LogcorePageContentIT` / `LogcorePageGuardsIT` / `LogcorePagePathsIT` 3 个经 FFI 的 IT 类
> 共 12 条——页行切片与崩溃字段、尾页/空页、未知元数据哨兵、状态门禁与参数上限、
> 截断 `IO_ERROR`、缓存命中一致、源文件改名后仍读装载内容、重复取页稳定）。
> 全量实测 **914/915**（zh-CN 与 en-US 各复跑均同）：唯一失败为
> `SourceAcquireFailureIT.Direct_sniff_failure_falls_back_to_proxy_without_events`
> （master 上既有已知失败，本 change 未触碰该路径）；`SingleInstanceTests` 在整机高负载时
> 偶发失败（单跑该类 7/7 全过）。其余全过。覆盖率**未重采**。

> 2026-11-14 **source-acquire-contract**：852 → **902**（+50：`LogcoreBindingTests` 14 条绑定层
> UT——封送往返、错误码与 `INVALID_ARG.field` 映射、commit 受理描述形状、事件反序列化、
> 维护入口封送、缺失 dll 明确报错、`MAX_FEED_LINES` 与 core 常量对拍；19 个 `SourceAcquire*IT`
> 类共 36 条经 FFI 打真实 core 的 IT——commit 受理模型、本地直读、sidecar 二次打开与版本降级、
> 代理 spool 与实例复用、失败路径、取消、配置快照、停止排空、关闭作废、关闭并发、多源并存、
> 状态矩阵、超长路径、启动维护、推入与吞吐）。
> 全量实测 **897/902**：5 条 `SingleInstanceTests` / `SingleInstanceNameTests` 在**本机已有
> `logcat.exe` 运行**时必然失败（`Local\logcat-viewer-single-instance` 互斥量已被占用），
> 与本 change 无关（同一环境下在 master 上复跑同样 5 条也失败）；关停所有 logcat / andtools
> 实例后可全过。
> 吞吐观测：`SourceAcquireFeedThroughputIT` 以 10×1 万行推入，Debug 构建实测 10 万行
> **788 ms（约 12.6 万行/秒，含 D8 深拷贝）**，行数零丢失。该数字只作背压评估，不推导退出等待（D12）。
> 覆盖率**未重采**（表内 94.26% / 88.64% / 92.77% 仍是 2026-11-08 口径，不含本轮新增绑定层）；
> Rust 侧覆盖率口径独立，见 §6。

> 2026-11-10 **fix-zero-hit-bind**（预发布线 `V0.1.9`）：856 → **859**（+3：`SidecarEquivalenceTests`——
> 零命中装载仍接管并绑定文档、清条件后过滤能正常出内容、绑定丢失后过滤自愈）。
> `dotnet test` 实测 Release **859/859** 全过，无跳过。覆盖率未重采（改动全在窗体层，
> 不计入 Services+Models 口径）。根因：装载期过滤把新文件全滤掉时零发布，而「接管文档并绑定视图」
> 只挂在发布路径上——文档随后成为「当前文档」而视图始终无绑定，之后任何过滤只改行数不补绑定，
> 表现为「总 N 条 / 命中 N，但每行渲染为空」。

> 2026-11-10 **statbar-collapse-probe**：852 → **856**（+4：`StatBarProbeTests`——快照字段
> 齐全、空文本项长度记 0、无消息泵时延迟快照不抛异常、换代抢占后仍落尾帧）。
> `dotnet test` 实测 Debug **856/856** 全过，无跳过。覆盖率未重采（本次只加状态栏诊断插桩，
> 未改动被统计的解析 / 索引 / 过滤主体）。

> 2026-11-08 **结构重组后的基线**：852 条（含 `LocTableTests` 的 30 条本地化一致性用例），
> 行覆盖率 94.26%、分支 88.64%、方法 92.77%，均为同批重采。

> 2026-11-06 **fix-devices-changed-race**：846 → **848**（+2：`DeviceSelectorTests`——
> 通知参数是快照（后续变更不影响已交付内容）、后台刷新与清空并发时枚举不抛）。
> 同批新增 `WinFormsCollection`（独占集合）：`frmMainTests` / `SidecarEquivalenceTests` /
> `AdbClearLogButtonTests` 并入，消除并行构造窗体时 `Loc.BindTip` → 共享 `ToolTip` 内部
> `Dictionary` 的并发破坏（实测 4 次全量挂 2 次）。`dotnet test` 实测 Debug **848/848** 全过。

> 2026-11-06 **sidecar-cache-index**：825 → **846**（+21：`SidecarCacheTests` 16 条——落盘格式
> 往返与 magic/版本/段长校验、缓存键与身份摘要、原子替换与写失败静默、静态文件边界、
> 容量上限与 LRU 淘汰、四类静默降级；`SidecarEquivalenceTests` 5 条——sidecar 装载与全量解析
> 逐列/字典/崩溃事件/行边界等价、命中不进入分块编排、装载后立即按当前条件过滤）。
> `dotnet test` 实测 Debug **846/846** 全过，无跳过。覆盖率未重采。

> 2026-11-02 **split-android-tools-exe**：791 → **825**（+34：配置三拆迁移与原子写 /
> legacy DTO 键面 / 语言存储 / 单实例注入名 / `DeviceSelector` 逻辑类 /
> `AndToolsWindowGeometry` 几何存取 / 工具箱启动器探测 / 唤醒前置兜底判定）。
> `dotnet test` 实测 Debug **825/825** 全过，无跳过。覆盖率未重采：Services/Models 主体
> 已随拆分迁 `logcat.UiCore/`，§4 排除口径需按三工程结构调整后另行重采。

> 2026-11-01 **发版前复验（V0.1.7）**：`dotnet test` Release / Debug / en-US 三口径
> 实测 **791/791 全过，无跳过**，与基线一致。变异测试同批第五轮（chunked 锚点补挂 +
> remove-join-merge 删后对照补跑 + 2 条待甄别项收尾）：102 变异点
> **KILLED 92 / SURVIVED 10（全部等价/性能/纵深防御）/ SKIP 0 / BUILD-FAIL 0**，
> 详见 [`UT-AUDIT.md`](UT-AUDIT.md) §0f。覆盖率未重采（用例与代码自 chunked 重采后未变）。

> 2026-11-01 **chunked-progressive-load**：744 → **791**（+47：分块加载管线 / 增量块扫描与
> 加载期过滤 / 视图分段行号结构与发布节流 / frmMain 接线与取消清空，及 6 样本 × 3 块长
> 的参数化等价用例）。
> `dotnet test` 实测 Debug `791/791` 全过，无跳过。
> ⚠️ tstrun 口径注意：`ChunkedEquivalenceTests` 18 例为 `MemberData` 参数化，tstrun 会
> 静默跳过（§3.2）；本次口径为 `dotnet test`。
> 覆盖率同批重采（Debug + `--collect:"XPlat Code Coverage"` + `coverlet.runsettings`）：
> 行 97.42% → **97.31%**（3,663/3,760 → 3,828/3,934，新增管线/接线代码覆盖良好，新增
> 未覆盖 19 行多为防御与异常分支），分支 88.75% → **88.65%**（1,524/1,717 → 1,625/1,833），
> 方法 95.70% → **95.61%**（401/419 → 414/433）。

> 2026-11-01 **remove-join-merge**：756 → **744**（−12：删 20 条 join/单行化语义用例，
> 新增 8 条自然行口径真能力用例，另修 8 处编译/断言适配）。
> `dotnet test` 实测 Debug `744/744` 全过，无跳过。
> 覆盖率同批重采（Debug + `--collect:"XPlat Code Coverage"` + `coverlet.runsettings`）：
> 行 97.46% → **97.42%**（未覆盖行 98 → 97，删 join 已覆盖代码 ≈104 行致分母缩小，比率微降为分母效应），
> 分支 88.67% → **88.75%**（未覆盖分支 199 → 193），方法 95.77% → **95.70%**（未覆盖方法 18 → 18）。
> ⚠️ 方法覆盖率口径勘误：历次「方法覆盖 N/M」实为「方法内 ≥1 行命中」，此前 408/426 与
> 本表 401/419 均按此口径核对；按「全部行命中」口径则两轮同为 ≈88.5%。

> 2026-10-30 **filter-msgfilter-block-scan**：717 → **756**（+39，新增
> `FilterEngineBlockScanTests`：跨块命中 / 同行与重叠区去重 / 长行跨块 / 头部不误报 /
> 空正文 / CI 与 SIMD-标量互等 / 非 ASCII 行回退 / 组合语义 / 分派三条件 / 进度与取消）。
> `dotnet test` 实测 Debug `756/756`、Release `756/756` 全过，无跳过。
> 覆盖率同批重采（Debug + `--collect:"XPlat Code Coverage"` + `coverlet.runsettings`）：
> 行 97.46% → **97.46%**（分母 3,503 → 3,864，新增块扫描层与 `MessageSession.TryAcquireRaw`），
> 分支 88.43% → **88.67%**，方法 95.49% → **95.77%**。
>
> 2026-10-25 **device-scoped-file-browser-path**（分支口径）：673 → 706（+33：
> 按设备记忆目录的存取与旧配置平滑 7 条、起始目录候选链与首个可用者选取 11 条、
> 面板静默尝试与「用户最后导航目录」跟踪 8 条、窗体记忆写回与降级不覆盖 7 条）。
> 覆盖率同批重采（`--collect:"XPlat Code Coverage"` + `coverlet.runsettings`）：
> 行 97.43% → **97.46%**，分支 88.36% → **88.43%**，方法 95.40% → **95.49%**
> （三者均以同一命令在 master 与本分支各采一次，避免跨口径对比）。
> 新增代码全部在统计口径内：`Services/StartDirResolver.cs` 12/12 行、
> `Services/AppSettings.cs` 80/81 行、`Models/DeviceLastDir.cs` 2/2 行。

> ✅ 空计数回归已查明并解决（2026-10-11），两个独立根因：
> 1. **PDB 没了**：10-10 的自包含发布改动（`1b17b79`）给主工程加了
>    `<DebugType>none</DebugType><DebugSymbols>false</DebugSymbols>`，且无条件生效——
>    Debug 构建也不再产 pdb，coverlet 直接拒绝插桩
>    （诊断日志：`Skipping module 'logcat.dll': not eligible for instrumentation. Module has no PDB`）。
>    **已修复（2026-10-11）**：csproj 里改为仅 Release 生效，Debug 保留默认 portable；
>    采集不再需要命令行覆盖属性。
> 2. **hits 文件写不进 AppData\Temp**：恢复 PDB 后插桩成功但命中仍为 0——
>    testhost 退出时 `Tracker...TryAcquireExclusiveLockOnFile` 抛
>    `UnauthorizedAccessException: ...\logcat_<guid>.lock`，testhost 崩溃、hits 未落盘。
>    把 `TMP`/`TEMP` 指到仓库内目录（如 `<仓库根>/.tmp-test/covtemp`）即正常。
>    成因疑为机器上安全软件盯防 AppData\Temp，未再深挖。
>
> 与 10-16 基线的差异（2026-10-18 重采）：fileproxy / root 检测 / i18n 等新代码使分母
> 2,971 → 3,557；本轮变异测试暴露 7 处覆盖缺口，补测试后用例 519 → 623（净 -22 条
> 被完全包含的冗余用例、+6 条缺口用例，外加 fileproxy 增量）。行覆盖率 98.85%→97.36%
> 的下滑全部来自新增代码的异常/拉起错误路径（见 §4 未覆盖清单），核心路径经变异
> 测试验证咬得住（103 个变异点 102 KILLED + 1 个确认等价变异）。
>
> 2026-10-24 增量：662 → 663（+1），新增 `强制界面语言已生效`——声明
> `LOGCAT_FORCE_UI_CULTURE` 时校验测试进程实际界面语言。区域强制机制见 §3.4：
> Windows 上 `LANG` 无效，此前「设环境变量即可」的结论已更正。
>
> 2026-10-25 **filter-msgfilter-zero-copy**（合入 master 口径）：706 → **717**（+11：零拷贝读取会话
> 5 条 + 过滤引擎零拷贝 6 条），`dotnet test -c Release` 实测 **717/717** 全过。
> 该 change 在独立 worktree 中实施时分支口径为 673 → 684，合入 master 后以全量为准。
> 覆盖率未随本次重采，表中覆盖率数字仍为 device-scoped-file-browser-path 口径。
>
> 2026-10-24 **minute-byte-column**（分支口径）：663 → 673（+10：分钟字段透传 / 分钟列 / 闰秒过滤 /
> 方括号 long 前缀 / 崩溃行序化与时间文本）→ **650**（−23：删除年份机制用例，
> 跨年回退 4、`TsToText` 2、`TsFromParts` 全部含 Theory、`NearestPos` 2、
> `HasYear`/`BaseYear` 2、混合年份锚点 1，Theory 展开后合计 23 条）。
>
> 2026-10-24 **合入 master 后**：minute-byte-column 与 file-transfer-progress（+23）均已合并，
> `dotnet test` 实测 **673/673** 全过——历史记录，现役基线表为上方 2026-10-25 口径。
> 分支期的 650 是单一 change 的分项，master 实际值以两者合并后的全量为准。
> **当时的覆盖率数字仍是 10-23 重采值；本 change 已随 filter-msgfilter-zero-copy 重采（见上）。**
>
> ⚠️ 若在智能体沙箱里看到 spool / 临时目录清理相关 7 条红，先读 §3.5（伪失败）。
>
> 2026-10-23 增量：655 → 662（+7 条），`fix-msgfilter-capacity-scan` 修复回归——
> 折叠函数 internal 直测 5 条（纯 ASCII 折叠 / 含非 ASCII 返回 false 且弃用缓冲 / 空切片 /
> 0x7F/0x80 边界 / 数组与切片重载结论一致）+ 行为等价回归 1 条（`MsgFilter_ResidualBytes_AsciiLineStillMatches`）
> + 「扫描总字节 == Σ 各行正文长度」计数器主钉 1 条（`MsgFilter_ScanBytes_EqualSumOfLineBytes`）。
> 新用例不涉及 `Loc.*` 输出，无需双语断言。
>
> 2026-10-23 **重采覆盖率**（Debug + coverlet collector，TMP 指向 `.tmp-test/covtemp`）：
> 行覆盖率 97.47% **持平**（3,504/3,595 → 3,507/3,598，分母 +3 行 = 切片重载与转发，全部被覆盖）、
> 分支 88.46% **持平**（1,411/1,595）、
> 方法 95.66% → **95.69%**（375/392 → 377/394，+2 个方法全部覆盖：切片重载与计数器属性）。
>
> 2026-10-22 增量：638 → 655（+17 条），三项内容——
> ① adb server 自愈提示本地化的双语断言（+3，另把 2 条既有断言改成双语）；
> ②「清空日志」按钮状态机与设备下拉框清理的覆盖（+12）；
> ③ CI 语言回归防线扫描器（+2）。
> **双环境验证**：zh-CN 与 en-US（CI 实际环境）各跑 655/0/0，en-US 连跑 3 次无偶发。
>
> 2026-10-22 **重采覆盖率**（Debug + coverlet collector，TMP 指向 `.tmp-test/covtemp`）：
> 行覆盖率 97.60% → **97.47%**（3,499/3,585 → 3,504/3,595）、分支 88.46% **持平**、
> 方法 95.65% → **95.66%**（374/391 → 375/392，净 +1 个方法且被覆盖）。
> **下滑归因（实测核实，勿凭印象改）**：分母 3,585 → 3,595（+10 行）来自**排除项之外**的
> 既有代码在上一轮重采之后又长过；本轮改动的三个生产文件 `AdbManager.cs` / `frmMain.cs` /
> `LocTable.RuntimeMsg.cs` 中，前两个在 coverlet 排除项内（实测零未覆盖行），
> 只有 `LocTable.RuntimeMsg.cs` 的 +5 行译文进分母且**全部被覆盖**。
> 换言之本次改动**未拉低覆盖率**，0.13 个百分点是分母自然增长所致。
>
> 2026-10-18 二次重采（`fix-spool-multisession` 落地后）：用例 623 → 628（+5 条暂存目录活性锁
> 用例，全部是 `[Fact]`）；行覆盖率 97.36% → 97.60%（分母 +28 行 = 活性锁原语，其中 3 行未覆盖：
> 两个公开无参重载 + 活性探测的外层防御 `catch`，仅由生产路径调用）；分支 88.44% → 88.46%（1,411 / 1,595）；
> 方法 95.32% → 95.65%（+7 个方法全部覆盖）。未覆盖行清单已按当前 HEAD 行号刷新（见 §4）。
>
> ⚠️ 采集命令见 §2.2：**该命令此前漏了 `Services/Loc.cs` 排除项**，照抄会得到一个不可比的
> 分母（3,861 行 / 92.25%）——已补齐（本次即按补齐后的命令采集）。

> 本轮口径变化：新增的 `Services/Loc.cs`（本地化运行时）**被排除**，理由同 `DpiFix`——
> 它一半的代码是控件树遍历、字体替换与文本像素测量，没有真实窗体与消息泵无从验证。
> 与它同目录的 `LocTable.*`（纯数据译文表）**不排除**，是 i18n 的核心验证面。
>
> `frmMain` 同样在排除范围内，但其中的**纯函数**（`IsNetworkPath` / `EllipsizeMiddle` /
> `HumanSize` / `CanStartCapture` / `CanClearLog` / `ClearDeviceCombo`）已改为
> `internal static` 并由 `frmMainHelperTests` / `AdbClearLogButtonTests` 直接覆盖——
> 判据是「能否在无窗体条件下被有意义地验证」，能验证就不该只靠排除项蒙混。
>
> 覆盖率是「代码被执行过」的证明，**不等于**「断言咬得住」。
> 本项目做过两轮变异测试审计，累计发现 13 处「覆盖率统计覆盖、却一个用例都抓不到」的代码，详见 [`UT-AUDIT.md`](UT-AUDIT.md)。

### 0.1 「通过」的口径

- **「全过」= 受影响类全过 + 全量无新增失败**，不是「跑了没红」。
- 用 tstrun 报告结果必须带口径声明：**tstrun 口径 N 条**（`[Fact]` 全部 + `[Theory]` 按 `[InlineData]` 展开），
  并声明已知跳过类别——`MemberData` / `ClassData` 驱动的 Theory 会被 runner **静默跳过**（§3.2 坑 3），
  汇总行里看不到它们。
- 交叉验证：tstrun 口径条数应与上表基线（**930**）一致；不一致先怀疑 runner 漏扫，
  **不要改数字迁就 runner**。
- 两条路径都跑不了时（如沙箱故障），如实写「**未验证**」——禁止声称「通过」。

---

## 1. 两条路径，先选对再往下看

|          | 路径 A：`dotnet test`                    | 路径 B：tstrun 反射 runner              |
| -------- | --------------------------------------- | --------------------------------------- |
| 跑测试   | `dotnet test`（**首选**）               | `dotnet .tmp-test/tstrun/bin/Debug/net10.0-windows/tstrun.dll` |
| 出覆盖率 | `dotnet test --collect`（§2.1）         | `coverlet.console` 驱动 tstrun（§2.2）  |
| 适合谁   | 人终端 + **智能体沙箱（2026-10-22 起可用）** | 覆盖率采集的沙箱兜底 / 定制过滤         |

### 1.1 两条路径的关系（2026-10-22 更新）

**历史**：`dotnet test` 会拉起 `testhost.exe`（apphost），它在当时的沙箱里加载 `hostfxr.dll`
时报 **`0x80070005`**（拒绝访问）。沙箱开关、`TEMP` 指向、进程位数、目录 ACL、是否管理员
—— 全部试过并排除，于是改用反射 runner（§3）绕开 testhost。

**现状（2026-10-30 实测）**：本机 `dotnet test` **已可直接运行**，minute-byte-column、
file-transfer-progress、device-scoped-file-browser-path、filter-msgfilter-zero-copy 与
filter-msgfilter-block-scan 相继合入后 **756 条全过（756/756）**（2026-11-01 remove-join-merge 后为 **744/744**）；
此前 663 条中 656 条通过、7 条为沙箱伪失败（§3.5），2026-10-23 首测时 662/662 全过：

```bash
dotnet test tests/logcat.Tests/logcat.Tests.csproj -c Release --no-build -v minimal
```

且**多语言用例在 `dotnet test` 下会被真正执行**——这与 tstrun 有个关键差异：
tstrun 反射调用不 `await` 返回 `Task` 的方法，仓库既有 3 个 `async Task` 用例
（`FilterEngineTests` 2 个 + `LogDocumentTests` 1 个）在 tstrun 下**从未真正跑过**（假绿），
而 `dotnet test` 会 `await` 它们。**故现在优先用路径 A。**

tstrun 仍保留的价值：

1. **覆盖率采集**：`dotnet test --collect` 走同一个 testhost，若某台机器上仍起不来，
   改用 §2.2 的 coverlet console 驱动 tstrun；
2. **类名过滤**：`tstrun <类名子串>` 快速只跑一类（`dotnet test` 需 `--filter`）；
3. **控制台输出**更干净，排查单条用例时好用。

> ⚠️ tstrun 口径与 `dotnet test` 口径**可能不一致**：tstrun 不支持 `MemberData`/`ClassData`
> 驱动的 Theory（会静默跳过），也不 `await` async 用例。**报告结果时务必声明用的是哪条路径**。

---

## 2. 出覆盖率

### 2.1 路径 A：终端 collector 模式

> 2026-10-11 起 `TMP`/`TEMP` 必须指到仓库内目录（见 §0 根因 2），否则 hits 文件写不进
> AppData\Temp，产出空报告。PDB 问题已在 csproj 修复，无需再传 `-p:DebugType`。

```powershell
$env:TMP = $env:TEMP = "<仓库根>\.tmp-test\covtemp"   # 目录需存在，先 mkdir
dotnet test tests/logcat.Tests/logcat.Tests.csproj `
  --collect:"XPlat Code Coverage" `
  --settings tests/logcat.Tests/coverlet.runsettings
python tests/coverage-report.py
```

产物在 `tests/logcat.Tests/TestResults/<guid>/coverage.cobertura.xml`，
`coverage-report.py` 会自动取**最新**那个 xml，输出 `tests/coverage-report.html`。

> 注意区分：这里的 `TMP`/`TEMP` 只影响 **coverlet 写 hits 文件**（testhost 进程级）；
> 测试自身的临时文件早已迁到 `tests/logcat.Tests/tmp/`（`TempRoot`），与环境变量无关。

### 2.2 路径 B：coverlet console 驱动 tstrun（绕开 testhost）

用 `coverlet.console` 全局工具，把 tstrun 当 runner 注入 Profiler。

```bash
dotnet tool install -g coverlet.console        # 需 ≥ 10.1.0，见 §5.3
```

```bash
cd .tmp-test/tstrun/bin/Debug/net10.0-windows
coverlet logcat.Tests.dll \
  --target tstrun.exe --targetargs "" \
  --include "[logcat]*" \
  --exclude "[logcat]logcat.ApplicationConfiguration" \
  --exclude "[logcat]logcat.Forms.*" \
  --exclude "[logcat]logcat.Controls.*" \
  --exclude "[logcat]logcat.frmMain" \
  --exclude "[logcat]logcat.frmMain.*" \
  --exclude "[logcat]logcat.Program" \
  --exclude "[logcat]logcat.Services.AdbManager" \
  --exclude "[logcat]logcat.Services.AdbManager.*" \
  --exclude "[logcat]logcat.Services.LogcatStream" \
  --exclude "[logcat]logcat.Services.LogcatStream.*" \
  --exclude "[logcat]logcat.Services.ClipboardHelper" \
  --exclude "[logcat]logcat.Services.StartupLog" \
  --exclude "[logcat]logcat.Services.DpiFix" \
  --exclude "[logcat]logcat.Services.DpiDiag" \
  --exclude "[logcat]logcat.Services.Loc" \
  --exclude-byfile "**/Forms/*.cs" \
  --exclude-byfile "**/Controls/*.cs" \
  --exclude-byfile "**/frmMain.cs" \
  --exclude-byfile "**/frmMain.Designer.cs" \
  --exclude-byfile "**/Program.cs" \
  --exclude-byfile "**/Services/DpiFix.cs" \
  --exclude-byfile "**/Services/DpiDiag.cs" \
  --exclude-byfile "**/Services/Loc.cs" \
  --format cobertura \
  --output <仓库>/tests/logcat.Tests/TestResults/coverlet-tstrun/coverage.cobertura.xml
```

然后同样跑 `python tests/coverage-report.py` 出 HTML（它按 mtime 取最新 xml，不关心是哪个 collector 产的）。

> **⚠️ 头号坑：`--exclude` 不接受逗号分隔。**
> 上面写成了 **15 个 `--exclude` + 8 个 `--exclude-byfile`**，这不是啰嗦，是**必须**这么写。
> 把 `coverlet.runsettings` 里 `<Exclude>` 的逗号串原样塞进单个 `--exclude`，coverlet console
> 会把它当成**一个**无效表达式，然后**全部静默失效** —— 不报错、不警告，只是 UI / 集成层全被算进
> valid，行覆盖率假降到 **23.85%**。详见 §5.1。

---

## 3. 智能体沙箱怎么跑测试：tstrun 反射 runner

`.tmp-test/tstrun` 是仓库内的 runner 工程（`.tmp-test/` 已被 `.gitignore` 忽略；`%TEMP%` 会被清、且被沙箱/安全软件盯防，故不放那里）。
它是控制台工程，通过 `ProjectReference` 引用 `logcat.Tests.csproj`，
反射扫出所有 `[Fact]` / `[Theory]` 方法直接调用，绕开 testhost。

### 3.1 重建方法

`tstrun.csproj`：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <Nullable>disable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <UseWindowsForms>true</UseWindowsForms>
    <AssemblyName>tstrun</AssemblyName>
    <NoWarn>$(NoWarn);CS8600;CS8602;CS8604;CS8625;CS0618;xUnit1004</NoWarn>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Runner.cs" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="<仓库绝对路径>/tests/logcat.Tests/logcat.Tests.csproj" />
  </ItemGroup>
</Project>
```

`Runner.cs`（顶栏语句，**不要**写 `static int Main`）：

```csharp
using System.Reflection;
using System.Text;

// 用反射直接跑 xUnit 测试方法，绕开 testhost 加载 hostfxr.dll 失败（0x80070005）的问题。
// 同时处理 [Fact]（无参）与 [Theory] + [InlineData]（按数据行展开）。
// 注意：早期版本只匹配 FactAttribute，导致 20 个 Theory 全部被跳过、用例数对不上，
//       排查时务必用「用例总数」交叉验证 runner 本身没漏。
// 用法：tstrun [类名过滤子串，可逗号分隔多个，任一命中即入选]   不带参数则跑全部测试类。
// 环境变量 TSTRUN_FAIL_FAST=1：首个失败用例后立即停止（变异测试 KILLED 快速判定用）；
//       未设置时行为与旧版完全一致。

var asm = typeof(logcat.Tests.FilterEngineTests).Assembly;
var filter = args.Length > 0 ? args[0] : null;
var filters = filter?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
bool failFast = Environment.GetEnvironmentVariable("TSTRUN_FAIL_FAST") == "1";

int pass = 0, fail = 0, skipped = 0;
var failures = new List<string>();
bool aborted = false;

foreach (var type in asm.GetTypes().Where(t => t.IsClass && !t.IsAbstract).OrderBy(t => t.Name))
{
    if (aborted) break;
    if (filters != null && !filters.Any(f => type.Name.Contains(f, StringComparison.OrdinalIgnoreCase))) continue;

    var tests = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
        .Where(m => m.GetCustomAttributes().Any(a =>
               a.GetType().Name is "FactAttribute" or "TheoryAttribute"))
        .OrderBy(m => m.Name).ToList();
    if (tests.Count == 0) continue;

    foreach (var m in tests)
    {
        if (aborted) break;
        bool isTheory = m.GetCustomAttributes().Any(a => a.GetType().Name == "TheoryAttribute");

        // InlineData 展开
        var datas = new List<object[]>();
        foreach (var a in m.GetCustomAttributes())
        {
            if (a.GetType().Name != "InlineDataAttribute") continue;
            if (a.GetType().GetMethod("GetData")?.Invoke(a, new object[] { m }) is IEnumerable<object[]> rows)
                datas.AddRange(rows);
        }
        if (datas.Count == 0)
        {
            if (isTheory) { skipped++; continue; }   // MemberData/ClassData 等未支持的情形
            datas.Add(Array.Empty<object>());
        }

        foreach (var data in datas)
        {
            if (aborted) break;
            var argText = string.Join(", ", (object[])data);          // 坑②：先提到变量
            string label = $"{type.Name}.{m.Name}({argText})";
            object inst = null;
            try
            {
                inst = Activator.CreateInstance(type);
                m.Invoke(inst, (object[])data);
                pass++;
            }
            catch (Exception ex)
            {
                var real = ex is TargetInvocationException tie ? tie.InnerException : ex;
                fail++;
                var msg = real is Xunit.Sdk.XunitException xe
                    ? xe.Message
                    : real.GetType().Name + ": " + real.Message;
                failures.Add(label + "\n    " + msg.Replace("\r\n", "\n    "));
                if (failFast) aborted = true;
            }
            finally
            {
                (inst as IDisposable)?.Dispose();
            }
        }
    }
}

Console.OutputEncoding = Encoding.UTF8;
Console.WriteLine($"passed: {pass}   failed: {fail}   skipped(theory w/o InlineData): {skipped}");
if (fail > 0)
{
    Console.WriteLine("\n================ FAILURES ================");
    foreach (var f in failures) Console.WriteLine("  " + f);
    Environment.Exit(1);
}
```

跑法：

```bash
cd .tmp-test/tstrun
dotnet run                 # 全量
dotnet run FilterEngine    # 只跑类名含 FilterEngine 的
dotnet run "LogDocument,FilterEngine"   # 逗号分隔多个子串，任一命中即入选
TSTRUN_FAIL_FAST=1 dotnet run           # 首败即停（变异测试脚本用；日常勿开，会看不到失败总数）
```

### 3.2 三个必须知道的坑

1. **顶栏语句文件里不能写 `static int Main`** —— 报 CS7022，Main 被忽略，程序**静默什么都不跑**，
   表现为「跑完没输出、看起来像全绿」。**假绿**比报错危险得多。
2. **插值表达式里内嵌 `"null"` 会提前闭合字符串**：`$"...{string.Join(", ", data)}..."` 在某些参数下
   会被解析成 `string.Join(", ", data) + "..."` 之类，`string.Join` 的结果要**先提到变量**再插值。
3. **只匹配 `FactAttribute` 会漏掉全部 Theory** —— 所以要么同时匹配 `TheoryAttribute` 并按
   `[InlineData]` 展开（上面的代码已做），要么**必须**拿「用例总数」与已知基线（当前 **859**）交叉验证
   runner 本身没漏。这个交叉验证是每次改 runner 后的必做动作。

### 3.3 本地化相关的两个特殊坑（2026-10-07）

**① 源码扫描类测试必须先断言「扫到了东西」**

`LocTableTests` 要扫源码找漏翻的中文键。扫描器的成员访问解析一旦写错（`Loc.T` 后面是 `.` 不是 `(`），会返回 **0 条**，而"没有漏翻"照样成立——**假绿比报错危险**。所以必须配一条硬断言：

```csharp
int scanned = 0;
foreach (var _ in EnumerateLocCallKeys(repoRoot)) scanned++;
Assert.True(scanned > 300, $"只找到 {scanned} 个调用点，解析逻辑大概率坏了");
```

改扫描逻辑后，**务必跑一份独立 Python 脚本交叉验证条数**，别信"全绿"。

仓库路径用 csproj 的 `AssemblyMetadata("RepoRoot")` **编译期注入**，不要靠 `AppContext.BaseDirectory` 往上找 `logcat-viewer/logcat.csproj`——tstrun 跑在 `.tmp-test/` 下，bin 输出目录与仓库根的相对层级会随 runner 重建变化，靠往上找不稳。

**② `LocTableTests` 只扫 `Loc.*` 调用点，不扫所有字面量**

诊断日志（`StartupLog` / `DpiDiag` / `_logger`）与 `ArgumentException` 消息按约定**保持中文不翻译**。全量扫字面量会把它们误判成漏翻，测试与设计直接冲突。

### 3.4 CI 语言环境：本地全绿、推送就红 ⚠️

**这是本项目最坑的一类 CI 失败，已经翻车 4 次**（2026-10-09 ×2、10-10、10-18）。

#### 机制

界面语言由 `logcat-uicore/Services/Loc.cs` 的**静态构造期**按 `CultureInfo.CurrentUICulture` 探测；
仓库根没有 `settings.json` 时完全由**系统区域**决定：

| 环境       | CurrentUICulture | 界面语言 |
| ---------- | ---------------- | -------- |
| 本地开发机 | zh-CN            | 中文     |
| GitHub runner | en-US         | 英文     |

于是：**被测输出走 `Loc.T`/`Loc.F` 的用例，若把期望值硬编码成中文，本地全绿、CI 必红。**
本地反复跑也复现不出（因为本机就是中文），只有推送后才炸。

历史记录：

- 10-09 ×2、10-10：412 条里挂 9 条（7 条是语言），典型是 `CommandStore` 内置分类
- 10-18：623 条里挂 1 条，fileproxy 越界消息（异常消息走 `Loc.F`，断言找中文「越界」，
  实际消息是英文 "out-of-range"）

#### 三道防线（2026-10-22 起）

**① 写用例时锁语言**（治本）

用 `LangScope.InZh` / `LangScope.InEn` **双语各「生成 + 断言」一遍**：

```csharp
LangScope.InZh(() => Assert.Contains("越界", ex.Message));
LangScope.InEn(() => Assert.Contains("out-of-range", ex.Message));
```

三条硬要求：

1. **必须双语**——只测一种语言的话，被测代码退回硬编码中文仍然全绿，抓不住回归；
2. **生成必须在语言作用域内**——消息是抛出那一刻按当时语言算出来的，事后切语言拿到的是旧语言的串；
3. **用到语言 helper 的测试类必须打 `[Collection(LangCollection.Name)]`**——
   `Loc._lang` 是进程级静态，xUnit 默认按类并行，不串行就会互相抢语言。

**② 扫描器测试**（预防，已入库）

`tests/logcat.Tests/CiLocaleAssertionTests.cs` 扫测试源码，找出
「硬编码中文断言 + 该字面量**恰好是本地化资源键** + 所在方法未锁语言」的高危组合并报错。
已实测：注入一个 CI 会挂的写法后，该测试立刻变红；同一个变异在英文界面下也确实失败
（`Expected "（无过滤）"` vs `Actual "(no filter)"`）——**防线与 CI 真实故障同源**。
（区域切换方式已于 2026-10-24 更正，见 ③。）

> 判据里的「恰好是资源键」很关键：普通数据字面量（如 "别名"、"正文"）与界面语言无关，
> 不该被拦。豁免清单在 `KnownLocaleSensitiveAssertions`，每条都要写理由。

**③ 本地用 en-US 跑一遍**（兜底）

```bash
bash scripts/run-tests-en-us.sh
```

> ⚠️ 本机若 `bash` 解析到未安装的 WSL（报「适用于 Linux 的 Windows 子系统…」），
> 可在 PowerShell 里直接等价执行——脚本的核心就是下面第一行：
>
> ```powershell
> $env:LOGCAT_FORCE_UI_CULTURE='en-US'; dotnet test tests/logcat.Tests/logcat.Tests.csproj -c Release --no-build -v minimal
> ```

脚本设 `LOGCAT_FORCE_UI_CULTURE=en-US`，由测试程序集 `TestCultureBootstrap`
（`[ModuleInitializer]`）在**测试进程内**把 `CurrentCulture` / `CurrentUICulture`
钉成 en-US，再跑 `dotnet test`。

> ⚠️ **不要靠 `LANG` / `LC_ALL` / `DOTNET_CLI_UI_LANGUAGE`**（2026-10-24 实测更正）：
> Windows 上这三个变量**都不改变** `CultureInfo.CurrentUICulture`——不设是 zh-CN，
> 设了仍是 zh-CN；它们只在 Unix 生效。此前「设了环境变量 → en-US」的结论是错的，
> 会让 Windows 上的英文复现实际跑中文却显示全绿。
>
> 硬断言：`CiLocaleAssertionTests.强制界面语言已生效` 校验测试进程的实际区域；
> 初始化器失效时立即红，不会静默退回中文。
>
> CI 的 Test 步骤同时声明 `LOGCAT_FORCE_UI_CULTURE`（真正生效）与 `LANG` 等
> （仅供 Unix runner），把「隐式依赖 runner 区域」变成「可验证的显式契约」。

### 3.5 智能体沙箱：`Directory.Delete` 静默失效（2026-10-24 实测）

在部分 IDE 托管的执行沙箱里，.NET 子进程的目录删除会**返回成功但目录仍在**：

- `Directory.Delete(dir, recursive: true)` 不抛异常，随后 `Directory.Exists(dir)` 仍为 true，
  进程退出后目录依然存在；
- 同一路径用 PowerShell `Remove-Item` 能删掉；往 `%TEMP%` 创建目录则直接抛
  `UnauthorizedAccessException`（沙箱限制）；
- 后果：spool / 临时目录清理相关 **7 条**「删完断言目录不存在」的用例会伪失败
  （`SpoolCleanupTests` / `SpoolLivenessTests` / `FileProxyLoopbackTests` /
  `LogDocumentProxiedTests` 等）。

**不是仓库缺陷**：普通终端与 CI 不受影响。看到这批红先确认是否在沙箱里跑，
必要时换本机普通终端复跑；不要据沙箱结果改代码。

> 附：同一沙箱也会拦 **shell 的 `rm -rf`**（`find -depth -type d -empty -delete` 删工作区目录同样被拦，
> 空目录除外），一步删除会中途截断、残留目录。清理 `.tmp-test-temp` 这类大目录的两步配方：
> 先 `find . -mindepth 1 -type f -delete` 删光文件，再 `find . -mindepth 1 -depth -type d -empty -delete`
> 删空目录（2026-12-09 实测 424MB 全清）。

### 3.6 智能体沙箱：Next.Tests 跑完 `dotnet test` 不退出（trx 已写出）（2026-12-09 实测）

**症状**：沙箱内全量并行跑 Next.Tests，测试本体 1 分钟内完成、trx 完整写出（823/823），
但 `dotnet test` 进程挂死不退出（实测 >22 分钟），表现像「卡死」。

**根因**：`FileProxyIntegrationTests` 4 条用 `Process.Start` 派生 `logcore-test-proxy.exe`；
测试代码 `using var proxy` 只 Dispose 句柄**不杀子进程**，而代理进程
（`crates/cabi/src/bin/test_proxy.rs` → `spawn_listener` 管道服务循环）**设计上永不自行退出**，
依赖 vstest testhost 会话收尾统一清理测试期间派生的子进程（Windows 上走 Job Object 强杀）。
沙箱拦这个进程树清理 → testhost 退出路径挂死 → `dotnet test` 不退出。

**对照证据**（`--filter` 单类复跑）：

| 实验 | 结果 |
| --- | --- |
| `Next.Tests.FileProxyIntegrationTests`（派生子进程） | trx 5/5 写出，runner 120s 不退出，需强杀 |
| `Next.Tests.LogcoreIntegrationTests`（FFI 调引擎、无子进程派生） | 783ms 干净退出 |
| 挂死现场 | 派生的 4 个代理进程存活、CPU=0；外部强杀后零残留（Job 随进程死亡一并清理） |

**沙箱内 SOP**：

1. **判「卡死」先查结果**：看 results-directory 的 trx 是否完整写出（`<Counters>` 的 total
   与预期用例数一致、executed=total），写出即结果有效，不用重跑；
2. 强杀 `dotnet` / `testhost` 进程树；
3. 清理孤儿 `logcore-test-proxy`（`Get-Process logcore-test-proxy` 确认后 `Stop-Process`）。

**不是仓库缺陷**：普通终端与 CI 无沙箱，收尾清理正常执行，不受影响。
不要据沙箱现象给测试代码加杀进程逻辑——子进程生命周期交给 testhost 收尾是既有设计。

---

## 4. 统计口径（为什么不是 100%）

覆盖率**只统计可单测的业务逻辑层**，规则集中定义在 `tests/logcat.Tests/coverlet.runsettings`，
排除两类代码：

| 排除类别              | 成员                                                                                                         | 理由                                                                                                                                                                                           |
| --------------------- | ------------------------------------------------------------------------------------------------------------ | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **UI 层**             | `Forms.*` / `Controls.*` / `frmMain` / `Program` / `DpiFix` / `DpiDiag` / `Loc` / `ApplicationConfiguration` | WinForms 依赖消息泵与 STA 线程，构造/布局/事件绑定单测成本极高、收益极低；DPI 兜底要真实窗口与缩放链路才有意义；`Loc` 的控件树遍历、字体替换与像素测量同理。行业惯例交给 UI 自动化或人工验收。 |
| **系统 / 设备集成层** | `AdbManager`（只测了两个纯函数）/ `LogcatStream` / `ClipboardHelper` / `StartupLog`                          | 分别需要真实 adb+设备、设备流、Windows 剪贴板（共享资源+UI 线程）、固定写用户目录（会污染真实数据）。                                                                                          |

> `LocTable.*`（纯数据译文表）**刻意留在口径内** —— 它没有控件依赖，且是 i18n 的核心验证面。
> 判断标准是「**这条代码能不能在无窗体条件下被有意义地验证**」，不是「这个文件新不新」。

所以报告里的 ~100% 指的是「**该测的都测到了**」，不是「整个程序集都测到了」。
看覆盖率变化要**按类对比**，别只看总数字 —— 总数字持平完全可能掩盖了某个类的塌方。

> 2026-10-18 二次重采后的 86 行未覆盖清单（行号按当前 HEAD，按行号去重）：
> `AppSettings.cs:104`；`CommandStore.cs:80,306,311-315`；`CrashExtractor.cs:127,130,214,223`
> （Java 异常类型「第一个非空行不是已知命名空间」与包名校验的死支路）；
> `FavoritesStore.cs:91`；`FileProxyClient.cs:106,115,147,162,199-202,206,216,324,327-330`
> （连接/握手/收尾的异常与超时路径）；`FileProxyException.cs:55`；
> `FileProxyService.cs:151,204,207-210,212-215,217,260,304,352,363-367,374-380,393,400,450,461`
> （自动拉起编排的异常留痕、进程句柄观测与杀进程树的防御分支；`304`/`400` = 仅生产路径
> 调用的公开无参重载，`393` = `DefaultRoot` 初始化，`450` = 活性探测的外层防御 `catch`，
> `461` = `SpoolFileNameFor` 的非法路径分支）；
> `FilterEngine.cs:208`；`LogDocument.cs:160-165,630,647,738-740,882-884,1051`；
> `LogParser.cs:155,163-165`；`SingleInstance.cs:45`。
> fileproxy 未覆盖集中在「需要真实子进程/网络态失败」的拉起与连接错误路径，
> 构造代价与风险不匹配，与既往口径一致不硬凑；其余多为 10-07 旧基线就有的死支路。

---

## 5. 踩坑清单

### 5.1 coverlet console 的 `--exclude` 不接受逗号分隔 ⚠️

**症状**：把 runsettings 的逗号串塞进单个 `--exclude`，覆盖率从 ~98% 掉到 **23.85%**，且**无任何报错**。

**根因**：coverlet **collector** 的 `<Exclude>` 配置支持逗号分隔；
但 **console 命令行**的 `--exclude` / `--exclude-byfile` 每个参数只吃**一个**表达式。
逗号串被当成单个表达式、匹配不到任何东西，于是**一条都没排除** —— 静默失效。

**正解**：拆成 14 个 `--exclude` + 7 个 `--exclude-byfile`（见 §2.2）。

**自查**：出报告后先确认分母。`lines-valid` 应该是 ~1700 量级；
若是几千，说明排除规则没生效（UI 层的 ~9400 行灌进来了）。

### 5.2 cobertura XML 里同一行号会输出两次（行数与分支数都会翻倍）

同一行号的 `<line>` 条目在 coverlet 的 cobertura 输出里**重复出现两次**。后果有两条：

- 按类直接累加**行数**会翻倍；
- 累加每个 `<line>` 的 `condition-coverage` 里的分支数，**分支数同样翻倍**
  （实测：直接累加得 1,984 / 2,244，按行号去重后是真实的 **992 / 1,122**）。

行数翻倍曾把 `1,716/1,741` 显示成 `3,432/3,482`，**百分比恰好不变**，极具迷惑性
（`README` 的「Current status」行一度长期挂着这个错数，2026-10-04 才修正）。

`coverage-report.py` 已按行号去重（2026-10-03），**直接用它的输出**。
自己解析 xml 时务必按行号去重（`line_hits[num] = max(...)`），分支同理。

### 5.3 coverlet 必须 ≥ 10.1.0

6.0.4 在 .NET 10 上覆盖率**全 0**。当前 `logcat.Tests.csproj` 引用 `coverlet.collector` 10.1.0。
若换回旧版，会看到「测试全过但覆盖率 0%」的现象。

### 5.4 跑 `scripts/mutation-test.py` 前先确认工作区干净 ⚠️

该脚本按「内存保存变异前内容 → 跑完原地写回」恢复被变异的文件（2026-10-24 起不再用
`git checkout`——那条路会打回 HEAD、抹掉未提交改动，曾实测两次丢失）。但仍要求
工作区干净：并发编辑会污染编译与判定结果。
细节与完整审计见 [`UT-AUDIT.md`](UT-AUDIT.md)。

---

## 6. Rust core（`logcore`）

Rust core 的测试分两层，**口径与上表的 C# 数字互不相加**：

| 层 | 入口 | 说明 |
| --- | --- | --- |
| UT | `cargo test --workspace -- --test-threads=1` | crate 内 `#[cfg(test)]` 模块：路由九格、嗅探边界、sidecar 键与命中/降级、缓存维护、描述符、事件不变量、推入/排空/关闭、状态矩阵、FFI 导出 |
| IT | `dotnet test` 中的 `SourceAcquire*IT` | xUnit 经 C ABI 打真实 core：本地直读、sidecar、FakeProxy / `logcore-test-proxy.exe` spool、失败路径、取消、多源、启动维护、吞吐 |

**必须串行**：代理实例注册表与 `shutdown` 是进程全局状态，默认并行跑会出现互踩的伪失败
（实测默认并行 9 条代理/装载用例失败，`--test-threads=1` 后全过）。报告 Rust 结果时写明
「串行口径 N 条」。本机实测：Rust UT **core 1053 + cabi 70**（串行，2026-12-09；另 2 条 `#[ignore]`
不计入，`--ignored` 单跑）；C# 侧绑定 UT + 经 FFI 的 IT 合计 **72/72**（2026-12-09
随主仓 en-US 全量复跑通过）。

> 2026-12-05 **filter-scan-perf**：Rust UT 801 → **807**（+6，全在 core 的 `filter::tests`：
> 自动机 `And` 重叠命中 `filter_msg_and_overlapping_needles`、重复/折叠等价词计数
> `filter_msg_and_duplicate_needles`、强制回退等价 `filter_msg_automaton_fallback_matches`、
> 并行与串行结果一致 `filter_parallel_matches_serial`、并行错误确定性
> `filter_parallel_error_is_deterministic`、采集快照并行一致 `live_filter_parallel_matches_serial`）。
> 性能对拍（release）：37 MB core 中位 **39.6 ms**（目标 < 61）、1.1 GB core 中位 **830.6 ms**（目标 < 1375）；
> 装载行数与命中数与 C# 对拍一致。行为契约不变（`skip_specs`）；C# / Next / MCP 零改动。串行实测 **807/807**。

> 2026-12-05 **取消不落盘完整侧车（R16）**：Rust UT 799 → **801**（+2，core：
> `cancel_at_load_completion_skips_sidecar_flush`——装载成功与发布 `Loaded` 之间取消，不得落盘侧车；
> `sidecar_discard_removes_saved_entry`——取消兜底删除已落盘条目）。
> 行为修复：装载收尾先查「取消已请求」再发布 `Loaded`；后台落盘线程启动前与落盘后再查一次，命中即跳过或删除。
> 新增内部位 `cancel_requested` 只由 `cancel()` 置位，`close` / `drop` 的正常收尾仍照常落盘（既有 3 条侧车用例守护）。
> 串行实测 **801/801**；C# / Next / MCP 零改动。

> 2026-12-05 **logcore-crash-attribution**：Rust UT 789 → **799**（+10，全在 core：快筛大小写
> `crash_screen_case_insensitive_signal`、头行触发 `crash_extractor_head_only_trigger`、窗口标记不改类
> `crash_extractor_window_marker_does_not_reclassify`、Tombstone 头要求 `crash_extractor_tombstone_requires_head`、
> Tombstone 单条 `tombstone_block_yields_single_crash`、第 3 行前瞻抑制
> `tombstone_signal_at_last_lookahead_suppressed`、窗口外 Native `signal_beyond_tombstone_window_stays_native`、
> 侧车旧版本拒绝 `old_format_version_entry_rejected`、采集 Tombstone 单条 `capture_tombstone_block_single_summary`、
> 解析层 Tombstone 单条 `crash_attribution_tombstone_single_entry`；另扩展 `crash_extractor_native` 大小写断言
> 不增用例，`crash_sample` 期望由 5 条改 4 条、生成样本 Tombstone 预期 2→1、golden dump 除版本字段外
> 逐字节一致）。串行实测 **799/799**；C# 侧零改动 **932/932**（en-US）；Next.Tests **410/410**；
> MCP **184/184**（引擎 e2e 启用，指向本 worktree 的 debug dll）。

> 2026-12-04 **dlt-typeinfo-encoding-fix**：Rust UT 770 → **773**（+3，全在 core：真实样本首条 144 字节
> 内嵌回归 `decode_real_sample_strg_record`、STRG 尾部 NUL 剥除 `decode_strg_trailing_nul_stripped`、
> 合成器官方 TypeInfo 布局断言 `gen_official_typeinfo_layout`；另 2 条既有断言随编码重算——gen 布局自测
> 与未识别降级夹具改官方 VARI `0x0800`。行为修复本身不改用例数：verbose 分派改官方 AUTOSAR 位标志、
> 定长宽度取 `TYPE` 低四位、辅助位降级、合成器六类参数同步切官方编码）。串行实测 **773/773**；
> C# 侧零改动 **932/932**（en-US，未复跑，沿用 2026-12-03）；Next.Tests 与 MCP 零改动。

> 2026-12-03 **dlt-log-format**：Rust UT 730 → **770**（+40：core +39——格式判定三态与 `Route::LocalDecode`
> 线格式、`columns_for` 双列集与 `warnings[]`、DLT 骨架五轴、解码器 23 条（层序/跨块/resync/伪魔数/
> 六类参数/级别映射/规范文本/流式内存）、导出文本双形态解析 3、获取链接入 11 条（plan 路由/首条失败/
> 中间损坏警告/空文件/缓存豁免/导出文本直读/进度事件/取消/维护共存/代理暂存）、错误码表 21；
> cabi +1——`DLT_DECODE_FAILED` 经 FFI 错误事件透传）。串行实测 **770/770**；C# 侧不变 **932/932**（en-US）；
> Next.Tests 不变 **316/316**；MCP 零改动 **167/167**（引擎 e2e 启用）。

> 2026-12-02 **rust-core-live-filter**：Rust UT 688 → **730**（+42，全在 core：采集态查询开启与回填、
> 增量追加与 `filter_appended` 事件、分页/定位/生命周期/提升后读取、慢消化并发取页；cabi 不变 45）。
> 串行实测 **730/730**。C# 侧不变 **932/932**（en-US）；Next.Tests 与 MCP 零改动（实测 316/316、167/167）。

> 2026-12-02 **logcore-capture-promote**：Rust UT 680 → **688**（+8：core +7——状态矩阵 `Promote` 行与逐格
> 断言 1；采集提升 6——转文件源读面（行数/取页/查询/标记/描述符不变）、崩溃摘要保留、运行中/重复/关闭后/
> 文件源拒绝、写失败返回 `FAILED`、`close` 删临时文件、关闭竞态返回已关闭；cabi +1——经 FFI 提升用例）。
> 串行实测 **688/688**。C# 侧 931 → **932**（+1 `SourceAcquirePromoteIT`）；Next.Tests 不变；MCP 零改动。

> 2026-12-01 **rust-core-capture-read**：Rust UT 659 → **680**（+21，全在 core：快照一致性 2——段与字典
> 随同一快照发布、字典无新增时复用同一快照；状态门禁 1——采集三态（Running/Stopping/Stopped）放行行数/
> 取页；消费者发布 3——每批发布带字典/崩溃的快照、正常排空末尾崩溃定稿、写失败保留失败快照；采集读面
> 15——运行中行数与取页、行数与描述符一致、超已发布行返回空页、追加后历史行不变、截断整页报读错误并带
> 采集路径、改名后读绑定内容、崩溃摘要未定稿/补足前瞻/停止定稿/非崩溃无摘要、慢消化并发取页返回当前
> 快照、取页不推进进度、排空期取页可见、作废返回 20、关闭返回已关闭、查询与标记仍拒；cabi 不变 44）。
> 串行实测 **680/680**。C# 侧用例数不变，仍 **931/931**；Next.Tests 仍 **297/297**（见 §8）；MCP 侧零改动，
> `npm test` 实测 **167/167**（引擎 e2e 启用；口径见 §7）。

> 2026-11-30 **rust-core-panic-isolation**：Rust UT 650 → **659**（+9，全在 core：source 集成 8——
> 装载/消化线程 panic 作废与单条 `PANIC` 终态、作废句柄拒绝读面/变更面并放行轮询与关闭、
> 作废后停止返回作废码且不发 `stopped`、关闭不阻塞、双线程竞争只发一条终态、sidecar 落盘与
> 标记写线程 panic 不作废句柄；events 1——事件队列在持锁 panic 后仍可推入/排空；cabi 不变 44）。
> 串行实测 **659/659**。C# 侧用例数不变，仍 **931/931**（码名表断言 +4）；Next.Tests 仍
> **264/264**；MCP 153 → **154**（+1 契约：19/20 映射 `TOOL_ENGINE_HANDLE_INVALID` 与码名）。

> 2026-11-29 **rust-core-encoding-normalize**：Rust UT 617 → **650**（+33，全在 core：编码判定与
> 归一 9、索引行归一 3、分页归一与 `moff` 归一坐标 3、过滤子串/正则命中与 Utf8 字节不变 3、
> 导出归一与分页原文逐字节一致 2、缓存键编码盐 3——Utf8 键钉死不变/Gbk 键不同/标记键不含盐、
> source 集成 10——描述符编码与文件变更一次更新、plan 窗口不可读回退、代理暂存后判定、采集恒
> Utf8、GBK 行列与 `lens` 原始字节长、缓存二次打开命中/旧 Utf8 键不命中/升级前 Utf8 条目仍命中；
> cabi 不变 44）。串行实测 **650/650**。C# 侧用例数不变，仍 **931/931**；Next.Tests 仍
> **264/264**；MCP 仍 **125/125**（真实引擎 dll，引擎 e2e 启用）。

> 2026-11-29 **logcore-export**：Rust UT 585 → **617**（+32：core +26——基础写盘 5、受理校验 6、
> 原子写盘与清理 3、快照与生命周期 4、事件面 6、并发隔离 2；cabi +6——导出往返、事件 schema、
> 取消、受理失败清空输出、释放 null 安全、释放等待取消）。串行实测 **617/617**。
> C# 侧主仓不变，仍 **931/931**；Next.Tests 229 → **235**（见 §0、§8）。

> 2026-11-29 **rust-core-streaming-load**：Rust UT 572 → **585**（+13，全在 core：切行器跨块 5 条
> （行内断块、`\r\n` 分属两块、BOM 仅首行/跨 2 字节块、无换行末行）、流式内核 4 条（多块长与整份逐位一致、
> 只读到上限、文件短于上限报读错误、空文件零行）、代理装载与直读逐字节等价 1 条、装载中进度推进/
> 取消无终态事件/源被截断报错 3 条；cabi 不变 38）。串行实测 **585/585**。C# 侧用例数不变，仍 **931/931**。
>
> 2026-11-29 **rust-core-marks-persist**：Rust UT 522 → **572**（+50，全在 core：`.lcm` 格式编码与结构校验
> 10 条、装载恢复存活规则 10 条、`Marks` 脏位与整体替换 2 条、`.lcm` 键派生与淘汰保留 2 条、启动维护
> 保留与残留清理 3 条、`warning` 事件形状 1 条、source 集成 22 条——防抖合并、触发写入、关闭冲刷、
> 空集写成合法空文件、原子写无残留、自动建目录、高版本覆盖、失败只告警一次且状态不变、取消/释放/
> 装载中关闭停写、后写覆盖、无缓存目录与代理/采集不落文件；cabi 不变 38）。串行实测 **572/572**；
> 首轮出现 1 条失败、复跑全绿，判为 master 既有抖动（同 §6 已知环境性偶发）。C# 侧用例数随之 +1（见 §0）。
>
> 2026-11-28 **rust-core-marks**：Rust UT 490 → **522**（+32：core +27——标记集合单元、`markedOnly` 过滤
> （缺席/false 等价、组合、成员冻结、空集、类型拒绝）、查询页实时标记位与关闭后冻结、状态矩阵与参数
> 错误；cabi +5——7 个标记导出往返、批量状态位成功/短读/错误、状态与越界、关闭）；C# 侧用例数不变，
> 仍 **923/923**；Next.Tests 122 → **129**（+7 经 FFI 的 `LogcoreInteropTests`：打标往返、导航端点、
> 批量状态位、池缓冲 stackalloc、空缓冲、页解码标记位、并发冒烟）。
>
> 2026-11-27 **rust-core-substr-limit**：Rust UT 478 → **490**（+12：core +12——子串规模闸拒绝与归因
> 6 条、不回归与分档隔离 4 条（两组同挂 `filter::tests::substr_tests`，共 10 条）、查询开启面子串
> 超限 2 条；cabi 不变，子串错误码 18 只加 C# 侧两处镜像表断言）；C# 侧用例数不变，仍 **923/923**
> （`LogcoreBindingTests` 的 `Code_names_match_d15_table` 扩了 18 的两条断言，不新增用例）。
>
> 2026-11-27 **rust-core-msg-regex**：Rust UT 425 → **478**（+53：core +53——正则档校验与拒绝归因
> 15 条、扫描与正文语义 23 条、方言边界 14 条（三组同挂 `filter::tests::regex_tests`，共 52 条），
> 查询开启面 2 条，另删 1 条与既有无效条件用例重复的 `filter_expr_rejects_regex_mode`；cabi 不变，
> 正则错误码 17 只加 C# 侧断言）；C# 侧用例数不变，仍 **923/923**
> （`LogcoreBindingTests` 的错误码表扩了 17 的两条断言，不新增用例）。
>
> 2026-11-24 **rust-core-query-handle**：Rust UT 373 → **425**（+52：core +45——查询句柄开启/定位、
> 双向分页、生命周期与一致性 38 条，结果集定位原语 6 条，状态矩阵 1 条；cabi +7——查询导出
> 开/读/定位/双向取页/释放与失败清空）；C# 915 → **923**（+8 经 FFI 的 `LogcoreQueryIT`）。
>
> 2026-11-23 **rust-core-filter-kernel**：Rust UT 285 → **373**（+88：过滤模型与校验 21 条、
> 结构化/tag 结果集 19 条、正文回读与大小写/空词 28 条、错误与分页/只读 20 条）；C# 侧未改，仍 **915/915**。
>
> 2026-11-22 **rust-core-result-set**：Rust UT 270 → **285**（+15：结果集模型与 `resolve`
> 12 条、页装配恒等/非恒等与页头断言 3 条），用例总数变化仅此一处；C# 侧未改，仍 **915/915**。

**前置**：C# IT 要求先 `cargo build`（产出 `logcore/target/debug/logcore.dll`
与 `logcore-test-proxy.exe`，探测顺序见 [`BUILDING.md`](BUILDING.md)）。缺 dll 时 IT 会以
`LogcoreUnavailableException` 明确失败，而不是静默跳过。

**覆盖率**：Rust 覆盖率是独立口径（`cargo llvm-cov`），不并入 C# 的 94.26% 统计。
本机实测（2026-12-02，串行，`rust-core-live-filter` 同批重采）：行 **94.03%**（13,040 / 13,868）、
区域 94.07%（24,519 / 26,066）、函数 92.40%（1,411 / 1,527）；实时过滤新增面落在 `query.rs`
（行覆盖 97.19%，采集查询数据面与读取）、`source.rs`（行覆盖 92.26%，活动查询登记与增量接入）、
`filter.rs`（行覆盖 97.78%，段判定入口）与 `page.rs`（行覆盖 97.35%，采集查询页装配）。
`crates/cabi/src/bin/test_proxy.rs`（测试代理入口，0%）与 `crates/cli/src/main.rs`（CLI 入口，0%）
计入分母，剔除后库本体行覆盖 **94.66%**（13,040 / 13,776）；库内最低是 `winserver.rs` 78.21%
（监听线程的异常分支多由代理子进程侧触发，进程内测不到）。
采集命令：`cargo llvm-cov -- --test-threads=1`（需先 `cargo install cargo-llvm-cov` 并
`rustup component add llvm-tools-preview`）。插桩构建把测试代理建在 cargo 的 target 目录，
`test_proxy_exe()` 在测试可执行目录旁找不到时按 `cargo metadata` 的 `target_directory` 回退。

---

## 7. MCP 服务端（Node，`mcp/`）

MCP 服务端工程 `mcp/`（OpenSpec change mcp-node-shell）是独立的 Node 进程，
用例数与覆盖率**不并入**上方 C# / Rust 的合计口径：

| 入口 | 说明 |
| --- | --- |
| `npm --prefix mcp ci` | 按锁文件安装依赖（Node ≥ 22.6） |
| `npm --prefix mcp run build` | TypeScript 编译，产出在 `mcp/dist/`（已忽略，不入库） |
| `npm --prefix mcp test` | 编译后跑 `node --test "dist/test/*.test.js"`（Node 内置测试运行器，无第三方 runner；参数用 glob 而非目录，原因见本节末的 Node 版本口径） |
| `npm --prefix mcp run test:coverage` | 同上并输出 Node 内置覆盖率（`--experimental-test-coverage`） |
| `npm --prefix mcp run harness` | 手工验收台：起一个网页把 stdio 服务端桥成 HTTP，可看工具清单、调工具、看原始 JSON-RPC 流量（需先 `npm --prefix mcp run build`） |

覆盖内容：契约信封与错误码（信封同源、错误码取值与命名族、区域无关性）、
握手与能力声明、工具注册与列举、未注册工具与未握手调用的拒绝路径、
自述工具五项字段、stdout 纯净性、端到端链路（子进程拉起）、客户端断开后的进程退出、
引擎无关性与依赖清单检查、缓存与配置落位解析、启动维护（残留与损坏条目清理、超限回收、
至多一次、降级不阻断、诊断写标准错误）。

本机实测（2026-11-26）：**45 条用例，45 通过 / 0 失败 / 0 跳过**。
「收到终止信号后退出」这条需求由 `shutdown.test.ts` 在所有平台直接断言收尾逻辑
（写诊断、以 0 退出、退出前不写标准输出）与信号注册；它的**端到端**形态（真起
子进程、真发信号）在本仓不可自动化——Windows 上父进程无法给子进程投递可被 JS
处理的信号（`child.kill('SIGTERM')` 与 `SIGBREAK` 都是强杀），而本仓 dev 与 CI
均为 Windows，故那条永远跑不到的用例已删除，不留长期跳过项。
断开标准输入触发退出是另一条用例，已在本机通过。

> 2026-12-12 **mcp-e2e-speedup**：测试布局调整，**用例总数 340 不变**（-2 +2，零新增零删除）。
> 「大样本打开中途取消」与「携带进度令牌的进度通知」两条墙钟用例（含 500 万行大样本夹具生成，
> 仅被这两条用例引用）从 `log-access.test.ts` 拆至独立文件 `log-access-slow.test.ts`：
> node --test 的并行发生在文件级、文件内恒串行，拆出后主 run 借文件级并行与 export e2e 等重叠；
> CI 与 ci-check.sh 的发现链回退验证按文件名定点运行 `log-access.test.js`，慢用例自然从回退 run
> 排除——CI 步骤与脚本命令均不变，不引入新环境变量。实测（wt 内 cargo build debug dll）：
> 主 run **340/340 零跳过 124.4s**（拆分前 155-189s）；回退腿 probe devtree 命中 + `log-access.test.js`
> **63/63（65 → 63）44.4s**（拆分前 155-205s，重复的墙钟用例与夹具生成不再重跑）。
> 无 dll 口径总数 333 为 abi-info 两个套件级 skip 的既有行为（静态注册总数 340 不变）。
> 本次只动 MCP 测试布局与本文档，Rust / C# 侧与 `mcp/src/` 零改动。
>
> 2026-12-06 **mcp-export-formats**：MCP 全量实测 **308 条，308 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向 worktree 内 `cargo build -p logcore` 自建 debug dll，引擎 e2e 启用）。
> 无 dll 口径 301 条 / 224 通过 / 77 跳过（引擎 e2e 门控跳过）。较 `mcp-core-alignment` 基点 286 条 +21
> （本 change 新增用例）：描述面 1 条（`format` 三格式、`columns` 取值来源为 `list` 元信息 `columns[].id`、
> `Text` 不接受列选择、`exportFormats` 能力守卫与 `TOOL_ENGINE_UNAVAILABLE`、`gzip` 与 CSV+gzip 示例）、
> 入参 schema 3 条（`format` 非枚举拒绝、`columns` 非字符串数组拒绝且空数组合法、`gzip` 非布尔拒绝与
> 全选项组合合法）、出参 schema 1 条重写（成功形状含 `format`/`gzip`，非法格式值拒绝）、结构化编排契约
> 12 条（默认路径不查能力不调新入口、显式 `Text` 无其它选项仍走旧入口、`gzip:true` 走新入口且请求 JSON
> 透传、`columns` 空数组走新入口（字段出现判据）、`format`+`columns`+`gzip` 全透传、能力 unsupported/
> unknown 双拒绝且不产生作业、能力缺失时默认路径不受影响、引擎拒绝 `field:columns`/`field:format`
> 保留字段归属、新入口 `field:path` 仍归目标路径拒绝口径、结构化 done 回显 `format`/`gzip`）、引擎端到端
> 5 条（CSV 列选择+gzip 表头列序与压缩后 bytes、JSON Lines 键与列选择一致且级别列为数值、gzip 解压与
> 未压缩逐字节一致、`Text` 携带列选择拒绝保留字段、未知/重复/空列选择拒绝保留字段且无产物）。
> 实施面（仅 MCP 侧，Rust/C# 零改动）：`binding.ts` 可选绑定 `logcore_query_export_with_options` 与
> `exportFormats` 三态能力查询、`engine-worker.ts`/`engine.ts` 分发、`manager.ts` 入口选择（D1 字段出现
> 判据）+ 能力守卫（D2 三态）+ 受理错误按字段归属分流 + 结果回显 `format`/`gzip`、`tools/export.ts`
> schema 三参数与描述扩展。默认文本路径零改动（旧入口与既有用例锁定）。本机口径 `node --test`
> （默认并发）全绿；引擎 dll 为 worktree 内 debug 自建产物（与 core 侧当前源码一致，本 change 不改引擎）。
>
> 2026-12-06 **mcp-crash-stats**：MCP 全量实测 **267 条，267 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向真实引擎 dll——worktree 内 `cargo build` 自建产物，引擎 e2e 启用）。
> 较同基点基线 **253 条 +14**；合入 `master` 后（含 master 侧 `logcore-crash-context` 的 +3）全量
> **270 条，270 通过 / 0 失败 / 0 跳过**——分析面（`crashes` / `summarize` 两个新工具，工具总数 7 → 9）14 条：描述面 2 条（两工具标题与
> 关键句：类别命名枚举、四个维度、「元数据缺失」项、引擎内一次完成与耗时随文档规模增长）、
> 参数校验 2 条（未打开文档两个工具均以 `TOOL_DOC_NOT_FOUND` 拒绝；非法崩溃类别与未声明入参键
> 均 `TOOL_FAILED`）、符号缺失降级 1 条（绑定层：两个分析原语符号缺失时绑定照常构造、两个分析
> 调用给出 `TOOL_FAILED` 且描述指明缺少分析原语）、发起前取消 1 条（已取消信号 → `TOOL_CANCELLED`
> 且不发起引擎调用）、引擎端到端 8 条（崩溃清单与分组计数、
> 按类别筛选与筛选无命中、清单上限截断而总数与分组不漂移、级别聚合计数之和等于命中总数、
> 四维度均可聚合并按计数降序、过滤后聚合计数之和等于命中总数且与 `search` 同条件计数一致、
> 空过滤条件与非法维度被拒、分析不改变标记状态）。
> 本次只动 MCP 侧（绑定、worker、门面、manager、两个工具、测试与 README），Rust / C# 侧零改动；
> 主仓 en-US 与 Next.Tests 口径不变（沿用既有基线，本次未复跑 C# 侧）；覆盖率未重采。
>
> 口径补充（2026-12-06 实测）：本机 72 逻辑核，`node --test` 默认并发随核数放大，共享文件里
> 「大样本打开 / 导出中途取消」等重型用例会撞上自身 120s 等待上限而报超时（同轮对照：未改动的
> 基线树在同机同并发下可通过，重型用例单独跑亦通过）。判定为环境争用、非本 change 引入；
> 本 change 新增的分析面用例自建 6 行小样本，不参与大样本装载。上面的数字取
> `node --test --test-concurrency=4`（与 CI runner 的 2 核并发同量级）全绿口径。
> 
> 2026-12-06 **mcp-core-alignment**：MCP 全量实测 **286 条，286 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向主树 `cargo build --release` 产物 logcore.dll，引擎 e2e 启用）。
> 较 `mcp-crash-stats` 合入后的基点 **270 条 +16**；无 dll 口径 274 条 / 208 通过 / 66 跳过（引擎 e2e
> 门控跳过）。+16：条件判空与描述 6 条（`timeRange` 至少一端非空即有效、两端为空仍拒绝、时间区间与
> 列条件相交、仅时间区间在 `search` / `rows` / `summarize` 三工具放行且不触碰引擎、两端全空单独提交
> 以 `TOOL_FAILED` 拒绝、四工具描述披露 `timeRange` 端点格式/闭区间/至少一端口径）、编码与元信息契约 5 条
> （UTF-16LE/BE 显式编码写入 plan 请求、能力不满足时 UTF-16 显式编码拒绝、logcat 六列 / DLT 十一列 /
> 描述符缺字段回退不失败）、引擎端到端 5 条（仅时间区间计数与聚合放行且计数正确、非法时间区间映射
> `TOOL_FAILED`、UTF-16LE/BE 显式打开返回对应编码、logcat 文档元信息含六列/装载模式/源路径）。
> 实施面：共享判空模块 `src/tools/filter-condition.ts`（`search`/`rows`/`summarize` 共用，`export`
> 不接入判空）、`list` 编码枚举扩为四值并透传、描述符 `format`/`columns`/`loadMode`/`sourcePath`
> 驻留并随 `list` 透出、四个工具描述补 `timeRange` 口径。引擎 dll 为兼容主树当前源码重建（本 change
> 不改 Rust/C# 侧）；本机口径 `node --test`（默认并发）全绿，无大样本争用。
> 另注：worktree 未自带引擎产物时，`abi-info.e2e` 会因找不到本树 `logcore/target/debug/logcore.dll`
> 而整条跳过（少 1 条），故引擎 dll 取 worktree 内 `cargo build` 自建产物。

> 2026-12-06 **mcp-engine-host-parity**：MCP 全量实测 **241 条，241 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向本 worktree 自编的调试引擎 dll，引擎 e2e 启用）。较此前基线 **232 条 +9**——
> 发现链 4 条（两档位产物并存时命中调试档、仅发布档时命中发布档、档位顺序为调试优先、
> 自根目录逐层向上查找）、页布局版本 2 条（版本不符抛出携带双方版本号的失败、失败消息含期望与实际版本号）、
> 错误映射 2 条（不同代描述含产物路径与双方版本号、错误码取 `TOOL_ENGINE_HANDLE_INVALID`）、
> 不同代降级 1 条（数据工具失败可定位，自述工具仍正常、会话存活、工具列举仍在）。
> 与同期并入 master 的 `logcore-abi-introspection`（+8）合并后，master 全量实测 **249 条，249 通过 / 0 失败 / 0 跳过**。
> 另新增 CI 步骤「发现链验证」：清空 `LOGCAT_LOGCORE_DLL` 后走开发树回退并做一次真实数据访问，
> 本地同口径实测 **63 条，63 通过 / 0 失败 / 0 跳过**（引擎 e2e 未被跳过，即回退确实命中了本次新编产物）。
> 本次只动 MCP 侧、CI 与文档，Rust / C# 侧零改动。
>
> 2026-12-06 **logcore-abi-introspection**：MCP 全量实测 **240 条，240 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向本次构建的真实引擎 dll，引擎 e2e 启用；单文件串行执行）。
> 本次新增 8 条——绑定降级 3 条（`abi_info_absent_degrades_to_legacy`、
> `abi_info_nonzero_rc_degrades`、`abi_info_malformed_payload_degrades`）、
> 有效负载与 dll 位置 2 条（`abi_info_maps_valid_payload`、dll 路径与来源可供诊断）、
> 诊断格式化 2 条（`abi_info_legacy_diagnostic`、`abi_info_diagnostic_fields`）、
> 真实 dll 端到端 1 条（`abi_info_diagnostic_on_stderr`）。
> 当前树既有用例为 232 条（与上一文档基线 225 的 7 条差异为此前未入账的既有用例，本次一并计入）；
> 工具 schema、标题与描述均未改动；Rust 侧 +4 见 §6。
> 注：默认并发执行时 `log-access` 的进度节流用例曾 120s 超时一次；该用例单跑 107.7s、
> 串行全量 92.5s 均通过，属既有耗时抖动，非本次改动引入。
>
> 2026-12-06 **mcp-tool-schema-surface**：MCP 全量实测 **225 条，225 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向真实引擎 dll，引擎 e2e 启用）。较此前基线 **214 条 +11**——
> 声明面 8 条（列举每个工具条目含根为对象的出参模式；列举的出参模式与该工具声明的出参模式同源；
> 行记录对象保留透传语义不被静默裁剪；每个入参属性都有非空描述；自述工具无入参属性仍为合法对象模式；
> 属性描述为中文且不混入跨参数用法引导；出参模式根非对象时列举整体失败而非静默跳过该工具；
> 全部已注册工具携带未声明键均返回 TOOL_FAILED 且描述含键名），
> 引擎端到端 3 条（各工具调用成功的结构化内容字段集被出参模式覆盖，含 search 的 count / resolve 两形态；
> 过滤条件对象内的未知列键由引擎侧拒绝、错误码同为 TOOL_FAILED 且不返回部分结果；
> 未知键被拒时不执行该工具的任何处理）。本次只动 MCP 侧声明面与测试，Rust / C# 侧零改动；
> 主仓 en-US 与 Next.Tests 口径不变（沿用 2026-12-05 基线，本次未复跑 C# 侧）。

> 2026-12-05 **mcp-cache-maintenance**：MCP 全量实测 **201 条，201 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向真实引擎 dll，引擎 e2e 启用）。较此前基线 **184 条 +17**——
> 缓存与配置落位解析（部署目录可用 / 不可写回退应用数据目录 / 临时目录恒在系统 temp /
> 环境变量与配置文件覆盖优先级 / 部署目录定位回退）6 条、配置文件容错读取（缺失 / 合法 /
> 内容非法整体回落 / 单字段非法单独回落 / 默认上限）5 条、维护执行器（请求形状、缺省上限
> 不写入、配置覆盖上限写入、引擎缺维护入口则跳过、维护失败收敛为失败结果、成功含七项统计）
> 5 条、启动维护端到端（首次数据访问前清理损坏条目与 `.tmp-` 残留、诊断写标准错误且不出现在
> 标准输出、重复打开不重复维护）1 条。本次只动 MCP 侧，Rust / C# 侧零改动。

> 2026-12-03 **mcp-encoding-desc-fix**：MCP 全量实测 **168 条，168 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向真实引擎 dll，引擎 e2e 启用）。较此前基线 **167 条 +1**——
> log access e2e 1（GBK 夹具：编码标识如实上报 `Gbk`、正文归一为可读中文且无替换字符、
> 中文子串在 GBK 源上可命中）；另在工具描述断言组补 4 条编码口径断言（正向 2 + 反向 2，
> 防「仅支持 UTF-8 / GBK 乱码」旧文案回流）。本次只动 MCP 侧文案与测试，Rust / C# 侧零改动。

> 2026-11-30 **rust-core-panic-isolation**：MCP 全量实测 **154 条，154 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向真实引擎 dll，引擎 e2e 启用）。较此前基线 **153 条 +1**——
> 契约 1（`EngineCode.Panic`=19 / `HandleInvalid`=20 与 `engineCodeName` 覆盖，映射归
> `TOOL_ENGINE_HANDLE_INVALID`）。同 commit 基线对照：引擎码表新增 19/20，其余映射路径不变。

> 2026-11-29 **mcp-marked-only**：MCP 全量实测 **125 条，125 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向真实引擎 dll，引擎 e2e 启用）。较此前基线 **113 条 +12**——
> 契约 2（rows 反向取页 start/end 互斥、非法终点拒绝）+ marks e2e 10（元信息标记行数×2、
> `markedOnly` 计数×2、`markedOnly` 分页、行记录标记状态、无标记文档全 false、
> 反向取页全量行、命中集反向连续翻页、侧车只读边界）。同 commit 基线对照实测 **113/113**
> 未受影响；本 change 引擎零改动。

> 2026-11-29 **mcp-export**：MCP 全量实测 **153 条，153 通过 / 0 失败 / 0 跳过**
> （`LOGCAT_LOGCORE_DLL` 指向真实引擎 dll，引擎 e2e 启用）。较此前基线 **125 条 +28**——
> 契约 17（export schema 7：缺 path / path 非字符串 / filter 非对象 / overwrite 非布尔 /
> 最小合法入参 / 空对象 filter 合法 / 输出 schema；编排 10：受理拒绝消息形状、
> 非参数失败不套拒绝消息、done 终态、空结果集、警示收集、error 终态 IO/内部、
> 取消传播、进度转发、filter 缺省恒等查询）+ export e2e 11（全量导出与分页逐字节
> 一致、过滤导出、空结果集零字节、无文档拒绝、坏正则拒绝、受理守卫×4、覆盖替换、
> 重复导出字节一致、大样本中途取消）。取消 e2e 夹具 4M 行——1M 行在 NVMe 上写盘
> 过快会抢在取消往返之前完成（引擎 cancel 对完成终态幂等）。同 commit 基线对照实测
> **125/125** 未受影响（无 dll 口径 92 过 33 跳过）；本 change 引擎零改动。

> 端到端用例以子进程方式拉起服务端并观测真实的标准输出、标准错误与退出码，
> 不做进程内替换；标准输出的每一行都逐行断言为合法协议消息。

> **Node 版本口径**：测试运行器参数用 glob（`dist/test/*.test.js`）而非目录——
> Node 22 的 `--test` 不接受目录参数（会当模块加载并报 `MODULE_NOT_FOUND`），
> glob 支持自 Node 22.6.0 起才有，故工程 `engines` 要求 `>=22.6.0`。
> CI 的 `mcp` 作业用矩阵跑 **Node 26（当前 Active LTS，与本机同版本）+ Node 22（最老维护版，作支持下限）**，
> 避免版本漂移造成「本地全绿、推送就红」。
> 本机实测：**Node 22.23.5 与 Node 26.8.1 均为 41 通过 0 失败 1 跳过**。

---

## 8. 新 UI 宿主（`logcat-next/`）

新 UI 宿主（OpenSpec change avalonia-ui-shell）带独立测试工程 `Next.Tests`，数字与上表互不相加：

| 入口 | 说明 |
| --- | --- |
| `dotnet test logcat-next/Next.Tests/Next.Tests.csproj` | 互操作绑定与导出缺失、页布局 v1 解码与释放恰好一次（含页头首行序号）、查询句柄绑定（按文档行号取页、双向取页、定位越界取首末、源关闭后仍可读、释放幂等）、会话内标记绑定（打标/取消/计数、严格排他导航、批量状态位与短读、页标记位）、导出作业绑定（发起、轮询事件、取消、拒绝已存在目标、覆盖、源关闭后导出、释放等待）、真实 core 端到端（plan/commit/轮询/行数/分页边界/空文件）、双语目录键集合与占位符、语义 token 完整性、视口取页范围、行选择区间集与手势、指针命中、按行区间取页与复制编排、双击详情判定、最近文件列表维护与持久化、最近文件菜单展示规则与失效条目移除、装载完成才记录最近文件的时点约束、装载进度视图归一与刷新去重、状态栏进度文案与语言切换、装载代次守卫、命中视图供给（按 ord 缓存与顺序翻页、任意位置定位与跳转合并、失败页不重试、空结果集）、过滤状态（空白/全角空格/换行切词、大小写去重、规模上限按 Unicode 标量、失败与进行中保持、代次丢弃、计数与耗时、清除复位）、输入法重复提交护栏（组合提交后补发字符丢弃、非组合字符与组合更新不误伤、组合结束与失焦复位） |

**前置**：同样要求先 `cargo build`（装载层按旧查看器同一探测顺序回退到
`logcore/target/debug/logcore.dll`，另支持 `LOGCORE_DLL` 与应用目录显式定位）。
双语目录以 JSON 文件随输出复制（`Strings\`），不用 EmbeddedResource——Avalonia
构建任务会把 EmbeddedResource 吸进 `!AvaloniaResources`，清单不可见（实测）。

本机实测（2026-12-01）：**Next.Tests 316/316**（`next-startup-maintain` 新增 19 条：维护请求组装 2、结果解析 3、维护/收尾真实原生库集成 3、宿主生命周期服务 8、启动/退出接线源码守卫 1、打开流程等待维护 2；此前的用例组见下方历史条目）；主仓 `logcat.slnx` 全量 **931/931** 未受影响
（新工程与旧 viewer 完全并存，互不引用）。

> 2026-12-01 **next-startup-maintain**：Next.Tests 297 → **316**（+19：`MaintenanceRequestTests` 2 条请求
> 形状与可选上限缺省、`MaintainResultTests` 3 条状态与七项统计解析、`MaintenanceIntegrationTests` 3 条
> 相对目录拒绝/无主产物清理与幂等/收尾幂等、`AppLifecycleTests` 8 条至多一次/失败降级/收尾幂等与未装载
> 跳过、`ProgramLifecycleWiringTests` 1 条启动调度与 finally 收尾源码守卫、`MainViewModelLifecycleTests`
> 2 条装载前等待与已完成不额外等待）。全量实测 Next **316/316**，无跳过。覆盖率未重采。

> 2026-11-29 **logcore-export**：Next.Tests 229 → **235**（+6：`LogcoreExportTests`——过滤结果逐行写盘、
> 事件以 done 收尾、取消不留目标与临时文件、拒绝已存在目标、声明覆盖、源关闭后导出）。
> 全量实测 Next **235/235**、主仓 `logcat.slnx` **931/931** 未受影响。覆盖率未重采。

> 2026-11-29 **rust-core-marks-persist**：Next.Tests 146 → **147**（+1：`WarningEventParsesKindAndParams`，
> warning 事件的 `kind` 与 `params` 解析）；主仓 `logcat.slnx` 930 → **931**（同型用例 + 六类事件解析
> 断言）。实测 Next **147/147**、主仓 Debug / en-US 各 **931/931**。

> 2026-11-29 **next-log-marks**：Next.Tests 189 → **229**（+40：标记控制层与视图模型生命周期 12、
> 仅看标记条件与清除联动 9、过滤行宽度 3、标记目标行解析与行号列命中 5、标记导航 5、
> 仅看标记开关接线 6）。全量实测 Debug **229/229**、en-US **229/229**，无跳过；
> 主仓 `logcat.slnx` **931/931** 未受影响。覆盖率未重采。

---

## 9. 一句话速查

- 我在终端 → §2.1（`dotnet test --collect` + `python tests/coverage-report.py`）。
- 智能体沙箱 → §3 建 tstrun 跑测试、§2.2 用 coverlet console 出覆盖率。
- 沙箱里测试跑完 `dotnet test` 不退出 → §3.6，先查 trx 是否已写出再决定重跑。
- 数字看着不对 → §5，先查分母（§5.1）。
- 数字好看但心里没底 → [`UT-AUDIT.md`](UT-AUDIT.md) 跑变异测试。
- MCP 服务端（Node）→ §7，`npm --prefix mcp test`。
- 发版 / push 前一次过 CI → §10，`bash scripts/ci-check.sh`。

---

## 10. 一键 CI 预检（发版 / push 前，2026-12-12 新增）

`scripts/ci-check.sh` 把 GitHub CI 的四个作业面在本地一次跑齐，环境变量按 CI 口径自动设好，
不再需要手工拼四套命令（run-tests-en-us.sh 只覆盖 cs 面，其余三面此前全靠手工）：

| 面   | 对应 CI 作业 | 实际执行 |
| ---- | ------------ | -------- |
| rust | `rust` 作业  | `cargo build` + `cargo test --workspace -- --test-threads=1`（串行；2 条 `#[ignore]` 不跑，与 CI 同口径） |
| cs   | `test` 作业前半 | `dotnet build/test tests/logcat.Tests`（Release + `LOGCAT_FORCE_UI_CULTURE=en-US`） |
| next | `test` 作业后半 | `dotnet build/test logcat-next/Next.Tests`（Release） |
| mcp  | `mcp` 作业   | `npm ci`（缺 node_modules 时）+ `npm run build` + `node --test`（`LOGCAT_LOGCORE_DLL` 指 debug dll，引擎 e2e 启用）+ 发现链回退验证（清空变量走 devtree，CI 同款步骤） |

```bash
bash scripts/ci-check.sh              # 全量（面间串行，默认）
bash scripts/ci-check.sh --parallel   # 面间并行：所选面同时启动，各面独立日志，墙钟 ≈ 最慢一面
bash scripts/ci-check.sh rust mcp     # 只跑指定面（可多个）
bash scripts/ci-check.sh --fail-fast  # 任一面失败即停（默认跑完全部再汇总；仅串行模式生效）
bash scripts/ci-check.sh mcp --fresh  # mcp 面强制 npm ci
```

脚本行为：

- **步骤 0 恒为 `cargo build`**（debug）：C# IT、Next 互操作与 MCP e2e 共用
  `logcore/target/debug/logcore.dll` 与 `logcore-test-proxy.exe`，与 CI 相同；
- **环境自动设好**：`LOGCAT_FORCE_UI_CULTURE=en-US`（语言）、`TMP/TEMP` 指向仓库内
  `.tmp-test-temp`（对普通终端无害，对沙箱是绕过配方）、`LOGCAT_LOGCORE_DLL`（mcp 面）；
- **跑完汇总再退出**：任一面失败不中断其余面（除非 `--fail-fast`），末尾打印各面
  PASS/FAIL 与耗时；有失败即退出码 1，并提示 AGENTS.md §一.7 的 push 门禁；
- **完整输出落盘**：`.tmp-test/ci-check/ci-check-<时间戳>.log`，失败面可直接翻日志；
- **`--parallel` 模式**（2026-12-12 新增）：所有所选面作为独立子进程同时启动，输出各写
  `ci-check-<时间戳>.<面>.log`（主日志只有心跳与汇总，失败面自动打印日志末尾 40 行），
  每 20s 心跳报完成进度。墙钟 ≈ 最慢一面（本机 mcp ~320s，全量约 6.5 分钟，省 0.5–1.5 分钟）。
  已实测验证面间无互踩：带/不带 mcp 并行跑 rust+cs+next，失败集逐条一致（均为 §3.5
  已知沙箱伪失败类，见下注）。

与 CI 的唯一差异：CI 的 mcp 用 Node 26/22 双版本矩阵，本地只跑当前 Node 版本
（跨版本回归历史上只在依赖漂移上出过问题，`--fresh` 可复核锁文件安装）。

实跑记录（2026-12-12）：**四面全 PASS，总 7 分 3 秒**——rust 1058 过 / 2 ignored（47s）、
cs 932/932（30s）、next 905/905（8s）、mcp 340/340 + 发现链回退 65/65 零跳过（155s）。
TMP/TEMP 重定向生效，此前 §3.5 的「删工作区目录」类伪失败在实跑中未出现。

> 已知坑：报「failed to remove ... logcore-test-proxy.exe / 拒绝访问（os error 5）」时，
> 是上一轮测试残留的 `logcore-test-proxy.exe` 进程锁住了 exe（脚本失败分支会提示），
> `tasklist | findstr logcore-test-proxy` 找到后 taskkill 再重跑即可。

> 注意：脚本在本机普通终端跑才是 CI 真口径。AI 工具沙箱里跑会有已知的
> 「删工作区目录」类伪失败（§3.5），结果不可作为 push 依据。
> 且该拦截**有间歇性**（2026-12-12 实测：同日同树，上午串行 932/932 全绿，晚间同码
> 逐条撞上 10 条 C# + 9 条 Next + 1 条 Rust 的 RemoveDirectory 拒绝，失败集与历史
> 伪失败名单吻合）——沙箱结果要按「失败用例是否属于已知伪失败类」判断，不看总数。
