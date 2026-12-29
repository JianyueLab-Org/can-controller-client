using Avalonia.Controls;

namespace RadarClient.Views.Windows;

/// <summary>仿 vatSys InfoDisplayWindow：放在屏幕上随时看的一份 METAR 或 ATIS（不会自动更新）。</summary>
public partial class InfoDisplayWindow : Window
{
    public InfoDisplayWindow() => InitializeComponent();

    public InfoDisplayWindow(string title, string text) : this()
    {
        Title = title;
        scrollBar1.IsVisible = false; // 文本框自带滚动条
        if (Content is DockPanel { Children: [TitleBar bar, ..] }) bar.Title = title;
        infoDisplayBox.Text = text;
    }
}
