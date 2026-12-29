using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using ToggleButton = Avalonia.Controls.Primitives.ToggleButton;
using Track = vatsys.Track;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadarClient.Views.Windows;
using vatsys;
using PlacementMode = Avalonia.Controls.PlacementMode;
using Spot = vatsys.MMI.ClickspotTypes;

namespace RadarClient.Views;

/// <summary>
/// 标牌和进程单的点击操作，照 vatSys：呼号 → AircraftContextMenu（移交 / 接受…），
/// CFL → CFLMenu，PRL → LevelMenu，绕飞 → DiversionMenu，SAR → TimeMenu，跑道 → 跑道菜单，操作信息 → 就地输入框。
/// 接管和移交的状态转换仍走 Traffic（EuroScope 的阶段）。
/// 所有修改都要 fdr.HavePermission（本席跟踪或无人跟踪）；CFL、操作信息、跑道经 FDP2 同步到 FSD（见 vatSys LabelSharing.cs）。
/// </summary>
internal static class TagMenus
{
    /// <summary>执行一个点击区域动作（vatSys ASD_MouseDown / StripPanelDX 的对应分支）。返回是否处理。</summary>
    public static bool Run(Control anchor, PixelPoint at, Track t, Spot spot, bool ground, Rect? field = null, bool fromAsd = true)
    {
        var fdr = t.GetFDR(ground);
        switch (spot)
        {
            case Spot.Label_ACID_Menu: OpenAircraftMenu(anchor, t, ground); return true;
            case Spot.Label_CFL_Popup: OpenCFL(anchor, at, t, fromAsd); return true;
            case Spot.Label_PRL_Popup: OpenPRL(anchor, at, fdr); return true;
            case Spot.Label_WX_L_Popup: OpenOTD(anchor, at, fdr, left: true); return true;
            case Spot.Label_WX_R_Popup: OpenOTD(anchor, at, fdr, left: false); return true;
            case Spot.Label_SAR_Popup: OpenSAR(anchor, at, fdr); return true;
            case Spot.Label_Runway: OpenRunways(anchor, t, fdr); return true;
            case Spot.Label_OpData_Popup: if (field is { } r) EditOpData(anchor, r, fdr); return true;
            // vatSys StripPanelDX：全局操作信息（发 GD）、本地操作信息（只在本席）就地输入，最多 15 字；指配编码 → 自动分配菜单。
            case Spot.Strip_GlobalOps:
                if (field is { } g && fdr is { HavePermission: true })
                    EditText(anchor, g, fdr.GlobalOpData, 15, text => FDP2.SetGlobalOps(fdr, text));
                return true;
            case Spot.Strip_LocalOps:
                if (field is { } l && fdr != null) EditText(anchor, l, fdr.LocalOpData, 15, text => FDP2.SetLocalOps(fdr, text));
                return true;
            case Spot.Strip_ASSR: OpenAssignCode(anchor, fdr); return true;
            case Spot.Strip_SIDSTAR: OpenSIDSTAR(anchor, fdr); return true;
            case Spot.Label_Field18_Popup when !fromAsd: if (fdr != null) Host(anchor)?.OpenFlightPlan(fdr); return true;
            default: return false;
        }
    }

    internal static MainWindow? Host(Control anchor)
    {
        for (var w = TopLevel.GetTopLevel(anchor) as Window; w != null; w = w.Owner as Window)
            if (w is MainWindow host) return host;
        return null;
    }

    // ---------------------------------------------------------------- AircraftContextMenu

