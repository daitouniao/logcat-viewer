# Tasks: rgsearch-gbk-large-file

## 1. 实施位置

- [x] 1.1 直接在主工作树实施（用户当轮明确指示不使用 worktree）；目标分支 `master`，无需额外合入

## 2. 取证（已完成，结论见 design）

- [x] 2.1 复现：构造 6 个受控样本（小 GBK / ASCII 头 70 KB + GBK / 窗口内坏字节 / 跨头干净 GBK / ASCII 头 60 KB + GBK / 窗口外坏字节），经 MCP 实测命中数、`encoding` 标注与文本
- [x] 2.2 判别：以旧/新 dll 对照 + 判据复刻，区分出三条独立缺陷（A 头部 ASCII 判否 / B 窗口外坏字节致整读失败 / C 窗口内坏字节致探测判否）
- [x] 2.3 结论写回 design.md（旧/新对照表 + 三条根因），据此确定修复方案与契约形态（MODIFIED）

## 3. 修复

- [x] 3.1 探测判据（根因 A）：按块扫描越过纯 ASCII 前缀，到首个非 ASCII 字节起取判定窗口；窗口为合法 UTF-8 判否；EOF 全 ASCII 判否
- [x] 3.2 探测容忍个别非法字节（根因 C）：窗口宽松解码后替换字符 ≤ 2 个不否决判定，超过判否
- [x] 3.3 转码健壮性（根因 B）：整读解码不再「全或无」，保留解码结果（替换字符）并保持编码标注
- [x] 3.4 上限收敛：探测与转码共用 256 MB 上限，超限统一「不转码、不标注、不报错」；上限以 `probe_is_gbk_with_limit` 参数化，便于小上限覆盖降级分支
- [x] 3.5 描述披露：`rgsearch` 工具描述加一句「GBK 探测 256 MB 上限、超限不标注」；情报点断言补一条；描述体积上限常量 3800 → 3900

## 4. 契约与既有用例

- [x] 4.1 复核既有用例：`raw_search_gbk_invalid_sequence_stays_lossy`（无 CJK 样本）在新判据下仍判否、仍不标注，保持不变；新增「探测判是 + 坏字节」用例覆盖新语义
- [x] 4.2 复核主规范 MODIFIED 后的《非 UTF-8 文本编码探测》与实现逐条对应（含超限降级、真 UTF-8 不误判、BOM/二进制不变）

## 5. 测试

- [x] 5.1 Rust 单测：ASCII 前缀 + GBK 正文命中并标注；尾部个别非法字节仍命中并标注；跨 64 KB 头干净 GBK 命中；上限参数化降级；既有 GBK/UTF-8/二进制用例不回归（`cargo test -p logcore_core raw_search` 68 过）
- [x] 5.2 `mcp` e2e：ASCII 头 + GBK 样本经 `rgsearch` 真实链路验证命中、`encoding` 标注与文本可读（e2e 17 过）
- [x] 5.3 全量回归：Rust 串行（core 1211 过 / cabi 78 过，另 2 ignored）+ `mcp` 全量 559/559 零跳过（逐文件并发 2 口径，引擎 e2e 启用）；用例数变化已同批更新 `docs/TESTING.md` 与双 README

## 6. 收口

- [x] 6.1 `openspec validate rgsearch-gbk-large-file --strict` 通过
- [x] 6.2 从工作树构建部署并冒烟：dist 备份 `dist.bak-20261226-1049`、vendor 换 release dll（4,805,120 B，旧版留 `logcore.dll.bak-20261226-1049`）；全量实例与仅检索实例冒烟均通过；部署位 6 个 GBK 样本端到端全部命中并标注
- [x] 6.3 清理取证残留（`.tmp-test/gbk-probe`、临时脚本与日志已删；保留长期测试目录）
- [x] 6.4 确认工作区改动与 tasks 一致（不使用 worktree，无分支合入动作）
