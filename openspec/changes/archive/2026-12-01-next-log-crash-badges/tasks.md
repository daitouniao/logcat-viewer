# Tasks

## 1. 准备

- [x] 1.1 在独立 worktree 中实施：分支 `wt/next-log-crash-badges`，路径以 `git worktree list` 定位（`git worktree add` 需当轮授权，不写本机绝对路径）；确认基线 `dotnet build logcat-next/logcat-next.slnx` 与 `Next.Tests` 全量通过后开始编码。

## 2. 页解码

- [x] 2.1 `Next.Interop` 页行模型增加崩溃类别（可空）、异常类型、包名三个成员；解码时读标志位崩溃位与类别字节，并保留异常表、包名表按行内下标取值（无值下标映射为空）。测试 `PageDecodeTests`：`CrashRowFieldsDecoded`（崩溃行类别/异常/包名）、`NonCrashRowCrashFieldsEmpty`（非崩溃行三者皆空）、`MissingExceptionAndPackageAreNull`（下标为无值时为空）、`UnknownCrashKindTolerated`（类别值超出现有范围不抛错）。
- [x] 2.2 新增崩溃类别到角标字母与主题令牌键的纯映射：0–3 对应 J/N/R/T（ANR 用 R），未知值对应中性 `?` 角标，非崩溃返回无角标。测试 `CrashBadgeTests`：`MapsFourKnownKinds`、`MapsUnknownKindToNeutral`、`NonCrashHasNoBadge`。

## 3. 列表渲染

- [x] 3.1 主题令牌增加四类崩溃与未知类别的角标色、行底色，浅色与深色各一套（按 design 的色值表，与既有标记底色明显区分）。测试 `ThemeTokenTests`：五类角标与底色令牌在浅色和深色主题中均存在且为画刷，浅色底色与 `Mark.Row` 不相等。
- [x] 3.2 行号列左侧固定 13 DIP 角标槽位：`#` 列默认宽度 62→78 DIP、最小宽度 40→53 DIP，已保存列宽值不迁移；行号文本与表头 `#` 的文本起点统一右移槽位宽度，列起点、列分隔线与过滤行位置不变。测试 `ColumnLayoutTests`：`HeaderAndNumberStartShiftedByBadgeSlot`（文本内边距 = 既有内边距 + 槽位宽度，列起点不受影响）、`DefaultNumberWidthFitsBadgeSlot`、`StoredWidthNotMigrated`。
- [x] 3.3 画布绘制：抽出渲染决策结构（崩溃底色键、角标字母与色键、标记标志、选中标志）；崩溃行先铺崩溃底色，再按既有顺序叠加标记底色与选中底色，最后单独绘制类别角标与 `●` 行号前缀；每帧开头缓存五个角标画刷，非崩溃行与占位行不画角标。测试 `CrashBadgeRenderTests`：`NonCrashRowDrawsNoBadge`、`BadgeStillDecidedWhenSelectedAndMarked`（渲染决策在崩溃且选中/标记时仍含角标）、`MarkedCrashRowKeepsBothPrefixes`。
- [x] 3.4 过滤命中视图回归：命中行沿用同一行模型与绘制路径，确认崩溃角标在过滤视图可见且不影响命中数与滚动范围。测试 `FilterPageProviderTests`：新增 `CrashFieldsSurviveQueryPage`（查询页行携带崩溃字段）。

## 4. 详情窗口

- [x] 4.1 「完整记录」窗口顶部增加只读崩溃信息条：崩溃类别（按当前语言本地化）、异常类型、包名；异常类型与包名单行省略、悬浮提示显示全文、文本可选中复制；字段无值时显示本地化占位；非崩溃行整条隐藏。测试 `CrashDetailTests`：`BuildsThreeFieldsForCrash`、`UnavailableFieldsUsePlaceholder`、`NonCrashProducesNoSection`。
- [x] 4.2 详情窗口经构造函数注入本地化服务（缺省单例）：语言切换后重设字段标签与类别名，原文与行号标题不变；窗口关闭时退订。测试 `CrashDetailTests`：`LanguageSwitchRefreshesLabels`、`CloseUnsubscribesLocalization`。

## 5. 文案与文档

- [x] 5.1 双语目录增加崩溃类别名（Java 崩溃 / 原生崩溃 / ANR / Tombstone / 未知崩溃）、字段标签（类别/异常类型/包名）与不可用占位键；`LocalizationTests` 的键集与空译用例覆盖中英两表。
- [x] 5.2 跑 `Next.Tests` 全量与主仓全量测试，确认无新增失败；用例数变化时同步更新 `docs/TESTING.md` 的数字与口径说明。

## 6. 验收与合入

- [x] 6.1 手工验收：四类崩溃各自角标与底色、未知类别中性标识、非崩溃行无标识、选中/标记/过滤视图叠加可辨认、浅色/深色/跟随系统主题、语言切换后列表与已打开详情窗口文案、详情缺失字段占位与长字段省略/悬浮全文/选中复制、复制崩溃行仅原文、列宽拖拽与过滤行位置不变、既有已保存列宽升级后的行号显示、千万行文件滚动无可感知卡顿。
- [x] 6.2 将 `wt/next-log-crash-badges` 合入 `master`，合入后主仓构建与全量测试全绿。
