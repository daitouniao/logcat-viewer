# Design

## Context

- 过滤控制层 `FilterController` 持有全部条件输入、匹配选项与开关，`ApplyAsync` 是唯一判定入口；`Reset()` 清空全部输入与视图，`Clear()` 保留输入字段的复位口径。`_appliedConditions` 保存最近一次成功生效的条件（含 `MessageOpts` / `TagOpts` / `PidExclude` / `TidExclude` / `TimeFrom` / `TimeTo` / `CrashKinds` / `LevelMask`）。
- 宿主 `MainViewModel` 的三处清空点：`ResetForLoad()`（装载、采集开始前）、`ResetForCapture()`（复用 `ResetForLoad`）、`FinishStopFailedAsync` 兜底分支显式 `_filter.Reset()`。采集视图就绪在 `AttachCaptureView`，文件视图就绪在装载完成回调（`ApplyColumnSet` → `_fullView`/`Provider` → `SetMarks`）。
- 源格式：`ApplyColumnSet` 落定 `_sourceFormat`（缺省 logcat），并同步 `_filter.HiddenColumns`，维度可用性由 `FilterConditions.DropHiddenDimensions` 按列集裁剪。采集源恒为 logcat。
- 设置先例：`NextSettings.ColumnWidthsByFormat`（`Dictionary<string, Dictionary<string,double>>`）与 `NextSettingsService.LayoutFor` / `HiddenColumnsFor` 按格式取键；读取按字段级容错，缺键取缺省，schema 版本固定为 1。
- 引擎采集查询：`crates/core/src/source.rs` 的 `open_live_query` 直接拒绝 `markedOnly=true` 与任何非空 `timeRange`；`FilterExpr::compile` 已实现时间区间的格式校验与闭区间判定，并与文件源共用判定代码。
- 采集期标记状态只在宿主侧：`MarkController` 基于 `IMarkStore` 读实时标记位、枚举相邻标记行（`TryNextMark` / `TryPrevMark`）；引擎采集查询页内标记恒为未标记，过滤视图变更事件只携带计数。
- 状态栏消息区目前只有「装载完成 / 采集状态 / 过滤进行中 / 复制反馈 / 错误」几类，无「无命中」与「无标记」提示。

## Goals / Non-Goals

**Goals:**

- 过滤状态按源格式持久化并在装载、重载、采集开始、清空日志重开、失败兜底与重启后自动恢复。
- 采集期放开时间区间与「仅看标记」，且不改变引擎既有的「采集查询不支持 markedOnly」边界。
- 恢复失败、快照损坏、维度被裁剪、命中为 0 等各种收尾都有明确且可测的降级口径。

**Non-Goals:**

- 不把宿主标记存储下沉到 core，不为采集源实现 markedOnly。
- 不引入按文件路径的条件记忆、过滤历史或多套条件槽。
- 不改设置文件 schema 版本，不读写旧查看器设置。

## Decisions

### D1 快照按源格式成一套，作为设置键 `FilterByFormat`

`NextSettings` 新增：

```text
FilterByFormat: Dictionary<string, FilterSnapshotSettings>?
FilterSnapshotSettings:
  Message, Pid, Tid, Tag, Minute, Ecu, Session, Mcnt, Noar, Type, Subtype, Apid, Ctid, TimeFrom, TimeTo: string
  LevelMask: int
  CrashKinds: int[]
  MessageOptions / TagOptions: { Any?: bool, CaseSensitive?: bool, Exclude?: bool }
  PidExclude, TidExclude: bool
  MarkedOnly: bool
```

键为 `ApplyColumnSet` 落定的格式名（`logcat` / `dlt`，与 `ColumnWidthsByFormat` 同键），采集恒用 `logcat`。读取沿用「非对象整节作废、单格式条目非法只丢该条目、未知维度忽略」的字段级容错；缺键按未设置过滤；保存只写已识别键且不改 schema 版本。

**理由**：列宽与列显隐已按格式各成一套，过滤依赖列集，按格式切分是同一模型的自然延伸；同一设置文件与同一写入管道保证「互不覆盖、单项损坏不扩散」。**备选否掉**：全局单槽快照——DLT 与 logcat 的维度集合不同，切换格式必须裁剪，体验等同丢失；独立过滤配置文件——违背设置、日志、缓存同根的单一设置面。

### D2 快照只记录成功生效的条件；写入时机跟随过滤状态变化

