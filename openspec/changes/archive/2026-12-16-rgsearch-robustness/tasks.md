# Tasks

- [x] 1. 建 apply worktree：分支 `wt/rgsearch-robustness`，目录置于仓库同级 `logcat-wt/rgsearch-robustness/`，路径以 `git worktree list` 定位回填此处（禁写绝对路径）。已回填：分支 `wt/rgsearch-robustness`，目录标识 `rgsearch-robustness`（`git worktree list` 可定位）
- [x] 2. Rust：修复 Sink 上下文错位——offset 跳过命中时清空前置暂存并丢弃其 After 上下文；实施期先跑探针取证 grep-searcher 重叠窗口的 kind 归属（取证记录见本 change `notes-probe.md`，随归档移 notes）。测试：`raw_search_tests` 新增 offset 跳过无残留上下文用例、上下文条数不超 before/after 用例（对齐 spec「分页跳过不混入残留上下文」「上下文条数不超声明值」）
- [x] 3. Rust：编码探测与命中标注（实施修订：grep-searcher `encoding` 选项仅支持 UTF-8/UTF-16 族、不支持 GBK（E0308 取证），改为整读 + encoding_rs GBK 解码 + `search_slice`，零新增依赖替代 chardetng 原案；design D2 已同步）。测试：GBK 中文命中并标注、探测失败维持 lossy、UTF-16/二进制口径不变（对齐 spec「非 UTF-8 文本编码探测」三场景）
- [x] 4. Rust：`timeoutMs` 入参（非法值拒绝不扫描）+ Instant 检查点（文件条目与 sink 回调）+ `timedOut` 输出标志。测试：超时返回部分结果（部分结果可为空——1ms 时限可在首个检查点触发，spec 允许）、与截断标志独立、未超时不置位、非法取值拒绝、计数形态超时返回部分值（对齐 spec「搜索超时与部分结果」五场景）
- [x] 5. Rust：cargo test 全量（core + cabi）——core 1161 过（1 条 marks_persist 为沙箱伪失败，TMP 绕法复跑通过，TESTING.md §3.7 口径）+ raw_search 面 57 过；cabi 77 过，`timeoutMs`/`timedOut`/`encoding` JSON 透传用例在位
- [x] 6. mcp：配置文件加载——`LOGCAT_MCP_SEARCH_CONFIG` env 或部署根 `search.json` 逐调用读取（热加载），非法值逐项回落缺省 + stderr 诊断；仓库 `mcp/config/search.json` 缺省模板落位（构建同步见部署任务）。e2e：配置缺失启动正常、三项语义生效、热加载、非法值回落
- [x] 7. mcp：允许根校验——两步规范化 + `TOOL_PATH_FORBIDDEN`；未配置禁用三要素反馈、禁用态保持工具注册；越界拒绝附允许根清单。e2e：白名单内通过/外拒绝附清单/热加载/禁用三要素/工具列举全过
- [x] 8. mcp：defaultExcludes 以 `!` 模式注入调用方 glob（单文件形态不注入）+ timeoutMs 下发引擎。e2e：缺省排除不可解除、单文件豁免、超时部分结果透传
- [x] 9. mcp：搜索不阻塞——实施走任务文本允许的降级口径：koffi 异步探针有坑，降级 worker_threads 搜索专用 worker（design D7 已记录）。e2e：长搜索期间 rows 正常完成且先于搜索响应
- [x] 10. mcp：rgsearch 入参/出参 schema 与描述更新——`timedOut` 必填、`encoding` 可选；描述新增 ACCESS CONTROL / TIME BOUND / GBK-first heuristic / default exclusion merge；描述显式断言测试同步（rgsearch.test.ts 新增 5 断言用例）
- [x] 11. mcp：e2e 全量跑齐——npm test 421 过 / 0 失败 / 0 跳过（dll 就位，无沙箱伪失败残留）；工具清单/文案断言核对在位（§2.7）
- [x] 12. 部署：备份部署目录 `dist/` 为 `dist.bak-20261216-204228` → wt 内 build 同步 → `search.json` 模板落位部署根（首次落位，未覆盖既有用户配置）→ 引擎 dll 同步（debug + release 两档均重建；vendor 取 release 档）→ 冒烟 17 断言全过：工具清单齐全、描述四段文案显式断言、出参 timedOut 必填、禁用态三要素、热加载白名单态、越界拒绝附清单、info 引擎面正常；冒烟后部署根 search.json 已恢复缺省模板（allowRoots 空）
- [x] 13. 文档：mcp README 增补「rgsearch 搜索配置（search.json）」一节（落位/热加载/BREAKING 禁用默认/三字段表/越界拒绝与链接逃逸口径）；TESTING.md 基线上移三处——§0 表 rust 1161+77=1238、mcp 421+1，§6 详细段 1238 过 / 2 ignored，§7 mcp 421/421 零跳过；发现链回退口径定点复跑 1/1 通过；双 README 无测试数字联动项（徽章为版本号）
- [x] 14. wt 合入目标分支：`git merge wt/rgsearch-robustness` 合入 master（归档前置，合入后本项勾选关闭）
