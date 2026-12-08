# logcore/source-acquire Specification

## MODIFIED Requirements

### Requirement: 警告计数

源描述 SHALL 携带警告计数集合：每个元素由警告码与计数组成，无警告时 SHALL 为空集合。警告计数 SHALL 在装载推进中累加并随描述快照更新，MUST NOT 用警告表达应当中断的失败（终态失败走错误事件或同步返回）。DLT 源 SHALL 使用警告码 `DLT_RECORD_SKIPPED`（损坏记录跳过数）与 `DLT_TRUNCATED`（单条超长跳过数），并 MAY 携带 DLT 解码失败诊断的细分原因码（只追加语义，见 DLT 解码诊断契约）；细分原因码 MUST NOT 改变聚合口径两码的计数语义；警告码集合为封闭集合，MUST NOT 出现既非聚合口径两码也非已声明细分原因码的其他警告码。非 DLT 源的警告计数 SHALL 为空集合。

#### Scenario: DLT 损坏计数随描述可读

- **GIVEN** 一个 `.dlt` 文件解码完成，其中跳过若干损坏记录
- **WHEN** 宿主读取源描述
- **THEN** 警告计数含 `DLT_RECORD_SKIPPED` 且计数与实际跳过数一致；无超长跳过时不含 `DLT_TRUNCATED`

#### Scenario: 无警告源为空集合

- **GIVEN** 一个 logcat 文本源装载完成
- **WHEN** 宿主读取源描述
- **THEN** 警告计数为空集合

#### Scenario: 警告不替代终态错误

- **GIVEN** 一个 `.dlt` 文件首条记录无法解析
- **WHEN** 获取失败
- **THEN** 失败经终态错误上报且不建立源，警告计数不承载该失败

#### Scenario: 细分原因码随描述可读

- **GIVEN** 一个 `.dlt` 文件解码完成，跳过的损坏记录含可归入细分原因码者
- **WHEN** 宿主读取源描述
- **THEN** 警告计数可含对应细分原因码条目且计数与实际出现次数一致，`DLT_RECORD_SKIPPED` 计数仍为损坏跳过总数，聚合与细分计数语义互不影响
