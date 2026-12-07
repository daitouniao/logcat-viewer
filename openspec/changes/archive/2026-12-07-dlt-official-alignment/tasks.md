# Tasks

- [x] 0.0 建立本 change 专属 worktree：分支 `wt/dlt-official-alignment`，标识 `dlt-official-alignment`（路径以 `git worktree list` 定位，按仓库同级 wt 目录约定存放）
- [x] 1.1 合成样本生成器补用例（gen.rs）：TRAI 文本负载、VARI+STRG、VARI+SINT（名+单位）、VARI+BOOL、VARI+RAWD、VARI+TRAI（TRAI 分支忽略 VARI，名字字节按字符串内容读入）、FIXP+SINT（描述字段按 TYLE 宽度）、ARAY|SINT、STRU|UINT、SINT/FLOA 的 MSBF 大端、FLOA TYLE_8BIT（hex 呈现）、无类型位（损坏）、仅辅助位置位（ARAY/VARI/STRU 单独，损坏）、TYLE 非法 0/6/7（损坏）、FIXP 单独置位（损坏）各一；验证 `cargo test -p logcore-core` 现有用例全绿（新用例在 1.2 前仅生成不解析断言）
- [x] 1.2 解析测试先行（decode tests）：按 spec 新场景写断言——TRAI 按文本呈现且不停止后续参数、VARI 附加字段被消费且正文只含参数值（含 BOOL 只消费名）、ARAY/STRU 忽略位按基本类型解析、多类型位取优先序命中分支、FIXP+SINT 消费描述字段后数值照常解析、FLOA 非常规宽度按对应宽度 hex、SINT/FLOA MSBF 大端正确、无类型位/TYLE 非法/FIXP 单独置位判损坏计损坏跳过、Noar 超实判损坏；验证：跑测试应红（现实现未支持）
- [x] 2.1 实现 `parse_verbose_params` 官方 if 链分派（D1）：优先序 STRG > BOOL > SINT|UINT > FLOA > RAWD > TRAI，多类型位取首个命中；VARI 名字段无条件消费、数值类再消费单位（D2）；FIXP 整数分支消费描述字段；TRAI u16 长度 + 文本；ARAY/STRU 位掩掉；无法解析（无类型位/TYLE 非法/字节不足）返回 None 判损坏（D4）；验证：1.2 全部用例转绿
- [x] 2.2 SINT/FLOA 端序修复（D6）：按标准头 MSBF 位选择端序，与 UINT 既有实现同构；验证：MSBF 用例绿
- [x] 2.3 修正 noar 超实场景注释并清理 AUX_BITS 相关误导性注释（行为不变，与 spec「参数声明个数超出实际判损坏」对齐）；验证：`cargo test -p logcore-core` 全量绿
- [x] 3.1 全量验证（CI 口径）：`cargo build` + `bash scripts/run-tests-en-us.sh` 全绿；DLT 相关既有测试（DltFileLoadIT 等宿主 IT）无回归；gen.rs 既有用例随新口径调整后全绿
- [x] 4.1 spec 与行为一致性核对：逐条 spec 新场景对照实现与测试名清单（TRAI/VARI/ARAY/STRU/多类型位/FIXP/MSBF/非常规宽度/无类型位/TYLE 非法/Noar 十一项），确认无描述漂移；验证：核对清单入本任务备注
  - 核对结论（2026-12-07）：十一项全部对应无漂移——① TRAI 文本直读 `decode_trai_text_param_and_continues`；② VARI 消费 `decode_vari_extra_fields_consumed`（STRG/SINT+单位/BOOL/RAWD 四形态，附加字段不进正文）；③ VARI+TRAI 例外 `decode_vari_on_trai_ignored`（VARI 门控排除 TRAI，名字节按 TRAI 长度语义）；④ ARAY/STRU 忽略 `decode_aray_stru_flags_ignored`；⑤ 多类型位优先序 `decode_multi_type_bits_priority_strg`（match guard 序 STRG>BOOL>SINT|UINT>FLOA>RAWD>TRAI）；⑥ FIXP 描述字段 `decode_fixp_sint_consumed`（TYLE 1/2/3→4B、4→8B、5→16B）；⑦ MSBF 端序 `decode_msbf_sint_floa_big_endian`（SINT/FLOA 按 msbf 大端，UINT 既有）；⑧ 非常规宽度 hex `decode_numeric_odd_width_hex`（FLOA 1/2/5 号与整数 TYLE5 → 对应宽度 hex 不判损坏）；⑨ 无类型位判损坏 `decode_no_type_bits_corrupt`（全零/仅 ARAY/仅 VARI/仅 STRU/FIXP 单独）；⑩ TYLE 0/6/7 判损坏 `decode_tyle_invalid_corrupt`；⑪ Noar 超实判损坏 `decode_noar_exceeds_actual_corrupt`。另 gen 布局断言 `gen_aux_bits_layout` 锁构造器口径。
- [x] 4.2 对外描述面核查：MCP 工具描述与两 README 确认无 DLT 参数级描述需同步（预期无涉）；验证：核查结论记录
  - 核查结论（2026-12-07）：MCP 描述面仅有 DLT 列级语义（十一列平铺），无参数级（TRAI/VARI/FIXP/ARAY/STRU/TypeInfo）文案；两 README 无 DLT 解码行为描述。均无涉，无需同步。
- [x] 5.1 wt 合入 master：`git merge wt/dlt-official-alignment`（目标分支 master）
- [x] 5.2 部署副本引擎同步（用户拍板）：wt 合入后以 release profile 构建 `logcore.dll`，备份部署副本原 `vendor/logcore.dll` 为 `.bak-YYYYMMDD`（不覆盖）后同步，冒烟验证 DLT 样本 rows 输出（解析文本取代 hex 降级）；汇报注明 dll 来源 profile
  - 结论（2026-12-07 22:20）：wt 构建 release（engineVersion 0.1.9-pre1）→ 备份 vendor/logcore.dll.bak-20261207 → 同步 3361280 字节；冒烟 4/4——工具清单 9 项齐全、list 打开 testdata/1.dlt 247 行、rows 首条 STRG 解析文本「CPU usage in interval : 1.79257%…」（非 hex 降级）、正文无 hex 降级块；abi 自省 capabilities 含 queryAggregate
- [x] 5.3 汇报测试口径与遗留（含真实样本回归建议：用户取得新 .dlt 样本后重测「解码失败」场景，本 change 不承诺消除该症状）
  - 测试口径：dlt 模块 36/36（+10 新用例）；logcore_core 962 过 / 6 沙箱伪失败（proxy 子进程类，主树同款复现，非本 change 引入）；CI 口径 cargo build + en-US 932/932 全绿

## Workflow follow-up

- 用户验收通过后：`openspec archive dlt-official-alignment`（随归档授权 wt 清除）
- 真实 .dlt 样本到手后跑探针回归（`.tmp-test/dlt-probe/` 仍可用），验证「合法记录被判损坏」是否消除
