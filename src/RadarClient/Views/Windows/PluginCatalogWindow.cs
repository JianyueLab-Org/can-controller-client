using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using vatsys.Plugin;

namespace RadarClient.Views.Windows;

public sealed class PluginCatalogWindow : Window, IHostWindow
{
    private readonly StackPanel _list = new() { Margin = new Thickness(10), Spacing = 5 };
    private MainWindow? _main;
    public PluginCatalogWindow()
    {
        Classes.Add("vatsys");
        Title = "插件";
        Width = 680; Height = 400; MinWidth = 350; MinHeight = 200;
        CanResize = true; SizeToContent = SizeToContent.Manual;
        var caption = new TitleBar { Title = Title };
        DockPanel.SetDock(caption, Dock.Top);
        var refresh = new Button { Content = "刷新", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        refresh.Classes.Add("wbutton");
        refresh.Click += (_, _) => Refresh();
        DockPanel.SetDock(refresh, Dock.Bottom);
        Content = new DockPanel { Children = { caption, refresh, new ScrollViewer { Content = _list } } };
    }
    public void Load(MainWindow owner) { _main = owner; Refresh(); }
    private void Refresh()
    {
        if (_main == null) return;
        _list.Children.Clear();
        Group("CAN · Python", _main.PythonPluginIds);
        Group("CAN · .NET", _main.NativePluginIds);
        Group("vatSys", Plugins.LoadedPlugins.Select(p => p.Name));
        foreach (var note in Plugins.LoadNotes) Line(note);
    }
    private void Group(string title, IEnumerable<string> names)
    {
        _list.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 6, 0, 0) });
        var items = names.ToArray();
        Line(items.Length == 0 ? "尚无已加载的插件" : string.Join("、", items));
    }
    private void Line(string s) => _list.Children.Add(new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap });
}
