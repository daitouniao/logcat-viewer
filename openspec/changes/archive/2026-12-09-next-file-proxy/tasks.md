# Tasks

- [x] 0.0 建立本次 apply 的 worktree：分支 `wt/next-file-proxy`，目录标识 `next-file-proxy`（仓库同级 `logcat-wt/` 下，路径以 `git worktree list` 定位）；本条仅登记标识，建 wt 需当轮授权。

## 1 引擎面探针（D1/D8 前置核实）

- [x] 1.1 引擎代理面探针：以引擎测试代理程序实测打开请求 `mode` 三态行为、代理失败错误码与原因参数分类、`Spooling` 阶段进度总量与逐块推进、追逐态（实收超预计）时进度快照取值；重点回填已复核的两处分类缺口证据（未连接与拉起失败同为 `PROXY_LAUNCH_FAILED`；协议不符与连接中断同为 `PROXY_DISCONNECT`，仅 reason 文本不同），并给出最终形态建议（新增错误码或结构化原因参数）。结论记入本 change 讨论区（或 design 附注）。验证：探针脚本可复跑，结论逐项有代码或实测依据。
- [x] 1.2 引擎错误细分补丁：按 1.1 结论补 `logcore` spec delta（代理失败错误细分：未连接、协议不符可辨识）与 Rust 实现 + Rust 测试；若探针意外证明现有码已可辨（与静态核实不符），记录「引擎零改动」并关闭本条。实现与测试用例名回填本条。验证：delta 合并后 `openspec validate` 通过，Rust 测试全绿。
  实现：新增码 25 `PROXY_NOT_CONNECTED`（params `pipeName`）、26 `PROXY_PROTOCOL_MISMATCH`（params `pipeName`、`reason`）；`request.rs` 允许 `launchFile` 空串表示手动接入；两处 C# 错误码镜像与 mcp `codes.ts` 同步。
  测试：`proxy_not_connected_classified`、`proxy_proto_mismatch_rejected_without_spawn`、`request_allows_empty_launch_file_for_manual_proxy`、`error_code_table_values_are_stable`、`error_params_schema_is_stable`、`probe_error_classification_gaps`（共 30 条代理相关 + 2 条错误表用例全绿；`openspec validate next-file-proxy --strict` 通过）。

## 2 next 设置承载与打开接线

- [x] 2.1 设置键面扩展：设置模型新增文件代理节（模式、管道名、启动可执行文件、参数模板、拉起超时），容错读取（损坏按关闭处理、不影响其他键）、保存只写已识别键；单测覆盖「持久化往返」「损坏回退关闭且其他设置不受影响」「修改文件代理不清除其他设置」（对应 `next/app-storage` delta 三场景）。验证：`dotnet test` 相应用例全绿。
- [x] 2.2 模式解析与校验判据：三态解析（只认精确小写取值，其余一律回退关闭）、管道名校验（非空、无路径分隔符、长度上限按「引擎附加 `-<pid>` 后仍不超过 256」计算）、命令预览拼装（占位符替换加引号、无占位符末尾追加——仅用于预览，下发参数保持原始模板 tokens，替换与追加由引擎完成）；单测与 `viewer/fileproxy` 规范场景逐条对齐（含 `"On "`、`"ON"` 等看着像的值）。验证：单测全绿，用例名覆盖上述各场景。
- [x] 2.3 `BuildRequest` 接线：从设置读模式与代理参数注入打开请求；默认关闭；关闭模式仍传 `proxy` 必填形状（固定占位常量，不随设置变化）；配置不完整（开启/自动但缺管道名，或手动/自动方式均未配置）按关闭处理；`launchArgs` 下发原始模板 tokens；消除硬编码 `Auto` + 假代理。单测覆盖三态 × 配置组合与「配置不完整回退关闭」的请求 JSON 形状断言（模式字段、代理节取值、Off 时行为不变）。验证：单测全绿；关闭模式下打开样本文件行为与改动前一致（手测 + 既有装载 IT 全绿）。
  实现/测试：`FileProxyRequestTests` 12 条全绿；`LogcoreIntegrationTests` + `RecentFilesTests` 19 条全绿（Off 行为不变，`cargo build -p logcore` 后运行）。

