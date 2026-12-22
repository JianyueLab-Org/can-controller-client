using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 管制员列表，照 CRC Controllers（ControllerListContent / ControllerGroupView），Ctrl+L：
/// 按设施分组（呼号前缀，组名“前缀 - 名称”），另有“其他”“ATIS”“观察员”组；组可折叠（折叠时标题后显示人数），组名用 Info 色。
/// 每行：席位名、连接线、等宽频率（未开频显示 199.998）；本席强调色；颜色取主题；提示呼号。
/// 双击（不是本席）打开与他的私聊页。数据来自 vatsys.Network 的在线管制员，加上本席。
/// </summary>
public sealed class ControllerListWindow : CrcToolWindow, IHostWindow
{
    private enum GroupType { Normal, Other, Atis, Observers }

    private sealed record Entry(string Callsign, string Name, string Frequency, bool Primed, bool Mine, string Tip);

    private static readonly HashSet<string> Collapsed = new(StringComparer.Ordinal);

    private readonly StackPanel _groups = new() { Margin = new Thickness(6, 6, 6, 0) };

    public ControllerListWindow() : base("管制员", 220, 320, 105, 90)
    {
        SetBody(new Border { Classes = { "inset" }, Margin = new Thickness(6, 0, 6, 6), Child = new ScrollViewer { Content = _groups, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } });
        Network.OnlineATCChanged += OnChanged;
        Network.ValidATCChanged += OnChanged;
        Audio.VSCSFrequenciesChanged += OnChanged;
        ClientSettings.Applied += Rebuild;
        Closed += (_, _) =>
        {
            Network.OnlineATCChanged -= OnChanged;
            Network.ValidATCChanged -= OnChanged;
            Audio.VSCSFrequenciesChanged -= OnChanged;
            ClientSettings.Applied -= Rebuild;
        };
        Rebuild();
    }

    public void Load(MainWindow owner) { }

    private static double Size => Math.Clamp(ClientSettings.Current.ControllerListFontSize, 8, 24);

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Rebuild);

    private static string Prefix(string callsign) => callsign.Split('_')[0].ToUpperInvariant();
    private static string Suffix(string callsign) => callsign.Contains('_') ? callsign[(callsign.LastIndexOf('_') + 1)..].ToUpperInvariant() : "";

    private static string Mhz(int fsd) => (100 + fsd / 1000m).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>设施名：配置包里同前缀的机场名或扇区名（取第一个），没有就只显示前缀。</summary>
    private static string FacilityName(string prefix)
    {
        if (Airspace2.GetAirport(prefix) is { } airport && airport.FullName is { Length: > 0 } name) return name;
        return "";
    }

    private void Rebuild()
    {
        var entries = new List<(GroupType Type, string Group, Entry Entry)>();
        var atcs = Network.GetOnlineATCs.ToList();
        if (Network.IsConnected && Network.Callsign.Length > 0 && atcs.All(a => !a.Callsign.Equals(Network.Callsign, StringComparison.OrdinalIgnoreCase)))
            atcs.Add(Network.Me);
        foreach (var atc in atcs)
        {
            var callsign = atc.Callsign.ToUpperInvariant();
            bool mine = callsign.Equals(Network.Callsign, StringComparison.OrdinalIgnoreCase);
            var suffix = Suffix(callsign);
            var sector = SectorsVolumes.Sectors.FirstOrDefault(s => s.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase));
            // 每行都显示频率：已开频显示发射频率（多个时提示里全列），未开频同 vatSys 显示 199.998
            var primed = atc.Frequencies.Where(f => f is > 0 and < 99998).Distinct().ToList();
            string frequency = primed.Count > 0 ? Mhz(primed[0]) : Mhz(99998);
            string tip = primed.Count > 1 ? $"{callsign}  {string.Join(" / ", primed.Select(Mhz))}" : callsign;
            GroupType type;
            string name;
            if (suffix == "ATIS") { type = GroupType.Atis; name = callsign; }
            else if (suffix is "OBS" or "SUP") { type = GroupType.Observers; name = callsign; }
            else if (callsign.Contains('_')) { type = GroupType.Normal; name = sector?.FullName is { Length: > 0 } full ? full : callsign; }
            else { type = GroupType.Other; name = callsign; }
            var group = type switch
            {
                GroupType.Normal => FacilityName(Prefix(callsign)) is { Length: > 0 } fn ? $"{Prefix(callsign)} - {fn}" : Prefix(callsign),
                GroupType.Atis => "ATIS",
                GroupType.Observers => "观察员",
                _ => "其他"
            };
            entries.Add((type, group, new Entry(callsign, name, frequency, primed.Count > 0, mine, tip)));
        }

        _groups.Children.Clear();
        foreach (var g in entries.GroupBy(e => (e.Type, e.Group)).OrderBy(g => g.Key.Type).ThenBy(g => g.Key.Group, StringComparer.Ordinal))
            _groups.Children.Add(Group(g.Key.Group, g.Select(e => e.Entry).OrderBy(e => e.Name, StringComparer.Ordinal).ToList()));
        if (entries.Count == 0)
            _groups.Children.Add(new TextBlock { Text = Network.IsConnected ? "没有其他在线管制员。" : "未连线。", Foreground = Muted, Margin = new Thickness(2, 4) });
    }

    private Control Group(string name, List<Entry> entries)
    {
        bool expanded = !Collapsed.Contains(name);
        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(expanded ? "M1,4.5 L4.5,1 L8,4.5" : "M1,1.5 L4.5,5 L8,1.5"),
            Stroke = Dim, StrokeThickness = 2,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 3, 0)
        };
        var title = new TextBlock { FontSize = Size, Text = name, Foreground = Info, FontWeight = FontWeight.SemiBold, Margin = new Thickness(4, 0, 0, 0) };
        var count = new TextBlock { FontSize = Size, Text = $" ({entries.Count})", Foreground = Muted, IsVisible = !expanded };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Margin = new Thickness(1), Children = { arrow, title, count } };
        header.Cursor = new Cursor(StandardCursorType.Hand);
        header.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) return;
            if (!Collapsed.Remove(name)) Collapsed.Add(name);
            Rebuild();
        };
        var list = new StackPanel { IsVisible = expanded };
        foreach (var entry in entries) list.Children.Add(Row(entry));
        return new StackPanel { Margin = new Thickness(0, 0, 0, 8), Children = { header, list } };
    }

    private static Control Row(Entry e)
    {
        var fore = e.Mine ? Accent : Text;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(12, 0, 0, 0) };
        grid.Children.Add(new TextBlock { FontSize = Size, Text = e.Name, Foreground = fore, VerticalAlignment = VerticalAlignment.Center });
        {
            var line = new Border { BorderBrush = Res("Brush.Border", Line), BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(5, 0, -1, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(line, 1);
            grid.Children.Add(line);
            var freq = new TextBlock { FontSize = Size, Text = e.Frequency, FontFamily = Mono, Foreground = e.Mine ? Accent : e.Primed ? Frequency : Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
            Grid.SetColumn(freq, 2);
            grid.Children.Add(freq);
        }
        var row = new Border { CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0.5), Padding = new Thickness(0, 2), Background = Brushes.Transparent, Child = grid };
        ToolTip.SetTip(row, e.Tip);
        row.PointerEntered += (_, _) => row.Background = Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        // CRC RequestChatWindow：双击打开私聊页（本席除外）
        row.DoubleTapped += (_, _) => { if (!e.Mine) MessageCenter.OpenChat(e.Callsign); };
        return row;
    }
}
