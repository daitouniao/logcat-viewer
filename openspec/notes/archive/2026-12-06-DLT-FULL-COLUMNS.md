# DLT 完整列支持 —— 探索记录（2026-12-05）

状态：已收敛为 change `dlt-full-columns`（proposal / specs / design / tasks 已出，待评审）。

## 1. 目标

把 DLT 源从现有四列（时间、级别、Tag、正文）扩展为完整列，并让这些列可用于过滤；落地范围限定 next 宿主与 MCP，主 WinForms 不动。

## 2. 现状取证

- 列集：DLT 固定四列由 `crates/core/src/descriptor.rs` 的 `DLT_COLUMNS` 组装；`openspec/specs/logcore/source-acquire` 明文写死该集合。
- 二进制解码：`crates/core/src/format/dlt/decode.rs` 读到存储头 ECU、标准头消息计数、扩展头 Noar 与会话，但除时间/级别/APID+CTID 复合 Tag 外均丢弃或不读；规范行只带 `[Tag] [type] [subtype]`。
- 导出文本直读：`crates/core/src/parse.rs` 的 DLT 导出分支已解析 10 个 token（相对时间、mcnt、ECU、APID、CTID、session、type、subtype、mode、nargs），只回填 Tag/级别/正文，其余丢弃。
- 行承载：`LineMeta`、`Payload`、页布局 v1（52 字节定宽 + 三张字符串表）均无 DLT 字段位；页布局有 Rust / C# / TS 三份编解码。
- 真实样本 `testdata/1.dlt` 首条可验证字段：ECU=MGUL、MCNT=77、Noar=1、APID=MON、CTID=CPUS、type=log、subtype=error；会话缺省。
- DLT 按既有契约不落 sidecar 索引缓存，也不走采集态 `Segment` 通道。

## 3. 方案比较

| 方案 | 结论 |
| --- | --- |
| 扩展规范行承载全部字段 | 采用：沿用「解码 → 文本 → 重解析」链路，复制/导出/MCP 文本一行即含全字段 |
| 规范行保持精简 + 结构化元数据旁路 | 不采用：需改解码产物协议与装载路径，改动更深 |
| 页布局 v2 固定字段 | 采用：与既有页头计数 + 定宽行 + 字符串表模式一致 |
| 通用 extras 映射 | 不采用：三端解码与测试复杂度明显更高 |
| DLT 元数据并入 sidecar | 不采用：DLT 不落 sidecar，扩列只会让所有非 DLT 缓存升版并增大体积 |

## 4. 已定决策

1. DLT 列集十一列：时间、ECU、会话标识、消息计数、Noar、Type、Subtype、APID、CTID、级别、正文；不保留复合 Tag 列。
2. 二进制解码保留 ECU / 会话 / 消息计数 / Noar，并写入规范行八段固定前缀；缺失字段用 `-`，无扩展头时 Noar 为 0。
3. 外部导出文本不改写原文，只把已有 token 回填为同一组元数据。
4. 页面缓冲升级 v2：页头 56 字节、行记录 80 字节；会话用数值 + 存在标志，其余新字段用字符串表引用；三份解码器显式校验版本。
5. DLT 元数据只驻内存（`Payload` 可选子结构），sidecar 格式与版本不变。
6. 过滤新增八个维度：字符串 `ecus` / `types` / `subtypes` / `apids` / `ctids`（沿用 tag 语义），数值 `sessions` / `messageCounters` / `noars`（精确集合）；缺失字段启用不命中、排除保留；负数拒绝。
7. next：十一列渲染，过滤行仍单行按列起点对齐；DLT 隐藏 PID/TID/Tag，新增八个条件输入。
8. MCP：`rows` / `context` 平铺八个字段；DLT 行省略 `pid` / `tid` / `tag`；`search` / `export` 描述补列新条件。
9. 复合 Tag 继续保留为行元数据，供引擎与 MCP 的 `tags` 条件使用；next 不呈现该列与控件。

## 5. 规范行形态

```
<时间> [ECU] [会话] [消息计数] [Noar] [APID] [CTID] [类型] [子类型] <正文>
```

解析要求：时间前缀 + 恰好八个方括号段 + 消息计数/Noar 为数字；正文从第八段之后开始。导出文本原文保持文件原值。

## 6. 影响面

- 引擎：DLT 解码、行解析、`Payload` DLT 子结构、页布局 v2、列集、过滤。
- next：Interop 页解码、列参数/表头/画布、过滤行与条件组装、双语文案。
- MCP：页解码、行记录映射、工具描述与描述断言测试。
- 文档：`docs/TESTING.md` 与 README 的用例数/徽章随用例变化同批更新；README 现未描述 DLT 支持范围。

## 7. 后续

- 由 `dlt-full-columns` 的 design 与 tasks 承接实施；本笔记在 change 归档时同批移入 `openspec/notes/archive/`。
- 未纳入：主 WinForms、FIBEX / non-verbose 全解析、时间列新增过滤、列显隐/排序、旧 DLT 列宽迁移。