    /// <summary>vatSys AircraftContextMenu.Configure：按航迹状态显示可用项。</summary>
    public static void OpenAircraftMenu(Control anchor, Track t, bool ground)
    {
        var fdr = t.GetFDR(ground);
        if (fdr == null) { OpenQuickTagMenu(anchor, t, ground); return; }
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        menu.Items.Add(new MenuItem { Header = fdr.Callsign.Replace("_", "__"), IsEnabled = false });
        void Add(string title, Action action)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var state = t.State;
        Add("飞行计划", () => Host(anchor)?.OpenFlightPlan(fdr));
        if (t.GetRadarTrack() is not { OnGround: false } && CanClearance.InControlArea(fdr.DepAirport)) Add("放行…", () => Host(anchor)?.OpenClearance(fdr));
        {
            // 标牌自由文本（操作信息）：菜单关闭后在原位置打开输入框，否则焦点还给雷达时输入框会被关掉
            var at = new Rect(anchor.PointToClient(PointerScreen(anchor)), new Size(100, 16));
            Add("自由文本…", () => Dispatcher.UIThread.Post(() => EditOpData(anchor, at, fdr)));
        }
        bool active = state is MMI.HMIStates.Announced or MMI.HMIStates.GhostJurisdiction or MMI.HMIStates.Jurisdiction;
        if (active && !ground)
        {
            Add("SELCAL", () => { if (Host(anchor)?.OpenNamed("SELCALWindow") is SELCALWindow selcal) selcal.SetFlight(fdr); });
        }
        if (!ground)
        {
            // vatSys Route（键盘默认小键盘 -）：在雷达上画出剩余航路
            Add(t.GraphicRTE ? "隐藏航路" : "显示航路", () =>
            {
                if (anchor is AsdView asd) asd.ToggleRoute(t);
                else { t.GraphicRTE = !t.GraphicRTE; t.GraphicRTELabelsVisible = t.GraphicRTE; MMI.RequestRedraw(); }
            });
            if (active && fdr.HavePermission) AddDirect(menu, t, fdr);
            if (active && fdr.HavePermission && anchor is AsdView view && t.GetRadarTrack() is { OnGround: false }) Add("在雷达上改航", () => view.BeginReroute(t));
            AddProbe(menu, t);
            bool handoff = state == MMI.HMIStates.Jurisdiction ||
                (state is MMI.HMIStates.Announced or MMI.HMIStates.GhostJurisdiction && fdr.IsTrackedByMe);
            if (handoff && Traffic.CanCoordinate(t, CanTrackAction.Offer))
                Add("移交", () => OpenHandoff(anchor, t));
            if (state != MMI.HMIStates.Jurisdiction && CanAccept(t))
                Add("接受", () => MMI.AcceptJurisdiction(t));
        }
        if (Network.ValidATC && !Network.IsObserver) Add("请机组联系我", () => SendContactMe(t));
        if (Network.IsSupervisor) Add("踢出…", () => { if (Host(anchor)?.OpenNamed("KillWindow") is KillWindow kill) kill.SetCallsign(fdr.Callsign); });
        menu.Open(anchor);
    }

    /// <summary>没有飞行计划的雷达航迹：只有快速标记（vatSys QuickTag）。</summary>
    private static void OpenQuickTagMenu(Control anchor, Track t, bool ground)
    {
        if (ground || t.GetRadarTrack() == null) return;
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        void Add(string title, Action action)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("快速标记…", () => { if (Host(anchor)?.OpenNamed("QuickTagWindow") is QuickTagWindow tag) tag.SetTrack(t); });
        if (t.GetQuickTag() is { } existing) Add("去掉快速标记", () => { RDP.RemoveQuickTag(existing); MMI.RequestRedraw(); });
        menu.Open(anchor);
    }

    /// <summary>这一架的短期航路探测：跟随全局、关闭，或单独的时间 / 距离。</summary>
    private static void AddProbe(ContextMenu menu, Track t)
    {
        var root = new MenuItem { Header = "航路探测" };
        void Add(string title, MMI.SRPTypes type, int value, MMI.SRPVisibilities visible)
        {
            var item = new MenuItem { Header = title, ToggleType = MenuItemToggleType.Radio, GroupName = "srp", IsChecked = (t.SRPType, t.SRPVisible) == (type, visible) && (type == MMI.SRPTypes.Global || t.SRPValue == value) };
            item.Click += (_, _) => { (t.SRPType, t.SRPValue, t.SRPVisible) = (type, value, visible); MMI.RequestRedraw(); };
            root.Items.Add(item);
        }
        Add("跟随全局", MMI.SRPTypes.Global, 0, MMI.SRPVisibilities.Global);
        Add("关", MMI.SRPTypes.Global, 0, MMI.SRPVisibilities.Off);
        Add("开", MMI.SRPTypes.Global, 0, MMI.SRPVisibilities.On);
        foreach (int minutes in MainWindow.ProbeMinutes) Add($"{minutes} 分钟", MMI.SRPTypes.Time, minutes, MMI.SRPVisibilities.On);
        foreach (int nm in MainWindow.ProbeMiles) Add($"{nm} 海里", MMI.SRPTypes.Distance, nm, MMI.SRPVisibilities.On);
        menu.Items.Add(root);
    }

