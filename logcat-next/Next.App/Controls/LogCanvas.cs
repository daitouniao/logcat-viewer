using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Next.App.Selection;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;

namespace Next.App.Controls;

/// <summary>
/// 自绘日志画布（design D5）：定行高、只绘制视口行；不创建逐行控件。颜色只取
/// DesignTokens 语义角色，随主题变体切换重绘（design D3）；字体显式给出中文回退链。
/// </summary>
public class LogCanvas : Control
{
    const string LevelQuestion = "?";
    static readonly string[] LevelLetters = { LevelQuestion, "V", "D", "I", "W", "E", "F", "A" };
    static readonly Typeface TextTypeface = new("Microsoft YaHei UI, Segoe UI");

    /// <summary>字号→行高派生（design D5）：单一来源，供 MainWindow 命中与滚动计算共用。</summary>
    public static double RowHeightFor(int fontSize) => LogFontSizes.RowHeightFor(fontSize);

    /// <summary>当前日志字号档位（仅 9/10/11/12/14）；与自绘文本、行高同步。</summary>
    public int LogFontSize { get; set; } = LogFontSizes.Default;

    /// <summary>当前行高（DIP）：随 <see cref="LogFontSize"/> 派生。</summary>
    public double RowHeight => RowHeightFor(LogFontSize);

    const double PadTop = 2;

    /// <summary>文字左内边距；表头定位也用它，保证与数据列同起点。</summary>
    public const double TextPadding = 8;

    /// <summary>行号列左侧的崩溃角标槽位宽度（design D2）。</summary>
    public const double BadgeSlotWidth = 13;

    /// <summary>行号数字与 # 列表头的文本起点：常规内边距 + 角标槽位。</summary>
    public const double NumberTextInset = TextPadding + BadgeSlotWidth;

    /// <summary>未注入布局时的兜底：logcat 默认列集（起点仍是同一份布局）。</summary>
    static readonly ColumnLayout DefaultLayout = ColumnLayout.LogcatDefault();

    public static readonly StyledProperty<IViewRowSource?> ProviderProperty =
        AvaloniaProperty.Register<LogCanvas, IViewRowSource?>(nameof(Provider));

    public static readonly StyledProperty<double> OffsetYProperty =
        AvaloniaProperty.Register<LogCanvas, double>(nameof(OffsetY));

    public static readonly StyledProperty<double> ViewportHeightProperty =
        AvaloniaProperty.Register<LogCanvas, double>(nameof(ViewportHeight));

    public static readonly StyledProperty<IRowSelection?> SelectionProperty =
        AvaloniaProperty.Register<LogCanvas, IRowSelection?>(nameof(Selection));

    /// <summary>列宽布局（design D1）：表头与自绘共用的唯一列起点来源。</summary>
    public static readonly StyledProperty<ColumnLayout?> LayoutProperty =
        AvaloniaProperty.Register<LogCanvas, ColumnLayout?>(nameof(Layout));

    /// <summary>标记状态读面（design D3）：标记变化时经 Changed 重绘。</summary>
    public static readonly StyledProperty<IMarkView?> MarkViewProperty =
        AvaloniaProperty.Register<LogCanvas, IMarkView?>(nameof(MarkView));

    /// <summary>对外行号口径（physical-line-number design §2.6）：`#` 列按它换算文档行号。</summary>
    public static readonly StyledProperty<LogcoreLineNumbering?> LineNumberingProperty =
        AvaloniaProperty.Register<LogCanvas, LogcoreLineNumbering?>(nameof(LineNumbering));

    public IViewRowSource? Provider
    {
        get => GetValue(ProviderProperty);
        set => SetValue(ProviderProperty, value);
    }

    public double OffsetY
    {
        get => GetValue(OffsetYProperty);
        set => SetValue(OffsetYProperty, value);
    }

    public double ViewportHeight
    {
        get => GetValue(ViewportHeightProperty);
        set => SetValue(ViewportHeightProperty, value);
    }

    /// <summary>选中判定（只读）：选择集合原地变化时重绘（design D3）。</summary>
    public IRowSelection? Selection
    {
        get => GetValue(SelectionProperty);
        set => SetValue(SelectionProperty, value);
    }

