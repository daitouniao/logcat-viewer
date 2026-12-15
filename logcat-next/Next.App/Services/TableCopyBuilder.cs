using Next.App.Controls;
using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 复制内容拼装（design D14 + 本 change）：每行以 0 基序号（纯数字，不含标记符号）起头，
/// 其后按界面列序输出各可见数据列，被隐藏的列不输出。单元格用分号 `;` 分隔、行间用换行符，
/// 不做转义或替换。崩溃行正文列还原完整原文（对齐旧壳「摘要只用于显示」口径）。
/// 列值复用画布取值函数，保证「所见即所拷」。Ctrl+C 与右键「复制」同口径（design D4）。
/// </summary>
internal static class TableCopyBuilder
{
    /// <param name="visibleColumnIds">界面当前可见数据列（含正文列，按界面列序）。</param>
    internal static string Build(
        IEnumerable<LogcorePageRow> rows,
        IReadOnlyList<string> visibleColumnIds,
        bool dltLayout)
    {
        var builder = new System.Text.StringBuilder();
        var firstRow = true;
        foreach (var row in rows)
        {
            if (!firstRow)
            {
                builder.Append('\n');
            }
            firstRow = false;
            builder.Append(row.Ord);
            foreach (var columnId in visibleColumnIds)
            {
                builder.Append(';');
                // 崩溃行的界面正文列显示摘要：表格复制还原完整原文
                builder.Append(columnId == ColumnLayout.MessageColumnId && row.CrashKind is not null
                    ? CopyTextBuilder.RowText(row)
                    : LogCanvas.CellText(row, columnId, dltLayout));
            }
        }
        return builder.ToString();
    }
}
