namespace logcat.Services;

/// <summary>英文译文表：设备操作（截图 / 录屏 / run-as / 设备操作总窗口）。</summary>
static partial class LocTable
{
    public static Dictionary<string, string> DeviceUi() => new Dictionary<string, string>()
    {
        ["截图"] = "Screenshot",
        ["录屏"] = "Screen Record",
        ["文件浏览"] = "File Browser",
        ["安装 APK"] = "Install APK",
        ["卸载 APK"] = "Uninstall APK",
        ["请先在主窗口选择设备"] = "Select a device in the main window first",
        ["上次 root 检测未得到明确结果（su 授权可能被拒绝或等待超时）。\n是否重试 root 检测？设备端可能弹出授权提示。"] =
            "The last root detection got no definite result (su authorization may have been denied or timed out).\nRetry root detection? The device may pop up an authorization prompt.",

        // ── 截图 ──
        ["截图 — {0}"] = "Screenshot — {0}",
        ["截图数据为空"] = "Screenshot data is empty",
        ["截图失败：{0}"] = "Screenshot failed: {0}",

        // ── 录屏 ──
        ["录屏 — {0}"] = "Screen Recording — {0}",
        ["点击「开始录屏」录制设备屏幕"] = "Click \"Start Recording\" to capture the device screen",
        ["开始录屏"] = "Start Recording",
        ["停止录屏"] = "Stop Recording",
        ["拉取到本地…"] = "Pull to Local…",
        ["录屏中…"] = "Recording…",
        ["录屏完成（{0:F1} 秒），可拉取到本地"] = "Recording finished ({0:F1}s), ready to pull locally",
        ["已拉取 → {0}"] = "Pulled → {0}",
        ["拉取失败：{0}"] = "Pull failed: {0}",
        ["● 录屏中  {0:D2}:{1:D2}"] = "● Recording  {0:D2}:{1:D2}",

        // ── run-as 模式 ──
        ["run-as 模式"] = "run-as Mode",
        ["应用包名（可输入，或从访问过的包名中选择）："] = "App package (type it, or pick from visited packages):",
        ["受限目录（/data/data 等）的文件将以该应用的身份直接读取或写入，不经设备端中转目录；应用需为可调试应用。"] =
            "Files in restricted directories (such as /data/data) are read and written directly as that app, without any device-side relay directory; the app must be debuggable.",
        ["请输入应用包名。"] = "Please enter an app package name.",
        ["回到 root 模式"] = "Back to root Mode",
        ["退出 run-as 模式"] = "Exit run-as Mode",
        ["切换包名…"] = "Switch Package…",

        // ── 记录详情 ──
        ["记录 #{0}"] = "Record #{0}",
// 键里的 \n 是 verbatim 字符串里的字面两字符（反斜杠 + n），
        // 与调用点 Loc.T(@"把字面的 \n 也拆成真实换行") 完全一致
        ["把字面的 \\n 也拆成真实换行"] = "Also turn literal \\n into real line breaks",

        // ── 传输失败分类（流式通道）──
        ["正在准备传输：正在经流式通道读取…"] = "Preparing transfer: reading over the streaming channel…",
        ["正在准备传输：正在经流式通道写入…"] = "Preparing transfer: writing over the streaming channel…",
        ["传输未完成：预期 {0} 字节，实际 {1} 字节，半成品已删除"] =
            "Transfer incomplete: expected {0} bytes, got {1}; the partial file was deleted",
        ["传输未完成：预期 {0} 字节，实际 {1} 字节"] = "Transfer incomplete: expected {0} bytes, got {1}",
        ["读取 {0} 需要 root 权限或进入 run-as 模式"] = "Reading {0} requires root privileges or run-as mode",
        ["写入 {0} 需要 root 权限或进入 run-as 模式"] = "Writing {0} requires root privileges or run-as mode",
        ["该应用不可调试，run-as 不可用，需要 root 权限才能读取 {0}"] =
            "That app is not debuggable, so run-as is unavailable; root privileges are required to read {0}",
        ["该应用不可调试，run-as 不可用，需要 root 权限才能写入 {0}"] =
            "That app is not debuggable, so run-as is unavailable; root privileges are required to write {0}",
        ["设备端文件不存在：{0}"] = "File not found on device: {0}",
        ["设备端读取失败：{0}{1}"] = "Device-side read failed: {0}{1}",
        ["设备端写入失败：{0}{1}"] = "Device-side write failed: {0}{1}",
    };
}