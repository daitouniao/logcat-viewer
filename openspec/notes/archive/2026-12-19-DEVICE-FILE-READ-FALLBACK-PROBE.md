# 设备文件下载失败取证：非 root 设备受限路径读取通道探针（2026-12-19）

- 状态：待评审（探索结论，不含实施）
- 日期：2026-12-19
- 关联：待办 API `group=logcat` 第 2 项（"非 root 设备能看到 data/data/包名中的文件，但下载失败"）；`openspec/specs/uicore/device-file-transfer/spec.md`（既有传输进度与文案契约）；change `device-file-read-fallback`（本笔记为其事实依据）
- 验收结论：不适用（只做探针取证，不实施）

> 口径：以 4 台在线真机（adb over TCP）为探针对象，以 `adb shell` / `adb pull` / `adb exec-out` 的实际返回为事实依据。设备标识按 SDK 分组描述，不记录本机路径与设备网络信息；无法由探针证实的判断显式标【推测】。

## 0 结论速览

**根因不是「本机临时目录没权限」**，而是**设备端中转目录在分区存储下对应用不可写**：

1. `adb pull` 的 sync 服务**恒以 shell 身份（uid=2000）运行**，与设备是否 root 无关；因此 `/data/data/**` 直连 pull 必然 `Permission denied`（三台设备实测一致）。
2. 现有读通道把受限路径**先 `cp` 到设备端中转目录再经 sync 拉回**。root 模式的中转目录是 `/data/local/tmp`，实测可行；但 **run-as 模式的中转目录是 `/sdcard/Download`，在 Android 10+（SDK 30 实测）run-as 身份写它直接 `Permission denied`**——这正是"能列目录、下载必失败"的直接成因。
3. 同一写操作在 **Android 8.1（SDK 27 实测）成功**（run-as 身份可写 `/sdcard/Download`）→ 该失败是**分区存储引入后的版本相关回归**，与具体设备无关。
4. **`adb exec-out` 流式通道可行且二进制完好**：`exec-out run-as <pkg> cat <file>` 与 `exec-out su -c "cat <file>"` 均能把字节原样送到本机（8.7 MB APK 落地后 ZIP 魔数 `50 4B 03 04` 完好、文本内容一致）→ 这是唯一不依赖设备端中转目录的读通道。

## 1 探针环境

| 组 | SDK（Android） | su 可用性 | 用途 |
| --- | --- | --- | --- |
| A | 30（11） | Magisk su 可用（`uid=0`，`context=u:r:magisk:s0`） | 现代分区存储行为 |
| B | 27（8.1） | Magisk su 可用 | 旧系统对照 |
| C / D | 29 / 30 | Magisk su 可用 | 交叉验证 |

全部 4 台设备 `adb shell id` 均为 `uid=2000(shell)`，即 **adbd 非 root**（与用户所述"非 root 设备"一致）；root 能力来自设备侧 `su`，不是 adbd 提权。

## 2 逐条证据

### E1 直连 pull 对受限路径必然失败

```
adb shell ls -l /data/data/<pkg>
→ ls: /data/data/<pkg>: Permission denied

adb pull /data/data/<pkg>/shared_prefs <local>
→ adb: error: failed to stat remote object '...': Permission denied
```

设备有可用 `su`（`su -c id` → `uid=0(root)`）时，**shell 直连依然失败**——印证 sync 通道与设备 root 状态无关（代码注释 `logcat-uicore/Controls/DeviceFilePane.cs:496-501` 已有同结论）。

### E2 run-as 模式下"能列、不能下"

run-as 身份可读自己的数据目录：

```
adb shell run-as <debuggable-pkg> ls -l /data/data/<pkg>/files
→ total 0                      # 读取成功
```

但现有下载链路的设备端第一步（`cp` 到中转目录）在现代 Android 上失败：

```
adb shell run-as <pkg> touch /sdcard/Download/_probe_ra
→ touch: '/sdcard/Download/_probe_ra': Permission denied
```

且 `/sdcard/Android/data/<pkg>/files` 同样不可用（父目录 `/sdcard/Android` 不可写、该应用目录在设备上不存在）→ **run-as 身份在 Android 10+ 没有任何可用的共享存储落点**，中转式读通道在该系统版本上不成立。

### E3 同一写操作在 Android 8.1 成功（版本相关回归）

```
（SDK 27）adb shell run-as <pkg> touch /sdcard/Download/_probe_sdk27
→ 无错误；ls -l 显示：-rw-rw---- 1 root sdcard_rw 0 ... /sdcard/Download/_probe_sdk27
```

