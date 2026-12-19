# Design

## Context

当前 `mcp/src/docs/manager.ts` 的 `DocumentManager` 只有一个 `resident: ResidentDoc | null` 槽位：`open()` 打开新路径后先建后切、随即 `closeAndFree` 旧槽；各文档访问工具（`rows` / `search` / `context` / `marks` / `export` / `crashes` / `summarize`）在工具层用 `manager.current()` 与入参 `doc` 比对，不一致即抛 `TOOL_DOC_NOT_FOUND`，真正查询一律走 `ensureFresh()` 隐式取单槽。`close` 无入参，关闭该槽。

约束：core 支持同一实例多活动源互不干扰（每个文档一个 slot，关闭即释放句柄）；服务端内存随驻留文档数线性增长（列索引 ≈ 0.75×文件体积）；打开/关闭已有 `openQueue` 串行互斥语义；配置文件 `config.json` 已有字段级回落模式（`entryLimitBytes` / `dirLimitBytes` / `settingsPath`）。

动机见 [proposal.md](proposal.md)，行为契约见 [specs/mcp/log-access/spec.md](specs/mcp/log-access/spec.md)。

## Goals / Non-Goals

**Goals:**

- 会话内同时驻留多份文档，可用文档标识在各工具间切换。
- 容量受控：默认上限 + LRU 淘汰，避免驻留文档把内存打穿。
- 既有单文档调用方零改参：`doc` 缺省、`close` 无入参、`list` 出参形状均不变。

**Non-Goals:**

- 跨文档聚合 / 对比查询（core 查询句柄仍是单文档语义）。
- 空闲自动回收、调用方指定淘汰对象、无上限模式。
- GUI（WinForms）与 Next 宿主的单活动文档模型。

## Decisions

### D1 会话模型 = 文档表 + 活跃指针 + 单调使用序号

`Map<docId, ResidentDoc>` 取代单槽；另存 `activeDocId` 与每条记录的 `lastUsedSeq`（进程内单调递增计数器，不用时间戳，避免同毫秒并列与时钟回拨）。`docId` 继续单调递增、**不复用**——保证「失效标识」返回 `TOOL_DOC_NOT_FOUND`，不会指向后来新建的文档。

备选：数组 + 线性查找（文档数 ≤4，本来够用）——否决：`docId` 查找在每个工具入口都要发生，Map 语义更直白，且淘汰排序需稳定序号。

### D2 淘汰时机 = 先建后淘汰，且在打开互斥队列内

`openInner()` 沿用「先建后切」：新文档 `buildDoc` 成功后写入文档表，若条目数超过上限，按 `lastUsedSeq` 升序淘汰直至回到上限（**永不淘汰刚加入的文档**）。打开失败时文档表不变，不会误淘汰。

代价：新档构建期间引擎内会短暂多持一个句柄，内存峰值可达「上限 + 1 份索引」。这是刻意的取舍——若改为「先淘汰后建」，新档打开失败时被淘汰的档无法恢复，违背既有「打开失败保留会话状态」语义。峰值在工具描述中披露。另：`maxResidentDocs` 设为 1 时本模型退化为既有单档行为（打开新路径即淘汰旧档）。

理由：与既有「打开失败保留原文档」的原子语义同构；淘汰发生在同一 `openQueue` 串行段内，无需额外锁。

### D3 活跃文档 = 最近一次成功打开

「打开成功」含复用同路径的重复打开；`doc` 显式引用**只更新 `lastUsedSeq`，不改变活跃文档**。因此 `doc` 缺省始终指向「我最后打开的那个文件」，查询行为无副作用。

备选：引用即活跃（否决）——AI 用 `doc=A` 查一次后，下一条省略 `doc` 的查询会突然换到 A，缺省含义随历史漂移，难以预测。

### D4 文档解析统一收口到 manager

新增 `resolveResident(docId?: string): ResidentDoc`：缺省取活跃文档；标识未命中（含已淘汰、已关闭）抛 `TOOL_DOC_NOT_FOUND`。各 manager 方法（`rows` / `count` / `window` / `resolve` / `marksWrite` / `marksNavigate` / `export` / `aggregate` / `crashes`）增加可选 `docId` 入参并在入口解析；工具层删除自写的 `manager.current()` 比对，只做参数透传。

理由：现状把「标识校验」散在 8 个工具里，多文档后每处都要改一遍，必然漏；收口到一条解析路径后，错误码与口径只在一处。

### D5 `list` 返回会话全景

无 `path`：返回全部驻留文档；有 `path`：先打开/复用，再返回全部驻留文档。排序 = 打开序号降序（最近打开在前）。每条元信息带 `active` 布尔，会话内恰一条为真。`docs` 数组形状不变，单文档场景除新增该布尔字段外与现状完全一致（一项）。

备选：有 `path` 时只返回新开项（否决）——调用方要做对比还得再调一次 `list` 才知道会话里还有什么。