    /// <summary>列宽布局（design D1）：拖动生效时经 Changed 重绘。</summary>
    public ColumnLayout? Layout
    {
        get => GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    /// <summary>标记状态读面（design D3）：打标 / 取消后立即重绘可见区。</summary>
    public IMarkView? MarkView
    {
        get => GetValue(MarkViewProperty);
        set => SetValue(MarkViewProperty, value);
    }

    /// <summary>对外行号口径：装载完成、换文档与提升为文件源时随之更新并重绘。</summary>
    public LogcoreLineNumbering? LineNumbering
    {
        get => GetValue(LineNumberingProperty);
        set => SetValue(LineNumberingProperty, value);
    }

    readonly Action _providerDataChanged;
    readonly Action _selectionChanged;
    readonly Action _marksChanged;
    readonly EventHandler _layoutChanged;

    public LogCanvas()
    {
        // 自绘不在样式系统内：订阅主题变更手动重绘（design D3）
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        _providerDataChanged = () => InvalidateVisual();
        _selectionChanged = () => InvalidateVisual();
        _marksChanged = () => InvalidateVisual();
        _layoutChanged = (_, _) => InvalidateVisual();
        ProviderProperty.Changed.AddClassHandler<LogCanvas>((c, e) => c.HandleProviderChanged(e));
        SelectionProperty.Changed.AddClassHandler<LogCanvas>((c, e) => c.HandleSelectionChanged(e));
        MarkViewProperty.Changed.AddClassHandler<LogCanvas>((c, e) => c.HandleMarkViewChanged(e));
        LayoutProperty.Changed.AddClassHandler<LogCanvas>((c, e) => c.HandleLayoutChanged(e));
        LineNumberingProperty.Changed.AddClassHandler<LogCanvas>((c, _) => c.InvalidateVisual());
    }

    void HandleMarkViewChanged(AvaloniaPropertyChangedEventArgs e)
    {
        if (e.GetOldValue<IMarkView?>() is { } old)
        {
            old.Changed -= _marksChanged;
        }
        if (e.GetNewValue<IMarkView?>() is { } fresh)
        {
            fresh.Changed += _marksChanged;
        }
        InvalidateVisual();
    }

    void HandleLayoutChanged(AvaloniaPropertyChangedEventArgs e)
    {
        if (e.GetOldValue<ColumnLayout?>() is { } old)
        {
            old.Changed -= _layoutChanged;
        }
        if (e.GetNewValue<ColumnLayout?>() is { } fresh)
        {
            fresh.Changed += _layoutChanged;
        }
        InvalidateVisual();
    }

    void HandleSelectionChanged(AvaloniaPropertyChangedEventArgs e)
    {
        if (e.GetOldValue<IRowSelection?>() is { } old)
        {
            old.Changed -= _selectionChanged;
        }
        if (e.GetNewValue<IRowSelection?>() is { } fresh)
        {
            fresh.Changed += _selectionChanged;
        }
        InvalidateVisual();
    }

    void HandleProviderChanged(AvaloniaPropertyChangedEventArgs e)
    {
        if (e.GetOldValue<IViewRowSource?>() is { } old)
        {
            old.Changed -= _providerDataChanged;
        }
        if (e.GetNewValue<IViewRowSource?>() is { } fresh)
        {
            fresh.Changed += _providerDataChanged;
            // 不在此处预取：此刻 OffsetY 仍是旧视图的滚动位置，
            // 换视图后窗口会立即按钉屏目标滚动，等 OffsetY 更新后再预取真实视口。
        }
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // 滚动偏移 / 视口高度变化 → 预取并重绘；主题变化走 ActualThemeVariantChanged
        if (change.Property == OffsetYProperty || change.Property == ViewportHeightProperty)
        {
            if (Provider is { } p)
            {
                PrefetchViewport(p);
            }
            InvalidateVisual();
        }
    }

    void PrefetchViewport(IViewRowSource provider) =>
        provider.Prefetch((long)(OffsetY / RowHeight), (int)(ViewportHeight / RowHeight) + 1);

    public override void Render(DrawingContext context)
    {
        var provider = Provider;
        var background = TryBrush("Surface.Canvas");
        if (background is not null)
        {
            context.FillRectangle(background, Bounds);
        }
        if (provider is null || ViewportHeight <= 0)
        {
            return;
        }

        var muted = TryBrush("Text.Muted");
        var selectionBrush = TryBrush("Surface.Selection");
        var markRowBrush = TryBrush("Mark.Row");
        var markTextBrush = TryBrush("Mark.Foreground") ?? muted;
        // 每帧缓存五类崩溃的底色与角标画刷，避免逐行查资源字典（design D3）
        var crashBrushes = new (IBrush? Row, IBrush? Badge)[5];
        for (var k = 0; k < crashBrushes.Length; k++)
        {
            var kind = (CrashBadgeKind)(k + 1);
            crashBrushes[k] = (TryBrush(CrashBadge.RowBrushKey(kind)!), TryBrush(CrashBadge.BadgeBrushKey(kind)!));
        }
        var selection = Selection;
        var markView = MarkView;
        var numbering = LineNumbering ?? LogcoreLineNumbering.Document;
        var layout = Layout ?? DefaultLayout;
        // 列集驱动绘制（本 change D1/D4）：按列 id 映射行字段，未声明的维度不画
        var dltLayout = IsDltLayout(layout);
        var messageIndex = layout.ColumnCount - 1;
        var firstRow = Math.Max(0, (long)(OffsetY / RowHeight));
        var visible = (int)(ViewportHeight / RowHeight) + 2;
        var total = (long)provider.TotalRows;

        for (var i = 0; i < visible; i++)
        {
            var index = firstRow + i;
            if (index >= total)
            {
                break;
            }
            var y = index * RowHeight - OffsetY;
            var isSelected = selection?.Contains(index) == true;
            var row = provider.TryGetRow(index);
            if (row is null)
            {
                // 页未就绪：选中底色仍按视图行号绘制（design D5），数据到达后经 Changed 重绘正文
                if (selectionBrush is not null
                    && SelectionPaint.For(pageReady: false, isSelected: isSelected).PaintSelectionBackground)
                {
                    context.FillRectangle(selectionBrush, new Rect(0, y, Bounds.Width, RowHeight));
                }
                DrawCell(context, layout, 0, y, (index + 1).ToString(), muted, NumberTextInset);
                continue;
            }

            // 崩溃底色先铺，其后标记底色、选中底色按既有顺序覆盖；角标最后单独绘制（design D4）
            var paint = CrashPaint.For(row.CrashKind);
            if (paint.IsCrash)
            {
                var crashRowBrush = crashBrushes[(int)CrashBadge.FromKind(row.CrashKind) - 1].Row;
                if (crashRowBrush is not null)
                {
                    context.FillRectangle(crashRowBrush, new Rect(0, y, Bounds.Width, RowHeight));
                }
            }
            var marked = markView?.IsMarked(row.Ord, row.IsMarked) == true;
            if (marked && markRowBrush is not null)
            {
                context.FillRectangle(markRowBrush, new Rect(0, y, Bounds.Width, RowHeight));
            }
            if (selectionBrush is not null
                && SelectionPaint.For(pageReady: true, isSelected: isSelected).PaintSelectionBackground)
            {
                // 选中底色铺满整行（含 Message 右侧留白），文字颜色不变（design D5）
                context.FillRectangle(selectionBrush, new Rect(0, y, Bounds.Width, RowHeight));
            }

            if (paint.IsCrash)
            {
                var badgeBrush = crashBrushes[(int)CrashBadge.FromKind(row.CrashKind) - 1].Badge ?? muted;
                DrawCrashBadge(context, layout, y, paint.BadgeGlyph!, badgeBrush);
            }
            var rowPaint = RowTextPaint.For(row.Level, marked);
            var levelBrush = TryBrush(rowPaint.LevelBrushKey) ?? muted;
            var ordText = NumberText(row, marked, numbering);
            DrawCell(context, layout, 0, y, ordText,
                marked ? TryBrush(rowPaint.NumberBrushKey) ?? markTextBrush : levelBrush, NumberTextInset);
            for (var column = 1; column < layout.FixedColumnCount; column++)
            {
                DrawCell(context, layout, column, y,
                    CellText(row, layout.ColumnIds[column], dltLayout), levelBrush);
            }
            if (layout.HasMessage)
            {
                DrawCell(context, layout, messageIndex, y, row.Message, levelBrush);
            }
        }
    }

    /// <summary>行号列左侧槽位内绘制崩溃类别角标（design D2）。</summary>
    void DrawCrashBadge(DrawingContext context, ColumnLayout layout, double y, string glyph, IBrush? brush)
    {
        using (context.PushClip(CellRect(layout, 0, y)))
        {
            Draw(context, glyph, layout.Start(0), y, brush, TextPadding);
        }
    }

    /// <summary>按列裁剪后绘制：超宽 TAG 截断在列内，不再覆盖 Message。</summary>
    void DrawCell(
        DrawingContext context, ColumnLayout layout, int column, double y, string text, IBrush? brush,
        double leftInset = TextPadding)
    {
        using (context.PushClip(CellRect(layout, column, y)))
        {
            Draw(context, text, layout.Start(column), y, brush, leftInset);
        }
    }

    /// <summary>列裁剪矩形；最后一列到控件右边界为止。</summary>
    Rect CellRect(ColumnLayout layout, int column, double y)
    {
        var start = layout.Start(column);
        var end = column + 1 < layout.ColumnCount
            ? layout.Start(column + 1)
            : Math.Max(Bounds.Width, start);
        return new Rect(start, y, Math.Max(0, end - start), RowHeight);
    }

    void Draw(DrawingContext context, string text, double x, double y, IBrush? brush, double leftInset)
    {
        if (string.IsNullOrEmpty(text) || brush is null)
        {
            return;
        }
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            TextTypeface,
            LogFontSize,
            brush);
        context.DrawText(formatted, new Point(leftInset + x, y + PadTop));
    }

