using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace RadarClient.Views.Windows;

/// <summary>
/// CRC 工具窗口外观（消息、管制员列表、语音开关）：黑底、1 像素 #141414 边框、16 像素高的 #141414 标题条
/// （11 号白字标题，右侧关闭），无任务栏按钮，可拖动、可调大小。
/// </summary>
public abstract class CrcToolWindow : Window
{
    public static readonly IBrush Black = Brushes.Black;
    public static readonly IBrush Chrome = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
    public static readonly IBrush Line = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33));
    public static readonly IBrush LightGray = new SolidColorBrush(Color.FromRgb(0xD3, 0xD3, 0xD3));
    public static readonly IBrush Gray = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
    public static readonly FontFamily Mono = new("Courier New, Consolas, monospace");

    private readonly TextBlock _title = new()
    {
        Foreground = Brushes.White, FontSize = 11, Margin = new Thickness(4, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center
    };
    private readonly DockPanel _root = new();

    protected CrcToolWindow(string title, double width, double height, double minWidth, double minHeight)
    {
        Title = title;
        _title.Text = title;
        Width = width; Height = height; MinWidth = minWidth; MinHeight = minHeight;
        WindowDecorations = WindowDecorations.None;
        SizeToContent = SizeToContent.Manual;
        CanResize = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Black;
        BorderBrush = Chrome;
        BorderThickness = new Thickness(1);
        FontSize = 12;
        Foreground = LightGray;

        var close = new Button
        {
            Content = "✕", FontSize = 8, Width = 26, Padding = new Thickness(0), Background = Brushes.Transparent,
            Foreground = Brushes.White, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Focusable = false, MinHeight = 0, Height = 16
        };
        ToolTip.SetTip(close, "关闭");
        close.Click += (_, _) => Close();
        var bar = new Grid { Height = 16, Background = Chrome, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        bar.Children.Add(_title);
        Grid.SetColumn(close, 1);
        bar.Children.Add(close);
        bar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button) BeginMoveDrag(e);
        };
        DockPanel.SetDock(bar, Dock.Top);
        _root.Children.Add(bar);
        Content = new Panel { Children = { _root, new ResizeGrips() } };
    }

    protected void SetBody(Control body) => _root.Children.Add(body);

    protected void SetTitle(string title) => Title = _title.Text = title;

    /// <summary>CRC 窗口快捷键（Ctrl+M / Ctrl+L / Ctrl+I）在工具窗口里同样有效，交给主窗口。</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && Owner is MainWindow main) main.HandleCrcShortcut(e);
    }
}
