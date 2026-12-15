using System.Text;
using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 记录原文取值（本 change 后仅供崩溃行还原与完整记录窗口使用；复制链路统一走
/// <see cref="TableCopyBuilder"/> 的可见列拼装，design D4）。
/// </summary>
internal static class CopyTextBuilder
{
    internal static string RowText(LogcorePageRow row) => Encoding.UTF8.GetString(row.Raw);
}
