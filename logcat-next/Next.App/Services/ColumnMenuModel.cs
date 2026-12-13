using Next.Interop;

namespace Next.App.Services;

/// <summary>列选择菜单项：列标识、文案键与当前勾选态（本 change D7）。</summary>
public sealed record ColumnMenuItem(string ColumnId, string LabelKey, bool Visible);

/// <summary>
/// 表头列选择菜单的构建（纯逻辑，无 UI 依赖）：仅 DLT 源提供菜单，按列池顺序列出数据列，
/// 声明中不在列池内的未知列按声明序追加；序号列不可勾选，故不出现在菜单项中。
/// </summary>
public static class ColumnMenuModel
{
    public static IReadOnlyList<ColumnMenuItem> Build(
        bool supported,
        IReadOnlyList<LogcoreColumnDef> declared,
        Func<string, bool> isVisible,
        Func<string, string> labelKeyFor)
    {
        if (!supported || declared.Count == 0)
        {
            return [];
        }
        var declaredIds = declared.Select(column => column.Id).ToHashSet(StringComparer.Ordinal);
        declaredIds.Remove(ColumnLayout.RowColumnId);
        var ordered = ColumnLayout.DltColumnPool
            .Where(declaredIds.Contains)
            .Concat(declaredIds.Where(id => !ColumnLayout.DltColumnPool.Contains(id)));
        return ordered
            .Select(id => new ColumnMenuItem(id, labelKeyFor(id), isVisible(id)))
            .ToArray();
    }
}
