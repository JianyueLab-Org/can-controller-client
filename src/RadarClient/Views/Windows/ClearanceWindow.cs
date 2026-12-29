using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 放行（地面放行席）：CAN 自己的界面。
/// 上方选机场（只列本席管制范围内的）、当前离场跑道和该跑道的起始高度（存 clearance.json）；左边是该机场待放行的离场航班，颜色表示检查结果；
/// 右边是选中航班的放行：跑道、离场程序（按航路首点和跑道自动选）、起始高度、应答机、巡航高度检查（公制高度层与方向，
/// 可一键改成建议高度），以及中英文放行指令（可复制或私聊发给机组）。“放行”把跑道和程序写进航路、起始高度设为 CFL、
/// 分配应答机，并标记已放行。权限同标牌：本席跟踪或无人跟踪。
/// </summary>
public sealed class ClearanceWindow : Window, IHostWindow
{
    private readonly ComboBox _airport = new() { Width = 90 };
    private readonly ComboBox _runway = new() { Width = 70 };
    /// <summary>高度单位：配置包规定用英尺（如日本）时为英尺，否则为米。</summary>
    private static string Unit => CanClearance.UseFeet ? "英尺" : "米";
    private readonly TextBox _defaultClimb = new() { Width = 64 };
    private readonly CheckBox _showCleared = new() { Content = "显示已放行" };
    private readonly TextBox _qnh = new() { Width = 56, PlaceholderText = "METAR" };
    private readonly ComboBox _nextSector = new() { Width = 150, PlaceholderText = "选席位" };
    private readonly TextBox _nextZh = new() { Width = 90, PlaceholderText = "中文名称" };
    private readonly TextBox _nextEn = new() { Width = 130, PlaceholderText = "英文名称" };
    private readonly TextBox _nextFreq = new() { Width = 64, PlaceholderText = "频率" };
    private readonly TextBox _search = new() { PlaceholderText = "搜索呼号（回车选中，Esc 清除）", Margin = new Thickness(6, 6, 6, 2) };
    private readonly ListBox _list = new();
    private readonly StackPanel _detail = new() { Spacing = 6, Margin = new Thickness(10) };
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private MainWindow? _main;
    private string _selected = "";
    private bool _dirty = true, _loading;
    private bool _english;

    // 详情里可编辑的项（切换航班时重建）
    private ComboBox? _rwyBox, _sidBox;
    private TextBox? _climbBox, _ssrBox;
    private ClearanceProposal? _proposal;