### D6 `close` 增加可选 `doc`，出参形状不变

- 带 `doc`：关闭该文档并释放句柄，其余不动；标识不存在 → `TOOL_DOC_NOT_FOUND`。
- 省略：关闭活跃文档，其余保留；无驻留文档 → 幂等 `closed: false`（MUST NOT 报错）。
- 关闭后活跃指针切到剩余文档中打开序号最大者，无剩余则清空。
- 关闭/淘汰动作仍入 `openQueue` 串行（装载进行中调用时排队到装载完成后执行，不取消打开）。

### D7 淘汰与导出作业的解耦

淘汰复用既有 `closeAndFree`；导出作业在启动时已持有独立于源句柄的数据引用（`close` 既有契约），因此淘汰不中断作业。实现时需确认 `export()` 在作业生命周期内不再次读取「文档表」中的元信息。

### D8 新鲜度检查按目标文档执行

`ensureFresh()` 改为作用于解析出的目标文档：源文件被改写时只重建该文档（保留其 `docId`），其他文档不受影响；代理渠道文档沿用既有「不按本地戳判新鲜」口径。

### D9 配置项 `maxResidentDocs`

`config.json` 新增 `maxResidentDocs`（正整数，缺省 4，非法 → 记诊断并回落缺省），沿用 `config.ts` 的字段级回落；经 `storage-roots` 解析后的 config 透传给 `DocumentManager` 构造。该值只约束驻留文档数，与侧车缓存上限（`entryLimitBytes` / `dirLimitBytes`）无关。

### D10 描述面与断言同步

`list` / `close` 与 8 个带 `doc` 的工具：字段说明统一改为「缺省作用于活跃文档（会话内最近打开的文档）」，描述补多文档、容量上限与淘汰口径；模块头注释同步。`tool-description-sync.test.ts` 增加多文档文案断言，`tool-schema-surface.test.ts` 增 `close.doc` 可选声明与 `list` 出参 `active` 声明断言，防描述与行为漂移。

### D11 并发口径：不引入文档引用计数

`openQueue` 仍只串行「打开 / 重建 / 关闭 / 淘汰」。查询与导出继续进行，不使用引用计数推迟淘汰：

- 导出作业本就持有独立数据引用（既有契约），淘汰不使其失败。
- 普通查询撞上淘汰时，按既有错误通道返回，MUST NOT 使服务端崩溃或返回未知错误。这与当前 `close` 撞上在途查询的暴露面相同，本变更不扩大风险面，只把它写进规范。
- `close` 携带的标识在排队期间被其它调用关闭或淘汰时，返回 `TOOL_DOC_NOT_FOUND`（与查询口径一致），不返回 `closed:false`——避免调用方把「没关到」误判为幂等成功。

备选：引用计数（否决）——每条查询路径都要登记/注销，收益仅是消除该类偶发错误，复杂度不成比例。

### D12 契约版本 0.8.0 → 0.9.0

`list` 无路径返回多档、旧 `docId` 不再随新开失效，属行为语义不兼容变更；`close` 新增可选 `doc`、`docs` 项新增 `active` 属兼容新增。按 `mcp/server-shell` 的契约版本口径递增 minor，并同步 `info` 自述断言与 README。

### D13 测试夹具支持多 slot

现有假引擎多处 `plan` 恒返回 `slot: 1`，两档并存时会同槽串扰。夹具改为每次 `plan` 递增分配 slot，并记录 `closeAndFree` 的 slot 序列，供「淘汰了哪一个」断言使用。

## Risks / Trade-offs

- [驻留 4 份大文档内存可达数 GB] → 默认上限 4（而非无上限），可配置降到 1/2；描述中披露淘汰语义，调用方可显式 `close`。
- [工具层漏改某处标识校验] → 解析统一收口（D4），并以工具级用例覆盖每个带 `doc` 的工具在「两文档并存」下的取档正确性。
- [淘汰静默，AI 误以为文档仍在] → `TOOL_DOC_NOT_FOUND` 描述提示「可能已关闭或淘汰」，`list` 可随时查看会话全景。
- [旧客户端依赖「打开新路径后旧标识失效」] → 该依赖方向本身就是缺陷；语义变更在 proposal 标 BREAKING 并在工具描述中写明，入参形状不变。
- [进程内单调序号在超长会话溢出] → JS 安全整数范围内不可达（每次使用 +1），不额外处理。

## Migration Plan

- 无数据/schema 迁移：配置缺省即兼容旧部署；`docs` 出参与工具入参形状不变（仅新增 `active` 与 `close.doc`）。
- 契约版本递增到 `0.9.0`，调用方若按版本分支需相应更新。
- 部署按既有约定：worktree 内 `npm run build` 产出 `dist/`，备份部署目标原 `dist/` 后同步，冒烟断言工具清单与描述文案；回滚 = 恢复备份目录。
