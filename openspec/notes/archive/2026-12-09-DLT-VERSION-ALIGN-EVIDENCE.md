# 2026-12-09 DLT 版本位取证笔记（dlt-version-align）

> 状态：已定案（根因定位 + 官方取证完成，change `openspec/changes/dlt-version-align` 承接修复）
> 本文为探索取证留档，change 归档时同批移入 `openspec/notes/archive/`。

## 症状

用户报告一份真实 `.dlt` 文件解析失败：诊断文件显示 `DLT_SKIP_LAYER` 100+ 条、`rows 0`——整份文件无一条记录通过记录层校验。

## 诊断事件分析（真实样本，ECU 名保留、时间戳字节脱敏）

用户提供的诊断细节事件（两条）：

```json
{"offset":0,"reason":"DLT_SKIP_LAYER","declaredLen":72,"htyp":21,"ecu":"MOBI","mcnt":1,"header":"44 4c 54 01 [时间戳 8 字节] 4d 4f 42 49 15 01 00 48"}
{"offset":88,"reason":"DLT_SKIP_LAYER","declaredLen":69,"htyp":21,"ecu":"MOBI","mcnt":0,"header":"44 4c 54 01 [时间戳 8 字节] 4d 4f 42 49 15 00 00 45"}
```

推理链（按时间顺序，含被否定的假设）：

1. **假设一（MSBF 字节序反了）——被数据否定**：`htyp=0x15` 的 bit1=0（MSBF=0），按规范条文长度字段应小端解读。但事件一 offset=0、事件二 offset=88，`88 − 16（存储头）= 72 = declaredLen`——大端解读的声明长度与记录间隔逐条吻合（`16 + len` 官方语义：len 含标准头不含存储头）。**长度字段实际是大端**，MSBF 位是生成端乱置的，不是失败根因；core 的固定大端读法反而正确。
2. **假设二（长度公式差 4 字节）——被常量核实否定**：`STORAGE_HEADER_BYTES=16`，流层切分 `need = 16 + len`（88 = 16+72 ✓）与校验公式 `rec.len() == 16 + len` 完全自洽，无 16/20 混淆。
3. **定位根因——版本位**：`htyp = 0x15 = 0b0001_0101`，bit5-7（版本号）= 000，core 的 `htyp >> 5 != 1` 即拒 → 每条记录在此被判「记录层序校验失败」（事件字段 declaredLen/htyp/ecu/mcnt 全有值，与该触发点的字段填充形状吻合）。

## 官方取证（dlt-viewer master 分支，2026-12-09 抓取）

`qdlt/qdltfile.cpp` 索引构建逻辑（`git blob API` 取证，沙箱直连被拦）：

```cpp
// 版本位：未知版本一律默认 v1 布局继续，无任何拒绝分支
current_htyp = (unsigned char)cbuf[num];
version = (((unsigned char)cbuf[num])&0xe0)>>5;
if(version==1)      { lengthOffset = 2; }
else if(version==2) { lengthOffset = 5; }
else                { lengthOffset = 2;  // default
}

// 长度字段：固定大端（先读低字节再 <<8 | 高字节），不看 MSBF 位
message_length = (unsigned char)cbuf[num];            // low
...
message_length = (message_length<<8 | ((unsigned char)cbuf[num]));  // high
```

结论：官方对版本位的实际口径 = v1 走 v1 布局、v2 走 v2 布局、**其余任何值（含 0）默认按 v1 继续，从不拒绝**；长度字段固定大端与 core 现状一致。

## 与官方的完整差异清单（本 change 只修第一项）

| 差异点 | 官方 | core | 处置 |
|---|---|---|---|
| 版本位校验 | 未知版本默认 v1 继续，不拒绝 | `htyp>>5 != 1` 即拒 | 本 change 修复（对齐官方） |
| 长度字段字节序 | 固定大端 | 固定大端 | 已一致 |
| `DLT02` 魔数 | 支持（存储头 13 字节，无微秒） | 不支持（仅 DLT01/16 字节） | 已知差异，另行立项 |
| v2 布局 | 支持（`lengthOffset=5`） | 不支持 | 已知差异（与 dlt-official-alignment 的 Non-Goal 一致） |
| 「长度与实际不符」拒绝 | 索引按声明长度直接跳，无此校验 | 有（诊断细分码之一） | 保留——core 的诊断下钻设计，非本次范围 |

## 事实与猜测边界

- 事实：以上官方代码片段（2026-12-09 master 抓取）、诊断事件字节、`16+len` 间隔吻合。
- 猜测（显式标注）：生成端「把版本位与 MSBF 位都漏置」的具体成因未知——不影响修复口径（无论成因如何，官方行为是默认 v1 继续）。
- 无待澄清项。
