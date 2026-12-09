using Avalonia.Controls;
using Avalonia.Interactivity;
using Next.App.Services;
using Next.App.Storage;

namespace Next.App.Views;

/// <summary>
/// 文件代理设置对话框（design D4）：三态模式、手动与自动两种接入方式、命令预览。
/// 预览仅展示宿主侧等价拼装；下发请求保留模板原样，由引擎完成替换与派生名追加。
/// </summary>
public partial class FileProxySettingsWindow : Window
{
    readonly NextSettingsService? _settings;

    public FileProxySettingsWindow()
    {
        InitializeComponent();
    }

    internal FileProxySettingsWindow(NextSettingsService settings) : this()
    {
        _settings = settings;
        var proxy = settings.FileProxy;
        var mode = FileProxyConfig.ParseMode(proxy?.Mode);
        ModeOff.IsChecked = mode == FileProxyMode.Off;
        ModeOn.IsChecked = mode == FileProxyMode.On;
        ModeAuto.IsChecked = mode == FileProxyMode.Auto;
        PipeNameBox.Text = proxy?.PipeName ?? "";
        LaunchFileBox.Text = proxy?.LaunchFile ?? "";
        LaunchArgsBox.Text = proxy?.LaunchArgs ?? "";
        TimeoutBox.Text = (proxy?.LaunchTimeoutMs ?? FileProxyConfig.DefaultLaunchTimeoutMs)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        UpdatePreview();
        UpdateValidation();

        ModeOff.IsCheckedChanged += (_, _) => UpdateValidation();
        ModeOn.IsCheckedChanged += (_, _) => UpdateValidation();
        ModeAuto.IsCheckedChanged += (_, _) => UpdateValidation();
        PipeNameBox.TextChanged += (_, _) =>
        {
            UpdatePreview();
            UpdateValidation();
        };
        LaunchFileBox.TextChanged += (_, _) => UpdatePreview();
        LaunchArgsBox.TextChanged += (_, _) => UpdatePreview();

        SaveButton.Click += OnSave;
        CancelButton.Click += (_, _) => Close(false);
    }

    FileProxyMode SelectedMode =>
        ModeOn.IsChecked == true ? FileProxyMode.On
        : ModeAuto.IsChecked == true ? FileProxyMode.Auto
        : FileProxyMode.Off;

    void UpdatePreview()
    {
        PreviewBox.Text = FileProxyConfig.BuildPreviewCommand(
            LaunchFileBox.Text, LaunchArgsBox.Text, PipeNameBox.Text ?? "");
    }

    /// <summary>管道名校验即时反馈：非法时不保存（保存按钮禁用并显示本地化提示）。</summary>
    void UpdateValidation()
    {
        var valid = FileProxyConfig.IsConfigurationValid(SelectedMode, PipeNameBox.Text);
        PipeError.IsVisible = !valid;
        SaveButton.IsEnabled = valid;
    }

    void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_settings is null)
        {
            Close(false);
            return;
        }
        if (!FileProxyConfig.IsConfigurationValid(SelectedMode, PipeNameBox.Text))
        {
            UpdateValidation();
            return;
        }
        _settings.SetFileProxy(new FileProxySettings
        {
            Mode = SelectedMode switch
            {
                FileProxyMode.On => "on",
                FileProxyMode.Auto => "auto",
                _ => "off",
            },
            PipeName = PipeNameBox.Text,
            LaunchFile = LaunchFileBox.Text,
            LaunchArgs = LaunchArgsBox.Text,
            LaunchTimeoutMs = int.TryParse(TimeoutBox.Text, out var timeout) ? timeout : null,
        });
        Close(true);
    }
}