## 3 next UI 面

- [x] 3.1 设置菜单与对话框骨架：主菜单新增「设置」菜单与「文件代理…」子菜单项，打开设置对话框（三态模式选择、手动代理区、自动拉起区、命令预览、保存/取消）；双语资源生成 + 断言（`LangScope` 双语口径）。验证：手测打开/保存/取消；双语断言用例全绿。
- [x] 3.2 对话框校验与预览：管道名校验即时提示、非法值不保存；命令预览随配置即时刷新（占位符替换、引号、末尾追加）；单测覆盖校验分支与预览拼装（用例名对应 2.2 判据）。验证：单测全绿 + 手测非法输入路径。
- [x] 3.3 渠道状态区：状态栏新增渠道段，按描述符渠道轴显示直接读 / 文件代理读 / 设备采集三态，空态占位不隐藏，拉取失败复位空态，随语言切换刷新；单测覆盖状态机与双语。验证：单测全绿 + 手测三种来源文档的状态显示。
- [x] 3.4 拉取进度映射：拉取阶段 0–50%，拉取完成后的所有装载阶段（索引、解码等）50–100%，文案表明经文件代理读取，追逐态驻留 50% 并显示已接收字节数；`next/load-progress` 例外口径落地（含「进入新阶段重置」对代理阶段不生效）；单测覆盖映射边界（0、50%、追逐态、拉取完成切换、DLT 解码阶段不回落 0）。验证：单测全绿（用例名含追逐态驻留与超总量按 100% 的对照）。
- [x] 3.5 超大文件确认：plan 后预计大小 ≥ 1 GB 弹确认、取消不受理装载并释放 plan 句柄（已建立的代理连接按引擎租约释放，不产生暂存目录）、确认文案双语；确认委托注入便于无界面测试；单测覆盖门控三场景（确认 / 取消 / 低于阈值不弹）。验证：单测全绿。
- [x] 3.6 错误分类文案与诊断留痕：代理失败按 D8 判据映射五类本地化文案（未识别回退通用文案），关闭模式直读失败不呈现代理文案；分流决策与拉取结果写诊断日志、诊断失败不阻断；单测覆盖映射表与回退分支（双语）。验证：单测全绿。
- [x] 3.7 next 端到端 IT：以引擎测试代理程序跑真链路——开启模式经代理装载成功、自动模式文本直读 / 失败转代理、手动未连接报引导文案、取消确认无暂存目录；用例名回填本条。验证：Next.Tests IT 全绿（沙箱受限用例按既有口径委托用户终端复跑）。
- [x] 3.8 代理文档外部变更监测豁免：渠道为文件代理的文档不启动 `FileChangeMonitor`（本地不可读时戳为空、本地可读时也不以本地变化误报远端内容），F5 手动重载仍按既有流程重新拉取；单测覆盖「代理文档不产生外部变更提示」「F5 重载可用」。验证：单测全绿 + 手测代理文档无变更弹窗、F5 可重拉。

## 4 MCP 接线