快照来源取 `FilterController` 最近一次成功 `ApplyAsync` 时的输入原文与开关，而不是当前编辑中的输入：用户改了输入但未回车 / 未到自动生效时点，切换文档不应把未提交内容当成过滤。写入时机：① `ApplyAsync` 返回 `Applied`；② `Clear()` / `Reset()` 后写空快照（该格式键清空）；③ 仅看标记、级别、匹配选项等经 `ApplyAsync` 的变更同 ①；④ 语言 / 主题切换不写。

恢复不回写设置：恢复成功只更新内存与视图；若恢复时维度被裁剪导致条件实质变化，**不**把裁剪结果回写快照，避免在不同格式间来回切换后条件被逐次侵蚀。

**理由**：把「已生效」与「编辑中」分开，才能同时满足「切换文档保持过滤」与「未提交编辑不被当成条件」。**备选否掉**：以输入框当前内容为快照——会把半截输入变成持久条件，且自动生效与手动回车两种路径口径不一致。

### D3 恢复点在视图与列集就绪之后，恢复动作复用 `ApplyAsync`

- 文件视图：装载完成回调内在 `ApplyColumnSet(outcome.Descriptor)`、`_fullView` / `Provider` 与 `SetMarks` 之后调用 `RestoreFilterForFormat(_sourceFormat)`。
- 采集视图：`AttachCaptureView` 内在 `ApplyColumnSet(new LogcoreDescriptor())` 与 `SetMarks` 之后调用同一入口，且先置 `_filter.LiveMode = true`。
- F5 与外部变更重载、采集失败兜底都走上述同一路径（重载复用装载流程；兜底在设置 `Provider` / `SetMarks` 后调用）。
- 恢复实现：把快照字段写回 `FilterController` 的输入与开关 → `ApplyAsync(anchorDocRow: 0, docRows: 当前行数, rowOffset: 0, hasSelection: false)`。锚点取文档首行的既有「无选中」口径，采集态按跟随口径定位末条命中。
- `ResetForLoad()` / `ResetForCapture()` 仍清空内存态（旧源视图必须立即失效），恢复只发生在装载完成之后。

**理由**：`ApplyAsync` 已包含维度裁剪（`DropHiddenDimensions`）、空条件回落 `Clear()` 与既有锚定规则，恢复不需要第二套判定路径；若在 `ResetForLoad` 内恢复，此时无 provider、无行数，只能推迟，反而产生两套时序。**备选否掉**：在 `ResetForLoad` 里保留条件——装载失败会留下指向旧条件的输入且没有可判定对象。

### D4 采集期时间区间：只放开引擎门禁与宿主可用性，判定语义复用

- core：`open_live_query` 删除 `time_range` 拒绝分支，保留 `FilterExpr::compile` 的校验（格式非法、起止颠倒仍按参数错误拒绝）；增量判定与回填继续走已编译过滤器，与文件源同一代码。
- 宿主：采集期不再隐藏 / 清空时间区间输入与高级面板入口；进入采集时该条件随快照恢复。
- 判定语义沿用既有「显示时间、闭区间、无时间戳不命中」。

**理由**：时间区间判定与崩溃条件都是「按记录字段判定」，引擎侧已具备全部能力，原先的拒绝只是采集查询上线时的能力收口；放开后不需要新判定代码。**备选否掉**：宿主在采集视图上叠时间区间——需要把每条命中行的显示时间再取回宿主，成本高于引擎内判定。

### D5 采集期「仅看标记」由宿主叠加，交集基于标记行枚举而非命中全集扫描

引擎仍拒绝 `markedOnly`（快照里的开关只作为宿主视图条件）。宿主在 `LiveMode` 下：

1. 构造判定 payload 时剔除 `markedOnly`，关键词、结构化条件、时间区间照常下推。
2. 维护「标记行 → 是否命中」的交集：按 `IMarkStore` 枚举标记行（`TryNextMark` 升序），对每行用实时结果集的按文档行号定位判定是否属于命中集，命中则记为交集项；交集保持文档行号升序。
3. 视图：以交集行号序列为索引包装实时结果集——行数取交集大小，取页时按交集行号逐段读取实时结果集页（同段按页缓存），页内 `Ord` 为交集序号、`DocRow` 为真实文档行号。
4. 增量：`filter_appended` 只带计数，故只对「行号大于上次水位」的标记行复检；交集只增不减（标记与命中都只增）。
5. 标记变化：`MarkController.Changed` 触发单行增减（已在交集内则移除，否则定位确认后插入），命中数取交集大小，视图与跟随即时刷新。
6. 交集为空：列表纯空白，命中数 0；若此时源无任何标记行，按「无标记」提示，否则按「过滤无命中」提示；开关保持开启。