    public ClearanceWindow()
    {
        Lang.Keep(_phrase);
        Classes.Add("vatsys");
        Title = "放行";
        Width = 980; Height = 560; MinWidth = 720; MinHeight = 380;
        CanResize = true; SizeToContent = SizeToContent.Manual;
        var caption = new TitleBar { Title = Title };
        DockPanel.SetDock(caption, Dock.Top);

        foreach (var c in new Control[] { _airport, _runway }) c.Classes.Add("wfield");
        _defaultClimb.Classes.Add("wfield");
        foreach (var c in new Control[] { _qnh, _nextSector, _nextZh, _nextEn, _nextFreq }) c.Classes.Add("wfield");
        var save = Button("设为该跑道起始高度", SaveDefaultClimb);
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 6),
            Children = { Label("机场"), _airport, Label("离场跑道"), _runway, Label($"起始高度（{Unit}）"), _defaultClimb, save, _showCleared }
        };
        DockPanel.SetDock(bar, Dock.Top);
        var metar = Button("取 METAR", () =>
        {
            if (_airport.SelectedItem is not string a) return;
            CanClearance.SetQnh(a, null);
            CanClearance.RequestMetar(a, force: true);
            ShowQnh(a);
        });
        metar.IsEnabled = Network.IsConnected;
        var bar2 = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 0, 10, 6),
            Children = { Label("修正海压"), _qnh, metar, Label("离地后联系"), _nextSector, _nextZh, _nextEn, _nextFreq }
        };
        DockPanel.SetDock(bar2, Dock.Top);

        var header = Row("呼号", "机型", "目的地", "巡航", "首点", "状态", true);
        _search.Classes.Add("wfield");
        var left = new DockPanel { Children = { _search, header, _list } };
        DockPanel.SetDock(_search, Dock.Top);
        DockPanel.SetDock(header, Dock.Top);
        var right = new ScrollViewer { Content = _detail };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,420"), Margin = new Thickness(10, 0, 10, 10) };
        body.Children.Add(new Border { Child = left, BorderThickness = new Thickness(1), [!Border.BorderBrushProperty] = this.GetResourceObservable("Brush.Border").ToBinding() });
        var splitter = new GridSplitter { [Grid.ColumnProperty] = 1, Background = Brushes.Transparent };
        body.Children.Add(splitter);
        var detailBorder = new Border { Child = right, [Grid.ColumnProperty] = 2, BorderThickness = new Thickness(1),
            [!Border.BorderBrushProperty] = this.GetResourceObservable("Brush.Border").ToBinding() };
        body.Children.Add(detailBorder);
        Content = new DockPanel { Children = { caption, bar, bar2, body } };

        _qnh.LostFocus += (_, _) => ApplyQnh();
        _qnh.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; ApplyQnh(); } };
        _nextSector.SelectionChanged += (_, _) =>
        {
            if (_loading || _nextSector.SelectedItem is not ComboBoxItem { Tag: SectorsVolumes.Sector sec }) return;
            _nextEn.Text = sec.FullName;
            _nextFreq.Text = ShortFrequency(sec.Frequency);
            SaveNext();
        };
        foreach (var box in new[] { _nextZh, _nextEn, _nextFreq })
        {
            box.TextChanged += (_, _) => { if (!_loading) SaveNext(save: false); };
            box.LostFocus += (_, _) => SaveNext();
        }
        CanClearance.MetarChanged += OnMetar;

        _airport.SelectionChanged += (_, _) => { if (!_loading) OnAirportChanged(); };
        _runway.SelectionChanged += (_, _) =>
        {
            if (_loading || _airport.SelectedItem is not string apt || _runway.SelectedItem is not string rwy) return;
            CanClearance.Settings(apt).Runway = rwy;
            CanClearance.SaveSettings();
            _defaultClimb.Text = CanClearance.InitialClimb(apt, rwy).ToString(CultureInfo.InvariantCulture);
            Invalidate(rebuildDetail: true);
        };
        _showCleared.IsCheckedChanged += (_, _) => Invalidate();
        _list.SelectionChanged += (_, _) =>
        {
            if (_loading || _list.SelectedItem is not ListBoxItem { Tag: string cs }) return;
            _selected = cs;
            // 搜到的是别的机场的航班：切过去（等本次选择事件结束再换列表）
            if (SelectedFlight is { } f && !IsShownAirport(f)) Dispatcher.UIThread.Post(() => Select(f));
            else BuildDetail();
        };
        _search.TextChanged += (_, _) => RefreshList();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(_search.Text)) _search.Text = "";
            else if (e.Key == Key.Enter && _list.Items.OfType<ListBoxItem>().FirstOrDefault() is { } first) _list.SelectedItem = first;
            else return;
            e.Handled = true;
        };
        Traffic.Changed += OnTraffic;
        MMI.SectorsControlledChanged += OnSectors;
        CanClearance.ClearedChanged += OnCleared;
        _refresh.Tick += (_, _) =>
        {
            // 跑道配置插件会改机场的离场跑道
            if (_airport.SelectedItem is string apt && CanClearance.Settings(apt).Runway is var rwy && rwy != _runway.SelectedItem as string
                && _runway.ItemsSource is List<string> all && all.Contains(rwy)) _runway.SelectedItem = rwy;
            if (_dirty) { FillAirports(); RefreshList(); }
        };
        Closed += (_, _) => { Traffic.Changed -= OnTraffic; MMI.SectorsControlledChanged -= OnSectors; CanClearance.ClearedChanged -= OnCleared; CanClearance.MetarChanged -= OnMetar; _refresh.Stop(); };
        KeyDown += (_, e) => { if (e.Key == Key.Enter && e.Source is not TextBox) { e.Handled = true; Issue(); } };
    }

    public void Load(MainWindow owner)
    {
        _main = owner;
        FillAirports();
        _refresh.Start();
    }

    /// <summary>从航空器菜单打开：切到该航班的起飞机场并选中它。</summary>
    public void Select(FDP2.FDR fdr)
    {
        _selected = fdr.Callsign;
        FillAirports(fdr.DepAirport);
        RefreshList();
    }

    private void OnTraffic() => _dirty = true;
    private void OnCleared(string _) => Dispatcher.UIThread.Post(() => Invalidate(rebuildDetail: true));

    private void Invalidate(bool rebuildDetail = false)
    {
        _dirty = true;
        RefreshList();
        if (rebuildDetail) BuildDetail();
    }

    // ---------------------------------------------------------------- 机场与跑道

    private static IEnumerable<FDP2.FDR> Departures(string airport) =>
        FDP2.GetFDRs.Where(f => string.Equals(f.DepAirport, airport, StringComparison.OrdinalIgnoreCase) &&
                                f.State != FDP2.FDR.FDRStates.STATE_FINISHED &&
                                (f.CoupledTrack == null || f.CoupledTrack.OnGround));

    private bool IsShownAirport(FDP2.FDR f) => string.Equals(f.DepAirport, _airport.SelectedItem as string, StringComparison.OrdinalIgnoreCase);

    /// <summary>列表里的航班：平时是所选机场的离场；搜索时按呼号片段找本席管制范围内所有机场的，本机场的在前，已放行的也列出。</summary>
    private IEnumerable<FDP2.FDR> Listed(string airport)
    {
        var text = (_search.Text ?? "").Trim();
        if (text.Length == 0)
            return Departures(airport).Where(f => _showCleared.IsChecked == true || !CanClearance.IsCleared(f) || f.Callsign == _selected)
                .OrderBy(CanClearance.IsCleared).ThenBy(f => f.Callsign, StringComparer.Ordinal);
        return AvailableAirports().SelectMany(Departures).Where(f => f.Callsign.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(IsShownAirport).ThenByDescending(f => f.Callsign.Equals(text, StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f.Callsign, StringComparer.Ordinal);
    }

    /// <summary>有离场航班、且在本席管制范围内的机场（用户要求），航班多的在前。</summary>
    private static List<string> AvailableAirports() =>
        FDP2.GetFDRs.Where(f => f.CoupledTrack == null || f.CoupledTrack.OnGround)
            .Select(f => (f.DepAirport ?? "").ToUpperInvariant()).Distinct().Where(CanClearance.InControlArea)
            .OrderByDescending(a => Departures(a).Count()).ThenBy(a => a, StringComparer.Ordinal).ToList();

    private void FillAirports(string? prefer = null)
    {
        var previous = _airport.SelectedItem as string;
        var current = (prefer ?? previous)?.ToUpperInvariant();
        var airports = AvailableAirports();
        // 正在看的机场航班都走了也留着，除非不在管制范围内
        if (current != null && !airports.Contains(current) && CanClearance.InControlArea(current)) airports.Insert(0, current);
        var select = current != null && airports.Contains(current) ? current : airports.FirstOrDefault();
        _loading = true;
        if (_airport.ItemsSource is not List<string> shown || !shown.SequenceEqual(airports)) _airport.ItemsSource = airports;
        _airport.SelectedItem = select;
        _loading = false;
        // 机场没变时不重建右边，免得冲掉正在填的内容
        if (prefer != null || select != previous) OnAirportChanged();
    }

    private void OnSectors(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => FillAirports());

    private void OnAirportChanged()
    {
        if (_airport.SelectedItem is not string apt)
        {
            _selected = "";
            _loading = true;
            _runway.ItemsSource = null;
            _defaultClimb.Text = _qnh.Text = _nextZh.Text = _nextEn.Text = _nextFreq.Text = "";
            _nextSector.ItemsSource = null;
            _loading = false;
            Invalidate(rebuildDetail: true);
            return;
        }
        if (SelectedFlight is { } f && !string.Equals(f.DepAirport, apt, StringComparison.OrdinalIgnoreCase)) _selected = "";
        _loading = true;
        var runways = Airspace2.GetAirport(apt)?.Runways.Select(r => r.Name).ToList() ?? new List<string>();
        _runway.ItemsSource = runways;
        var settings = CanClearance.Settings(apt);
        _runway.SelectedItem = runways.Contains(settings.Runway) ? settings.Runway : null;
        _defaultClimb.Text = CanClearance.InitialClimb(apt, settings.Runway).ToString(CultureInfo.InvariantCulture);
        _nextZh.Text = settings.NextZh;
        _nextEn.Text = settings.NextEn;
        _nextFreq.Text = settings.NextFreq;
        FillNextSectors(apt);
        CanClearance.RequestMetar(apt);
        ShowQnh(apt);
        _loading = false;
        Invalidate(rebuildDetail: true);
    }

    // ---------------------------------------------------------------- 修正海压、离地后联系

    private void OnMetar(string icao)
    {
        if (_airport.SelectedItem as string != icao) return;
        ShowQnh(icao);
        UpdatePhrase();
    }

    private void ShowQnh(string apt) => _qnh.Text = CanClearance.Qnh(apt)?.ToString(CultureInfo.InvariantCulture) ?? "";

    private void ApplyQnh()
    {
        if (_airport.SelectedItem is not string apt) return;
        var text = (_qnh.Text ?? "").Trim();
        if (text.Length == 0) CanClearance.SetQnh(apt, null);
        else if (int.TryParse(text, out var q) && q is >= 900 and <= 1100)
        {
            if (q != CanClearance.ParseQnh(CanClearance.Metar(apt))) CanClearance.SetQnh(apt, q);
        }
        ShowQnh(apt);
        UpdatePhrase();
    }

    /// <summary>离地后联系的候选：进近 / 离场 / 区调席位，在线的和本机场的排前。</summary>
    private void FillNextSectors(string apt)
    {
        var items = SectorsVolumes.Sectors
            .Where(s => s.Callsign.Length > 0 && s.Frequency > 0 && (s.Callsign.EndsWith("_APP") || s.Callsign.EndsWith("_DEP") || s.Callsign.EndsWith("_CTR")))
            .OrderByDescending(s => Network.IsControllerOnline(s.Callsign))
            .ThenByDescending(s => s.Callsign.StartsWith(apt, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => s.Callsign.EndsWith("_DEP") || s.Callsign.EndsWith("_APP"))
            .ThenBy(s => s.Callsign, StringComparer.Ordinal)
            .Select(s => new ComboBoxItem
            {
                Content = (Network.IsControllerOnline(s.Callsign) ? "● " : "") + s.Callsign + " " + ShortFrequency(s.Frequency),
                Tag = s
            }).ToList();
        _nextSector.ItemsSource = items;
        _nextSector.SelectedItem = null;
    }

    private static string ShortFrequency(uint hz)
    {
        var text = Conversions.FrequencyToString(hz);
        return text.Contains('.') ? text.TrimEnd('0').TrimEnd('.') : text;
    }

    private void SaveNext(bool save = true)
    {
        if (_airport.SelectedItem is not string apt) return;
        var s = CanClearance.Settings(apt);
        s.NextZh = (_nextZh.Text ?? "").Trim();
        s.NextEn = (_nextEn.Text ?? "").Trim();
        s.NextFreq = (_nextFreq.Text ?? "").Trim();
        if (save) CanClearance.SaveSettings();
        UpdatePhrase();
    }

    private void SaveDefaultClimb()
    {
        if (_airport.SelectedItem is not string apt) return;
        if (!int.TryParse(_defaultClimb.Text, out var m) || (CanClearance.UseFeet ? m is < 500 or > 20000 : m is < 150 or > 6000)) { _defaultClimb.Text = ""; return; }
        CanClearance.SetInitialClimb(apt, _runway.SelectedItem as string, m);
        Invalidate(rebuildDetail: true);
    }

    // ---------------------------------------------------------------- 列表

    private void RefreshList()
    {
        _dirty = false;
        if (_airport.SelectedItem is not string apt) { _list.ItemsSource = null; return; }
        var rows = new List<ListBoxItem>();
        foreach (var f in Listed(apt))
        {
            bool cleared = CanClearance.IsCleared(f);
            var p = CanClearance.Propose(f);
            string status = cleared ? "已放行" : p.HasErrors ? "需处理" : p.Checks.Count > 0 ? "提醒" : "可放行";
            if (!IsShownAirport(f)) status = f.DepAirport + " " + status;
            string brush = cleared ? "Brush.Text.Muted" : p.HasErrors ? "Brush.Danger" : p.Checks.Count > 0 ? "Brush.Warning" : "Brush.Success";
            var row = Row(f.Callsign, f.AircraftType, f.DesAirport, p.Rfl > 0 && !CanClearance.UseFeet ? p.Rfl + "米" : f.RFL > 0 ? "FL" + f.RFL / 100 : "",
                p.FirstFix, status, false, brush);
            rows.Add(new ListBoxItem { Content = row, Tag = f.Callsign, Padding = new Thickness(0) });
        }
        _loading = true;
        _list.ItemsSource = rows;
        _list.SelectedItem = rows.FirstOrDefault(r => (string)r.Tag! == _selected);
        _loading = false;
        if (_list.SelectedItem == null && rows.Count > 0 && string.IsNullOrEmpty(_selected))
        {
            _list.SelectedItem = rows[0];
        }
        else if (_proposal != null && _proposal.Flight.Callsign == _selected) UpdateChecksOnly();
    }

    private Control Row(string a, string b, string c, string d, string e, string status, bool header, string? statusBrush = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("90,56,60,70,70,*"), Margin = new Thickness(6, 3) };
        var cells = new[] { a, b, c, d, e, status };
        for (int i = 0; i < cells.Length; i++)
        {
            var t = new TextBlock { Text = cells[i], [Grid.ColumnProperty] = i, VerticalAlignment = VerticalAlignment.Center };
            if (header) t.Opacity = 0.6;
            if (i == 0 && !header) t.FontWeight = FontWeight.SemiBold;
            if (i == cells.Length - 1 && statusBrush != null) t.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(statusBrush));
            g.Children.Add(t);
        }
        return g;
    }

    // ---------------------------------------------------------------- 详情

    private FDP2.FDR? SelectedFlight =>
        FDP2.GetFDRs.FirstOrDefault(f => string.Equals(f.Callsign, _selected, StringComparison.OrdinalIgnoreCase));

    private readonly StackPanel _checks = new() { Spacing = 2 };
    private readonly SelectableTextBlock _phrase = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap };

    private void BuildDetail()
    {
        _detail.Children.Clear();
        // 这几个控件每次重建都复用，先从旧的父控件上取下来。
        foreach (Control c in new Control[] { _checks, _phrase, _note })
        {
            if (c.Parent is Decorator d) d.Child = null;
            else if (c.Parent is Panel panel) panel.Children.Remove(c);
        }
        _proposal = null;
        if (SelectedFlight is not { } f)
        {
            _detail.Children.Add(new TextBlock { Text = _airport.SelectedItem == null ? "管制范围内没有离场航班。" : "选择左侧的航班。", Opacity = 0.6 });
            return;
        }
        var p = _proposal = CanClearance.Propose(f, _runway.SelectedItem as string is { } r && string.IsNullOrEmpty(f.DepartureRunway?.Name) ? r : null);
        _detail.Children.Add(new TextBlock { Text = f.Callsign, FontSize = 18, FontWeight = FontWeight.Bold });
        _detail.Children.Add(new TextBlock
        {
            Text = $"{f.AircraftType}{(f.AircraftWake != "" ? "/" + f.AircraftWake : "")}  {f.DepAirport} → {f.DesAirport}  " +
                   (CanClearance.IsCleared(f) ? "（已放行）" : ""),
            Opacity = 0.8
        });
        _detail.Children.Add(new TextBlock { Text = f.Route, TextWrapping = TextWrapping.Wrap, FontFamily = TagMenus.MonoFont, Opacity = 0.8 });

        var dep = Airspace2.GetAirport(f.DepAirport ?? "");
        _rwyBox = new ComboBox { ItemsSource = dep?.Runways.Select(x => x.Name).ToList() ?? new List<string>(), SelectedItem = p.Runway, Width = 90 };
        _sidBox = new ComboBox { Width = 140 };
        FillSids(p);
        _climbBox = new TextBox { Text = p.InitialClimb.ToString(CultureInfo.InvariantCulture), Width = 90 };
        _ssrBox = new TextBox { Text = f.AssignedSSRCode > 0 ? CanClearance.SquawkText(f.AssignedSSRCode) : "", Width = 90, PlaceholderText = "自动" };
        foreach (var c in new Control[] { _rwyBox, _sidBox, _climbBox, _ssrBox }) c.Classes.Add("wfield");
        var autoSsr = Button("自动分配", () =>
        {
            if (SelectedFlight is { } fl) { FDP2.SetASSR(fl); _ssrBox.Text = CanClearance.SquawkText(fl.AssignedSSRCode); UpdatePhrase(); }
        });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("80,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), RowSpacing = 6 };
        void Add(int row, string label, Control c)
        {
            grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, [Grid.RowProperty] = row });
            c.SetValue(Grid.RowProperty, row); c.SetValue(Grid.ColumnProperty, 1); c.HorizontalAlignment = HorizontalAlignment.Left;
            grid.Children.Add(c);
        }
        Add(0, "跑道", _rwyBox);
        Add(1, "离场程序", _sidBox);
        Add(2, "起始高度", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _climbBox, Label(Unit) } });
        Add(3, "应答机", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _ssrBox, autoSsr } });
        _detail.Children.Add(grid);

        _rwyBox.SelectionChanged += (_, _) =>
        {
            if (SelectedFlight is not { } fl || _rwyBox.SelectedItem is not string rwy) return;
            _proposal = CanClearance.Propose(fl, rwy);
            _climbBox.Text = _proposal.InitialClimb.ToString(CultureInfo.InvariantCulture);
            FillSids(_proposal);
            UpdateChecksOnly();
        };
        _sidBox.SelectionChanged += (_, _) =>
        {
            if (SelectedFlight is not { } fl || _sidBox.SelectedItem is not string sid || _proposal == null) return;
            _proposal = CanClearance.Propose(fl, _proposal.Runway, sid);
            UpdateChecksOnly();
        };
        _climbBox.TextChanged += (_, _) => UpdatePhrase();
        _ssrBox.TextChanged += (_, _) => UpdatePhrase();

        _detail.Children.Add(new TextBlock { Text = "检查", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        _detail.Children.Add(_checks);

        var lang = Button(_english ? "中文" : "English", () => { _english = !_english; BuildDetail(); });
        var copy = Button("复制", async () =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(_phrase.Text ?? "");
        });
        var send = Button("私聊发给机组", async () =>
        {
            if (SelectedFlight is not { } fl) return;
            try { await Network.SendTextMessageAsync(fl.Callsign, _phrase.Text ?? ""); Note("已发给 " + fl.Callsign + "。", false); }
            catch (Exception ex) { Note("发送失败：" + ex.Message, true); }
        });
        send.IsEnabled = Network.IsConnected && !Network.IsObserver;
        var template = Button("模板…", EditTemplate);
        _detail.Children.Add(new DockPanel
        {
            Margin = new Thickness(0, 6, 0, 0),
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, [DockPanel.DockProperty] = Dock.Right, Children = { lang, template, copy, send } },
                         new TextBlock { Text = "放行指令", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } }
        });
        _detail.Children.Add(new Border { Child = _phrase, Padding = new Thickness(8), BorderThickness = new Thickness(1),
            [!Border.BorderBrushProperty] = this.GetResourceObservable("Brush.Border").ToBinding() });

        var issue = Button(CanClearance.IsCleared(f) ? "重新放行" : "放行（回车）", Issue);
        issue.Classes.Add("primary");
        var undo = Button("撤销放行", () => { if (SelectedFlight is { } fl) CanClearance.SetCleared(fl, false); });
        undo.IsEnabled = CanClearance.IsCleared(f);
        var plan = Button("飞行计划…", () => { if (SelectedFlight is { } fl) _main?.OpenFlightPlan(fl); });
        _detail.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { issue, undo, plan } });
        _detail.Children.Add(_note);
        _note.Text = f.HavePermission ? "" : Network.IsObserver ? Network.ObserverMessage : "他席跟踪中，本席不能放行。";
        issue.IsEnabled = f.HavePermission;
        UpdateChecksOnly();
    }

    private void FillSids(ClearanceProposal p)
    {
        if (_sidBox == null) return;
        var names = p.Sids.Select(s => s.Name).ToList();
        if (p.Sid != null && !names.Contains(p.Sid.Name)) names.Insert(0, p.Sid.Name);
        _sidBox.ItemsSource = names;
        _sidBox.SelectedItem = p.Sid?.Name;
    }

    /// <summary>刷新检查结果和放行指令（不重建输入框，避免打断输入）。</summary>
    private void UpdateChecksOnly()
    {
        if (_proposal == null || SelectedFlight is not { } f) return;
        _proposal = CanClearance.Propose(f, _proposal.Runway, _proposal.Sid?.Name);
        _checks.Children.Clear();
        if (_proposal.Checks.Count == 0) _checks.Children.Add(Colored("✓ 没有发现问题", "Brush.Success"));
        foreach (var c in _proposal.Checks) _checks.Children.Add(Colored((c.Error ? "✕ " : "! ") + c.Message, c.Error ? "Brush.Danger" : "Brush.Warning"));
        if (_proposal.SuggestedLevels.Count > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new TextBlock { Text = "改巡航高度为", VerticalAlignment = VerticalAlignment.Center });
            foreach (var level in _proposal.SuggestedLevels)
            {
                row.Children.Add(Button(CanClearance.LevelText(level), async () =>
                {
                    if (SelectedFlight is not { } fl) return;
                    try { await CanClearance.SetRflAsync(fl, CanClearance.ToFeet(level)); Note($"巡航高度已改为 {CanClearance.LevelText(level)}。", false); }
                    catch (Exception ex) { Note("修改失败：" + ex.Message, true); }
                    UpdateChecksOnly();
                }));
            }
            _checks.Children.Add(row);
        }
        UpdatePhrase();
    }

    private void UpdatePhrase()
    {
        if (_proposal == null || SelectedFlight is not { } f) return;
        int.TryParse(_climbBox?.Text, out var climb);
        int squawk = TryOctal(_ssrBox?.Text) ?? f.AssignedSSRCode;
        _phrase.Text = CanClearance.Phraseology(_proposal, climb, squawk, _english);
    }

    private static int? TryOctal(string? s)
    {
        s = (s ?? "").Trim();
        if (s.Length != 4) return null;
        try { return Convert.ToInt32(s, 8); } catch { return null; }
    }

    private async void Issue()
    {
        if (_proposal == null || SelectedFlight is not { } f) return;
        if (!int.TryParse(_climbBox?.Text, out var climb) || (CanClearance.UseFeet ? climb is < 500 or > 41000 : climb is < 150 or > 12000)) { Note("起始高度无效。", true); return; }
        int squawk = -1;
        if ((_ssrBox?.Text ?? "").Trim().Length > 0)
        {
            if (TryOctal(_ssrBox!.Text) is not { } code || !SquawkAssignment.IsCodeDiscrete(code)) { Note("应答机编码无效。", true); return; }
            squawk = code;
        }
        if (_proposal.Checks.Any(c => c.Error && !c.Message.StartsWith("巡航高度", StringComparison.Ordinal)))
            Note("注意：仍有未处理的问题，已按当前选择放行。", true);
        try
        {
            await CanClearance.IssueAsync(_proposal, climb, squawk);
            if (!_proposal.HasErrors) Note("已放行。", false);
            BuildDetail();
        }
        catch (Exception ex) { Note("放行失败：" + ex.Message, true); }
    }

    // ---------------------------------------------------------------- 小部件

    private void Note(string text, bool error)
    {
        _note.Text = text;
        _note.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(error ? "Brush.Danger" : "Brush.Success"));
    }

    private TextBlock Colored(string text, string brush)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(brush));
        return t;
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>编辑当前语言的放行指令模板（存 clearance.json，恢复默认 = 清空）。</summary>
    private void EditTemplate()
    {
        bool english = _english;
        var box = new TextBox { Text = CanClearance.PhraseTemplate(english), AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, Height = 70 };
        var dialog = new Window
        {
            Title = english ? "放行指令模板（English）" : "放行指令模板（中文）",
            Width = 560, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var save = Button("保存", () => { CanClearance.SetPhraseTemplate(english, box.Text ?? ""); dialog.Close(); UpdatePhrase(); });
        save.Classes.Add("primary");
        var reset = Button("恢复默认", () => box.Text = CanClearance.DefaultPhrase(english));
        var cancel = Button("取消", () => dialog.Close());
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(12), Spacing = 8,
            Children =
            {
                box,
                new TextBlock { Text = CanClearance.PhraseHelp, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { reset, cancel, save } },
            }
        };
        dialog.ShowDialog(this);
    }

    private static Button Button(string text, Action click)
    {
        var b = new Button { Content = text };
        b.Classes.Add("wbutton");
        b.Click += (_, _) => click();
        return b;
    }

    private static Button Button(string text, Func<Task> click)
    {
        var b = new Button { Content = text };
        b.Classes.Add("wbutton");
        b.Click += async (_, _) => await click();
        return b;
    }
}
