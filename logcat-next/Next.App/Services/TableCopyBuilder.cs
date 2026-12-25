using Next.App.Controls;
using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 复制内容拼装（copy-source-text D1/D2/D3）：按源格式分派——
/// Logcat 格式源每行输出记录源文本原样（无序号、无分隔符、不转义；崩溃行源文本行即完整原文）；
/// Dlt 格式源维持可见列拼装——每行以 0 基序号（纯数字，不含标记符号）起头，
/// 其后按界面列序输出各可见数据列，被隐藏的列不输出，单元格用分号 `;` 分隔、行间用换行符，
/// 不做转义或替换，崩溃行正文列还原完整原文（对齐旧壳「摘要只用于显示」口径）。
/// Dlt 分支列值复用画布取值函数，保证「所见即所拷」。Ctrl+C 与右键「复制」同口径。
/// </summary>
internal static class TableCopyBuilder
{
    /// <param name="isDltFormat">源描述格式轴是否为 Dlt。</param>
    /// <param name="visibleColumnIds">Dlt 源界面当前可见数据列（含正文列，按界面列序）；Logcat 格式源不取列，忽略。</param>
    /// <param name="numbering">对外行号口径（序数列与 `#` 列同口径；缺省文档行号）。</param>
    internal static string Build(
        IEnumerable<LogcorePageRow> rows,
        IReadOnlyList<string> visibleColumnIds,
        bool isDltFormat,
        LogcoreLineNumbering? numbering = null)
    {
        var lineNumbering = numbering ?? LogcoreLineNumbering.Document;
        // Logcat 格式源：源文本行本身信息完整（threadtime 原始格式），按行序原样输出。
        if (!isDltFormat)
        {
            return string.Join("\n", rows.Select(CopyTextBuilder.RowText));
        }
        var builder = new System.Text.StringBuilder();
        var firstRow = true;
        foreach (var row in rows)
        {
            if (!firstRow)
            {
                builder.Append('\n');
            }
            firstRow = false;
            builder.Append(lineNumbering.ToDisplay(row.Ord));
            foreach (var columnId in visibleColumnIds)
            {
                builder.Append(';');
                // 崩溃行的界面正文列显示摘要：表格复制还原完整原文
                builder.Append(columnId == ColumnLayout.MessageColumnId && row.CrashKind is not null
                    ? CopyTextBuilder.RowText(row)
                    : LogCanvas.CellText(row, columnId, dltLayout: true));
            }
        }
        return builder.ToString();
    }
}
