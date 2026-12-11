using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Next.App.Localization;
using Next.App.Services;

namespace Next.App.Controls;

/// <summary>
/// 过滤收藏区（spec next/filter-favorites 收藏区入口与展示）：当前文本的收藏 / 移除动作、
/// 按最近在前排列的收藏项列表与清空入口。纯 UI，状态与持久化由设置服务承担。
/// </summary>
public sealed class FavoritesPanel
{
    /// <summary>收藏项列表的最大高度（DIP）；超出滚动查看。</summary>
    const double ListMaxHeight = 160;

    /// <summary>收藏项文本的最大显示宽度（DIP）；超出省略，悬停显示全文。</summary>
    const double ItemMaxWidth = 220;

    /// <summary>当前生效项标记（语言无关的符号）。</summary>
    const string CurrentMark = "• ";

    readonly FavoriteDimension _dimension;
    readonly Func<string> _currentText;
    readonly Func<IReadOnlyList<string>> _items;
    readonly Action<string> _toggle;
    readonly Action<string> _apply;
    readonly Func<Task> _clear;

    readonly StackPanel _root = new() { Spacing = 4 };
    Button? _toggleButton;
    StackPanel? _listPanel;

    /// <summary>
    /// 构造收藏区：<paramref name="currentText"/> 取当前输入文本，
    /// <paramref name="toggle"/> 收藏 / 取消收藏该文本，<paramref name="apply"/> 应用某条收藏，
    /// <paramref name="clear"/> 清空本类收藏（确认由调用方负责）。
    /// </summary>
    public FavoritesPanel(
        FavoriteDimension dimension,
        Func<string> currentText,
        Func<IReadOnlyList<string>> items,
        Action<string> toggle,
        Action<string> apply,
        Func<Task> clear)
    {
        _dimension = dimension;
        _currentText = currentText;
        _items = items;
        _toggle = toggle;
        _apply = apply;
        _clear = clear;
    }

    /// <summary>收藏区根控件（挂到该维度的选项浮层内容里）。</summary>
    public Control Root => _root;

    /// <summary>按设置层当前列表重建收藏区内容（每次展开浮层时调用）。</summary>
    public void Refresh()
    {
        _root.Children.Clear();
        _toggleButton = null;
        _listPanel = null;

        var loc = LocalizationService.Instance;
        _root.Children.Add(new TextBlock
        {
            Text = loc["Filter.Favorites.Title"],
            FontWeight = FontWeight.SemiBold,
        });

        var current = _currentText();
        var trimmed = current.Trim();
        var favorited = _items().Any(item =>
            string.Equals(item, trimmed, StringComparison.OrdinalIgnoreCase));
        _toggleButton = new Button
        {
            Content = favorited ? loc["Filter.Favorites.Remove"] : loc["Filter.Favorites.Add"],
            IsEnabled = trimmed.Length > 0,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        _toggleButton.Click += (_, _) => _toggle(current);
        _root.Children.Add(_toggleButton);

        var items = _items();
        if (items.Count == 0)
        {
            _root.Children.Add(new TextBlock
            {
                Text = loc["Filter.Favorites.Empty"],
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        else
        {
            _listPanel = new StackPanel { Spacing = 2 };
            foreach (var item in items)
            {
                var isCurrent = string.Equals(item, trimmed, StringComparison.OrdinalIgnoreCase);
                var text = new TextBlock
                {
                    // 当前项标记（收藏状态只在浮层内表达，不进输入框内嵌钮高亮）
                    Text = isCurrent ? CurrentMark + item : item,
                    MaxWidth = ItemMaxWidth,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = isCurrent ? FontWeight.Bold : FontWeight.Normal,
                };
                var button = new Button
                {
                    Content = text,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                ToolTip.SetTip(button, item);
                button.Click += (_, _) => _apply(item);
                _listPanel.Children.Add(button);
            }
            _root.Children.Add(new ScrollViewer
            {
                MaxHeight = ListMaxHeight,
                Content = _listPanel,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            });
        }

        var clear = new Button
        {
            Content = loc["Filter.Favorites.Clear"],
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = items.Count > 0,
        };
        clear.Click += async (_, _) => await _clear();
        _root.Children.Add(clear);
    }

    /// <summary>本维度（供调用方拼接反馈文案）。</summary>
    public FavoriteDimension Dimension => _dimension;
}
