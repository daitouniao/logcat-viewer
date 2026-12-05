namespace Next.App.Services;

/// <summary>
/// 选中底色绘制决策（design D5）：选中底色只依赖视图行号与选择集合，
/// 与行数据是否就绪无关——页未就绪的占位行也绘制选中态。
/// 崩溃底色 / 标记底色仍只依据已取回的行数据，不在本决策内。
/// </summary>
public readonly record struct SelectionPaint(bool PaintSelectionBackground)
{
    public static SelectionPaint For(bool pageReady, bool isSelected) => new(isSelected);
}