    /// <summary>
    /// `#` 列文本（physical-line-number design §2.6）：先按对外行号口径换算文档行号，
    /// 再交给标记前缀逻辑（`● ` 前缀只加在换算后的数字前）。
    /// </summary>
    public static string NumberText(LogcorePageRow row, bool marked, LogcoreLineNumbering? numbering) =>
        CrashPaint.NumberLabel(marked, (numbering ?? LogcoreLineNumbering.Document).ToDisplay(row.Ord));

    /// <summary>
    /// 列 id → 行单元格文本（design D7）：按列标识取值，缺失字段返回空串。
    /// DLT 非日志类消息级别码为 0，级别列留空；logcat 未知级别仍显示 `?`。
    /// </summary>
    public static string CellText(LogcorePageRow row, string columnId, bool dltLayout) => columnId switch
    {
        "time" => row.Time,
        "timestamp" => row.Timestamp ?? "",
        "level" => dltLayout && row.Level == 0 ? "" : LevelLetter(row.Level),
        "pid" => row.Pid.ToString(),
        "tid" => row.Tid.ToString(),
        "tag" => row.Tag ?? "",
        "ecu" => row.Ecu ?? "",
        "session" => row.Session?.ToString() ?? "",
        "mcnt" => row.MessageCounter.ToString(),
        "noar" => row.Noar.ToString(),
        "type" => row.TypeName ?? "",
        "subtype" => row.SubtypeName ?? "",
        "apid" => row.Apid ?? "",
        "ctid" => row.Ctid ?? "",
        "message" => row.Message,
        _ => "",
    };

    /// <summary>DLT 列集判据：不声明进程、线程与复合标签列。</summary>
    public static bool IsDltLayout(ColumnLayout layout) =>
        layout.IndexOf("pid") < 0 && layout.IndexOf("tid") < 0 && layout.IndexOf("tag") < 0;

    static string LevelLetter(byte level) =>
        level < LevelLetters.Length ? LevelLetters[level] : LevelQuestion;

    IBrush? TryBrush(string key) =>
        Application.Current is { } app
        && app.Resources.TryGetResource(key, ActualThemeVariant, out var value)
        && value is IBrush brush ? brush : null;
}
