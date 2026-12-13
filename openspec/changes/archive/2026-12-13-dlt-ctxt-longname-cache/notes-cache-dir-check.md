# 备注：宿主缓存目录事实核查（tasks 4.3）

日期：2026-12-13

## 结论

**维持「宿主零接线」设计**：实际经 logcore 内核打开 DLT 源的宿主（logcat-next、mcp）在所有文件打开请求中均恒传 `options.sidecar.dir`，内核在该目录下托管固定名持久映射文件 `dlt-ctxt-names.json`；无需任何宿主接线改动。

## 逐宿主事实

| 宿主 | 打开 DLT 走内核？ | 打开请求是否传缓存目录 | 目录取值 |
| ---- | ---- | ---- | ---- |
| logcat-next | 是（`LogFileLoader.BuildRequest` 组装 File 请求） | **恒传**（所有 File 打开，含 DLT） | `StorageRoots.CacheDir` = 持久化根下 `cache/core` |
| mcp | 是（`buildRequestJson` 组装 File 请求） | **恒传**（所有打开，含 DLT） | `storage-roots` 的 `cacheDir`：env / config / 部署目录 `cache` / `%LOCALAPPDATA%\<app>\cache` 四级解析 |
| logcat-viewer（WinForms） | **否**——不经 logcore 引擎打开源（`Services/Logcore/` 包装类当前无调用方），且无 `.dlt` 打开能力 | 不适用 | 不适用 |

## 口径说明

- next 与 mcp 的缓存目录取值各自独立（不同应用各自的缓存根），默认不同值；持久映射的跨应用共享仅在两宿主配置为同一目录时发生，同应用内跨文件共享恒成立。与 design D4「宿主传目录、内核管文件」口径一致。
- 内核对「宿主未传 sidecar 目录」的打开请求降级为纯会话内映射（`CtxtState` 不绑文件），解码行为不受影响。
