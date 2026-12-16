# Tasks: copy-source-text

## 1 实施准备

- [x] 1.1 用户当轮明确授权免 worktree（AGENTS §2.3 豁免），本次在主工作树直接实施；实施前确认主工作树无未预期改动。验证：`git status` 无未预期改动。（已确认：主分支 master，仅 change 目录 untracked）

## 2 复制链路按源格式分派

- [x] 2.1 复制拼装入口按源格式分派：Logcat 格式源每行输出记录源文本原样（复用既有原文取值路径，行间换行连接，无序号、无分隔符、不转义），Dlt 格式源维持既有「序号 + 可见列分号拼装」逻辑不变；Ctrl+C 与右键「复制」两入口同口径。验证：`Next.Tests` 新增用例全绿——`CopyTests` 中 Logcat 源单行原样（与源行逐字符一致）、多行换行连接、正文含分号原样保留、崩溃行整行原文、Dlt 源既有拼装回归不变；状态栏「已复制 N 行」文案断言按 `LangScope.InZh` / `InEn` 双语各跑一遍（既有复制用例口径不变）。（完成：分派键用源描述格式轴 `ColumnLayout.IsDltFormat(SourceFormat)`；新增 `TableCopySourceFormatTests` 5 用例，`TableCopyBuilderTests` 旧 Logcat 拼装用例 2 条按新口径删除（由新类覆盖）、崩溃行用例改整行原文断言；复制面 14 用例全绿。「Status.Copied」文案机制与 key 未动，无新增本地化断言需求，既有基线覆盖。）

- [x] 2.2 描述面确认核查：核对 README.md 与 README.zh-CN.md——复制细节描述仅存在于旧壳「标记与导出」章节（与旧壳现状一致，不属本变更范围），next 复制无细节描述需更新。验证：两 README 核对结论在汇报中给出，无文件改动。（完成：README L59「复制原始文本或复制为表格行（Tab 分隔）」对应旧壳右键两项（frmMain 右键菜单现存），描述准确无需改动；README 快捷键表「Ctrl+C 复制选中行」口径中性仍成立；无文件改动。）

## 3 测试收口

- [x] 3.1 按测试口径跑受影响面：`Next.Tests`（Release）全量相对基线无新增失败；`logcat.Tests` 不涉及（复制为 next 宿主行为，旧壳未动）确认无需运行并说明口径。验证：报告口径数字与已知跳过类别（如走沙箱须按 TESTING.md 口径如实说明）。（完成：沙箱内 Next.Tests Release 全量总计 964 = 基线 961 + 新增 5 − 删除 2；失败 9 条（去重）全部命中 TESTING.md §3.5 next 面已知「导出清理/维护类」伪失败，无新增失败；普通终端复跑由用户按 ci-check 口径确认。`logcat.Tests` 未跑——旧壳未动，如实声明未验证不作为通过依据。TESTING.md next 基线 961 → 964 已同步。）

- [x] 3.2 spec 一致性核对：spec delta 中每个场景在实现或测试中可对应验证（尤其「Logcat 源复制不含序号与分隔符」「Dlt 源隐藏列不输出」两处），无场景无着落。验证：逐场景对照清单在汇报中给出。（完成：对照清单见汇报。）

## 4 收尾

- [x] 4.1 在主分支提交本次实施成果（commit message：`feat(next): 复制输出按源格式分派——Logcat 源源文本原样、Dlt 源维持拼装`；commit 属 git 写操作，须获当轮授权后执行）。验证：`git log` 可见提交，工作树干净。（完成：用户当轮指令「commit,归档,清理」授权，feat 提交代码 8 文件，change 产物随归档提交入库。）
