using Avalonia.Controls;
using Avalonia.Interactivity;
using Next.App.Localization;
using Next.App.Services;
using Next.Interop;

namespace Next.App.Views;

/// <summary>
/// 导出选项对话框（design D4）：先选格式 / 列 / 压缩，再选目标路径；任一步取消不产生文件。
/// 旧引擎（<see cref="ExportOptionsRequest.SupportsFormats"/> 为 false）只呈现 Text，
/// 不提供 gzip 与列选择（design D8：不静默降级，结构化选项不出现）。
/// Text 下禁用列选择；结构化格式默认全选声明列，至少保留一列（spec）。
/// </summary>
public partial class ExportOptionsWindow : Window
{
    readonly bool _supportsFormats;
    readonly IReadOnlyList<LogcoreColumnDef> _columns;
    readonly Dictionary<string, CheckBox> _columnChecks = [];
    readonly List<string> _checkedOrder = [];
    readonly LocalizationService _loc;

    public ExportOptionsWindow()
    {
        InitializeComponent();
    }

    internal ExportOptionsWindow(ExportOptionsRequest request, LocalizationService? localization = null) : this()
    {
        _loc = localization ?? LocalizationService.Instance;
        _supportsFormats = request.SupportsFormats;
        _columns = request.Columns;
        BuildFormatSelector();
        BuildColumns();
        UpdateOptionsVisibility();
        OkButton.Click += OnOk;
    }

    /// <summary>对话框产出；取消或直接关闭为 null（spec：取消不产生文件）。</summary>
    internal ExportOptionsResult? Result { get; private set; }

    LogcoreExportFormat SelectedFormat
    {
        get
        {
            if (_supportsFormats
                && FormatHost.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)
                    is RadioButton { Tag: LogcoreExportFormat format })
            {
                return format;
            }
            return LogcoreExportFormat.Text;
        }
    }

    void BuildFormatSelector()
    {
        AddFormatChoice("Export.FormatText", LogcoreExportFormat.Text, isChecked: true, enabled: true);
        AddFormatChoice("Export.FormatCsv", LogcoreExportFormat.Csv, isChecked: false, enabled: _supportsFormats);
        AddFormatChoice("Export.FormatJson", LogcoreExportFormat.Json, isChecked: false, enabled: _supportsFormats);
    }

    void AddFormatChoice(string textKey, LogcoreExportFormat format, bool isChecked, bool enabled)
    {
        var radio = new RadioButton
        {
            Content = _loc[textKey],
            Tag = format,
            IsChecked = isChecked,
            IsEnabled = enabled,
            GroupName = "ExportFormat",
        };
        radio.Checked += (_, _) => UpdateOptionsVisibility();
        FormatHost.Children.Add(radio);
    }

    /// <summary>结构化格式默认全选声明列（design D4）；勾选顺序即提交顺序（design D5）。</summary>
    void BuildColumns()
    {
        foreach (var column in _columns)
        {
            var check = new CheckBox
            {
                // 列文案取声明（DLT 正文列声明为 column.payload），旧引擎缺文案键时回退既有键
                Content = _loc[string.IsNullOrEmpty(column.LabelKey) ? $"column.{column.Id}" : column.LabelKey],
                IsChecked = true,
            };
            _columnChecks[column.Id] = check;
            _checkedOrder.Add(column.Id);
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true)
                {
                    if (!_checkedOrder.Contains(column.Id))
                    {
                        _checkedOrder.Add(column.Id);
                    }
                }
                else
                {
                    _checkedOrder.Remove(column.Id);
                }
                UpdateOkState();
            };
            ColumnsHost.Children.Add(check);
        }
    }

    void UpdateOptionsVisibility()
    {
        var format = SelectedFormat;
        var structured = format is not LogcoreExportFormat.Text;
        GzipCheck.IsVisible = _supportsFormats;
        ColumnsSection.IsVisible = structured && _columns.Count > 0;
        UpdateOkState();
    }

    void UpdateOkState()
    {
        var format = SelectedFormat;
        var structured = format is not LogcoreExportFormat.Text;
        // spec：结构化格式下至少保留一列
        OkButton.IsEnabled = !structured || _columns.Count == 0 || _checkedOrder.Count > 0;
    }

    void OnOk(object? sender, RoutedEventArgs e)
    {
        var format = SelectedFormat;
        var structured = format is not LogcoreExportFormat.Text;
        var columns = structured && _columns.Count > 0
            ? _checkedOrder.ToArray()
            : null;
        Result = new ExportOptionsResult(format, GzipCheck.IsChecked == true, columns);
        Close(Result);
    }
}
