# DLT mtin 级别探针（mcp-blackbox-alignment tasks 0.2）

日期：2026-12-11 ｜ 门控判定：**证伪（机制层面）** ｜ 第 5 组任务闸停

## 问题

黑盒实测 DLT 文档 476,835 行中 459,889 行（96.4%）level 为空。假设：日志类消息的 MSIN mtin 半字节承载官方日志级别码（此前实测 3=warn、4=info），引擎只从子类型名映射级别，非 verbose 帧可能漏取 mtin → 拟加「mtin 级别码兜底」。

## 取证方式

本机无真实 .dlt 样本（沿 dlt-log-format 8.1 跳过先例），以合成字节探针取证（gen.rs 组包 + 解码器全链路），探针代码为临时代码，结论沉淀于本笔记。另以代码静态走读交叉验证。

## 结论（探针输出为解码器实际产线）

1. **无 UEH 记录的 wire 上不存在 MSIN 字节**。DLT 标准头为 HTYP+MCNT+LEN 四字节，MSIN 仅存在于扩展头（UEH）内。探针：无 UEH 组包 → 解码行类型/子类型段均为缺省占位 `-`。**此类记录的级别信息在 wire 上根本不存在，mtin 兜底无从谈起**。
2. **带 UEH 的日志类记录，现有子类型名路径已覆盖全部合法 mtin 值**。`mtin_name(mstp=0, mtin)` 把 mtin 0–6 映射为 off/fatal/error/warn/info/debug/verbose（与官方 dlt-daemon 级别表一致，3=warn、4=info），`subtype_level` 再映射为六级。探针逐值验证 mtin=0..6 全部产出预期级别名。**「mtin 级别码兜底」是零增量的空操作**——凡是 mtin 可得的记录，子类型名同样可得且已映射。
3. mtin=7（越界）子类型呈现为数字、级别为空；mstp=1（app-trace）级别为空——均为 spec 规定行为（非日志类级别为空）。

## 对 96.4% 缺失构成的解释（推测，待真实样本复核）

- 大头应为**无 UEH 记录**（级别无数据，不可修）与**非日志类记录**（spec 正确为空）；
- 文件中部分行带复合 tag「SENS/AJP8」（apid/ctid 需 UEH），说明文件混合两类记录；
- 真实样本的构成占比未取证（无样本）。若未来拿到样本，可用本文探针口径（mstp/mtin/UEH 分布统计）复核。

## 门控处置

- 第 5 组（mtin 级别映射扩展）整体闸停，不实施。
- dlt-decode 的 spec delta（MODIFIED「payload 分派与级别映射」）描述的兜底分支为不可达行为，属 change 内容变更，修订方案待用户拍板：偏向**删除整条 delta**（行为无变化，spec 不动），探针笔记随归档沉淀。
- 本 change 其余各组（错误信封 union 化、聚合维度扩展、描述面修正）不受影响，照常实施。