    /// <summary>ContactMe 键 / 呼号菜单：私聊请机组联系本席主频率。</summary>
    public static async void SendContactMe(Track t)
    {
        try { await Network.SendContactMeAsync(t.Callsign); }
        catch (Exception ex) { Errors.Add(new Exception("“联系我”没有发出：" + ex.Message), t.Callsign); }
    }

    /// <summary>
    /// vatSys OpenDirectToMenu：前方航路点列表，选中后改航（当前位置 DCT 该点），同步 FSD，并画出航路。
    /// 位置在点击时重新取：菜单可能开着一会儿。
    /// </summary>
    private static void AddDirect(ContextMenu menu, Track t, FDP2.FDR fdr)
    {
        static List<(string Name, string Route)> Options(Track t, FDP2.FDR fdr) =>
            t.GetRadarTrack() is { OnGround: false, LatLong: { } here } radar ? RouteParser.DirectOptions(fdr, here, radar.Heading) : [];
        var points = Options(t, fdr);
        if (points.Count == 0) return;
        var direct = new MenuItem { Header = "直飞" };
        foreach (var (name, _) in points)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) =>
            {
                if (Options(t, fdr).FirstOrDefault(p => p.Name == name).Route is not { } route)
                {
                    Errors.Add(new Exception($"已飞过 {name}，不能直飞。"), fdr.Callsign);
                    return;
                }
                FDP2.ModifyRoute(fdr, route);
                t.GraphicRTE = t.GraphicRTELabelsVisible = true;
                MMI.RequestRedraw();
            };
            direct.Items.Add(item);
        }
        menu.Items.Add(direct);
    }

    private static bool CanAccept(Track t) => Traffic.CanCoordinate(t, t.State switch
    {
        MMI.HMIStates.HandoverIn => CanTrackAction.Accept,
        MMI.HMIStates.HandoverOut => CanTrackAction.Cancel,
        _ => CanTrackAction.Assume
    });

    /// <summary>vatSys MMI.OpenHandoffMenu：在鼠标处打开移交窗口。</summary>
    public static void OpenHandoff(Control anchor, Track t)
    {
        if (t.GetFDR() == null || TopLevel.GetTopLevel(anchor) is not Window owner) return;
        var window = new HandoffWindow(t);
        ShowAt(window, owner, PointerScreen(anchor));
    }

    private static PixelPoint PointerScreen(Control anchor) =>
        anchor is AsdView asd ? asd.PointerScreenPosition : anchor is StripCard strip ? strip.PointerScreenPosition : anchor.PointToScreen(new Point(anchor.Bounds.Width / 2, anchor.Bounds.Height / 2));

    // ---------------------------------------------------------------- 弹出窗口公共部分（vatSys BaseForm 菜单）

    /// <summary>在屏幕位置打开模态小窗口；限制在屏幕工作区内（MMI.EnsureWindowVisible）；中键关闭（MiddleClickClose）。</summary>
    internal static void ShowAt(Window window, Window owner, PixelPoint at)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = at;
        window.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(window).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed)
            { window.Close(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) { window.Close(); e.Handled = true; } };
        window.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (window.Screens.ScreenFromPoint(at) is not { } screen) return;
            var area = screen.WorkingArea;
            var size = PixelSize.FromSize(window.Bounds.Size, window.RenderScaling);
            int x = Math.Clamp(at.X, area.X, Math.Max(area.X, area.Right - size.Width));
            int y = Math.Clamp(at.Y, area.Y, Math.Max(area.Y, area.Bottom - size.Height));
            if (x != at.X || y != at.Y) window.Position = new PixelPoint(x, y);
        });
        _ = window.ShowDialog(owner);
    }

    private static Window MenuWindow(string title, Control body)
    {
        var bar = new TitleBar { Title = title };
        DockPanel.SetDock(bar, Dock.Top);
        var window = new Window { Title = title, Content = new DockPanel { Children = { bar, body } } };
        window.Classes.Add("vatsys");
        return window;
    }

    private const int ItemHeight = 25;

    /// <summary>vatSys NoBarListBox + ScrollBar：每项 25 像素、居中、等宽粗体，约显示 9 项。</summary>
    private static ListBox LevelList(IEnumerable<string> items)
    {
        var list = new ListBox { Width = 80, Height = 239, Margin = new Thickness(1) };
        list.Classes.Add("wlist");
        foreach (var text in items)
            list.Items.Add(new ListBoxItem
            {
                Content = text, Height = ItemHeight, MinHeight = 0, Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                FontFamily = MonoFont, FontWeight = FontWeight.Bold, FontSize = 15
            });
        return list;
    }

    internal static FontFamily MonoFont => Application.Current?.TryFindResource("Font.Mono", out var f) == true && f is FontFamily mono
        ? mono : FontFamily.Default;

    private static int IndexOf(ListBox list, string text)
    {
        for (int i = 0; i < list.Items.Count; i++)
            if (list.Items[i] is ListBoxItem { Content: string s } && s.StartsWith(text, StringComparison.Ordinal)) return i;
        return -1;
    }

    private static string Text(object? item) => item is ListBoxItem { Content: string s } ? s : "";

    /// <summary>窗口显示后把第 top 项滚到最上面（ListBox.TopIndex）。</summary>
    private static void ScrollTo(Window window, ListBox list, int top) => window.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
    {
        if (list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } viewer)
            viewer.Offset = new Vector(0, Math.Max(0, top) * ItemHeight);
    }, DispatcherPriority.Loaded);

    private static Button MenuButton(string text) => new() { Content = text, Width = 100, Height = 28, Classes = { "wbutton" } };
    private static ToggleButton MenuToggle(string text) => new() { Content = text, Width = 100, Height = 28, Classes = { "wbutton" } };

    /// <summary>vatSys 高度列表：590–410 每 20，410–180 每 10，180–000 每 5。</summary>
    private static List<int> Levels()
    {
        var list = new List<int>();
        for (int l = 590; l > 410; l -= 20) list.Add(l);
        for (int l = 410; l > 180; l -= 10) list.Add(l);
        for (int l = 180; l >= 0; l -= 5) list.Add(l);
        return list;
    }

    private static int ParseLevel(string text) => text switch
    {
        "VSA" => 2, "000" => 1, "NONE" => -1, _ => int.Parse(text, CultureInfo.InvariantCulture) * 100
    };

    private static string LevelText(int feet) => feet switch { 2 => "VSA", 1 => "000", _ => (feet / 100).ToString("D3", CultureInfo.InvariantCulture) };

    // ---------------------------------------------------------------- CFLMenu

    /// <summary>vatSys CFLMenu：单击即设 CFL；BLK 选两项设高度块；VISUAL 目视；快速高度按钮。</summary>
    public static void OpenCFL(Control anchor, PixelPoint at, Track t, bool markNew)
    {
        var fdr = t.GetFDR();
        if (fdr == null || !fdr.HavePermission || TopLevel.GetTopLevel(anchor) is not Window owner) return;
        var levels = Levels();
        var prime = MMI.PrimePosition;
        if (prime != null)
        {
            levels.AddRange(prime.CFLOptions.Select(o => o / 100));
            levels = levels.Distinct().OrderDescending().ToList();
        }
        var list = LevelList(levels.Select(l => l.ToString("D3", CultureInfo.InvariantCulture)).Append("VSA").Append("NONE"));
        var quick = MenuButton(prime is { CFLQuickLevel: not -1 } ? (prime.CFLQuickLevel / 100).ToString("D3") : "");
        quick.IsVisible = prime is { CFLQuickLevel: not -1 };
        var visual = MenuToggle("VISUAL") ;
        var block = MenuToggle("BLK");
        var body = new StackPanel { Children = { list, quick, visual, block } };
        var window = MenuWindow(fdr.Callsign.ToUpperInvariant(), body);
        bool configured = false;

        void Done(int lower, int upper)
        {
            FDP2.SetCFL(fdr, lower, upper, visual.IsChecked == true);
            if (markNew) t.NewCFL = true;
            MMI.RequestRedraw();
            window.Close();
        }
        quick.Click += (_, _) => Done(-1, prime!.CFLQuickLevel);
        block.IsCheckedChanged += (_, _) =>
        {
            configured = false;
            list.SelectedItems?.Clear();
            list.SelectionMode = block.IsChecked == true ? SelectionMode.Multiple | SelectionMode.Toggle : SelectionMode.Single;
            configured = true;
        };
        list.SelectionChanged += (_, _) =>
        {
            if (!configured || list.SelectedIndex == -1) return;
            if (block.IsChecked == true)
            {
                var selection = list.SelectedItems!;
                var chosen = selection.Cast<object>().Select(Text).ToList();
                if (chosen.Count == 2) Done(ParseLevel(chosen[0]), ParseLevel(chosen[1]));
                else if (chosen.Count > 2)
                {
                    // vatSys：选了第三项时只保留最后选的那一项。
                    configured = false;
                    var latest = list.Items[IndexOf(list, chosen[^1])];
                    selection.Clear();
                    selection.Add(latest);
                    configured = true;
                }
                return;
            }
            Done(-1, ParseLevel(Text(list.SelectedItem)));
        };

        // CFLMenu.ConfigureCFLMenu
        visual.IsChecked = fdr.CFLVisual;
        int top;
        if (fdr.CFLLower != -1)
        {
            block.IsChecked = true;
            list.SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
            foreach (var level in new[] { fdr.CFLLower, fdr.CFLUpper })
                if (level != -1 && IndexOf(list, LevelText(level)) is var i and >= 0) list.SelectedItems!.Add(list.Items[i]);
            top = IndexOf(list, LevelText(Math.Max(fdr.CFLLower, fdr.CFLUpper))) - 3;
        }
        else if (fdr.CFLUpper != -1 && IndexOf(list, LevelText(fdr.CFLUpper)) is var index and >= 0)
        {
            list.SelectedIndex = index;
            top = index - 3;
        }
        else top = IndexOf(list, "180") - 3;
        ScrollTo(window, list, top);
        configured = true;
        ShowAt(window, owner, at);
    }

    // ---------------------------------------------------------------- LevelMenu（PRL）

    /// <summary>vatSys OpenPRLMenu：只对没有关联雷达航迹的计划可用。</summary>
    public static void OpenPRL(Control anchor, PixelPoint at, FDP2.FDR? fdr)
    {
        if (fdr == null || fdr.CoupledTrack != null || !fdr.HavePermission || TopLevel.GetTopLevel(anchor) is not Window owner) return;
        var list = LevelList(Levels().Select(l => l.ToString("D3", CultureInfo.InvariantCulture)).Append("NONE"));
        var window = MenuWindow(fdr.Callsign, list);
        int top = IndexOf(list, "180") - 3;
        if (fdr.PRL != -1 && IndexOf(list, (fdr.PRL / 100).ToString("D3")) is var i and >= 0) { list.SelectedIndex = i; top = i - 3; }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex == -1) return;
            var text = Text(list.SelectedItem);
            fdr.PRL = text == "NONE" ? -1 : int.Parse(text, CultureInfo.InvariantCulture) * 100;
            FDP2.LabelDataChanged(fdr);
            window.Close();
        };
        ScrollTo(window, list, top);
        ShowAt(window, owner, at);
    }

    // ---------------------------------------------------------------- DiversionMenu（绕飞）

    public static void OpenOTD(Control anchor, PixelPoint at, FDP2.FDR? fdr, bool left)
    {
        if (fdr == null || !fdr.HavePermission || TopLevel.GetTopLevel(anchor) is not Window owner) return;
        var values = new List<string>();
        for (int n = 500; n > 200; n -= 50) values.Add(n.ToString(CultureInfo.InvariantCulture));
        for (int n = 200; n > 60; n -= 20) values.Add(n.ToString(CultureInfo.InvariantCulture));
        for (int n = 60; n > 10; n -= 5) values.Add(n.ToString(CultureInfo.InvariantCulture));
        for (int n = 10; n >= 0; n--) values.Add(n.ToString(CultureInfo.InvariantCulture));
        values.Add("NONE");
        var list = LevelList(values);
        var both = MenuToggle("L/R");
        var window = MenuWindow(fdr.Callsign, new StackPanel { Children = { list, both } });
        bool bothSelected = fdr.OTDLeft != 0 && fdr.OTDLeft == fdr.OTDRight;
        both.IsChecked = bothSelected;
        int current = bothSelected ? Math.Max(fdr.OTDLeft, fdr.OTDRight) : left ? fdr.OTDLeft : fdr.OTDRight;
        int top = list.Items.Count - 1;
        if (current != 0 && values.IndexOf(current.ToString(CultureInfo.InvariantCulture)) is var i and >= 0) { list.SelectedIndex = i; top = i - 3; }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex == -1) return;
            var text = Text(list.SelectedItem);
            int miles = text == "NONE" ? 0 : int.Parse(text, CultureInfo.InvariantCulture);
            if (both.IsChecked == true || left) fdr.OTDLeft = miles;
            if (both.IsChecked == true || !left) fdr.OTDRight = miles;
            FDP2.LabelDataChanged(fdr);
            window.Close();
        };
        ScrollTo(window, list, top);
        ShowAt(window, owner, at);
    }

    // ---------------------------------------------------------------- TimeMenu（SAR）

    /// <summary>vatSys OpenSARTimer + TimeMenu：输入 HHmm 或从 ±90 分钟列表选择；取消按钮清除。</summary>
    public static void OpenSAR(Control anchor, PixelPoint at, FDP2.FDR? fdr)
    {
        if (fdr == null || !fdr.HavePermission || TopLevel.GetTopLevel(anchor) is not Window owner) return;
        bool selected = fdr.SarTime != DateTime.MaxValue;
        var seed = selected ? fdr.SarTime : DateTime.UtcNow;
        seed = seed.AddSeconds(-seed.Second).AddTicks(-(seed.Ticks % TimeSpan.TicksPerSecond));
        var times = Enumerable.Range(-90, 181).Select(i => seed.AddMinutes(-i)).ToList();
        var list = LevelList(times.Select(t => t.ToString("HHmm", CultureInfo.InvariantCulture)));
        var entry = new TextBox { Width = 80, Margin = new Thickness(1), MaxLength = 4, Classes = { "wfield" }, FontFamily = MonoFont };
        var cancel = MenuButton("取消");
        var window = MenuWindow("TIME", new StackPanel { Children = { entry, list, cancel } });
        int seedIndex = 90;
        if (selected) list.SelectedIndex = seedIndex;
        void Set(DateTime value)
        {
            fdr.SarTime = value;
            FDP2.LabelDataChanged(fdr);
            window.Close();
        }
        bool configured = true;
        list.SelectionChanged += (_, _) => { if (configured && list.SelectedIndex >= 0) Set(times[list.SelectedIndex]); };
        entry.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            var text = entry.Text ?? "";
            if (text.Length < 4 || !int.TryParse(text[..2], out var hh) || !int.TryParse(text[2..], out var mm))
            {
                Errors.Add(new Exception("时间无效，请输入四位 HHmm。"), "SAR");
                return;
            }
            Set(seed.AddMinutes((hh - seed.Hour) * 60 + mm - seed.Minute));
        };
        cancel.Click += (_, _) => Set(DateTime.MaxValue);
        ScrollTo(window, list, seedIndex - 3);
        window.Opened += (_, _) => entry.Focus();
        ShowAt(window, owner, at);
    }

    // ---------------------------------------------------------------- 跑道菜单

    /// <summary>vatSys OpenRWYMenu：起飞前设离场跑道，起飞后设进场跑道；最后一项“None”清除。</summary>
    public static void OpenRunways(Control anchor, Track t, FDP2.FDR? fdr)
    {
        if (fdr == null || !fdr.HavePermission) return;
        bool departed = FDP2.IsDeparted(fdr);
        var airport = Airspace2.GetAirport(departed ? fdr.DesAirport : fdr.DepAirport);
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        menu.Items.Add(new MenuItem { Header = fdr.Callsign.Replace("_", "__"), IsEnabled = false });
        void Add(string name, Airspace2.SystemRunway? runway)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => { if (departed) FDP2.SetArrivalRunway(fdr, runway); else FDP2.SetDepartureRunway(fdr, runway); };
            menu.Items.Add(item);
        }
        if (airport != null)
            foreach (var r in airport.Runways)
                Add(r.Name, new Airspace2.SystemRunway { Airport = airport, Name = r.Name, Runway = r });
        Add("None", null);
        menu.Open(anchor);
    }

    /// <summary>
    /// vatSys MMI.OpenSIDSTARMenu：起飞前列出离场跑道可用的 SID，起飞后列出进场跑道可用的 STAR，末项 None；
    /// 须先有跑道。选中后航路首 / 尾写成 “程序/跑道” 并同步 FSD。
    /// </summary>
    public static void OpenSIDSTAR(Control anchor, FDP2.FDR? fdr)
    {
        if (fdr == null || !fdr.HavePermission) return;
        bool arrival = FDP2.IsDeparted(fdr);
        var runway = arrival ? fdr.ArrivalRunway : fdr.DepartureRunway;
        if (runway == null) return;
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        menu.Items.Add(new MenuItem { Header = fdr.Callsign.Replace("_", "__"), IsEnabled = false });
        string current = fdr.SIDSTARString;
        void Add(string title, string? name)
        {
            var item = new MenuItem { Header = title, ToggleType = MenuItemToggleType.CheckBox, IsChecked = name != null && name == current };
            var proc = name == null ? null : new Airspace2.SIDSTAR { Name = name };
            item.Click += (_, _) => { if (arrival) FDP2.SetSTAR(fdr, proc); else FDP2.SetSID(fdr, proc); };
            menu.Items.Add(item);
        }
        foreach (var name in FDP2.ProceduresFor(fdr, arrival, runway.Name)) Add(name, name);
        Add("None", null);
        menu.Open(anchor);
    }

    /// <summary>vatSys GenericContextMenu 只读提示（Expand 类点击区域）：标题 + 一行不可点的内容。</summary>
    public static void ShowInfo(Control anchor, string? title, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        if (!string.IsNullOrEmpty(title)) menu.Items.Add(new MenuItem { Header = title.Replace("_", "__"), IsEnabled = false });
        menu.Items.Add(new MenuItem { Header = text.Replace("_", "__"), IsEnabled = false });
        menu.Open(anchor);
    }

    // ---------------------------------------------------------------- 操作信息（就地输入框）

    /// <summary>vatSys Label_OpData_Popup：在字段位置放一个输入框，最多 11 个字符、大写；回车确认，Esc / 中键 / 失焦取消。</summary>
    public static void EditOpData(Control anchor, Rect field, FDP2.FDR? fdr)
    {
        if (fdr == null) return;
        if (!fdr.HavePermission)
        {
            // 不能改时说明原因，不要点了没反应
            var owner = MMI.FindTrack(fdr)?.TrackingController ?? "";
            ShowInfo(anchor, "自由文本", Network.IsObserver ? Network.ObserverMessage : owner != "" ? $"由 {owner} 跟踪，不能修改" : "当前不能修改标牌");
            return;
        }
        EditText(anchor, field, fdr.LabelOpData, 11, text => FDP2.SetLabelData(fdr, text));
    }

    /// <summary>vatSys MMI.OpenAssignCodeMenu：标题为当前编码，唯一一项“自动分配”。</summary>
    public static void OpenAssignCode(Control anchor, FDP2.FDR? fdr)
    {
        if (fdr == null || !fdr.HavePermission) return;
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        menu.Items.Add(new MenuItem { Header = fdr.AssignedSSRCode <= 0 ? "SSR 编码" : "编码 " + Convert.ToString(fdr.AssignedSSRCode, 8).PadLeft(4, '0'), IsEnabled = false });
        var auto = new MenuItem { Header = "自动分配" };
        auto.Click += (_, _) => FDP2.SetASSR(fdr);
        menu.Items.Add(auto);
        menu.Open(anchor);
    }

    /// <summary>就地输入框（标牌操作信息、进程单全局 / 本地操作信息）：大写，回车提交，ESC / 中键 / 失焦取消。</summary>
    internal static void EditText(Control anchor, Rect field, string initial, int maxLength, Action<string> apply)
    {
        if (TopLevel.GetTopLevel(anchor) is not Window owner) return;
        var box = new TextBox
        {
            Text = initial, MaxLength = maxLength, MinWidth = Math.Max(60, field.Width), MinHeight = 0, Height = Math.Max(20, field.Height + 6),
            Padding = new Thickness(2, 0), FontFamily = MonoFont, VerticalContentAlignment = VerticalAlignment.Center
        };
        var window = new Window
        {
            Content = box, WindowDecorations = WindowDecorations.None, SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Position = anchor.PointToScreen(field.TopLeft)
        };
        box.TextChanged += (_, _) =>
        {
            var upper = box.Text?.ToUpperInvariant();
            if (upper != box.Text) { int caret = box.CaretIndex; box.Text = upper; box.CaretIndex = caret; }
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { apply((box.Text ?? "").Trim().ToUpperInvariant()); window.Close(); e.Handled = true; }
            else if (e.Key == Key.Escape) { window.Close(); e.Handled = true; }
        };
        window.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(window).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed) window.Close();
        }, RoutingStrategies.Tunnel);
        window.Deactivated += (_, _) => window.Close();
        window.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        window.Show(owner);
    }
}
