namespace Next.App.Services;

/// <summary>
/// 列布局：固定列（序号 + 源格式声明的数据列）的宽度与起点；Message 列吃剩余宽度，
/// 不在固定列内（design D1/D2/D3）。列集由源格式列集驱动（契约按 id 取值，不按位置），
/// 数据列 id → 默认宽 / 最小宽查同一张参数表；表头、分隔线与自绘画布共用这一份，
/// 起点等于各列宽度的前缀和；无 UI 依赖，便于单测。
/// </summary>
public sealed class ColumnLayout
{
    /// <summary>序号列 id：恒在的第一固定列，不在源格式数据列声明内。</summary>
    public const string RowColumnId = "row";

    /// <summary>正文列 id：恒在的末列，吃剩余宽度。</summary>
    public const string MessageColumnId = "message";

    /// <summary>拖拽时正文列的最小可读宽度。</summary>
    public const double MessageMinWidth = 120;

    /// <summary>单列宽度上限，防止异常记录把窗口撑爆。</summary>
    public const double MaxColumnWidth = 4000;

    /// <summary>
    /// 序号列最小宽度：过滤行行首区（「仅看标记」勾选框 + 计数文本 + 高级条件入口）也落在这列，
    /// 最小值须容纳 8 内边距 + 勾选框约 36 + 间距 4 + 入口 18 = 66，故取 68 留 2 DIP 余量。
    /// </summary>
    public const double RowColumnMinWidth = 68;

    /// <summary>未知数据列 id 的兜底参数（新格式先于宿主参数表到达时不崩，可用即可）。</summary>
    const double UnknownDefaultWidth = 100;
    const double UnknownMinWidth = 60;

    /// <summary>数据列参数表（design D1 决策 C）：logcat 各列沿用既有现值，DLT 按列 id 取同表值。</summary>
    static readonly Dictionary<string, (double Default, double Min)> ColumnParameters = new()
    {
        [RowColumnId] = (78, RowColumnMinWidth),
        ["time"] = (128, 80),
        ["level"] = (30, 24),
        ["pid"] = (68, 48),
        ["tid"] = (68, 48),
        ["tag"] = (200, 60),
        // DLT 专属列：数值列取较窄默认宽，保证过滤行单行可读（design D4/D7）
        ["ecu"] = (70, 48),
        ["session"] = (70, 44),
        ["mcnt"] = (60, 40),
        ["noar"] = (60, 40),
        ["type"] = (80, 50),
        ["subtype"] = (90, 56),
        ["apid"] = (70, 48),
        ["ctid"] = (70, 48),
    };

    /// <summary>
    /// logcat 数据列的界面呈现顺序（与既有界面一致：Time / PID / TID / Lv / Tag）。
    /// 引擎列集声明的是集合与稳定 id，呈现顺序由宿主 UI 序决定（本 change D1）。
    /// </summary>
    public static readonly string[] LogcatDataColumns = ["time", "pid", "tid", "level", "tag"];

    /// <summary>
    /// DLT 数据列的界面呈现顺序：与引擎声明序一致（design D4），对齐 dlt-viewer 主表。
    /// </summary>
    public static readonly string[] DltDataColumns =
        ["time", "ecu", "session", "mcnt", "noar", "type", "subtype", "apid", "ctid", "level"];

    /// <summary>已知数据列的界面呈现顺序：未知列 id 按声明序追加在已知列之后（正文列除外）。</summary>
    public static readonly string[] KnownColumnOrder = ["time", "pid", "tid", "level", "tag"];

    /// <summary>源格式是否为 DLT（大小写不敏感）；DLT 列序取引擎声明序。</summary>
    public static bool IsDltFormat(string? format) =>
        string.Equals(format, "Dlt", StringComparison.OrdinalIgnoreCase);

