# Tasks

## 1. 工作树与基线

- [x] 1.1 在独立 worktree 中实施：分支名 `wt/dlt-typeinfo-encoding-fix`，标识 `dlt-typeinfo-encoding-fix`，路径按仓库同级 `logcat-wt/` 约定，以 `git worktree list` 定位（`git worktree add` 需当轮授权）；验证：`git worktree list` 能列出该分支且主工作树无改动
- [x] 1.2 在 worktree 内跑改动前基线：`cargo test -p logcore_core --lib dlt` 全绿并记录通过条数；验证：命令退出码为 0、无失败

## 2. 解码器改官方类型编码

- [x] 2.1 把 verbose 参数分派从 nibble 取类型改为官方位标志（BOOL `0x10` / SINT `0x20` / UINT `0x40` / FLOA `0x80` / STRG `0x200` / RAWD `0x400`），定长宽度改从 `TYPE` 低四位取值（1/2/3/4/5 → 1/2/4/8/16 字节）；忽略 SCOD 位（`0x38000`，dlt-daemon UTF8 字符串即 `0x8200`）；`ARAY/VARI/FIXP/TRAI/STRU` 任一置位按未识别降级 hex 并停止后续参数（防误析、不判损坏）；保留「先变长后定长、未知即降级并停止」结构并修正过时注释；验证：`cargo test -p logcore_core --lib dlt` 中 `decode_payload_dispatch_all_types` 与 `decode_extra_fields_in_bit_order` 通过
- [x] 2.2 字符串参数解码结果剥除尾部连续 NUL（中间 NUL 与换行不动），新增用例 `decode_strg_trailing_nul_stripped` 覆盖「长度含终止符」与「无终止符」两种输入；验证：该用例与 `decode_payload_dispatch_all_types` 通过

## 3. 合成器与测试夹具对齐

- [x] 3.1 合成器六类参数 TypeInfo 全部改官方编码（`str_param`→`0x200`、`sint_param`→`0x20|TYPE`、`uint_param`→`0x40|TYPE`、`floa_param`→`0x80|TYPE`、`bool_param`→`0x10`、`raw_param`→`0x400`），更新两条内部布局自测并新增 `gen_official_typeinfo_layout` 断言六类 TypeInfo 字面值；验证：该用例通过
- [x] 3.2 修正「未识别类型降级」夹具：把 `0x0F00`（新编码下含 STRG 位）换成 `0x0800`（官方 VARI 辅助位，本代不支持 → 降级），按新编码重算期望 hex，确认仍不判损坏；验证：`decode_unknown_param_type_degrades_to_hex` 通过
- [x] 3.3 把真实样本首条记录 144 字节（存储头 + 含 WTMS Extra 的标准头 + UEH + 单个 STRG 参数）以常量字节数组内嵌进 DLT 测试模块，新增 `decode_real_sample_strg_record` 断言完整解码行为：`2020-03-26 16:42:29.483000 [MON/CPUS] [log] [error] CPU usage in interval : 1.79257% iowait: 0% cpu since boot : 12.8926% Total thread cpu load : 1.09999%\n`（`\n` 为转义后字面两字符，正文不含尾部 NUL）；验证：该用例通过且断言逐字符相等

## 4. 集成核验与文档

- [x] 4.1 跑受影响类与全量 Rust 测试：`cargo test -p logcore_core --lib`，确认无新增失败，含 `source_tests` 的 `dlt_plan_commit_decode_full_flow`；验证：全绿且与基线相比仅新增本次用例
- [x] 4.2 用本地未入库探针跑真实样本：探针与样本均未跟踪、wt 内不存在——把主工作树的 `dlt_probe.rs` 临时复制进 wt 的 examples/ 目录（不提交），样本不复制、运行时传主工作树路径：`cargo run -p logcore_core --example dlt_probe -- <主仓>/testdata/1.dlt`，确认 `corrupt_skips=0`、247 条、前三条正文为文本而非 hex；验证：探针输出与预期一致（探针与样本均不纳入提交）
- [x] 4.3 更新 `docs/TESTING.md` §6 的 Rust 用例数与变更记录（用例数一变即更新），核对文档数字与实际运行结果一致；验证：文档数字等于 4.1 实测条数

## 5. 合入

- [x] 5.1 将 `wt/dlt-typeinfo-encoding-fix` 合入目标分支 `master`（`git merge` 需当轮授权），确认合并后 `cargo test -p logcore_core --lib dlt` 仍全绿；验证：`git branch --contains` 能看到 `master` 包含该分支提交

## Workflow follow-up

- 验收通过后按用户明确指示归档；归档时同批清除本 change 的 worktree。
- SINT / FLOA 忽略 MSBF 的端序缺陷不在本 change 范围，验收后另记 bug。
