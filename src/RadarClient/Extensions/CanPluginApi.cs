using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using RadarClient.Views;
using RadarClient.Views.Windows;
using vatsys;

namespace RadarClient.Extensions;

/// <summary>Python 插件的 JSON 接口。只在 Avalonia 线程上访问界面，不导出 CLR 对象。</summary>
public sealed partial class CanPluginApi : IDisposable
{
    private readonly MainWindow main;
    private readonly Dictionary<string, Extension> extensions = new();
    private readonly ConditionalWeakTable<Control, Handle> handles = new();
    private readonly HashSet<AsdView> radars = [];
    private int nextId;
    private bool disposed;
    private sealed record Handle(string Id);
    private sealed class Extension
    {
        public readonly HashSet<Control> Controls = [];
        public readonly List<Window> Windows = [];
        public readonly Dictionary<Control, List<Action>> Handlers = [];
        public readonly Dictionary<(Control, string), IDisposable> Overrides = [];
        public readonly ResourceDictionary Theme = new();
        public readonly Dictionary<string, Layer> Layers = [];
    }
    public Action<string, object?>? Publish { get; set; }
    public Action<string, string, object?>? PublishTo { get; set; }
    public CanPluginApi(MainWindow main)
    {
        this.main = main;
        main.ChildWindowOpened += WindowOpened;
        foreach (var window in main.ChildWindows.Prepend(main)) AttachRadars(window);
        Traffic.Changed += TrafficChanged;
        CanFsd.StateChanged += NetworkChanged;
        StripBoard.SettingsChanged += StripsChanged;
    }

    public async Task<object?> InvokeAsync(string pluginId, string method, JsonElement args, CancellationToken cancel)
    {
        var result = await Dispatcher.UIThread.InvokeAsync(() => Execute(pluginId, method, args), DispatcherPriority.Normal, cancel);
        if (result is Task action) { await action; return null; }
        return result;
    }