**理由**：采集期标记只在宿主侧，且标记数通常远小于命中数，O(标记数 × log 命中数) 的定位判定远低于扫描命中全集；引擎侧无需新概念。**备选否掉**：遍历实时命中全集求交——采集长时间运行后命中可达百万级，每次标记变化重扫不可接受；把宿主标记存储挂到采集源以支持引擎 `markedOnly`——需要 core 持有宿主存储，且与「采集期标记不持久化」的语义边界冲突。

### D6 0 命中与无标记提示落在状态栏消息区，优先级固定

消息区优先级：错误 > 过滤进行中 > 无命中 / 无标记提示 > 采集状态 > 装载完成。文案键新增 `Status.FilterNoHits`（当前过滤无命中，不引导按键清除）与 `Status.MarkedOnlyNoMarks`（当前源没有标记行），中英成对新增；列表内不出现空态占位，与「列表保持纯空白」一致。

**理由**：恢复过滤后最常见的困惑是「什么都没有，是不是坏了」，提示必须与计数区共存且不覆盖计数；「无标记」与「无命中」是两种不同成因，文案需区分；提示不引导按 Esc，因为 Esc 清除全量条件属于高破坏动作（见 D8）。**备选否掉**：在列表内画空态——与既有「不额外显示空态提示」条款冲突，且会影响滚动与命中行布局。

### D7 采集失败兜底与零行停止的口径分离

- 兜底复制成功：副本作为文件视图，按 logcat 快照恢复过滤（重新判定副本），不重放旧命中对象。
- 零行停止：仍不保留过滤视图（既有条款），快照保留供下次采集使用。
- 快照损坏 / 缺失 / 维度全被裁剪：按未设置过滤处理，视图全量、计数区留空。

**理由**：兜底路径的旧命中指向已丢弃的采集源，必须重新判定；零行停止没有可查看内容，保留视图无意义，但快照仍代表用户意图。

### D8 取消 Esc 清除过滤，清除入口收敛为「清空全部条件后回车」

新行为：

- 焦点在日志区或空条件框按 Esc：MUST NOT 清除过滤、MUST NOT 改变视图与快照。
- 焦点在非空条件输入框按 Esc：只清空该输入并按其余条件重新生效（既有局部清空口径）。
- 面板 Esc（关闭级别多选 / 高级条件面板并放弃本次修改）、输入法 Esc（取消候选）保持不变。
- 清除过滤仍由「清空全部条件后回车」触发，定位与恢复口径不变，并同时清空该格式快照。

实现落点：`MainWindow` 中处理过滤区 Esc 的分支只保留「非空输入框清空该输入」，删去调用 `_filter.Clear()` 的清除路径；`FilterController.Clear()` 继续服务回车清空路径，行为不变。

**理由**：Esc 是无确认的即时动作，与「装载/采集后自动恢复过滤」叠加后，一次误触会同时丢掉刚恢复的整份条件，收益（省一次清空+回车）远小于风险。**备选否掉**：Esc 弹确认——打断查看节奏且要新增模态；Esc 仅在无选中时清除——规则难以向用户解释。

## Risks / Trade-offs

- 交集视图的取页需要多次引擎定位读取，极端情况（大量标记 + 深度滚动）会有额外读页开销；通过同段页缓存与「只对新增水位复检」把常态成本压住。
- 快照恢复会让「打开新文件即带条件」成为默认行为，个别用户可能期望全新文件从全量开始；以 `Esc` 一键清除与 0 命中提示作为兜底出口。
- 保留「采集查询拒绝 markedOnly」使引擎与宿主各有一套标记语义，需要在规范中明确「采集期仅看标记由宿主叠加」，避免后续误在 core 侧重复实现。
- 取消 Esc 清除后，清除过滤只剩「清空全部条件后回车」一条路径，熟练用户会先按 Esc 再发现无反应；以 0 命中提示与滤空后自动回落全量（删掉最后一个条件即恢复全量）作为替代出口，不额外加提示或确认框。

## Migration

无需数据迁移：设置文件缺 `FilterByFormat` 时按未设置过滤处理，首次生效过滤后自然写入；schema 版本保持 1，未知键忽略，已有设置项读取路径不变。