- [x] 4.1 设置文件发现与读取：实现 D9 发现顺序（`LOGCAT_MCP_SETTINGS_FILE` → `config.json` 的 `settingsPath` → 固定 `<用户应用数据目录>/logcat-next/next-settings.json` → 均不可用按关闭处理），每次打开读取不缓存；解析容错与「无法识别回退关闭」；单测覆盖发现顺序、损坏回退、与 C# 设置 schema 同源的 JSON 样例夹具。验证：npm test 全绿。
- [x] 4.2 打开请求接入与预 stat 适配：`manager` 打开请求按配置注入模式与代理参数（消除硬编码 `Auto` + 假代理）；代理模式下跳过打开前 `statFile`，自动模式下 stat 失败仍下发引擎；`ensureFresh` 对代理文档跳过本地 stat；代理文档每次打开重新拉取重建（文档标识可变化），同一文档生命周期内查询复用；经代理成功装载的元信息口径回归；代理失败错误通道映射（错误标记 + 英文描述 + 回显路径 + 原因可辨，不伪装文件不可读）；单测 + e2e（引擎 e2e 口径）覆盖 `mcp/log-access` delta 各场景，含「本地不可读文件经代理打开」「重复打开重新拉取」「查询不因本地 stat 失败」。验证：npm test 全绿（e2e 启用口径）。
- [x] 4.3 描述面与契约版本：`list` 工具描述补代理分流语义与错误口径，契约版本按 `mcp/server-shell` 规则升 minor（0.2.0 → 0.3.0），README 与工具说明涉及打开行为的表述同批修正；描述断言测试同步更新。验证：npm test 描述断言用例全绿；`grep` 核对描述关键句在位。

## 5 收口验证

- [x] 5.1 全量测试与口径报告：next 全量（Next.Tests）、mcp 全量（npm test）、主仓受影响面（`dotnet test`）与 Rust（1.2 引擎补丁）；按 CI 口径（`cargo build` + `run-tests-en-us.sh`）复跑受影响区域，报告口径数字与已知跳过类别，同批更新 `docs/TESTING.md` 的用例数与记录（AGENTS §3.4）。验证：全绿或如实记录沙箱伪失败清单并委托用户终端复跑；测试文档与报告数字一致。
  实测（2026-12-09）：Next.Tests **817/817**（Debug、Release 各一遍；HEAD 724 → +93）；MCP **327/327**（引擎 e2e 启用，0 跳过）；主仓 **932/932**（Git Bash 跑 `scripts/run-tests-en-us.sh`，en-US Release）；Rust `cargo test --workspace -- --test-threads=1` 为 **core 1051 passed + 2 ignored / cabi 70 passed**（默认并行有 14 条代理与装载类互踩伪失败，串行全过）。`docs/TESTING.md` 已同步用例数与记录。
- [x] 5.2 MCP 部署与冒烟：备份部署副本 `dist.bak-YYYYMMDD` → 同步 wt 构建产物 → 冒烟（工具清单齐全 + `list` 描述关键句断言 + 打开冒烟）；如 1.2 触发引擎补丁，同步引擎 dll 并注明 profile。验证：冒烟脚本通过，报告备份位置与同步清单。
  实施：备份 `D:\06.install\LogcatUse\logcat-mcp\dist.bak-20261209` 与 `vendor\logcore.dll.bak-20261209`；同步 wt `mcp/dist` 与 `logcore/target/release/logcore.dll`（hash 一致，profile=release）。冒烟：initialize 契约 0.3.0、9 个工具齐全、`list` 描述三条关键句在位、`testdata/blank.log` 打开 30 行成功，引擎 `source=vendor`。
- [x] 5.3 规范与笔记收口：核对 delta 与实现一致（含描述面核查规则）；本 change 归档时同批将 `openspec/notes/2026-12-07-FILE-PROXY-ADOPTION.md` 移入 archive。验证：`openspec validate` 通过。
  核对：五类代理失败码（10/11/16/25/26）与 delta、C#/TS 镜像一致；`openspec validate next-file-proxy --strict` 通过；笔记移动随归档执行。

## 6 合入

- [x] 6.1 wt 合入目标分支：将 `wt/next-file-proxy` 合入 master（合并前完成 5.1 全绿口径），合并后主树复核关键用例。验证：合并提交在位，主树测试无新增失败。
  实施：用户当轮授权合并；wt 全部改动先 commit，随后主树 `git merge --no-ff wt/next-file-proxy`，合并后主树复核测试。
