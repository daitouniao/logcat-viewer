# Tasks

## 1. 前置与 worktree

- [x] 1.1 在独立 git worktree 中实施本 change：worktree 标识 = 分支 `wt/next-filter-favorites`（路径以 `git worktree list` 定位，禁写本机绝对路径），目标分支 `master`；验证：`git worktree list` 列出该分支，主工作树 `git status` 保持干净
- [x] 1.2 复核 design 与本 change 一致：D1–D14 无「待拍」标记，无未决 Open Questions；验证：通读 `design.md`，决策与两份 spec delta 无冲突
- [x] 1.3 复核 delta 基线与现行 spec 对齐：`openspec validate next-filter-favorites --strict` 通过，且 `next/app-storage` 的两条 MODIFIED 完整带回现行 spec 的文件代理相关场景；验证：validate 输出无 ERROR

## 2. 设置层与收藏纯逻辑

- [x] 2.1 设置模型与容错读写：设置模型与读取 DTO 增加收藏节（DTO 侧持 `JsonElement?`，**不得**声明为 `List<string>?`，否则单个坏条目会让整份设置按无设置处理）；读取按原始 JSON 逐项过滤（非数组的维度键整键作废、非字符串与空白条目丢弃、大小写不敏感去重保留最靠前一条、截断到 60）；保存只写已识别键；验证：`FilterFavoritesTests.LoadsFavoritesFromSettings`、`MissingFavoriteKeysYieldEmpty`、`IgnoresInvalidFavoriteEntries`、`TruncatesOverlongFavoritesOnLoad`、`KeepsMostRecentWhenTruncating`、`SavesFavoritesRoundTrip`、`FavoriteSavePreservesOtherSettings`，且 `SettingsStoreTests` 既有用例仍通过
- [x] 2.2 收藏归一化与切换纯逻辑（无 UI 依赖）：trim、拒绝空值、大小写不敏感去重且保留列表中最靠前的一条、新增插到最前、超过 60 条从尾部淘汰、切换时已存在则移除；验证：`FilterFavoritesTests.TrimsAndDropsBlank`、`DedupesCaseInsensitiveKeepingFirst`、`CapsAtSixty`、`ToggleAddsNewestFirst`、`ToggleRemovesExistingCaseInsensitive`、`ToggleRejectsBlank`
- [x] 2.3 收藏值形态与长度上限：收藏值为输入框整段文本（不按空白拆分），单条超过 200 个 Unicode 标量时截断后保存，保留原始大小写；验证：`FilterFavoritesTests.KeepsWholeTextAsSingleFavorite`、`TruncatesOverlongFavoriteValue`、`PreservesOriginalCasing`
- [x] 2.4 设置服务收藏入口：提供四类收藏只读视图、收藏 / 取消收藏、按类清空；每次变更整体落盘且不清除其他设置；持久化不可用时仅在内存生效；验证：`FilterFavoritesTests.MutationsPersistAcrossReload`、`ClearSeparatesDimensions`、`SessionOnlyKeepsFavoritesInMemory`，且 `NextSettingsService` 既有语言 / 主题 / 最近文件 / 列宽 / 文件代理用例仍通过

## 3. 选项浮层接线与文案

- [x] 3.1 收藏区 UI（Tag / 正文既有 aA 浮层）：在组合方式与大小写与排除三项之后追加收藏区——当前文本的收藏 / 移除动作（空白时禁用）、最近在前的收藏项列表（限定高度滚动、超宽省略、悬停显示全文）、空态说明与按类清空入口；每次展开按设置层当前列表重建；验证：手工核对 Tag 与正文两类浮层在「空列表、有收藏、超长文本、60 条满列表」四种状态下的显示与滚动
- [x] 3.2 APID / CTID 悬浮钮与浮层：为两列各加 18 DIP 悬浮选项钮（叠在输入框右缘内，不额外占列宽，可用性绑定 `FilterEnabled`），两列 TextBox 右内边距改为 `6,0,20,0`；新增同款浮层且只承载收藏区、不提供组合方式 / 大小写 / 排除开关；验证：手工核对悬浮钮位置不遮输入文字、窄窗裁剪行为不变、浮层内无开关项
- [x] 3.3 收藏动作接线：点击收藏 / 移除读取对应输入框当前文本，走设置服务并给出标明维度的状态栏反馈（含收藏文本），空文本提示不可收藏；操作后就地刷新收藏区与动作文案；验证：手工核对新增、取消、仅大小写不同取消、空文本拒绝四种路径，且反馈文案含维度名
- [x] 3.4 应用收藏：选择收藏项后写入对应维度的文本属性，沿用既有防抖自动生效；关闭浮层、焦点回到输入框、光标置于末尾；不改变组合方式 / 大小写 / 排除；验证：手工核对应用后结果集按防抖更新（不额外等待也不同步重建）、开关保持、焦点与光标位置
- [x] 3.5 清空收藏：四类分别清空，执行前弹既有模态确认窗口，确认后列表为空并落盘，取消零变化；验证：手工核对确认与取消两条路径，重启后清空状态保持
- [x] 3.6 高亮语义：选项钮高亮只表示该维度开关非缺省，收藏状态不进钮高亮（只在浮层内表达）；验证：手工核对开关改动时钮点亮、仅收藏不点亮
- [x] 3.7 双语文案：中文与英文目录同步新增收藏区标题、收藏 / 移除动作、空态、带维度的反馈与清空确认文案；验证：`LocalizationTests.KeySetsMatch`、`NoEmptyTranslations` 通过

## 4. 集成验证与合入

- [x] 4.1 全量测试与文档口径：运行 `dotnet test`（不可用则走 tstrun 反射 runner 并声明口径与已知跳过类别），相对基线无新增失败；新增文案断言按 `LocalizationService` 键取值比对（双语各一次），不使用硬编码中文断言；同批更新 `docs/TESTING.md` 的用例数与记录（主仓 `tests/logcat.Tests` 基线 932 不变，README 徽章与当前版本行不联动）；验证：测试输出全绿，文档数字与实测一致
- [x] 4.2 端到端手工核对：新增收藏后重启仍存在；四类收藏互不影响；应用收藏不改变开关；超 60 条淘汰最旧、读取时保留最近 60 条；单个非法条目不影响语言 / 主题 / 另一维度收藏；DLT 源不呈现 Tag 收藏区、logcat 源不呈现 APID / CTID 收藏区且数据仍保留；验证：手工逐条核对并记录结果（用户 2026-12-11 手测通过）
- [x] 4.3 wt 合入目标分支：把 `wt/next-filter-favorites` 合入 `master`；验证：`git log` 在 `master` 上可见本 change 提交，`git worktree list` 仍列出该 wt，主工作树干净（merge `3c96f98`）