→ run-as 中转方案在旧系统可用、在 Android 10+ 必然失败；**不能用"中转目录可写"作为设计假设**。

### E4 root 模式中转链路本身可用（对照组）

```
adb shell su -c 'cp /data/data/<pkg>/shared_prefs/settings.xml /data/local/tmp/_adb_probe3 && chmod a+r /data/local/tmp/_adb_probe3 && ls -lZ /data/local/tmp/_adb_probe3'
→ -rw-r--r-- 1 root root u:object_r:shell_data_file:s0 174 ...

adb pull /data/local/tmp/_adb_probe3 <local>
→ 1 file pulled（174 bytes）
```

→ root 模式下现有中转链路（含 `chmod a+r` 让 sync 读得到）**没有问题**；失效面集中在 run-as 模式。

### E5 exec-out 流式通道二进制完好

```
adb exec-out run-as <pkg> cat /data/data/<pkg>/files/_probe.txt
→ 内容：hello-probe

adb exec-out run-as <pkg> cat /system/framework/framework-res.apk
→ 落地 8,773,049 字节，首 4 字节 50-4B-03-04（ZIP 魔数，未被字符解码污染）

adb exec-out su -c 'cat /system/framework/framework-res.apk'
→ 落地 8,803,798 字节，首 4 字节 50-4B-03-04
```

→ **`exec-out` 流式读取在 run-as 与 root 两种身份下都可用，且不依赖设备端任何可写落点**，是受限路径读取的根本解。

### E6 目录型 `cp` 不成立（澄清项，非本刀缺陷）

```
adb shell su -c 'cp /data/data/<pkg>/shared_prefs /data/local/tmp/_adb_probe1'
→ cp: Skipped dir '...': No such file or directory
```

`cp` 不带 `-r` 拷不了目录。但**产品路径不涉及目录 cp**：目录在传输前由 `find <path> -type f` 展开为文件列表（`DeviceFilePane.cs:437-464`），逐文件下载 → 此项**不是缺陷**，本刀不做目录打包下载。

### E7 run-as 身份读不到共享存储里的中转文件（上传方向同源缺陷）

```
adb shell echo hi > /sdcard/Download/_shell_probe && chmod 644 /sdcard/Download/_shell_probe
→ -rw-rw---- 1 root everybody u:object_r:fuse:s0 3 ... /sdcard/Download/_shell_probe

adb shell run-as <debuggable-pkg> cat /sdcard/Download/_shell_probe
→ cat: /sdcard/Download/_shell_probe: Permission denied

adb shell run-as <debuggable-pkg> cp /sdcard/Download/_shell_probe /data/data/<pkg>/files/_x
→ cp: bad '/sdcard/Download/_shell_probe': Permission denied
```

→ 上传链路（`PushFileAsync`）的收尾步骤正是「用提权身份把中转文件 `cp` 到目标路径」；run-as 身份读不到中转文件 → **run-as 模式下的上传在 Android 10+ 同样必然失败**（与读方向同源，但发生在收尾而非准备阶段）。结合 E3（Android 8.1 可写可读 `/sdcard/Download`）：**上传方向在旧系统上仍可用**。后续决策（2026-12-19 用户拍板）：写方向改走 `exec-in` 流式（E8），中转仅作极端环境兜底，且**兜底目录由代码固定、不再提供中转目录配置项**（原「保留中转目录设置项」的想法随之作废）。

### E8 上传方向可用 `exec-in` 流式写入（不经任何中转目录）

```
adb exec-in run-as <debuggable-pkg> tee /data/data/<pkg>/files/_execin.bin   # stdin = 本机文件
→ 设备端：-rw-rw-rw- 1 u0_a228 u0_a228 5000 ... _execin.bin      # 写入成功，属主为应用

回读校验：adb exec-out run-as <pkg> cat <该文件>
src hash (SHA256): 8026E5C96CF1E502C8DEB3E89F8B8BC342F5039B871911A92EB10EDF9C6542D3
back hash(SHA256): 8026E5C96CF1E502C8DEB3E89F8B8BC342F5039B871911A92EB10EDF9C6542D3
```

→ 应用身份可**直接写自己的目标路径**，不需要任何设备端中转目录，也不依赖「应用能读中转文件」这个在 Android 10+ 不成立的前提。上传方向因此存在与读方向对称的流式解（`exec-in` 对 `exec-out`），而非只能靠中转目录兜底。

### E9 中转候选位置的双身份可写性矩阵（上传方向）

