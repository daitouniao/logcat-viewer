# 待办卡：next 壳接入 core 已落地能力（B-NEXT-01 ~ B-NEXT-03，已结项）与 UI 后续计划

- 状态：**B-NEXT-01 ~ 03 已结项；P1/P4 已落地，P2 core 前置已解除（UI 入口未做），P3 待排期**（2026-12-06 晚复核）
- 日期：2026-12-01 登记；2026-12-04 复核更新；2026-12-06 晚二次复核
- 验收结论：B-NEXT-01 / 02 / 03 均经对应 change 归档验收（见下）
- 关联笔记：`2026-12-04-CRASH-KIND-CONTRACT-ALIGNMENT.md`（崩溃类别三层分工，常驻参考）、`2026-12-06-NEXT-ALIGNMENT-GAP.md`（逐项差距与 A 批编号）

## 原三卡结项记录

### B-NEXT-01 导出结果集 —— 部分完成，残余并入新计划

- 标记行 / 选择行导出：已由 `next-export-rows`（2026-12-04 归档）落地——文件菜单两入口、区间快照取行、流式写盘原子替换、进度可取消、门控与双语。
- **残余**：「导出当前过滤结果集」未做。`next-export-rows` proposal 明文留给未来 change，届时评估接入 core 作业式导出（`logcore_query_export` 系已落地，`Next.Interop` 的 `LogcoreExportJob` 已完整封装并有测试覆盖，UI 未接）。并入下文计划项 P3。

### B-NEXT-02 启动维护与退出收尾 —— 已完成

已由 `next-startup-maintain`（2026-12-02 归档）落地：绑定 `logcore_startup_maintain` / `logcore_shutdown`，启动后台维护、退出 try/finally 收尾，失败降级为诊断日志。

### B-NEXT-03 实时采集 —— 已完成

依赖链全部落地：`rust-core-capture-read`（2026-12-01）、`next-adb-capture`（2026-12-03，取流/跟随/停止提升/另存）、`rust-core-live-filter` + `next-capture-live-filter`（2026-12-02 / 2026-12-04，采集期实时过滤与清空日志）。

## UI 后续计划（2026-12-04 盘点；2026-12-06 晚复核状态）

盘点口径：core 完整落地、UI 尚未接入，或被 core 缺口阻塞的能力。按「无阻塞程度 × 用户可感知」排序。

### P1 DLT 宿主收尾 —— 已落地

`next-dlt-support`（2026-12-05 归档）：列布局动态采纳 descriptor 列集、`Stage::Decoding` 映射、`warnings[]` 存宿主；DLT 字段面十一列由 `dlt-full-columns` 交付。

### P2 「只看崩溃」过滤入口 —— core 前置已全部解除，UI 入口未做

- **core①已落地**：`logcore-crash-filter`（已归档）交付 `crashKinds` 条件。
- **core②已落地**：`logcore-collect-crash-filter`（2026-12-06 归档）交付采集期崩溃条件下推（延迟判定 + 定稿回补），原「采集期拒绝崩溃条件」口径已作废。
- UI 侧（未做，对应差距笔记 A3）：过滤栏加崩溃类别筛选（多选 java / native / anr / tombstone，与既有条件组合），类别名与角标沿 `CrashBadge` 既有对照；采集期入口是否开放按新契约评审。

### P3 导出当前过滤结果集 —— 待排期（无 core 阻塞，对应差距笔记 A4）

core 作业式导出契约与绑定均已就绪（`LogcoreExportJob` 已封装事件轮询 / 终态 / 取消 / 释放，App 仍零引用），纯 UI 增量。core 另已交付 CSV/JSON/gzip/列选择（`logcore_query_export_with_options`，Interop 未绑），首发是否带格式选择待澄清。待澄清：入口位置（与「导出标记行 / 选择行」的菜单关系）、有过滤导结果集 / 无过滤导全文的语义（原 backlog 偏向 A）。

### P4 崩溃/统计概览面板 —— 已落地

`next-stats-crash-panel`（2026-12-06 归档）：四维分布 + 崩溃清单 + 类别筛选 + 条目定位，直接走 core `aggregate`/`crashes` 原语（无宿主全量扫描），进度 + 取消通道在位。错误聚类（同源崩溃归并）仍属长期方向，见 `BACKLOG-ERROR-CLUSTERING.md`。

### 可选小件（非缺口，产品决定）

- panic / `HANDLE_INVALID` 错误码区分文案（现统一显示 `Error.LoadFailed`）。
- core 新增崩溃类别时宿主跟进无强制机制（关联笔记 R4）：现状靠各宿主 change 与对照表测试手工同步；若后续类别频繁变动可考虑 core 侧名字导出（R7 枚举化，R18 可选符号机制已就绪）。

## 建议顺序（2026-12-06 晚更新）

1. **P3 整结果集导出**：无 core 阻塞，契约与绑定就绪，先做。
2. **P2 只看崩溃入口**：core 前置（含采集期下推）已全部解除，可立项。
3. 其余逐项差距与排序见 `2026-12-06-NEXT-ALIGNMENT-GAP.md` §5。

## 流程约束

- P2、P3 均改 UI 交互或跨层，须先建 OpenSpec change 评审。
