# Tasks — mcp-blackbox-alignment

- [x] 0.1 建立 apply worktree：分支 `wt/mcp-blackbox-alignment`，worktree 标识 `mcp-blackbox-alignment`（路径以 `git worktree list` 定位），本条记录标识后开始实施
- [x] 0.2 探针取证（D4 门控）：以黑盒 DLT 样本或合成样本统计日志类记录的 mstp/mtin 分布与「级别缺失行」的相关性，证实 mtin 半字节承载可用日志级别码则记入 `openspec/notes/2026-12-10-DLT-MTIN-LEVEL-PROBE.md` 并放行第 5 组任务；证伪则笔记记录结论、**暂停实施并停下等用户确认** dlt-decode delta 的修订（修订属 change 内容变更，须用户拍板后才继续），其余各组任务不受影响
- [x] 0.3 契约单测先行：在契约测试中固化「错误信封过出参模式」断言（红——当前 union 未实现）与「CONTRACT_VERSION 为 0.4.0」断言

## 1. 错误信封纳入出参模式（mcp）

- [x] 1.1 在契约实现处新增共享错误信封 schema（错误码取值集合 + 错误描述），供全部工具出参模式引用
- [x] 1.2 各工具出参模式改为「成功形状或错误信封」任一匹配声明（search / rows / list / context / marks / export / summarize / crashes / info——info 同样纳入，壳层异常兜底路径同样产出错误信封），共享形状单点派生，不逐工具复制
- [x] 1.3 壳层失败出口以共享信封 schema 做防御性自校验，信封形状漂移时显式报错；成功路径校验语义不变
- [x] 1.4 `CONTRACT_VERSION` 递增至 0.4.0，契约注释记录本次变更（出参模式声明放宽，向后兼容增量）
- [x] 1.5 测试：`test/server.test.ts` 与 `test/contract.test.ts` 补错误路径用例——每类失败（TOOL_FAILED / TOOL_DOC_NOT_FOUND / TOOL_FILE_NOT_FOUND / TOOL_FORMAT_UNSUPPORTED / TOOL_CANCELLED 等）返回体通过该工具出参模式校验；0.3 的红转绿；工具入参 schema 拒绝未知键等既有用例不回归

## 2. 聚合维度扩展（core）

- [x] 2.1 引擎聚合维度枚举新增 ecu / apid / type 三变体，计数复用既有取值 + 缺失桶机制（文本型，与 tag 同型；ECU 取存储头来源标识、APID 取扩展头应用标识、type 取消息类型名）
- [x] 2.2 core 单测：三个新维度的计数、缺失项独立成项、非 DLT 行全归缺失项、计数之和等于结果集行数、非法维度拒绝（沿 `aggregate.rs` 既有用例形态扩展）
- [x] 2.3 引擎聚合 spec 对齐核对：`logcore/aggregation` delta（七维度）与实现一致，`logcore_query_aggregate` 请求 JSON 口径不变（FFI 零改动核对，有出入在汇报中记录）

## 3. 聚合维度扩展（mcp）

- [x] 3.1 `summarize` 入参维度枚举扩容为七种，`groupBy` 与工具描述同步（新增维度取值说明 + 非 DLT 行归缺失项说明）
- [x] 3.2 mcp 测试：新维度经 manager 聚合链路返回计数（e2e 夹具 + DLT 合成样本覆盖缺失项），入参 schema 对不支持维度拒绝、未知键拒绝不回归

## 4. 对外描述面修正（mcp）

- [x] 4.1 search 描述：首句前置「msg 只扫消息体、搜 tag 用 tags 条件」；补 ecus（存储头 ECU）与 apids / ctids（扩展头标识）语义区分句、tag 列为 APID/CTID 复合值说明
- [x] 4.2 search / summarize 描述：补 DLT 时间基准句（timeRange 按行内时间填写，存储头时间不做时区换算）；list 与 info 描述核对「不存在的路径 / 非文本文件 / 契约信息」等口径句已明示（缺则补）
- [x] 4.3 描述断言测试同步更新：上述文案改动逐一以显式断言固化（沿 mcp-tool-docs-sync 口径），`test/tool-schema-surface.test.ts` 覆盖新枚举与新描述句

## 5. DLT 级别映射扩展（core，0.2 证实后执行）——已取消

- [x] 5.1（已取消，2026-12-11 用户拍板）0.2 探针证伪：无 UEH 记录 wire 上不存在 MSIN 字节（标准头仅 4 字节），UEH 日志帧 mtin 0–6 已全部经子类型名路径映射——「mtin 兜底」零增量，级别映射维持现状；dlt-decode delta 整体删除
- [x] 5.2（已取消，随 5.1）

## 6. 测试与收口

- [x] 6.1 Rust 全量测试（cargo test；TMP/TEMP 指仓库内 `.tmp-test-temp` 的沙箱绕过配方照旧），报告口径数字
- [x] 6.2 mcp 全量测试（npm test，LOGCORE_LOGCORE_DLL 指引擎 dll 启用 e2e），报告口径数字
- [x] 6.3 C# 与 Next 全量回归（dotnet test 主树口径），确认无新增失败
- [x] 6.4 按 AGENTS.md §2.7 从 wt 部署：备份 `dist.bak-YYYYMMDD` → `npm run build` 同步 → 冒烟（工具清单齐全 + 新描述文案显式断言 + 错误路径返回体过出参模式断言 + SEP-2106 wrap 实证结论记录）；引擎改动同步 `vendor/logcore.dll` 并注明构建 profile
- [x] 6.5 黑盒客户端错误路径复测（验收环节）：用户无黑盒环境（2026-12-11 确认），人工复测跳过；错误路径行为由部署冒烟覆盖——6 类错误路径（非法 regex / 空 query / 越界 levels / 不存在路径 / anchor 越界 / rows start:0）断言返回错误信封而非协议错误，冒烟 31/31 全过
- [x] 6.6 全量 CI 同口径验证（cargo build + run-tests-en-us.sh），全绿后待 wt 合入
- [x] 6.7 wt 合入主分支（`git merge wt/mcp-blackbox-alignment` → master `a3304a8`），tasks 勾选及时提交

## Workflow follow-up

- 用户验收后归档：`openspec archive mcp-blackbox-alignment`，同批归档探针笔记（0.2 产物移 `openspec/notes/archive/`）与 worktree 清除