| 候选目录 | shell（sync 身份）可写 | 应用身份（run-as）可读/可写 |
| --- | --- | --- |
| `/sdcard/Download` | ✓ | ✗（E2/E7：写与读均被拒） |
| `/data/local/tmp` | ✓ | ✗（实测 `touch` → Permission denied） |
| `/sdcard` 顶层 | ✓ | ✗（实测 `ls /sdcard` → Permission denied） |
| `/sdcard/Android/data/<包名>` | ✓（`sdcard_rw` 组 rwx） | ✓（应用自有目录，属主即应用）——但前提是该目录已存在，应用身份无法自行创建（父目录 `/sdcard/Android` 不可写） |
| 应用私有目录 `/data/data/<包名>/…` | ✗（shell 读不到） | ✓ |

→ 「多备几个通常存在的目录」只能覆盖**写不进去**的失败；当前上传的失败是**应用读不到中转文件**（E7），换目录不解决。唯一同时满足两端的公共位置是应用自有外部目录，且依赖其已存在——而 E8 的流式写入根本不需要它。

### E10 exec 通道的 stderr 混入与退出码缺失（失败判定不能依赖 exec 的退出码）

```
adb exec-out run-as <pkg> cat /data/data/<pkg>/files/_not_exist
→ 进程退出码：0
→ stderr：空
→ stdout：86 字节的错误文本（如 "run-as: Package ... is not debuggable"）
```

→ `exec-out` / `exec-in` **失败时退出码仍为 0、stderr 为空，错误文本混进 stdout**（二进制流里会被当作数据）。因此失败判定**不能**用 exec 通道的 stderr / 退出码；改为「shell 通道预检（取大小 / 判定可写性，并按输出文本分四类）→ 流式搬运 → 按字节数校验 → 不符即失败并删半成品」。

### E11 shell 通道的预检命令可用（取大小 / 判可写 / 原子替换）

```
adb shell "run-as <pkg> stat -c %s '/data/data/<pkg>/files/_execin.bin'"
→ 5000（exit=0）

adb shell "run-as <pkg> test -w '<dir>'"   → 可写性判定可用
adb shell "run-as <pkg> mv '<a>' '<b>'"   → 同目录临时名 → 原子替换可用
```

→ 预检与写后校验统一走 shell 通道（单参数整条命令可用），不依赖 exec 通道的退出码语义。

### E12 Su 型与 Adbd 型 root 的访问能力分野（由 sync 身份决定）

```
（Su 型设备）adb shell id       → uid=2000(shell) groups=...(shell)
（Su 型设备）adb root           → adbd cannot run as root in production builds
（Su 型设备）adb shell id（再测）→ uid=2000(shell)            # adbd 仍是 shell
（Su 型设备）adb pull /data/data/<pkg>/shared_prefs
                               → failed to stat remote object: Permission denied
```

→ **root 与「能否直读受限路径」不是同一件事**：访问能力属于 adbd 及其 sync 服务，`su -c` 只提升 shell 命令权限，提不动 sync。于是分成两型：

| root 形态 | adbd 身份 | sync 身份 | 受限路径直连 pull/push | 需要的通道 |
| --- | --- | --- | --- | --- |
| Adbd 型（`adb root` 生效：模拟器 / userdebug 工程机） | uid=0 | uid=0 | **可以**，中转多余 | 直连同步通道 |
| Su 型（Magisk 等绝大多数 root 手机） | uid=2000(shell) | uid=2000(shell) | **不行**（上例实测） | 设备端中转 + 同步通道，或流式通道 |

**验证缺口**：本机 4 台探针设备全为 production build（`adb root` 被拒），**无 Adbd 型设备可实测**；Adbd 型直连的依据是 adbd 以 root 身份重启后 sync 服务随之具备 root 权限这一既有语义，落地时须在模拟器 / userdebug 工程机上补验。

### E13 exec-out / exec-in 必须逐参数传入（命令串当单参数则命令不生效）

```
错误写法（整条命令串作单个参数）：
adb exec-out "run-as <pkg> cat '/data/data/<pkg>/files/_x.bin'"
→ stdout 仅 86 字节错误文本（命令未被执行）

adb exec-in "run-as <pkg> tee '/data/data/<pkg>/files/_y.bin'"
→ 设备端文件未创建

adb exec-out "run-as <pkg> mv '<a>' '<b>'"
→ 未发生替换
```

```
正确写法（逐参数传递）：
adb exec-out run-as <pkg> cat /data/data/<pkg>/files/_x.bin   → 字节流正常
adb exec-in  run-as <pkg> tee /data/data/<pkg>/files/_y.bin   → 写入成功
adb exec-out run-as <pkg> mv <a> <b>                          → 替换成功
```

