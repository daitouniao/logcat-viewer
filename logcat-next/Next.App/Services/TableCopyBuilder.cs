using Next.App.Controls;
using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 复制为表格行的拼装（design D14）：每行以行号（纯数字，不含标记符号）起头，
/// 其后按界面列序输出各可见数据列（决策 D5 甲：隐藏列不输出——当前列集即全部可见列），
/// 末列正文。单元格用制表符分隔、行间用换行符，不做转义或替换（与旧壳同口径）。
/// 崩溃行正文列还原完整原文（对齐旧壳「摘要只用于显示」口径）。列值复用画布取值函数，
/// 保证「所见即所拷」。
/// </summary>
internal static class TableCopyBuilder
{
    internal static string Build(
        IEnumerable<LogcorePageRow> rows,
        IReadOnlyList<string> dataColumnIds,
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
            builder.Append(row.Ord + 1);
            foreach (var columnId in dataColumnIds)
            {
                builder.Append('\t');
                builder.Append(LogCanvas.CellText(row, columnId, dltLayout));
            }
            builder.Append('\t');
            // 崩溃行的界面正文列显示摘要：表格复制还原完整原文
            builder.Append(row.CrashKind is not null ? CopyTextBuilder.RowText(row) : LogCanvas.CellText(row, "message", dltLayout));
        }
        return builder.ToString();
    }
}