    /// <summary>logcat 默认布局（# + 5 数据列）：未打开文件或描述符缺列集时的兜底。</summary>
    public static ColumnLayout LogcatDefault() => new(LogcatDataColumns);

    readonly string[] _ids;
    readonly double[] _widths;
    readonly double[] _minWidths;

    /// <summary>
    /// 按数据列 id 序列建布局；持久化记录缺失、数量不符或非法时用默认宽度（design D4）。
    /// </summary>
    public ColumnLayout(IReadOnlyList<string> dataColumnIds, IReadOnlyList<double>? stored = null)
    {
        ArgumentNullException.ThrowIfNull(dataColumnIds);
        if (dataColumnIds.Count == 0)
        {
            throw new ArgumentException("数据列不得为空", nameof(dataColumnIds));
        }

        _ids = [RowColumnId, .. dataColumnIds];
        _minWidths = new double[_ids.Length];
        var defaults = new double[_ids.Length];
        for (var i = 0; i < _ids.Length; i++)
        {
            var (def, min) = ColumnParameters.TryGetValue(_ids[i], out var p)
                ? p
                : (UnknownDefaultWidth, UnknownMinWidth);
            defaults[i] = def;
            _minWidths[i] = min;
        }

        _widths = ClampToMinimum(
            NormalizeStored(stored, _ids.Length) ?? defaults);
    }

    /// <summary>列 id 序列（含序号列，不含 Message）。</summary>
    public IReadOnlyList<string> ColumnIds => _ids;

    /// <summary>可拖拽的固定列数；Message 列吃掉剩余宽度，不在此列。</summary>
    public int FixedColumnCount => _ids.Length;

    /// <summary>含 Message 的列数（起点个数）。</summary>
    public int ColumnCount => _ids.Length + 1;

    /// <summary>宽度变化（拖动中每次生效都触发），用于表头重排与画布重绘。</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<double> Widths => _widths;

    /// <summary>全部固定列宽度之和。</summary>
    public double FixedWidth => Sum(_widths, FixedColumnCount);

    /// <summary>第 column 列的起点（0 = 序号列），等于前面各列宽度之和。</summary>
    public double Start(int column) => Sum(_widths, column);

    /// <summary>正文列宽度：可用宽度减去固定列总和，永不为负（窄窗直接裁剪）。</summary>
    public double MessageWidth(double availableWidth) => Math.Max(0, availableWidth - FixedWidth);

    /// <summary>按 id 取列位置（0 = 序号列）；未声明返回 -1。</summary>
    public int IndexOf(string columnId) => Array.IndexOf(_ids, columnId);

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
    /// 可用时把正值截到单列上限（最小宽截取在实例构造内按各列参数执行）。
    /// </summary>
    public static double[]? NormalizeStored(IReadOnlyList<double>? stored, int fixedColumnCount)
    {
        if (stored is null || stored.Count != fixedColumnCount)
        {
            return null;
        }

        var normalized = new double[fixedColumnCount];
        for (var i = 0; i < fixedColumnCount; i++)
        {
            var value = stored[i];
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
            {
                return null;
            }
            normalized[i] = Math.Min(
                Math.Round(value, MidpointRounding.AwayFromZero),
                MaxColumnWidth);
        }
        return normalized;
    }

    /// <summary>默认宽度按各列最小宽与单列上限钳制。</summary>
    double[] ClampToMinimum(double[] widths)
    {
        var clamped = new double[widths.Length];
        for (var i = 0; i < widths.Length; i++)
        {
            clamped[i] = Math.Clamp(widths[i], _minWidths[i], MaxColumnWidth);
        }
        return clamped;
    }

    double Clamp(int index, double width, double availableWidth)
    {
        var others = FixedWidth - _widths[index];
        var growthLimit = Math.Min(MaxColumnWidth, availableWidth - MessageMinWidth - others);
        var upper = Math.Max(_widths[index], growthLimit);
        return Math.Clamp(width, _minWidths[index], upper);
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
