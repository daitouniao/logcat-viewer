# 探针记录：正则错误诊断能力（regex-error-diagnostics 探索阶段）

日期：2026-12-17
关联 change：`openspec/changes/regex-error-diagnostics/`

## 目的

核实「正则语法错误能否给出 pattern 原文 + 出错位置 + caret 指示符」的技术可行性，以及两条正则路径各自的引擎与错误形态差异。全部结论以探针实测与仓库代码为准，推测部分已显式标注。

## 探针一：regex-syntax 0.8.12（临时 crate，未入库）

依赖：本地 registry 已有 `regex-syntax 0.8.12`。

```
regex_syntax::parse("(abc")
  -> Err(regex_syntax::Error::Parse(ast::Error))
  -> Display: "regex parse error:\n    (abc\n    ^\nerror: unclosed group"
  -> ae.span().start.offset = 0 ; ae.span().start.line = 1 ; ae.span().start.column = 1
  -> ae.kind() = "unclosed group" ; ae.pattern() = "(abc"

regex_syntax::parse("\\p{Nope}")
  -> Err(regex_syntax::Error::Translate(hir::Error))
  -> he.span().start.offset = 0 ; he.kind() = "Unicode property not found"
```

结论：
- 顶层错误有 `Parse(ast::Error)` 与 `Translate(hir::Error)` **两个变体**，二者都提供 `span()` / `kind()` / `pattern()`，Display 均为 caret 形态 → 诊断实现须**同时处理两个变体**。
- `span().start.offset` 为**字节偏移**（0 基）；`line` / `column` 为 1 基；多行 pattern 的 caret 文本自带 "on line N (column M)" 说明。
- caret 文本作用于**用户提交的原文**。

## 探针二：regex 1.13 的 RegexBuilder

`RegexBuilder::build` 的错误文本与 `regex_syntax` 一致（同样 caret 形态），可用于交叉验证。

## 探针三：grep-regex（ripgrep 内核）

依赖：同级 `ripgrep` clone（`crates/regex`，regex-automata 0.4.19）。

```
RegexMatcherBuilder::new().build("[unclosed")
  -> "regex parse error:\n    (?:[unclosed)\n       ^\nerror: unclosed character class"
  -> ErrorKind::Regex(<上述整段文本>)
```

结论：grep-regex 的 caret 指向**包装形态** `(?:...)`，偏移相对用户原文**系统性 +3**，不能直接透出给用户。

## 探针四：方言分歧实测

| pattern | grep-regex | regex-syntax |
| --- | --- | --- |
| `(?-u:\W)` | 接受 | 拒绝（`pattern can match invalid UTF-8`） |
| `\p{Nope}` | 拒绝 | 拒绝（kind 不同） |
| `a\1` | 拒绝 | 拒绝（kind 不同） |
| `(?>a)` | 拒绝 | 拒绝（kind 不同） |
| `x{2,1}` | 拒绝 | 拒绝（kind 不同） |

结论：两条路径**引擎不同且方言已不一致**；具体 kind 也不一致 → 对外只暴露 `reason="syntax"` 这一层，不暴露 kind 枚举。

## 仓库代码落点（事实）

| 位置 | 现状 |
| --- | --- |
| `crates/core/src/filter.rs:589` | `regex_syntax::parse(value).map_err(|_| regex_invalid("syntax", Some(index)))` —— 错误被整个丢弃 |
| `crates/core/src/filter.rs:784-790` | `regex_invalid(reason, &index)` → `CoreError`（reason 附键 + index 附键） |
| `crates/core/src/raw_search.rs:180-197` | `build_matcher` 用 `grep_regex::RegexMatcherBuilder`；:195 把 `e.to_string()` 塞进 `reason` |
| `crates/core/src/error.rs:21` | `REGEX_INVALID = 17` |
| `crates/core/src/error.rs:116` | `REGEX_INVALID => &["reason"]`（`param_keys` 表） |
| `crates/core/src/error.rs:132` | `REGEX_ERROR_INDEX_KEY = "index"`（附注键先例） |
| `crates/cabi/src/lib.rs:31-42` | `ABI_CAPABILITIES`（现有 10 项，含 `rawSearch`） |
| `crates/core/src/query.rs:683-694` | 既有断言 `reason == "syntax"` |
| `crates/core/src/filter_regex_tests.rs:82-137` | `reason` 四值与 `index` 断言 |
| `crates/core/src/raw_search_tests.rs:746-753` | 既有断言仅 `params.contains_key("reason")` |
| `mcp/src/logcore/codes.ts:85-175` | `mapEngineError`；17 码落 default 分支 → `"Logcore operation failed: <reason>"` |
| `mcp/src/docs/manager.ts:504-550` | `engineCodeToToolError`（异步事件通道，正则非法走不到） |
| `mcp/src/contract.ts:29` | `CONTRACT_VERSION = '0.7.0'` |
| `mcp/src/tools/rgsearch.ts:53,122-177` | pattern 描述 / 工具描述散文 |
| `mcp/src/tools/search.ts:64-66` | msg 正则口径描述 |
| `mcp/test/{contract,server,engine-parity,e2e}.test.ts` | 4 处 `'0.7.0'` 断言 |

## 待澄清项（已在 change 设计阶段解决）

1. **诊断文本来源**：用 `regex_syntax` 的 caret 文本（以用户原文为基准），不用 grep-regex 的包装形态文本。→ 已定：design D5。
2. **附注键 vs `param_keys`**：→ 已定：附注键，design D2。
3. **判定引擎是否统一**：→ 已定：判定权威不变、诊断仅重算，design D1。
4. **方言分歧是否本轮统一**：→ 已定：不统一（非目标），proposal 非目标清单。
5. **MCP 表现层**：→ 已定：专用形态，design D8。

## 推测（未经实测，仅供后续留意）

- 过滤路径当前把 `regex_syntax::parse` 的错误整体丢弃，因此其「接受集」与 `regex_syntax` 完全一致这一点，是从代码读出的，未单独跑探针验证每一类边界。
- `regex_syntax::parse` 对同一 pattern 的 AST 阶段与 HIR 阶段可能给出不同 offset（如 `x{2,1}` 这类量词错误落在 HIR 阶段）；实际落点需在实现时以用例确认。
