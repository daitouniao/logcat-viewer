# MCP 过滤与编码缺陷复核 —— 探索记录（2026-12-05）

状态：探索结论已收敛，**未立项 change**（用户决定先落笔记）。后续若要动 `logcore/encoding` 规范或 MCP 契约文案，需另起 change。

## 1. 起因

外部反馈了 6 条缺陷（B1/B2 过滤与 regex、B6 编码判定、B7 DLT 负载编码）。本轮用运行中的 MCP 服务端逐条复现，结论为：**B6、B7 成立；B1、B2 不成立**，但 B1/B2 指向的两处**披露缺陷**成立。复现环境为已部署的 MCP 服务端与其 `vendor/logcore.dll`。

## 2. 复现方法

- 样本：`testdata/gbk_sample.log`（GBK，全中文正文）、`testdata/gbk_late_chinese.log`（前段纯 ASCII、尾段 GBK 中文）、`testdata/gbk_payload.dlt`（DLT，首条 GBK 负载）。
- 手段：`list`（带 `path` 打开文档）、`rows`（读行）、`search`（`mode: "count"`，逐类过滤条件）。

## 3. 复现事实

| 文档 | 查询 | 结果 |
| --- | --- | --- |
| `gbk_sample.log`（23 行，Gbk） | `{"levels":[6]}` | 1 命中 |
| 同上 | `{"pids":{"values":[1201]}}` | 13 命中 |
| 同上 | `{"tids":{"values":[1210]}}` | 2 命中 |
| 同上 | `{"minutes":[0]}` / `{"minutes":[59]}` | 23 / 0 |
| 同上 | `{"msg":{"mode":"regex","values":["com\\.example\\.app"]}}` | 4 命中 |
| 同上 | `{"msg":{"mode":"regex","values":["[0-9]{2}"]}}` | 12 命中 |
| 同上 | `{"msg":{"mode":"regex","values":["不存在|启动进程"]}}` | 1 命中 |
| 同上 | `{"levels":{"values":[6]}}` | 报错 InvalidArg |
| `gbk_late_chinese.log`（1402 行，被判 Utf8） | `{"levels":[6]}` | 0 命中，**无错误**（该文档全为 level 3） |
| 同上 | `{"pids":{"values":[1200]}}` | 1402 命中 |
| 同上 | `{"msg":{"mode":"regex","values":["filler\\s+line\\s+\\d+"]}}` | 1400 命中 |
| 同上 | `{"msg":{"mode":"regex","values":["\\d{2}:\\d{2}\\.\\d{3}"]}}` | 0 命中 |
| `gbk_payload.dlt`（3 行，Utf8） | `{"levels":[6]}` | 1 命中（第 3 条记录 level 6） |
| 同上 | `{"msg":{"mode":"regex","values":["\\d{4}-\\d{2}-\\d{2}"]}}` | 0 命中 |
| 同上 | `{"timeRange":{"from":"12-02 00:00:00.000","to":"12-02 23:59:59.999"}}` | 报「无有效匹配条件」 |

## 4. 结论与定性

### B6 —— 成立，严重，且是设计级缺陷

`crates/core/src/encoding.rs` 的 `SAMPLE_BYTES` 固定 64 KiB，`detect` 只看文件头窗口。`gbk_late_chinese.log` 头部为纯 ASCII（合法 UTF-8）→ 判 `Utf8`；尾段 GBK 字节随后被 `Utf8` 的 lossy 解码替换为 U+FFFD。实测末两行正文全为替换字符，中文关键词必然搜不到。

要点：这不是实现走样，`openspec/specs/logcore/encoding` 的「文件源编码判定」「编码判定规则」两条 Requirement 明文写死"判定样本 MUST 为文件头部固定大小的窗口""判定 MUST 只依据窗口样本，文件其余部分不参与"。修复 = 改 spec + 改引擎，属较大改动，必须走 OpenSpec change。

候选修法（未决）：

| 方案 | 做法 | 代价 | 漏判 |
| --- | --- | --- | --- |
| A 多窗口采样 | 头 + 尾 + 中段各取窗口，任一判 GBK 即 GBK | 低 | 尾部恰为合法 UTF-8 时仍可能漏 |
| B 延迟判定 | 首次遇非法字节再触发一次全文件判定 | 中，且与"装载开始后编码轴不变"冲突 | — |
| C 双编码兜底 | `Utf8` 源内对 U+FFFD 连续区按 GBK 二次解码 | 高（需贯穿索引/过滤/导出保留字节偏移） | 混合编码语义不清 |
| D 显式编码覆盖 | 宿主可指定编码，默认仍自动判定 | 最低 | 需人工介入 |

