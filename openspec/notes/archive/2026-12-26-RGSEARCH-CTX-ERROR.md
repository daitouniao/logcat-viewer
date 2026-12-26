# rgsearch before/after 报错无详细提示（探索笔记）

- 状态：探索中（未立项）
- 日期：2026-12-26
- 待办来源：`group=logcat` 第 2 项「before/after 4m文件报错，没有详细提示。小文件没问题。」
- 关联：探索笔记 `2026-12-24-RGSEARCH-SPLIT.md` 已记「before/after 总调错」属参数语义与文案问题

## 1. 已取证事实（本机实测）

### F1 校验链上的唯一硬帽 = 每个方向 10 行

`crates/core/src/raw_search.rs`：`MAX_CONTEXT_CAP = 10`，`before`/`after` 任一超限即拒绝：

```rust
if before > MAX_CONTEXT_CAP || after > MAX_CONTEXT_CAP {
    return Err(invalid_arg("before/after", &format!("must not exceed {MAX_CONTEXT_CAP}")));
}
```

### F2 拒绝文案被映射层剥掉了原因

`mcp/src/logcore/codes.ts` 的兜底分支把参数类失败统一渲染为 `Invalid argument: <field>`，**丢弃引擎给出的 `reason`**（设计 D2/D3 有意「不外露引擎码」，但连同取值约束一起丢了）。

实测（探针直调 `createRgsearchTool` 的真实链路）：

| 调用 | 用户可见结果 |
| --- | --- |
| `before=11, after=0` | `TOOL_FAILED: Invalid argument: before/after` |
| `before=0, after=11` | 同上（分不清是哪一侧越界） |
| `before=10, after=10` | 成功，命中带 20 条上下文 |
| `maxHits=5000` | `Invalid argument: maxHits`（同样无上限值） |
| `offset=2000000` | `Invalid argument: offset`（同样无上限值） |

→ 与「报错，没有详细提示」完全吻合：既没说上限是 10，也没说是 before 还是 after。

### F3 上限 10 在对外契约里没有写

- 工具描述（`mcp/src/tools/rgsearch.ts` 的 `rgsearchToolDescription` / 入参说明）只说「整数、缺省 0」，未提上限。
- 主规范 `openspec/specs/logcore/raw-search/spec.md`「上下文行窗口」只写「N 非法（负数或超出引擎硬帽）时 MUST 以参数错误拒绝」，**未给出硬帽数值**。

→ 调用方无从得知 10 这个约束，只能撞墙。

### F4 「4 MB 文件」不是触发条件（未能复现）

4 MB 文件在以下形态下带 `before/after=10` 全部成功（debug dll，20 s 时限，单文件与目录两种入口）：

| 形态 | 无上下文 | 带上下文 10 |
| --- | --- | --- |
| 4 MB 常规日志（31,611 行，~130 B/行） | OK 64 命中 | OK 64 命中，全带上下文 |
| 4 MB 单行（无换行） | OK | OK（命中文本 4,194,297 字符） |
| 4 行 × ~1 MB 超长行 | OK | OK |
| UTF-16LE+BOM | OK | OK |
| 4 MB 目录形态（仓库外，避开 `.gitignore`） | OK 100 命中截断 | OK 100 命中各 10 条上下文 |
| offset+上下文、multiline+上下文 | — | 均 OK |

→ 现有证据不支持「文件大小本身触发报错」；能让 before/after 报错的**唯一可复现路径是取值越界（>10）**。合理推测（**猜测，未取证**）：小文件上用 1~3 行上下文、大文件上想看更多行，于是撞到 10 的硬帽。

### F5 旁证（未定位，可能是独立缺陷）

真实 GBK 编码 6.9 MB 日志（`Encoding.GetEncoding(936)` 生成）：搜索未走 GBK 探测转码路径——

- 命中 `encoding` 字段缺失（应为 `GBK`）；
- 命中文本与上下文均为 lossy 乱码；
- 以中文模式 `中文日志内容` 搜索命中 0 条。

即「探测命中但整读转码返回 None」或「探测未命中」，二者需 Rust 侧插桩区分。本次探索未继续深挖（与本待办正交，避免混淆结论）。

## 2. 结论

- 待办描述的**可复现根因**：`before`/`after` 每个方向硬帽 10，且该约束既不在工具描述也不在规范里，越界后错误文案又被剥成 `Invalid argument: before/after`——用户既不知道上限，也分不清哪一侧、当前传了什么。
- 待办描述的**「4 MB 才出现」未获证实**：4 MB 各形态均正常；需要用户给出实际调用参数与错误原文才能收口（见 §3）。

## 3. 澄清项（需维护者回答）

1. 当时的调用参数：`before` / `after` 各传了多少？`path` 是单文件还是目录？`maxHits` 是否显式传？
2. 错误原文：客户端里显示的完整报错（是 `Invalid argument: before/after` 还是别的形态，例如 `Engine worker failure` / 超时 / 连接断开）？
3. 用的客户端：Codex / Claude / TRAE MCP 哪个？若错误文本不是 `Invalid argument: ...`，则根因另在客户端或响应体积一侧（本机引擎侧测得 4 MB 单行时可返回 4 MB 级命中文本，MCP 层不做体积截断——`rows`/`context` 有截断、rgsearch 没有）。

## 4. 候选方案（供评审，未实施）

| 方案 | 内容 | 影响面 | 偏向 |
| --- | --- | --- | --- |
| A | 参数类拒绝文案带上取值约束与当前值：`Invalid argument: before (must be 0..=10, got 11)` | `mcp/src/logcore/codes.ts` + 引擎 `reason` 透出策略；错误文案属对外契约，需改 `mcp` 规范 | **推荐**（直接消灭「没有详细提示」） |
| B | 工具描述与规范写明 `before`/`after` 上限 10 | `mcp/src/tools/rgsearch.ts`、`specs/mcp/file-search`、`specs/logcore/raw-search` | **推荐**（与 A 同批，避免模型瞎猜） |
| C | 放大或放开上下文硬帽（如 50，或按 maxHits 折算） | 引擎常量 + 响应体积评估（上下文不计 maxHits，100 命中 × 2×50 行会显著膨胀） | 需定值后再议；若要放开，必须同时给响应体积上限 |
| D | 不改引擎、仅客户端重试提示（工具描述里教模型「超限时降到 ≤10」） | 描述文案 | 治标，可作 A+B 的补充 |

建议立项口径：**A+B 同属「参数错误文案与契约披露」一个 change**；C 单独评估（涉及响应体积与既有 spec 硬帽语义）；F5 的 GBK 大文件转码另立探索，不并进来。

## 5. 复现方式（探针，均在 git-ignored 区）

- 探针：`.tmp-test/probe-rgsearch/probe3.mjs`（越界文案）、`probe4.mjs`（目录/文件 + 上下文）、`probe5.mjs`（GBK 大文件）
- 依赖：`logcore/target/debug/logcore.dll`、`mcp/dist`（先 `npm --prefix mcp run build`）
- 样本与配置落在 `C:\Users\Administrator\rgprobe-ctx\`（仓库外，避免 `.gitignore` 干扰目录遍历）
