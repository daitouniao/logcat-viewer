# Tasks: rgsearch-gbk-large-file

## 1. 实施位置

- [ ] 1.1 在独立 worktree 实施：标识 `rgsearch-gbk-large-file`（分支 `wt/rgsearch-gbk-large-file`）；目标分支 `master`

## 2. 取证（先定位，再动手）

- [ ] 2.1 复现：生成本机 GBK 大文件（> 探测头 64 KB）与小文件对照样本，记录 `encoding` 标注、命中文本、中文模式命中数
- [ ] 2.2 插桩取证：确定落在「探测判否」还是「整读转码返回 None」，并记录判否原因（BOM / NUL / 超上限 / 头部合法 UTF-8 / GBK 解码失败）
- [ ] 2.3 结论写回本 change 的 design.md（把 Open Questions 第 1 条定性），并据此确定修复方案与是否需 spec delta

## 3. 修复

- [ ] 3.1 按取证结论修复探测/转码路径，使大文件 GBK 日志可被中文模式命中且携带编码标注
- [ ] 3.2 若必须整读转码：设置转码上限并在超限时明确降级（不标注 + lossy），禁止无界整读
- [ ] 3.3 若判据需要放宽：保留「头部为合法 UTF-8 即判否」硬护栏，并评估误判风险

## 4. 测试

- [ ] 4.1 Rust 单测：大文件 GBK 样本中文模式命中、编码标注在位；小文件既有用例不回归
- [ ] 4.2 `mcp` e2e：经 `rgsearch` 真实链路验证编码标注与正文可读
- [ ] 4.3 降级路径用例（若引入转码上限）：超限文件不标注且不报错
- [ ] 4.4 全量回归：Rust 串行 + `mcp` 全量；用例数变化同批更新 `docs/TESTING.md` 与双 README

## 5. 收口

- [ ] 5.1 `openspec validate rgsearch-gbk-large-file --strict` 通过
- [ ] 5.2 若涉及 `mcp` 构建产物：按 §2.7 部署并冒烟（描述/编码标注断言）
- [ ] 5.3 wt 分支合入目标分支 `master`