    private object? Execute(string plugin, string method, JsonElement a)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!extensions.TryGetValue(plugin, out var ext)) extensions.Add(plugin, ext = new Extension());
        switch (method)
        {
            case "ui.tree": return Tree(ext, a);
            case "ui.get": return Describe(Resolve(ext, S(a, "id")), ext);
            case "ui.set": SetProperties(ext, Resolve(ext, S(a, "id")), a.GetProperty("properties")); break;
            case "ui.window": return CreateWindow(ext, S(a, "title"), N(a, "width", 360, 100, 4000), N(a, "height", 240, 80, 3000));
            case "ui.open":
                var type = S(a, "window");
                if (!type.EndsWith("Window", StringComparison.Ordinal) || !type.All(char.IsAsciiLetterOrDigit))
                    throw new ArgumentException("请输入窗口类名。");
                main.OpenWindowByName(type); break;
            case "ui.create": return CreateControl(plugin, ext, a);
            case "ui.menu": return CreateMenu(plugin, ext, a);
            case "ui.remove": RemoveOwned(ext, Resolve(ext, S(a, "id"))); break;
            case "ui.on": Subscribe(plugin, ext, Resolve(ext, S(a, "id")), S(a, "event"), S(a, "action")); break;
            case "ui.resource":
                string key = S(a, "key");
                if (!key.StartsWith("Brush.", StringComparison.Ordinal)) throw new ArgumentException("需要 Brush.* 主题颜色键。");
                var brush = new SolidColorBrush(Color.Parse(S(a, "value")));
                if (ext.Theme.Count == 0) Application.Current!.Resources.MergedDictionaries.Add(ext.Theme);
                ext.Theme[key] = brush; break;
            case "radar.layer": SetLayer(ext, a); break;
            case "radar.clear": ext.Layers.Remove(S(a, "id")); main.RedrawAsd(); break;
            case "radar.view":
                var radar = Resolve(ext, S(a, "id", "Asd")) as AsdView ?? throw new ArgumentException("需要雷达控件。");
                if (a.TryGetProperty("latitude", out _)) radar.SetDisplayCenter(new Coordinate(N(a, "latitude", 0, -90, 90), N(a, "longitude", 0, -180, 180)));
                if (a.TryGetProperty("range", out _)) radar.SetZoom(N(a, "range", 100, 0.1, 3000), true);
                return new { range = radar.Range, latitude = radar.DisplayCentre.Latitude, longitude = radar.DisplayCentre.Longitude, ground = radar.IsGround };
            case "traffic.list": return Traffic.Tracks.Select(DescribeTrack).ToArray();
            case "traffic.action": return FlightAction(a);
            case "strips.list": return Traffic.Tracks.Where(t => t.GetFDR() != null).Select(t => new { callsign = t.Callsign, state = t.State.ToString(), hidden = StripBoard.IsHidden(t) }).ToArray();
            case "strips.restore": StripBoard.RestoreHidden(); break;
            case "connection.status": return new { state = CanFsd.State.ToString(), message = CanFsd.Status };
            default: throw new ArgumentException("未知的 CAN 插件方法：" + method);
        }
        return null;
    }

    private void TrafficChanged() => Publish?.Invoke("traffic.changed", null);
    private void StripsChanged() => Publish?.Invoke("strips.changed", null);
    private void NetworkChanged() => Publish?.Invoke("connection.changed", new { state = CanFsd.State.ToString() });
    private void WindowOpened(Window window)
    {
        AttachRadars(window);
        if (!PrivateWindow(window)) Publish?.Invoke("ui.opened", new { id = Id(window), type = window.GetType().Name });
    }

    private static bool PrivateWindow(Window w) => w is ConnectWindow or LoginWindow or GeneralSettingsWindow or CurrentMessageWindow
        or MessageEditorWindow or RequestHelpWindow or ErrorWindow or BroadcastWindow or MessagesWindow;
    // 消息窗口（聊天内容）同私密窗口一样不交给插件
    private static bool Private(Control c) => c is Window w && PrivateWindow(w) || c is TextBox { PasswordChar: not '\0' };
    private string Id(Control c) => handles.GetValue(c, _ => new Handle("u" + ++nextId)).Id;
    private IEnumerable<(Control Control, string? Parent, int Depth)> Walk(Control root, string? parent, int depth, int limit)
    {
        if (Private(root)) yield break;
        yield return (root, parent, depth);
        if (depth >= limit) yield break;
        foreach (var child in root.GetLogicalChildren().OfType<Control>())
            foreach (var item in Walk(child, Id(root), depth + 1, limit)) yield return item;
    }
    private IEnumerable<Window> Roots(Extension ext) => main.ChildWindows.Prepend(main).Concat(ext.Windows);
    private Control Resolve(Extension ext, string id)
    {
        if (id == "main") return main;
        foreach (var window in Roots(ext))
            foreach (var item in Walk(window, null, 0, 128))
                if (Id(item.Control) == id || item.Control.Name == id) return item.Control;
        throw new ArgumentException("找不到控件：" + id);
    }
    private object Tree(Extension ext, JsonElement a)
    {
        var roots = a.TryGetProperty("id", out var id) ? [Resolve(ext, id.GetString()!)] : Roots(ext).Cast<Control>();
        return roots.SelectMany(root => Walk(root, null, 0, (int)N(a, "depth", 8, 0, 64)))
            .Select(n => new { id = Id(n.Control), parent = n.Parent, name = n.Control.Name, type = n.Control.GetType().Name }).ToArray();
    }
    private object Describe(Control c, Extension ext) => new
    {
        id = Id(c),
        name = c.Name,
        type = c.GetType().Name,
        visible = c.IsVisible,
        enabled = c.IsEnabled,
        width = c.Bounds.Width,
        height = c.Bounds.Height,
        opacity = c.Opacity,
        text = c switch
        {
            TextBlock t => t.Text,
            TextBox t when ext.Controls.Contains(t) => t.Text,
            MenuItem m => m.Header as string,
            Button b => b.Content as string,
            Window w => w.Title,
            _ => null
        },
        value = c switch { ToggleButton t => (object?)t.IsChecked, RangeBase r => r.Value, SelectingItemsControl s => s.SelectedIndex, _ => null }
    };
    private object CreateWindow(Extension ext, string title, double width, double height)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(8) };
        var bar = new TitleBar { Title = title }; DockPanel.SetDock(bar, Dock.Top);
        var window = new Window
        {
            Title = title,
            Width = width,
            Height = height,
            SizeToContent = SizeToContent.Manual,
            CanResize = true,
            Content = new DockPanel { Children = { bar, panel } }
        };
        window.Classes.Add("vatsys");
        ext.Windows.Add(window); ext.Controls.Add(window); ext.Controls.Add(panel);
        window.Closed += (_, _) => { ext.Windows.Remove(window); ForgetSubtree(ext, window); };
        window.Show(main);
        return new { id = Id(window), content = Id(panel) };
    }
    private object CreateMenu(string plugin, Extension ext, JsonElement a)
    {
        var parent = Resolve(ext, S(a, "parent"));
        if (parent is not Menu && parent is not MenuItem) throw new ArgumentException("请选择菜单父项。");
        var item = new MenuItem { Header = S(a, "title") };
        var container = (ItemsControl)parent;
        container.Items.Add(item); ext.Controls.Add(item);
        if (a.TryGetProperty("action", out var key)) Subscribe(plugin, ext, item, "click", key.GetString()!);
        return new { id = Id(item) };
    }
    private object CreateControl(string plugin, Extension ext, JsonElement a)
    {
        var parent = Resolve(ext, S(a, "parent"));
        if (parent is not Panel && !(parent is Border { Child: null } && ext.Controls.Contains(parent)))
            throw new ArgumentException("需要 Panel、Grid、Canvas、StackPanel 或插件创建的空 Border 父控件。");
        Control c = S(a, "type") switch
        {
            "TextBlock" => new TextBlock(),
            "TextBox" => new TextBox(),
            "Button" => new Button(),
            "CheckBox" => new CheckBox(),
            "Slider" => new Slider(),
            "ComboBox" => new ComboBox(),
            "ListBox" => new ListBox(),
            "StackPanel" => new StackPanel(),
            "Grid" => new Grid(),
            "Canvas" => new Canvas(),
            "Border" => new Border(),
            "ProgressBar" => new ProgressBar(),
            _ => throw new ArgumentException("不支持的控件类型。")
        };
        ext.Controls.Add(c);
        try
        {
            if (a.TryGetProperty("properties", out var p)) SetProperties(ext, c, p);
            if (a.TryGetProperty("action", out var key)) Subscribe(plugin, ext, c, "click", key.GetString()!);
            if (parent is Panel panel) panel.Children.Add(c);
            else ((Border)parent).Child = c;
        }
        catch { ext.Controls.Remove(c); throw; }
        return new { id = Id(c) };
    }
    private static void RemoveOwned(Extension ext, Control c)
    {
        if (!ext.Controls.Contains(c)) throw new ArgumentException("只能删除本插件创建的控件。");
        ForgetSubtree(ext, c);
        if (c is Window w) w.Close();
        else if (c.Parent is Panel p) p.Children.Remove(c);
        else if (c.Parent is ItemsControl i) i.Items.Remove(c);
        else if (c.Parent is Border b) b.Child = null;
    }
    private static void ForgetSubtree(Extension ext, Control root)
    {
        foreach (var c in root.GetLogicalDescendants().OfType<Control>().Prepend(root))
        {
            ext.Controls.Remove(c);
            if (ext.Handlers.Remove(c, out var actions)) foreach (var remove in actions) remove();
            foreach (var key in ext.Overrides.Keys.Where(k => k.Item1 == c).ToArray())
            {
                ext.Overrides[key].Dispose();
                ext.Overrides.Remove(key);
            }
        }
    }
    private void Subscribe(string plugin, Extension ext, Control c, string kind, string action)
    {
        void Send() => PublishTo?.Invoke(plugin, "ui.action", new { id = Id(c), action, kind });
        void Detach(Action remove)
        {
            if (!ext.Handlers.TryGetValue(c, out var actions)) ext.Handlers[c] = actions = [];
            actions.Add(remove);
        }
        switch (kind)
        {
            case "click" when c is Button b:
                EventHandler<RoutedEventArgs> click = (_, _) => Send(); b.Click += click; Detach(() => b.Click -= click); break;
            case "click" when c is MenuItem m:
                EventHandler<RoutedEventArgs> menu = (s, e) => { if (e.Source == s) Send(); }; m.Click += menu; Detach(() => m.Click -= menu); break;
            case "selection" when c is SelectingItemsControl items:
                EventHandler<SelectionChangedEventArgs> select = (_, _) => Send(); items.SelectionChanged += select; Detach(() => items.SelectionChanged -= select); break;
            case "change" when ext.Controls.Contains(c) && c is TextBox input:
                EventHandler<TextChangedEventArgs> edit = (_, _) => Send(); input.TextChanged += edit; Detach(() => input.TextChanged -= edit); break;
            case "value" when c is RangeBase range:
                EventHandler<RangeBaseValueChangedEventArgs> value = (_, _) => Send(); range.ValueChanged += value; Detach(() => range.ValueChanged -= value); break;
            default: throw new ArgumentException("控件不支持所请求的事件。");
        }
    }
    public void Release(string plugin)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => Release(plugin)); return; }
        if (!extensions.Remove(plugin, out var ext)) return;
        foreach (var c in ext.Controls.ToArray()) RemoveOwnedIfPresent(c);
        foreach (var actions in ext.Handlers.Values) foreach (var detach in actions) detach();
        foreach (var value in ext.Overrides.Values) value.Dispose();
        Application.Current?.Resources.MergedDictionaries.Remove(ext.Theme);
        main.RedrawAsd();
        void RemoveOwnedIfPresent(Control c) { if (ext.Controls.Contains(c)) RemoveOwned(ext, c); }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        main.ChildWindowOpened -= WindowOpened;
        Traffic.Changed -= TrafficChanged; CanFsd.StateChanged -= NetworkChanged; StripBoard.SettingsChanged -= StripsChanged;
        foreach (var view in radars.ToArray()) DetachRadar(view);
        foreach (var id in extensions.Keys.ToArray()) Release(id);
    }
    private static string S(JsonElement a, string key, string? fallback = null) =>
        a.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! :
        fallback ?? throw new ArgumentException("缺少字符串参数：" + key);
    private static double N(JsonElement a, string key, double fallback, double min, double max)
    {
        if (!a.TryGetProperty(key, out var p)) return fallback;
        if (!p.TryGetDouble(out var n) || !double.IsFinite(n) || n < min || n > max) throw new ArgumentException("数值超出范围：" + key);
        return n;
    }
}
