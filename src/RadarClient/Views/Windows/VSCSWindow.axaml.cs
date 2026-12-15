using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys VSCSWindow：VSCS 面板 + 底部横向滚动条（页面超出宽度时出现，滚轮每次 40）。
/// 可调整大小（频率按钮列已移到语音开关，最小宽度相应减小）。外观用 can-client-ui 主题（用户要求），不用配置包的 VSCS 颜色。
/// 生成的布局里只有占位区，这里换成真正的面板。点顶部频率打开；“文字”按钮已去掉：频率文字在消息窗口（CRC 样式），频率收发另见语音开关。
/// </summary>
public partial class VSCSWindow : Window, IHostWindow
{
    private readonly VscsView _vscs = new();
    private readonly ScrollBar _pageScroll = new()
    {
        Orientation = Avalonia.Layout.Orientation.Horizontal,
        AllowAutoHide = false,
        Height = 20,
        Margin = new Avalonia.Thickness(86, 0, 6, 8), // 让开菜单按钮列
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
        Width = 520;
        Height = 290 + 34;
        MinWidth = 350;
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
}
