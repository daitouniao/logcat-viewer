# 实施期探针取证记录（rgsearch-robustness）

> 归档时本文件随 change 移入 `openspec/notes/`。均为代码取证，非猜测。

## P1-1：grep-searcher 重叠窗口的 kind 归属（After 优先）

- **取证方式**：读 vendored grep-searcher 源码 `grep-searcher-0.1.x/src/searcher/core.rs` 的 sink 回调顺序。
- **事实**：match 行先回调 `after_context_by_line`（该命中行的 After 窗口），再回调 `before_context_by_line`（下一命中行的 Before 窗口）；两窗口重叠的行由 **After** 发射，Before 发射区间为空集。
- **推论**：offset 跳过的命中若不清空 `pending_before`，其残留 Before 会错误混入下一个**上报**命中的上下文——这就是 P1 根因。修复口径：跳过命中时清 `pending_before` 并置 `last_skipped`，紧随的 After（属被跳过命中）同样丢弃。
- **固化用例**：`raw_search_offset_context_dense_within_caps`（偶数行 12 行密命中，offset 3 跳过 L4/L8 后，L6 before 空 + after=[7]，L12 无 after）。

## P1-2：grep-searcher `encoding` 选项不支持 GBK

- **取证方式**：编译期取证 + 读 grep-searcher 公开 API。
- **事实**：`SearcherBuilder::encoding(Some(enc))` 的 `Encoding` 是 grep-searcher 自有枚举，仅含 UTF-8 / UTF-16LE / UTF-16BE 族；传入其他值类型不匹配（E0308），无法表达 GBK。
- **决策**：原案 chardetng 整体废弃，改为**整读文件 + encoding_rs GBK 严格解码 + `search_slice`**：头部 64KB 探测（BOM/NUL/合法 UTF-8 → 否；GBK 严格解码无误且含 CJK → 是），命中时走解码后缓冲区搜索。零新增依赖。
- **固化用例**：`raw_search_gbk_chinese_hit_tagged` / `raw_search_gbk_clean_but_no_cjk_stays_lossy` / `raw_search_gbk_invalid_sequence_stays_lossy` / `raw_search_utf8_files_untagged`。

## P2：koffi 异步调用约定不可行 → 降级 worker_threads（任务 9 口径）

- **取证方式**：实施期探针。
- **事实**：koffi 异步约定在 worker 外的主线程引入额外线程模型复杂度，与既有「worker 内同步 FFI + 消息往返」架构不匹配。
- **决策**：采用任务文本允许的降级口径——**搜索专用 worker**（design D7）：rawSearch 在独立 worker 线程同步执行 FFI，与引擎 worker（文档解析/查询）互不阻塞；两 worker 各自串行队列，引擎错误 TLS 按线程隔离自洽。
- **固化用例**：e2e「搜索不阻塞引擎操作：长搜索期间 rows 正常完成且先于搜索响应」。

## 实施期口径备忘（非探针）

- e2e「白名单外路径拒绝」断言须匹配 `error.message` 原文而非 `JSON.stringify(structuredContent)`：后者会把反斜杠转义成 `\\`，路径正则（`[\\/]` 匹配单字符）无法命中。
- rows 工具入参键为 `doc`（非 `docId`），`start` 为 1 基（0 非法）——并发用例曾因两处键名/取值笔误误报失败。
