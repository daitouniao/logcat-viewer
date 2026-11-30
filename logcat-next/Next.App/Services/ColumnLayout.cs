namespace Next.App.Services;

/// <summary>
/// 固定列（# / Time / PID / TID / Lv / Tag）的宽度与起点（design D1/D2/D3）：
/// 表头、分隔线与自绘画布共用这一份，起点等于各列宽度的前缀和；无 UI 依赖，便于单测。
/// </summary>
public sealed class ColumnLayout
{
    /// <summary>可拖拽的固定列数；Message 列吃掉剩余宽度，不在此列。</summary>
    public const int FixedColumnCount = 6;

    /// <summary>含 Message 的列数（起点个数）。</summary>
    public const int ColumnCount = FixedColumnCount + 1;

    /// <summary>拖拽时正文列的最小可读宽度。</summary>
    public const double MessageMinWidth = 120;

    /// <summary>单列宽度上限，防止异常记录把窗口撑爆。</summary>
    public const double MaxColumnWidth = 4000;

    /// <summary>默认宽度（DIP）：与静态起点 0 / 78 / 206 / 274 / 342 / 372 / 572 一致；# 列含崩溃角标槽位。</summary>
    public static readonly double[] DefaultWidths = { 78, 128, 68, 68, 30, 200 };

    /// <summary>各列最小宽度（DIP）；# 列最小宽保证角标槽位与少量行号可见。</summary>
    public static readonly double[] MinWidths = { 53, 80, 48, 48, 24, 60 };

    readonly double[] _widths;

    /// <summary>按持久化记录建布局；记录缺失或非法时用默认宽度（design D4）。</summary>
    public ColumnLayout(IReadOnlyList<double>? stored = null) =>
        _widths = NormalizeStored(stored) ?? (double[])DefaultWidths.Clone();

    /// <summary>宽度变化（拖动中每次生效都触发），用于表头重排与画布重绘。</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<double> Widths => _widths;

    /// <summary>前 6 列宽度之和。</summary>
    public double FixedWidth => Sum(_widths, FixedColumnCount);

    /// <summary>第 column 列的起点（0 = #，6 = Message），等于前面各列宽度之和。</summary>
    public double Start(int column) => Sum(_widths, column);

    /// <summary>正文列宽度：可用宽度减去固定列总和，永不为负（窄窗直接裁剪）。</summary>
    public double MessageWidth(double availableWidth) => Math.Max(0, availableWidth - FixedWidth);

    /// <summary>
    /// 设置第 index 列宽度：取整到整数 DIP，不低于该列最小宽度、不超过单列上限，
    /// 且增长时不让正文列低于最小可读宽度；窄窗下只封顶增长，不强制压缩。
    /// 返回宽度是否真的变化。
    /// </summary>
    public bool SetWidth(int index, double width, double availableWidth)
    {
        if (index < 0 || index >= FixedColumnCount)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        var next = Clamp(index, Math.Round(width, MidpointRounding.AwayFromZero), availableWidth);
        if (next == _widths[index])
        {
            return false;
        }
        _widths[index] = next;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// 持久化记录归一化：记录不可用（缺失、数量不符、非数值、非正值）返回 null；
    /// 可用时把低于最小值的正值截到最小值，并限制单列上限。
    /// </summary>
    public static double[]? NormalizeStored(IReadOnlyList<double>? stored)
    {
        if (stored is null || stored.Count != FixedColumnCount)
        {
            return null;
        }

        var normalized = new double[FixedColumnCount];
        for (var i = 0; i < FixedColumnCount; i++)
        {
            var value = stored[i];
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
            {
                return null;
            }
            normalized[i] = Math.Clamp(
                Math.Round(value, MidpointRounding.AwayFromZero),
                MinWidths[i],
                MaxColumnWidth);
        }
        return normalized;
    }

    double Clamp(int index, double width, double availableWidth)
    {
        var others = FixedWidth - _widths[index];
        var growthLimit = Math.Min(MaxColumnWidth, availableWidth - MessageMinWidth - others);
        var upper = Math.Max(_widths[index], growthLimit);
        return Math.Clamp(width, MinWidths[index], upper);
    }

    static double Sum(double[] widths, int count)
    {
        var sum = 0d;
        for (var i = 0; i < count; i++)
        {
            sum += widths[i];
        }
        return sum;
    }
}
