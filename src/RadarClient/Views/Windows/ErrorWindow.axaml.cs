using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>仿 vatSys ErrorWindow：列出 Errors.Current（来源 + 内容），有新错误时自动刷新。</summary>
public partial class ErrorWindow : Window, IHostWindow
{
    private readonly StackPanel _list = new() { Spacing = 4, Margin = new Avalonia.Thickness(6) };

    public ErrorWindow()
    {
        InitializeComponent();
        // 生成的布局里错误列表区是第一个 inset 面板，换成可滚动的文字列表
        if (this.GetLogicalDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("inset")) is { } inset)
            inset.Child = new ScrollViewer { Content = _list };
        Errors.ErrorsChanged += OnErrorsChanged;
        Closed += (_, _) => Errors.ErrorsChanged -= OnErrorsChanged;
    }

    public void Load(MainWindow owner) => Refresh();

    private void OnErrorsChanged(object? sender, Errors.ErrorArgs e) => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        _list.Children.Clear();
        foreach (var ex in Errors.Current)
            _list.Children.Add(new SelectableTextBlock
            {
                Text = string.IsNullOrEmpty(ex.Source) ? ex.Message : $"[{ex.Source}] {ex.Message}",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            });
        if (_list.Children.Count == 0)
            _list.Children.Add(new TextBlock { Text = "（无错误）", Classes = { "muted" } });
    }
}