→ `exec-out` / `exec-in` **不经设备 shell**，由 adb 逐参数转义；把整条命令串当单个参数传入时，命令不被解释执行。`adb shell` 则相反——单参数整条命令可用（E11 的预检即依赖此形态）。→ **流式通道的命令构造必须产出参数数组，不能拼成单个字符串**。

## 3 对现有实现的对照

| 环节 | 现状（`logcat-uicore/Controls/DeviceFilePane.cs`） | 探针判定 |
| --- | --- | --- |
| 通道判定 `NeedsRelay`（`:500-501`） | 非 root 且未进 run-as 时为 false → 直连 pull | 该路径必然失败（E1），但失败文案未分类 |
| root 中转（`:557-579`） | `cp` → `chmod a+r` → sync pull → `rm` | **可用**（E4） |
| run-as 中转（`RelayDir` = `/sdcard/Download`，`:481`） | `cp` → `chmod a+r` → sync pull → `rm` | **在 Android 10+ 必然失败**（E2/E3） |
| 本机落盘（`:547-548`、`:541`） | 用户选定路径 + `FileShare.Read` 打开 | **无系统临时目录依赖**，与用户猜测的"临时目录没权限"无关 |
| 目录展开（`:437-464`） | `find -type f` 展开 | 正常（E6） |
| 上传方向（`PushFileAsync` `:590`） | 中转 → 提权身份 `cp` 回目标 | **Android 10+ 必失败**（E7：run-as 读不到中转文件）；Android 8.1 可用 |

## 4 设计输入（结论式，不替代 change 的 design.md）

1. 提权读通道应改为 **`exec-out` 流式**，消除"设备端中转目录可写"这一脆弱假设；root 模式可一并统一（少一次设备端写、少一次残留清理、避免 `/data/local/tmp` 空间占用）。
2. **无提权模式**下的受限路径读取必须**明确失败并分类引导**（需 root / 需 run-as / 应用不可调试），不得以笼统报错收场。
3. 流式通道的字节总量可经设备端 `stat -c %s` 取得 → 可给出真实百分比；不可得时按既有 spec 的不确定态处理。
4. 二进制保真要求：**不得经字符解码再编码**（现有 `RunAdbAsync` 用 `StandardOutputEncoding = UTF8`，只适合文本命令；流式读文件必须走 `BaseStream`）。
5. 上传方向（`PushFileAsync`）与读方向同源但不必同解：读可绕开设备端文件系统（`exec-out`），写也能（`exec-in`，E8 已实测字节一致）→ 上传方向的上位修法是**流式写入**，不是中转目录兜底（E9）。**最终决策（2026-12-19 用户拍板）**：读、写两向一并改流式优先；中转目录仅作流式不可用时的**代码级兜底**（候选固定 `/data/local/tmp` → `/sdcard/Download`，不提供配置项，Q5/Q8）。
6. 流式命令必须**逐参数**传给 `exec-out` / `exec-in`（E13），不能拼成单个命令串参数；`adb shell` 预检则用单参数整条命令（E11）。
7. 失败判定**不使用** exec 通道的 stderr / 退出码（E10）：改为 shell 通道预检 → 流式搬运 → 字节数校验 → 不符即失败并删半成品（写方向先写同目录临时名再 `mv` 原子替换）。
8. root 分两型（E12）：Su 型（sync 身份仍是 shell）维持设备端中转；Adbd 型（`adb root` 生效）走**直连 sync**，不产生设备端中转副本，写入仍按目标目录属主 chown 改回。
9. 截图（framebuffer 服务）与录屏（sync + `/sdcard` 直达）**不经被改分支**，不受本刀影响。

## 5 未取证 / 待人工补验

- 用户实际遇到的那台设备不在手边，**其 su 是否可用、应用是否 debuggable 未取证**；本笔记的根因结论是在"run-as 模式下列出成功、下载失败"这一形态下成立的（与用户描述吻合），若那台设备实为 root 模式，则失败点需按 E4 重新定位。
- `stat -c %s` 在各设备的 toybox 可用性未逐台验证（设计中按"不可得则退化为不确定态"处理，不依赖它）。
- **Adbd 型 root 设备无实机**（E12 验证缺口）：需模拟器或 userdebug 工程机补验「受限路径直连同步通道 + 设备端无中转副本」。
- GUI 层面的 8 项人工验收记录见 change 目录的 `verification.md`。
