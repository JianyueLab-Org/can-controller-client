using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace RadarClient.Views.Windows;

/// <summary>
/// CRC 工具窗口（消息、管制员列表、语音开关）的公共外壳。布局和操作照 CRC，外观与其他子窗口统一：
/// Window.vatsys 样式（面板底色、1 像素边框、无任务栏按钮）+ 公共 <see cref="TitleBar"/>，颜色、字体取主题令牌（Styles/Theme/Tokens.axaml）。
/// 与 Window.vatsys 不同的是可调大小（ResizeGrips）。
/// </summary>
public abstract class CrcToolWindow : Window
{
    /// <summary>内容区底色（列表、消息区、命令行），同 Border.inset。</summary>
    public static IBrush Surface => Res("Brush.Bg.App", Brushes.Black);
    public static IBrush Hover => Res("Brush.Bg.Hover", Brushes.DimGray);
    public static IBrush Line => Res("Brush.Border.Control", Brushes.Gray);
    public static IBrush Text => Res("Brush.Text", Brushes.LightGray);
    public static IBrush Muted => Res("Brush.Text.Muted", Brushes.Gray);
    public static IBrush Dim => Res("Brush.Text.Dim", Brushes.Gray);
    public static IBrush Accent => Res("Brush.Accent", Brushes.CornflowerBlue);
    public static IBrush Info => Res("Brush.Info", Brushes.Cyan);
    public static IBrush Frequency => Res("Brush.Frequency", Brushes.LightGreen);
    public static IBrush Tx => Res("Brush.Tx", Brushes.Red);
    public static IBrush Rx => Res("Brush.Rx", Brushes.Green);
    public static IBrush Danger => Res("Brush.Danger", Brushes.Red);
    public static FontFamily Mono => TagMenus.MonoFont;

    public static IBrush Res(string key, IBrush fallback) =>
        Application.Current?.TryFindResource(key, out var v) == true && v is IBrush b ? b : fallback;

    private readonly TitleBar _caption;
    private readonly DockPanel _root = new();

    protected CrcToolWindow(string title, double width, double height, double minWidth, double minHeight)
    {
        Classes.Add("vatsys");
        Title = title;
        Width = width; Height = height; MinWidth = minWidth; MinHeight = minHeight;
        SizeToContent = SizeToContent.Manual;
        CanResize = true;

        _caption = new TitleBar { Title = title };
        DockPanel.SetDock(_caption, Dock.Top);
        _root.Children.Add(_caption);
        Content = new Panel { Children = { _root, new ResizeGrips() } };
    }

    protected void SetBody(Control body) => _root.Children.Add(body);

    protected void SetTitle(string title) => Title = _caption.Title = title;

    /// <summary>CRC 窗口快捷键（Ctrl+M / Ctrl+L / Ctrl+I）在工具窗口里同样有效，交给主窗口。</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && Owner is MainWindow main) main.HandleCrcShortcut(e);
    }
}
