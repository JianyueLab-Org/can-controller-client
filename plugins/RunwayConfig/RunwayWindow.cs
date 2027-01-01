using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadarClient.Views.Windows;
using vatsys;

namespace RunwayConfig;

/// <summary>
/// 跑道配置窗口：每个机场一行，列出风、当前和推荐的起降跑道。推荐要点按钮才生效，换向还要再确认。
/// 收起后只列顺风超限的机场。
/// </summary>
internal sealed class RunwayWindow : CrcToolWindow
{
    private static RunwayWindow? instance;

    private readonly Weather weather = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Button toggle, applyAll;
    private readonly CheckBox hide = new() { Content = "隐藏无 METAR" };
    private readonly CheckBox stars = new() { Content = "自动显示 STAR" };
    private readonly CheckBox ils = new() { Content = "自动显示 ILS Z" };
    private readonly TextBlock message = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Muted };
    private readonly WrapPanel alerts = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel tools;
    private readonly Grid table = new() { Margin = new Thickness(8, 4) };
    private readonly ScrollViewer scroll;
    private readonly Size expandedSize = new(980, 460);
    private List<Airport> airports = [];
    private Airport? draft; // 正在编辑或等待确认换向的配置
    private string shown = "";

    public static void ShowWindow(Window owner)
    {
        if (instance == null)
        {
            instance = new RunwayWindow();
            instance.Closed += (_, _) => instance = null;
            if (RunwayStore.Current is { X: { } x, Y: { } y } && owner.Screens.ScreenFromPoint(new PixelPoint(x, y)) != null)
            {
                instance.WindowStartupLocation = WindowStartupLocation.Manual;
                instance.Position = new PixelPoint(x, y);
            }
            instance.Show(owner);
        }
        else instance.Activate();
    }

    public static void CloseCurrent() => instance?.Close();

    private RunwayWindow() : base("跑道配置", 980, 460, 320, 70)
    {
        toggle = Button("收起", () => SetCollapsed(!RunwayStore.Current.Collapsed));
        applyAll = Button("应用全部推荐", ApplyAll);
        hide.IsChecked = RunwayStore.Current.HideNoMetar;
        hide.IsCheckedChanged += (_, _) =>
        {
            RunwayStore.Current.HideNoMetar = hide.IsChecked == true;
            RunwayStore.Save();
            if (draft != null && !Shows(draft)) draft = null;
            Refresh(force: true);
        };
        stars.IsChecked = RunwayStore.Current.ShowStar;
        ils.IsChecked = RunwayStore.Current.ShowIls;
        stars.IsCheckedChanged += (_, _) => { RunwayStore.Current.ShowStar = stars.IsChecked == true; SaveMaps(); };
        ils.IsCheckedChanged += (_, _) => { RunwayStore.Current.ShowIls = ils.IsChecked == true; SaveMaps(); };
        var colours = new Button { Content = "程序颜色" };
        colours.Click += (_, _) =>
        {
            var flyout = new Flyout { Content = ProcedureColours.Editor(), Placement = PlacementMode.BottomEdgeAlignedLeft };
            flyout.ShowAt(colours);
        };
        tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { applyAll, hide, stars, ils, colours, message } };
        DockPanel.SetDock(toggle, Dock.Left);
        toggle.VerticalAlignment = VerticalAlignment.Center;
        var bar = new DockPanel { Margin = new Thickness(8, 6), Children = { toggle, new Panel { Margin = new Thickness(10, 0, 0, 0), Children = { tools, alerts } } } };
        DockPanel.SetDock(bar, Dock.Top);
        scroll = new ScrollViewer { Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        SetBody(new DockPanel { Children = { bar, scroll } });

        foreach (var _ in Enumerable.Range(0, 11)) table.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        table.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star)); // 确认行跨全部列，多出的宽度归这一列

        CanClearance.MetarChanged += OnMetar;
        MMI.SectorsControlledChanged += OnSectors;
        timer.Tick += (_, _) => Tick();
        Opened += (_, _) => { SetCollapsed(RunwayStore.Current.Collapsed); Tick(); timer.Start(); };
        Closing += (_, _) => { (RunwayStore.Current.X, RunwayStore.Current.Y) = (Position.X, Position.Y); RunwayStore.Save(); };
        Closed += (_, _) => { timer.Stop(); CanClearance.MetarChanged -= OnMetar; MMI.SectorsControlledChanged -= OnSectors; };
    }

    private static void SaveMaps()
    {
        RunwayStore.Save();
        ProcedureMaps.Current?.Update();
    }

    private void OnMetar(string _) => Refresh();
    private void OnSectors(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => Refresh());

    private async void Tick()
    {
        Refresh();
        var names = airports.Select(a => a.Icao).ToList();
        weather.RequestMetars(names);
        if (await weather.UpdateTafsAsync(names) && instance == this) Refresh();
    }

    private void SetCollapsed(bool collapsed)
    {
        if (collapsed != RunwayStore.Current.Collapsed) { RunwayStore.Current.Collapsed = collapsed; RunwayStore.Save(); }
        toggle.Content = collapsed ? "展开" : "收起";
        tools.IsVisible = scroll.IsVisible = !collapsed;
        alerts.IsVisible = collapsed;
        SizeToContent = collapsed ? SizeToContent.Height : SizeToContent.Manual;
        Width = collapsed ? 420 : expandedSize.Width;
        if (!collapsed) Height = expandedSize.Height;
    }

    // ---------------------------------------------------------------- 操作

    private bool Shows(Airport a) => !RunwayStore.Current.HideNoMetar || weather.Wind(a.Icao) is { Valid: true } or { Stale: true };

    private void Apply(params Airport[] targets)
    {
        RunwayStore.Apply(targets);
        if (targets.Any(t => t.Icao == draft?.Icao)) draft = null;
        message.Text = "";
        Refresh(force: true);
    }

    private void ApplyAll()
    {
        var all = airports.Where(Shows).Select(a => (Now: a, Next: Core.Recommend(a, weather.Wind(a.Icao)))).Where(p => p.Next != null).ToList();
        var turns = all.Where(p => Core.IsReversal(p.Now, p.Next!)).Select(p => p.Now.Icao).ToList();
        Apply(all.Where(p => !turns.Contains(p.Now.Icao)).Select(p => p.Next!).ToArray());
        if (turns.Count > 0) message.Text = "需要换向，请逐个确认：" + string.Join(" ", turns);
    }

    /// <summary>不换向的直接应用，换向的展开等确认。</summary>
    private void Propose(Airport now, Airport next)
    {
        if (!Core.IsReversal(now, next)) { Apply(next); return; }
        draft = next;
        Refresh(force: true);
    }

    // ---------------------------------------------------------------- 显示

    /// <summary>内容没变时不重建，免得打断正在点的按钮。</summary>
    private void Refresh(bool force = false)
    {
        airports = RunwayStore.Airports();
        if (draft != null && airports.All(a => a.Icao != draft.Icao)) draft = null;
        var key = string.Join("\n", airports.Select(a => $"{a.Icao} {weather.Wind(a.Icao)} {a.List(true)} / {a.List(false)}"));
        if (!force && key == shown && table.Children.Count > 0) return;
        shown = key;

        FillAlerts();
        table.Children.Clear();
        table.RowDefinitions.Clear();
        AddRow([Header("机场"), Header("风"), Header("当前起飞"), Header("当前着陆"), Header("推荐起飞"), Header("推荐着陆"), Header("顺风（m/s）")]);
        var visible = airports.Where(Shows).ToList();
        foreach (var a in visible)
        {
            AddAirport(a);
            if (draft?.Icao == a.Icao) AddDraft(a, draft);
        }
        if (visible.Count == 0)
            AddWide(Label(airports.Count == 0 ? "本席管制范围内没有可用的大陆机场" : "机场都没有 METAR，已隐藏", Muted));
    }

    private void FillAlerts()
    {
        alerts.Children.Clear();
        foreach (var (a, advice) in airports.Select(a => (a, Core.Advise(a, weather.Wind(a.Icao))))
                     .Where(p => p.Item2.Status >= Status.Over).OrderByDescending(p => p.Item2.Status))
        {
            var chip = Chip($"{a.Icao} {Number(advice.Tailwind, "0.0")}", advice.Status);
            chip.Margin = new Thickness(0, 0, 6, 2);
            alerts.Children.Add(chip);
        }
        if (alerts.Children.Count == 0) alerts.Children.Add(Label("没有顺风超限的机场", Muted));
    }

    private void AddAirport(Airport a)
    {
        var wind = weather.Wind(a.Icao);
        var advice = Core.Advise(a, wind);
        var color = advice.Status == Status.Unknown ? Muted : Text;
        var next = Core.Recommend(a, wind);
        bool active = Core.IsActive(a), turn = next != null && Core.IsReversal(a, next);

        var manage = Toggle("管理", draft?.Icao == a.Icao, on => { draft = on ? a : null; Refresh(force: true); });
        Control? Heading(bool north)
        {
            if (!Core.HasRoles(a.Icao)) return null;
            var config = Core.HeadingConfig(a, north, wind);
            var text = Core.IsEastWest(a) ? north ? "东向" : "西向" : north ? "北向" : "南向";
            return Toggle(text, Core.SameConfig(a, config), _ => { if (Core.SameConfig(a, config)) Refresh(force: true); else Propose(a, config); });
        }
        AddRow([
            Chip(a.Icao, advice.Status),
            Label(WindText(wind), wind.Valid ? Text : Muted),
            Label(active ? Runways(a, true) : "未设跑道", color),
            Label(active ? Runways(a, false) : "", color),
            next == null ? null : Label(Runways(next, true)),
            next == null ? null : Label(Runways(next, false)),
            advice.Status == Status.Unknown ? null
                : Chip((advice.Tailwind > 0.05 ? "顺风 " : "逆风 ") + Number(Math.Abs(advice.Tailwind), "0.0"), advice.Status),
            next == null ? null : Button(turn ? "换向" : "应用推荐", () => Propose(a, next)),
            manage, Heading(true), Heading(false)
        ]);
    }

    private void AddDraft(Airport now, Airport next)
    {
        var ends = new WrapPanel();
        foreach (var e in next.Ends)
        {
            void Set(RunwayEnd changed)
            {
                draft = next with { Ends = next.Ends.Select(x => x.Name == e.Name ? changed : x).ToList() };
                Refresh(force: true);
            }
            ends.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 18, 4),
                Children = { Label(e.Name), Toggle("起飞", e.Dep, on => Set(e with { Dep = on })), Toggle("着陆", e.Arr, on => Set(e with { Arr = on })) }
            });
        }
        bool turn = Core.IsReversal(now, next);
        var confirm = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                Label($"{(turn ? "换向，改为" : "改为")}　{Runways(next, true)}　{Runways(next, false)}", turn ? Danger : Text),
                Button("确认更改", () => Apply(next)),
                Button("取消", () => { draft = null; Refresh(force: true); })
            }
        };
        AddWide(new Border
        {
            Background = Surface, BorderBrush = Line, BorderThickness = new Thickness(1), Padding = new Thickness(8, 6), Margin = new Thickness(0, 2, 0, 4),
            Child = new StackPanel { Children = { ends, confirm } }
        });
    }

    private void AddRow(Control?[] cells)
    {
        int row = table.RowDefinitions.Count;
        table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] is not { } cell) continue;
            cell.Margin = new Thickness(0, 2, i < 7 ? 14 : 6, 2);
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, i);
            table.Children.Add(cell);
        }
    }

    private void AddWide(Control control)
    {
        Grid.SetRow(control, table.RowDefinitions.Count);
        Grid.SetColumnSpan(control, table.ColumnDefinitions.Count);
        table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        table.Children.Add(control);
    }

    private static string Number(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    private static string Runways(Airport a, bool dep) => (dep ? "起 " : "落 ") + (a.List(dep) is { Length: > 0 } list ? list : "-");

    private static string WindText(Wind w)
    {
        if (w.Stale) return "METAR 过期";
        if (!w.Valid) return "无 METAR";
        if (w.Speed == 0) return "静风";
        return (w.Forecast ? "TAF " : "") + (w.Variable ? "VRB" : w.Dir.ToString("000", CultureInfo.InvariantCulture)) + "/" + Number(w.Speed, "0")
            + (w.Gust > 0 ? "G" + Number(w.Gust, "0") : "");
    }

    private static TextBlock Label(string text, IBrush? color = null) => new() { Text = text, Foreground = color ?? Text, VerticalAlignment = VerticalAlignment.Center };
    private static TextBlock Header(string text) => Label(text, Muted);

    /// <summary>顺风超过上限黄底，超过 5 m/s 红底，否则只有文字。</summary>
    private static Border Chip(string text, Status status) => new()
    {
        Background = status switch { Status.Over => Brushes.Yellow, Status.Exceeded => Brushes.Firebrick, _ => null },
        Padding = new Thickness(4, 1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        Child = Label(text, status switch { Status.Over => Brushes.Black, Status.Exceeded => Brushes.White, Status.Unknown => Muted, _ => Text })
    };

    private static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Classes = { "wbutton" } };
        b.Click += (_, _) => click();
        return b;
    }

    private static ToggleButton Toggle(string text, bool on, Action<bool> click)
    {
        var b = new ToggleButton { Content = text, IsChecked = on, Classes = { "wbutton" } };
        b.Click += (_, _) => click(b.IsChecked == true);
        return b;
    }
}
