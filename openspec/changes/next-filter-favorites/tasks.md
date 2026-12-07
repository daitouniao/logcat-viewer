# Tasks

## 1. 前置与 worktree

- [ ] 1.1 在独立 git worktree 中实施本 change：worktree 标识 = 分支 `wt/next-filter-favorites`（路径以 `git worktree list` 定位，禁写本机绝对路径），目标分支 `master`；验证：`git worktree list` 列出该分支，主工作树 `git status` 保持干净
- [ ] 1.2 复核 design 与本 change 一致：D1–D11 无「待拍」标记，无未决 Open Questions；验证：通读 `design.md`，决策与两份 spec delta 无冲突

## 2. 设置层与收藏纯逻辑

- [ ] 2.1 设置模型与容错读写：设置模型与读取 DTO 增加 Tag / 正文收藏两个可选字符串数组键；读取按原始 JSON 逐项过滤（非数组整键作废、非字符串与空白条目丢弃、大小写不敏感去重、截断到 60）；保存只写已识别键；验证：`FilterFavoritesTests.LoadsFavoritesFromSettings`、`MissingFavoriteKeysYieldEmpty`、`IgnoresInvalidFavoriteEntries`、`TruncatesOverlongFavoritesOnLoad`、`SavesFavoritesRoundTrip`、`FavoriteSavePreservesOtherSettings`，且 `SettingsStoreTests` 既有用例仍通过
- [ ] 2.2 收藏归一化与切换纯逻辑（无 UI 依赖）：trim、拒绝空值、大小写不敏感去重且保留列表中最靠前一条、新增插到最前、超过 60 条从尾部淘汰、切换时已存在则移除；验证：`FilterFavoritesTests.TrimsAndDropsBlank`、`DedupesCaseInsensitiveKeepingFirst`、`CapsAtSixty`、`ToggleAddsNewestFirst`、`ToggleRemovesExistingCaseInsensitive`、`ToggleRejectsBlank`
- [ ] 2.3 设置服务收藏入口：提供两类收藏只读视图、收藏 / 取消收藏、按类清空；每次变更整体落盘且不清除其他设置；持久化不可用时仅在内存生效；验证：`FilterFavoritesTests.MutationsPersistAcrossReload`、`ClearSeparatesTagAndMessage`、`SessionOnlyKeepsFavoritesInMemory`，且 `NextSettingsService` 既有语言 / 主题 / 最近文件 / 列宽用例仍通过

## 3. 选项浮层接线与文案

- [ ] 3.1 收藏区 UI：在 Tag / 正文既有 aA 浮层内追加收藏区——当前文本的收藏 / 移除动作（空白时禁用）、最近在前的收藏项列表（限定高度滚动、超宽省略、悬停显示全文）、空态说明与按类清空入口；每次展开按设置层当前列表重建；验证：手工核对 Tag 与正文两类浮层在「空列表、有收藏、超长文本、60 条满列表」四种状态下的显示与滚动
- [ ] 3.2 收藏动作接线：点击收藏 / 移除读取对应输入框当前文本，走设置服务并给出「已收藏 / 已移除收藏 / 内容为空不可收藏」反馈；操作后就地刷新收藏区与动作文案；验证：手工核对新增、取消、仅大小写不同取消、空文本拒绝四种路径
- [ ] 3.3 应用收藏：选择收藏项后写入对应文本属性，沿用既有自动生效；关闭浮层、焦点回到输入框、光标置于末尾；不改变组合方式 / 大小写 / 排除；验证：手工核对应用后结果集更新、开关保持、焦点与光标位置
- [ ] 3.4 清空收藏：两类分别清空，执行前弹确认，确认后列表为空并落盘，取消零变化；验证：手工核对确认与取消两条路径，重启后清空状态保持
- [ ] 3.5 双语文案：中文与英文目录同步新增收藏区标题、收藏 / 移除动作、空态、反馈与清空确认文案；验证：`LocalizationTests.KeySetsMatch`、`NoEmptyTranslations` 通过

## 4. 集成验证与合入

- [ ] 4.1 全量测试与文档口径：运行 `dotnet test`（不可用则走 tstrun 反射 runner 并声明口径与已知跳过类别），相对基线无新增失败；同批更新 `docs/TESTING.md` 的用例数与记录；验证：测试输出全绿，文档数字与实测一致
- [ ] 4.2 端到端手工核对：新增收藏后重启仍存在；两类收藏互不影响；应用收藏不改变开关；超 60 条淘汰最旧；设置文件含非法收藏条目时应用正常启动且其他设置不受影响；验证：手工逐条核对并记录结果
- [ ] 4.3 wt 合入目标分支：把 `wt/next-filter-favorites` 合入 `master`；验证：`git log` 在 `master` 上可见本 change 提交，`git worktree list` 仍列出该 wt，主工作树干净
