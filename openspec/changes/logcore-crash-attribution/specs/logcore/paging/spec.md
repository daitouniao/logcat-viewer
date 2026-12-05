# Spec Delta

## ADDED Requirements

### Requirement: 崩溃头判定

崩溃头 SHALL 是携带崩溃标记的记录行：Java 头行正文含 `FATAL EXCEPTION:` 且其后至多 3 行内存在 `Process: <包名>, PID` 行；Native 头行正文含 `signal <数字> (SIG<名称>)` 且信号名在白名单内；ANR 头行正文以 `ANR in ` 开头且其后首 token 为包名形态；Tombstone 头行正文以 `*** *** ***` 开头且头行或其后的至多 3 行内存在 signal 行。头行判定 MUST 以头行自身标记为依据，前瞻窗口 MUST NOT 使不带头行标记的行成为崩溃头。

#### Scenario: 大写 SIGNAL 行判为 Native 崩溃头

- **GIVEN** 文档含一行正文为 `SIGNAL 11 (SIGSEGV), code 1` 的记录
- **WHEN** 宿主读取该行所在页
- **THEN** 该行携带崩溃类别编码 `1` 与信号名 `SIGSEGV`

#### Scenario: Process 行超出前瞻窗口不判 Java

- **GIVEN** 一行含 `FATAL EXCEPTION:`，其后第 4 行才出现 `Process: <包名>, PID`
- **WHEN** 宿主读取该行所在页
- **THEN** 该行不携带崩溃摘要字段

#### Scenario: Tombstone 头缺少 signal 不判崩溃

- **GIVEN** 一行以 `*** *** ***` 开头，其后 3 行内没有 signal 行
- **WHEN** 宿主读取该行所在页
- **THEN** 该行不携带崩溃摘要字段

#### Scenario: ANR 行首 token 非包名不判崩溃

- **GIVEN** 一行正文为 `ANR in this build`
- **WHEN** 宿主读取该行所在页
- **THEN** 该行不携带崩溃摘要字段

### Requirement: 崩溃判据大小写

崩溃判据中的 `signal` 关键字与白名单信号名 SHALL 按 ASCII 大小写不敏感匹配；`SIGNAL`、`Signal` 与全小写写法的判定结果 MUST 一致。其它崩溃关键字（`FATAL EXCEPTION`、`ANR in `、`*** *** ***`）的大小写口径不受本条改变。

#### Scenario: 全大写关键字与信号名

- **GIVEN** 文档含一行正文为 `SIGNAL 11 (SIGSEGV), code 1` 的记录
- **WHEN** 宿主读取该行所在页
- **THEN** 该行携带崩溃类别编码 `1` 与信号名 `SIGSEGV`

#### Scenario: 首字母大写关键字

- **GIVEN** 文档含一行正文为 `Signal 6 (SIGABRT), code -6` 的记录
- **WHEN** 宿主读取该行所在页
- **THEN** 该行携带崩溃类别编码 `1` 与信号名 `SIGABRT`

#### Scenario: 小写关键字与信号名

- **GIVEN** 文档含一行正文为 `signal 4 (sigill), code 2` 的记录
- **WHEN** 宿主读取该行所在页
- **THEN** 该行携带崩溃类别编码 `1` 与信号名 `SIGILL`

#### Scenario: 白名单外信号名仍不判崩溃

- **GIVEN** 文档含一行正文为 `SIGNAL 11 (SIGFOO), code 1` 的记录
- **WHEN** 宿主读取该行所在页
- **THEN** 该行不携带崩溃摘要字段

### Requirement: 崩溃块归属

崩溃块 SHALL 由崩溃头行与其判定窗口内的前瞻行组成。每一条崩溃摘要 MUST 只归属其崩溃块的头行，类别 MUST 由头行自身的标记决定；前瞻窗口中的其它行 MUST NOT 改变类别或摘要归属行。Tombstone 头行与其窗口内的 signal 行视为同一次崩溃，只在头行产出一条 tombstone 摘要，该 signal 行 MUST NOT 再产生 native 摘要。同一行出现多个头行标记时，按 Java、Native/Tombstone、ANR 的优先顺序取一个类别。

#### Scenario: 窗口内 ANR 不改变 Native 头行类别

- **GIVEN** 一行正文为 `SIGNAL 11 (SIGSEGV), code 1`，其后 3 行内存在 `ANR in com.example.app`
- **WHEN** 宿主读取该 SIGSEGV 行所在页
- **THEN** 该行携带崩溃类别编码 `1`，不携带 ANR 类别与 ANR 包名

#### Scenario: Tombstone 块只产出一条摘要

