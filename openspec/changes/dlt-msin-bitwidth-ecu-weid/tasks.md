# Tasks

## 1. 准备

- [ ] 1.1 创建独立 worktree：分支 `wt/dlt-msin-bitwidth-ecu-weid`，路径按 `git worktree list` 定位（apply 开始时经用户授权创建；本条记录 worktree 标识，禁写绝对路径）。验证：`git worktree list` 出现该分支与目录
- [ ] 1.2 受影响用例盘点：grep 现有断言中含 `[error]`/`[warn]`/`[info]`/`[MOBI]`/msin 字节字面量的 DLT 用例，列出需同步期望的清单（design D4）；验证：清单落在本 tasks 下方备注

## 2. 位宽修正（logcore）

- [ ] 2.1 `decode_record` 的 mstp/mtin 提取改官方位宽（MSTP bits1–3、MTIN bits4–7），`gen.rs` 打包改 `mtin<<4`；测试用例：MSIN=0x51 → log/warn、MSIN=0x41 → info（对应 spec 场景）
- [ ] 2.2 受影响既有用例期望同步（按 1.2 清单逐条修正并复跑 dlt 模块全量）；验证：`cargo test -p logcore_core --lib format::dlt` 全过

## 3. ECU 现值（logcore）

- [ ] 3.1 `decode_record` 留存 WEID 字段值，ECU 现值 = WEID 优先、否则存储头；行内 ECU 段与 CTXT 映射键统一用现值；测试用例：含 WEID → NAV、无 WEID → 存储头、映射键联动命中与跨 ECU 不命中（对应 spec 场景）
- [ ] 3.2 CTXT 持久缓存不迁移旧键（design D3），补一条说明性断言或注释；验证：重新注册后重建命中

## 4. 描述面与文档联动

- [ ] 4.1 mcp 文案核查：`search`/`rows` 描述中 ECU 来源表述与新语义对齐，描述断言测试同步；mcp 代码/文案改动按部署冒烟流程收口（§2.7）
- [ ] 4.2 `docs/TESTING.md` 用例数联动；两 README 若有类型/级别或 ECU 列语义表述随打 tag 同步（不在本 change 内改）

## 5. 收口

- [ ] 5.1 全量测试收口并报告口径数字：`bash scripts/ci-check.sh` 四作业面（与本仓现行收口口径一致）；无新增失败方可交付
- [ ] 5.2 将 `wt/dlt-msin-bitwidth-ecu-weid` 合入 `master`（归档前置条件，归档前勾选关闭）

## Workflow follow-up

- 验收通过后按归档门禁执行：tasks 全关 + wt 已合入 `master`，用户明确指示归档后 `openspec archive` 并同批清除 worktree。
- **归档顺序依赖**：本 change 第三处 MODIFIED（「上下文注册缓存与长短名替换」）目标需求由 `dlt-ctxt-longname-cache` 的 ADDED 引入，须待其先归档后再归档本 change，否则 archive 拒绝。
