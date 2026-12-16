using System.Text;
using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 记录原文取值：Logcat 格式源的复制链路与崩溃行还原、完整记录窗口共用本路径
/// （源文本行即完整记录原文）；Dlt 格式源复制链路仅在崩溃行正文列还原时取本路径。
/// </summary>
internal static class CopyTextBuilder
{
    internal static string RowText(LogcorePageRow row) => Encoding.UTF8.GetString(row.Raw);
}