倾向 D + A 组合：D 立刻止血，A 覆盖"前段纯 ASCII"这个真实设备场景。

### B7 —— 成立，属能力边界，不作为缺陷修

`gbk_payload.dlt` 打开后编码轴为 `Utf8`，首条 GBK 负载渲染为替换字符，ASCII 负载行正常。DLT 走独立二进制解码路径、不经 `Encoding::detect`，`crates/core/src/descriptor.rs` 与 `logcore/encoding` 的「本地解码源不执行编码判定」一致；DLT 规范约定 payload 为 UTF-8/ASCII，实现无偏离。建议在 MCP 侧写明"DLT 负载恒按 UTF-8 解释，设备侧若写本地编码需先转码"，避免再被当成 bug 报。

### B1 —— 不成立；真实机制是「形状两套 + 报错不指字段」

引擎 `FilterExpr` 口径：`levels` / `minutes` / `crashKinds` 为纯数组，`pids` / `tids` / `tags` / `msg` 为 `{"values":[...]}` 对象。给 `levels` 喂 `{"values":[6]}`（或给 `pids` 喂 `[6]`）反序列化失败 → InvalidArg。若测试脚本对所有字段统一用 `{"values":[...]}`，levels/minutes 必然全挂，看上去即"数值过滤全废"。

各文档实测均无 InvalidArg（GBK 源、DLT 源、误判编码的 GBK 源都是正常计数或 0 命中）。

**披露缺陷（真）**：InvalidArg 只回 `Logcore operation failed (engine code 6 InvalidArg)`，既不指字段名、也不说期望形状，上层无法自我纠正，把"用错形状"误判为"功能不存在"。

### B2 —— 不成立；真实机制是「msg 只扫正文」

`msg` 列不含时间戳、级别、tag 前缀——时间在 time 列、级别在 level 列。故 `\\d{2}:\\d{2}\\.\\d{3}` 这类"匹配时间戳"的模式必然 0 命中，与 regex 引擎能力无关。实测转义、字符类、`{n}`、交替、`\\s`、`\\d+` 全部正常（`filler\\s+line\\s+\\d+` 命中 1400）。

**披露缺陷（真）**：MCP 工具描述写了"`msg` 不扫 tag 列"，但没写"也不含时间戳/级别前缀"，上层自然得出"regex 不支持 `\\d`"的错误结论。

### 附带发现 —— 时间区间过滤双断

`timeRange` 在引擎侧已实现（`FilterExpr` 含该字段），但 MCP 服务端 `search.ts` 的 `hasValidCondition` 白名单不认识它 → 直接报「无有效匹配条件」。属服务端与引擎口径漂移，与已归档的 `mcp-filter-contract-align` 同类。

### 附带发现 —— 部署漂移（阻塞验证）

已部署 MCP 的 `vendor/logcore.dll` 为当日 07:54 构建，字符串探针显示**不含 `timeRange`**，即早于当日 22:08 的时间区间过滤提交与 20:52 的正文匹配自动机重构；而服务端 `dist` 是当日 22:18 重新部署的——服务端新、引擎旧。另一套部署目录的引擎更旧，连 `crashKinds` 都不含。两套部署口径不一致，任何"契约声明 vs 线上表现"的比对都建立在过期 dll 上，**B6 等修复的验证必须先重建并重新部署引擎**。

## 5. 未决事项

1. B6 修法选 A / B / C / D 哪条（或组合），是否同时放开"宿主显式指定编码"。
2. `timeRange` 是否补进 MCP 服务端有效条件白名单与工具描述。
3. InvalidArg 是否改为携带字段名与期望形状（需与引擎错误码 `field` 约定对齐）。
4. `msg` 列语义（不含时间戳/级别前缀）如何在工具描述与 spec 中写明。
5. DLT 负载编码边界是否写进 `mcp/log-access` 或工具描述。

## 6. 下一步

本笔记不立项。若推进，按仓库流程另起 OpenSpec change：`logcore/encoding` 的 spec delta（改判定样本口径）+ `mcp/log-access` / `mcp/server-shell` 的披露文案 + 服务端白名单与错误信息改造；实施前先完成引擎重建与部署。
