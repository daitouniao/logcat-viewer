# Tasks

## 1. worktree 与契约层基础

- [x] 1.1 建独立 worktree：分支 `wt/next-dlt-support`，标识记于本条（apply 时以 `git worktree list` 核对，标识不写本机路径）
- [x] 1.2 契约层补解析装载完成事件 `warnings[]`（`{ code, count }` 形状，JSON 缺字段安全，既有消费方零影响），含单测：`LogcoreWarningsParsingTests`（空数组 / 两已知码 / 缺字段 / 非法形状）
- [x] 1.3 `ColumnLayout` 参数化重构：常量类改为按列集实例构建，列 id → 默认宽 / 最小宽映射表（logcat 六列沿用现值），拖拽限位与正文列算法不变；改写既有 `ColumnLayoutTests` 为参数化形态并补 DLT 四列集断言（默认宽、最小宽、拖拽限位、正文列宽、持久化归一数量校验）

## 2. 列集随源格式接入

- [x] 2.1 描述符列集 → 宿主列布局的装配：装载收敛时按 `columns[]` 构建列布局实例，表头与自绘画布（`LogCanvas`）随实例渲染，行内容只填该格式具备字段、缺失字段留空；测试 `ColumnSetAdoptionTests`（logcat 六列 / DLT 四列表头与行内容 / 格式切换不残留）
- [x] 2.2 列宽持久化按源格式分键：设置键带格式维度，既有全局记录只读迁移为 logcat 键初值（不改写旧键，容错读取沿既有契约）；测试 `ColumnWidthFormatKeysTests`（同格式沿用 / 异格式互不覆盖 / 记录缺失回退默认 / 旧键迁移）
- [x] 2.3 过滤行结构化控件按列集排布：列集不含 pid / tid 列时不渲染对应输入框，其余控件按新列起点对齐；测试 `FilterRowColumnSetTests`（DLT 下无 PID/TID 控件且布局不错位 / 切回 logcat 恢复呈现）——摆放决策提炼为 `FilterRowLayout.PlaceFor` 纯函数，视图只套用

## 3. 过滤维度可用性

- [x] 3.1 `FilterController` 生效条件仅组装可用维度：未渲染维度不进入查询条件，tag / minute / level / 正文 / 仅看标记照常；测试 `FilterDimensionAvailabilityTests`（DLT 下正文过滤生效、复合标签命中、条件归一不含 pid/tid）

## 4. 进度阶段与解码警告

- [x] 4.1 `LoadProgressView` 增加 `Decoding` 阶段分支与本地化键，双语各「生成 + 断言」（`LangScope.InZh` / `InEn`）；测试 `LoadProgressStageDecodingTests`（落在 `LoadProgressTests` 内；next 本地化走注入双语字典 + 显式 SetLanguage，与进程区域无关）
- [x] 4.2 装载收敛处透出解码警告：已知码映射状态栏消息区一次性提示（两码各一条本地化文案），未知码忽略并记诊断日志，错误提示优先级更高、警告为空不提示；测试 `DecodeWarningsViewTests`（跳过计数 / 多类分别呈现 / 无警告不提示 / 警告数据缺失不阻断 / 错误不被覆盖）
- [x] 4.3 `DLT_DECODE_FAILED` 错误文案映射：装载错误机制新增该码映射（含失败位置参数），其余未识别码保持通用兜底，本地化键双语断言；测试 `DecodeFailureErrorTextTests`（解码失败含位置 / 未识别码回退通用）

## 5. 打开对话框过滤项

- [x] 5.1 打开文件对话框增加「日志文件 (*.log; *.txt; *.dlt)」过滤项并保留「所有文件」兜底，新增本地化键双语断言；测试随 4.x 本地化用例一并覆盖

## 6. 测试收口

- [x] 6.1 全量测试：C# `dotnet test`（或 tstrun 反射 runner，声明口径与已知跳过类别）；本地复现 CI 口径 `bash scripts/run-tests-en-us.sh`，全绿且相对基线无新增失败——口径：Next.Tests 457/457（release dll，含 DltFileLoadIT 4 用例）、主宿主 en-US 932/932（debug dll + test-proxy）
- [x] 6.2 手工冒烟：DLT 文件打开 → 四列呈现 → 正文 / 标签 / 级别过滤生效 → 解码期进度文案 → 损坏样本警告提示 → 切回 logcat 文件六列恢复——数据面已由 `DltFileLoadIT`（合成字节端到端：描述符四列 / 跳过警告 / 列内容 / 正文过滤）替代验证；UI 手工冒烟样本已生成于主树 `.tmp-test-temp/sample-dlt-smoke.dlt`（3 条日志 + 1 条损坏记录，不入库），2026-12-05 用户确认通过

## 7. 收尾

- [x] 7.1 wt 合入目标分支：`wt/next-dlt-support` 合入主分支（合入前置 = 6.1 / 6.2 完成；合入动作需当轮授权）——2026-12-05 merge acc5e3c 合入 master，wt 实现 590f383（24 文件 +1717/-121）
