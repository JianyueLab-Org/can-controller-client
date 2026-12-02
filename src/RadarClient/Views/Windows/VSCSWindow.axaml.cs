using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys VSCSWindow：VSCS 面板 + 底部横向滚动条（页面超出宽度时出现，滚轮每次 40）。
/// 与 vatSys 一样可调整大小（最小 610×318）。外观用 can-client-ui 主题（用户要求），不用配置包的 VSCS 颜色。
/// 生成的布局里只有占位区，这里换成真正的面板。目前不连接任何服务器。
/// </summary>
public partial class VSCSWindow : Window, IHostWindow
{
    private readonly VscsView _vscs = new();
    private readonly ScrollBar _pageScroll = new()
    {
        Orientation = Avalonia.Layout.Orientation.Horizontal,
        AllowAutoHide = false,
        Height = 20,
        Margin = new Avalonia.Thickness(172, 0, 6, 8),
        IsVisible = false,
        SmallChange = 40,
        LargeChange = 40,
    };

    public VSCSWindow()
    {
        InitializeComponent();
        if (Content is DockPanel dock && dock.Children.OfType<Canvas>().FirstOrDefault() is { } generated)
        {
            dock.Children.Remove(generated);
            // vatSys：面板 600×262，下方 28 像素始终留给滚动条（滚动条隐藏时也不占用）
            var grid = new Grid { RowDefinitions = new RowDefinitions("*,28") };
            grid.Children.Add(_vscs);
            Grid.SetRow(_pageScroll, 1);
            grid.Children.Add(_pageScroll);
            dock.Children.Add(grid);
        }
        SizeToContent = SizeToContent.Manual;
        CanResize = true;
        Width = 606;
        Height = 290 + 34;
        MinWidth = 610;
        MinHeight = 318;

        _vscs.PageWidthUpdated += (_, _) => ConfigurePageScrollBar();
        _vscs.SizeChanged += (_, _) => ConfigurePageScrollBar();
        _pageScroll.Scroll += (_, _) => _vscs.ScrollPage = (int)_pageScroll.Value;
        _vscs.PointerWheelChanged += (_, e) =>
        {
            _pageScroll.Value = Math.Clamp(_pageScroll.Value + (e.Delta.Y > 0 ? -40 : 40), 0, _pageScroll.Maximum);
            _vscs.ScrollPage = (int)_pageScroll.Value;
        };
    }

    public void Load(MainWindow owner)
    {
        _vscs.DevicesRequested += (_, _) => owner.OpenWindowByName("AudioSettingsWindow");
    }

    /// <summary>页面超出可见宽度时显示滚动条（vatSys ConfigurePageScrollBar）。</summary>
    private void ConfigurePageScrollBar()
    {
        var preferred = _vscs.PreferredPageWidth;
        var actual = _vscs.PageWidth;
        _pageScroll.IsVisible = actual > 0 && preferred > 0 && actual < preferred;
        _pageScroll.Maximum = Math.Max(0, preferred - actual);
        _pageScroll.ViewportSize = Math.Max(1, actual);
        _pageScroll.Value = Math.Min(_vscs.ScrollPage, _pageScroll.Maximum);
    }

    /// <summary>快速文字（vatSys ShowQuickText，按键 Quicktext）：切到直接文字页。</summary>
    public void ShowQuickText()
    {
        _vscs.SetPage(VscsView.PageTypes.DirectText);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _vscs.Focus();
    }
}