- **GIVEN** 文档含 `*** *** ***` 头行，其后至多 3 行内存在 `signal 6 (SIGABRT), code -6`
- **WHEN** 宿主读取该块各行的页
- **THEN** 只有头行携带崩溃类别编码 `3` 与信号名 `SIGABRT`，signal 行不携带崩溃摘要字段

#### Scenario: 窗口内非头行文本不夺取摘要归属

- **GIVEN** 一行正文含 `FATAL EXCEPTION:`，其后 3 行内含 `Process:` 行，并有一行含 `ANR` 字样但首 token 不是包名形态（不构成 ANR 头）
- **WHEN** 宿主读取该 FATAL 行及其后各行的页
- **THEN** 只有 FATAL 头行携带 Java 崩溃摘要，其余各行不携带崩溃摘要字段

#### Scenario: Native 与 ANR 头行各自归属

- **GIVEN** 文档含一行 SIGSEGV 头行，紧邻其后 3 行内另有一行独立的 `ANR in com.example.app`
- **WHEN** 宿主读取这两行的页
- **THEN** SIGSEGV 行携带 Native 摘要，ANR 行携带 ANR 摘要，两条摘要互不合并

## MODIFIED Requirements

### Requirement: 崩溃摘要字段

崩溃头行 SHALL 随页携带崩溃类别与摘要所需的异常类型、包名，使宿主无需另行查询即可渲染摘要；异常类型与包名可为空。崩溃类别 SHALL 以整数编码下发，取值为 `0` = Java、`1` = Native（原生崩溃）、`2` = ANR、`3` = Tombstone；各编码的含义固定，新增或调整类别须经规范变更。引擎给出集合之外的编码时，宿主 SHALL 按未知类别呈现，MUST NOT 因此拒绝该页或报错，且 MUST 能获知引擎给出的原始编码。类别经规范变更新增或调整后，宿主尚未在其映射中同步该类别时，该编码 SHALL 同样按未知类别呈现，且宿主 MUST NOT 自行推断其含义；宿主完成同步后方可呈现该类别的含义。崩溃摘要 MUST 只归属其崩溃块的头行；同一崩溃块内的其余行即使参与判定，也 MUST NOT 携带崩溃摘要字段。

#### Scenario: Java 崩溃头随页返回

- **GIVEN** 文件源装载完成，结果集中包含一行 Java 崩溃头
- **WHEN** 宿主读取该行所在页
- **THEN** 该行携带崩溃类别编码 `0`、异常类型与包名，宿主可据此渲染摘要

#### Scenario: Native 崩溃头随页返回

- **GIVEN** 结果集中包含一行原生崩溃头
- **WHEN** 宿主读取该行所在页
- **THEN** 该行携带崩溃类别编码 `1`

#### Scenario: ANR 崩溃头随页返回

- **GIVEN** 结果集中包含一行 ANR 崩溃头
- **WHEN** 宿主读取该行所在页
- **THEN** 该行携带崩溃类别编码 `2` 与包名

#### Scenario: Tombstone 崩溃头随页返回

- **GIVEN** 结果集中包含一行 Tombstone 崩溃头
- **WHEN** 宿主读取该行所在页
- **THEN** 该行携带崩溃类别编码 `3`

#### Scenario: 异常类型缺失的崩溃头

- **GIVEN** 一行崩溃头没有可提取的异常类型
- **WHEN** 宿主读取该行所在页
- **THEN** 该行携带崩溃类别，异常类型为空，摘要降级显示原文而不报错

#### Scenario: 未知崩溃类别按未知呈现

- **GIVEN** 页中一行携带集合之外的崩溃类别编码
- **WHEN** 宿主读取该行所在页
- **THEN** 宿主按未知类别呈现该行，可获知原始编码，页读取成功且不报错

#### Scenario: 宿主未同步的新增类别按未知呈现

- **GIVEN** 崩溃类别经规范变更新增了一个类别，其编码已进入下发集合，而某宿主尚未同步该类别
- **WHEN** 该宿主读取携带该编码的行所在页
- **THEN** 该宿主按未知类别呈现该行，可获知原始编码，且不推断该编码对应的类别含义

#### Scenario: 宿主同步后呈现新增类别

- **GIVEN** 某宿主已在其映射中同步了经规范变更新增的崩溃类别
- **WHEN** 该宿主读取携带该类别编码的行所在页
- **THEN** 该宿主呈现该类别对应的含义，而非未知类别

#### Scenario: 非崩溃行不带摘要字段

- **GIVEN** 结果集中的普通行
- **WHEN** 宿主读取该行所在页
- **THEN** 该行不携带崩溃摘要字段
