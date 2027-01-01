using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RadarClient;
using RadarClient.ViewModels;
using RadarClient.Views;
using RadarClient.Views.Windows;
using vatsys;

/// <summary>
/// 雷达显示工具和辅助窗口。<see cref="Run"/> 不需要配置包，每次都跑；<see cref="RunWithProfile"/> 用真实配置包离屏画出来，
/// 模拟按键和鼠标操作并截图：CAN_SHOT_PROFILE=配置包目录（复制后使用，不改原来的）、CAN_SHOT_DIR=截图目录。
/// </summary>
internal static class DisplayToolScenarios
{
    public static void Run(MainWindow main)
    {
        // 侧风：跑道 36，风 270/20 → 左侧来风 20，无顶风
        var wind = Open<CrosswindCalculatorWindow>(main);
        void Wind(string runway, string direction, string speed, string cross, string along)
        {
            Box(wind, "rwyField").Text = runway;
            Box(wind, "wndDirField").Text = direction;
            Box(wind, "windSpdField").Text = speed;
            Dispatcher.UIThread.RunJobs(); // TextChanged 是投递执行的
            Assert(Box(wind, "crossField").Text == cross && Box(wind, "alongField").Text == along, $"侧风 {runway} {direction}/{speed}：{Box(wind, "crossField").Text} {Box(wind, "alongField").Text}");
        }
        Wind("36", "270", "20", "L20", "0");
        Wind("36", "090", "20", "R20", "0");
        Wind("360", "180", "15", "0", "T15");
        Wind("18", "210", "20", "R10", "H17");
        Wind("18", "", "20", "", "");
        wind.Close();

        // 标牌过滤
        var filter = Open<FilterWindow>(main);
        var boxes = Descendants<TextBox>(filter).ToList();
        (boxes[0].Text, boxes[1].Text, boxes[2].Text) = ("100", "300", "21");
        Click(filter, "应用");
        Assert(MMI.LowerLevelFilter == 10000 && MMI.UpperLevelFilter == 30000 && MMI.SSRCodeFilter1 is { } codes && codes.EndCode == Convert.ToInt32("2177", 8), "过滤生效");
        boxes[0].Text = "400";
        Click(filter, "应用");
        Assert(MMI.LowerLevelFilter == 10000, "下限高于上限时不改");
        Click(filter, "全部清除");
        Assert(!MMI.FiltersActive, "清除过滤");
        filter.Close();

        // 显示设置：立即生效，关闭后保存，重新读取后一致
        var display = Open<DisplaySettingsWindow>(main);
        display.FindControl<Slider>("mapSlider")!.Value = 3;
        display.FindControl<CheckBox>("compassRoseButton")!.IsChecked = true;
        display.FindControl<CheckBox>("scaleMarkerButton")!.IsChecked = false;
        Assert(Math.Abs(Colours.GetBrightness(Colours.BrightnessCategory.PrimaryMap) - 0.6) < 0.01 && MMI.CompassRose, "显示设置立即生效");
        Assert(main.FindControl<MenuItem>("ScaleMenu")!.IsChecked == false, "比例尺菜单同步");
        display.FindControl<CheckBox>("scaleMarkerButton")!.IsChecked = true;
        display.FindControl<ComboBox>("labelSizeDropDown")!.SelectedIndex = 2;
        display.Close();
        var saved = System.Text.Json.JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(Path.Combine(Helpers.GetClientDataFolder(), "client-settings.json")))!.Display;
        Assert(saved.CompassRose && saved.LabelFontSize == 24 && Math.Abs(saved.Brightness[Colours.BrightnessCategory.PrimaryMap] - 0.6) < 0.01, "显示设置保存");
        Assert(saved.Windows.ContainsKey("DisplaySettingsWindow"), "窗口位置保存");
        MMI.CompassRose = false;
        saved.Apply();
        Assert(MMI.CompassRose, "启动时套用");
        display = Open<DisplaySettingsWindow>(main);
        Assert(display.FindControl<Slider>("mapSlider")!.Value == 3, "重新打开显示当前亮度");
        display.FindControl<Button>("resetButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        display.FindControl<ComboBox>("labelSizeDropDown")!.SelectedIndex = 1;
        display.FindControl<CheckBox>("compassRoseButton")!.IsChecked = false;
        display.Close();
        Assert(Colours.GetBrightness(Colours.BrightnessCategory.PrimaryMap) == 1, "重置亮度");

        // 限制区窗口
        RestrictedAreas.Instance.Areas = [new("R1", RestrictedAreas.AreaTypes.Restricted, 0, 20000) { Area = { List = { new(30, 110), new(31, 110), new(31, 111) } } }];
        var areas = Open<RestrictedAreaWindow>(main);
        areas.FindControl<ListBox>("areaBox")!.SelectedIndex = 0;
        Box(areas, "startField").Text = "H24";
        Box(areas, "hiField").Text = "15000";
        areas.FindControl<Button>("saveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(RestrictedAreas.Instance.Areas[0] is { AltitudeCeiling: 15000 } r1 && r1.IsActive() && DisplayMaps.DynamicRestrictedAreas.Lines.Count == 1, "限制区修改生效");
        Box(areas, "startField").Text = "2500";
        Box(areas, "endField").Text = "0100";
        areas.FindControl<Button>("saveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(RestrictedAreas.Instance.Areas[0].IsActive(), "无效时段不改");
        areas.Close();
        RestrictedAreas.Instance.Areas = [];
        DisplayMaps.UpdateDynamicRMaps();

        // 未连线时不能发送
        var selcal = Open<SELCALWindow>(main);
        (Box(selcal, "textField1").Text, Box(selcal, "textField2").Text) = ("ab", "cd");
        Dispatcher.UIThread.RunJobs();
        Assert(Box(selcal, "textField1").Text == "AB" && !selcal.FindControl<Button>("sendButton")!.IsEnabled, "SELCAL 未连线不能发送");
        selcal.Close();
        var kill = Open<KillWindow>(main);
        kill.SetCallsign("TEST1");
        Box(kill, "reasonField").Text = "原因";
        Dispatcher.UIThread.RunJobs();
        Assert(!kill.FindControl<Button>("killButton")!.IsEnabled, "不是监督员不能踢出");
        kill.Close();
        Open<METWindow>(main).Close();
        Open<QuickTagWindow>(main).Close();
        Console.WriteLine("显示设置、标牌过滤、限制区、侧风、SELCAL、踢出窗口验证通过。");
    }

    public static void RunWithProfile(string output)
    {
        Directory.CreateDirectory(output);
        ClientSettings.Current.Display.AtcListX = 900;
        var main = new MainWindow { DataContext = new MainWindowViewModel(), Width = 1400, Height = 900 };
        main.Show();
        Until(() => ((MainWindowViewModel)main.DataContext!).ProfileLoaded, 60);
        foreach (var child in main.OwnedWindows.ToList()) child.Close();
        var asd = main.FindControl<AsdView>("Asd")!;
        void Shot(string name)
        {
            for (int i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); asd.InvalidateVisual(); }
#pragma warning disable CS0618
            main.CaptureRenderedFrame()?.Save(Path.Combine(output, name + ".png"));
#pragma warning restore CS0618
        }
        Point At(Coordinate c) => asd.TranslatePoint(asd.ProjectLocation(c), main)!.Value;
        void Press(Point p, MouseButton button)
        {
            main.MouseMove(p, RawInputModifiers.None);
            main.MouseDown(p, button, RawInputModifiers.None);
            main.MouseUp(p, button, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
        void Command(string name)
        {
            var key = KeyCommands.Get(name);
            asd.HandleKeyCommand(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key.Key, KeyModifiers = key.Modifiers });
            Dispatcher.UIThread.RunJobs();
        }

        Traffic.SetOnline(false);
        foreach (var t in Traffic.Tracks.ToList()) t.IQL = false;
        var a0 = new Coordinate(31, 118.5);
        var b0 = new Coordinate(30, 119.5);
        void Fly()
        {
            Traffic.UpdatePilot("CES100", a0, 30100, 450, 90, Convert.ToInt32("2101", 8));
            Traffic.UpdatePilot("CSN200", b0, 29100, 450, 0, Convert.ToInt32("2102", 8));
            Traffic.UpdatePilot("BLIP3", new Coordinate(31.6, 119), 12000, 250, 180, Convert.ToInt32("1200", 8));
        }
        Traffic.UpdatePlan("CES100", "A320", "ZHHH", "ZSPD", "3100N11800E 3100N11930E 3100N12030E", 30100);
        Traffic.UpdatePlan("CSN200", "B738", "ZSFZ", "ZBAA", "2930N11930E 3100N11930E 3200N11930E", 29100);
        Fly();
        Track T(string callsign) => Traffic.Tracks.Single(t => t.Callsign == callsign);
        asd.SetDisplayCenter(new Coordinate(31, 119.5));
        asd.SetZoom(250, setExact: true);
        Shot("1-base");

        MMI.CompassRose = true;
        main.FindControl<MenuItem>("TerrainMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Until(() => Terrain.HasData || Errors.Current.Any(x => x.Source == "DEM"), 30, soft: true);
        Shot("2-compass-terrain");
        Console.WriteLine("地形数据：" + (Terrain.HasData ? "已载入，31N119E = " + Terrain.GetHeight(new Coordinate(30.1, 118.2)) + " 英尺" : "没有"));
        MMI.TerrainHeights = false;

        Press(At(a0), MouseButton.Left);
        Assert(MMI.SelectedTrack == T("CES100"), "点选航迹");
        Command("SRP");
        Assert(T("CES100").ShowsSRP, "SRP 键");
        MMI.SetGlobalShortRouteProbe(MMI.SRPTypes.Time, 15, true);
        Command("TOP");
        Press(At(b0), MouseButton.Left);
        Assert(MMI.SelectedTrack == T("CES100"), "选第二架时不改变选中");
        Shot("3-probe-top");
        asd.BeginPair(AsdView.PairTools.ConflictArea, 15);
        Press(At(b0), MouseButton.Left);
        Shot("4-conflict");
        asd.ClearPairs();
        MMI.SRPDefaultOn = false;
        T("CES100").ToggleSRP();

        asd.AddLatLongPoint(atCentre: true);
        main.MouseMove(At(new Coordinate(30.4, 118.6)), RawInputModifiers.None);
        Command("AddLatLong");
        Assert(asd.Find("ZSPD") && !asd.Find("不存在"), "查找机场");
        Shot("5-find");
        asd.SetDisplayCenter(new Coordinate(31, 119.5));

        // 改航：飞机 → 空地一点 → 航路末段的点
        Command("Reroute");
        Press(At(a0), MouseButton.Left);
        Press(At(new Coordinate(31.5, 119.5)), MouseButton.Left);
        main.MouseMove(At(new Coordinate(31.2, 120.2)), RawInputModifiers.None);
        Shot("6-reroute");
        var before = T("CES100").GetFDR().Route;
        Press(At(new Coordinate(31, 120.5)), MouseButton.Left);
        Console.WriteLine($"改航：{before} → {T("CES100").GetFDR().Route}");
        Assert(T("CES100").GetFDR().Route.EndsWith("DCT 3100N12030E") && T("CES100").GetFDR().Route != before, "改航写入航路");
        asd.HideAllRoutes();
        asd.ClearLatLongPoints();

        RDP.AddQuickTag(T("BLIP3"), "TAGGED");
        RestrictedAreas.Instance.Areas = [new("R1", RestrictedAreas.AreaTypes.Restricted, 0, 20000)
        {
            LinePattern = DisplayMaps.Map.Patterns.Solid, InfillType = DisplayMaps.Map.InfillTypes.Normal, Activations = { new() { H24 = true } },
            Area = { List = { new(31.8, 120.2), new(32, 120.8), new(31.5, 121) } }
        }];
        DisplayMaps.UpdateDynamicRMaps();
        ClientSettings.Current.Display.LabelFontSize = 24;
        Colours.SetBrightness(Colours.BrightnessCategory.PrimaryMap, 0.4f);
        Shot("7-tag-area-font-dim");
        MMI.LowerLevelFilter = 20000;
        T("BLIP3").IQL = false;
        Shot("8-filter");
        MMI.LowerLevelFilter = 0;
        foreach (var name in new[] { "DisplaySettingsWindow", "FilterWindow", "RestrictedAreaWindow", "METWindow", "KillWindow", "QuickTagWindow", "SELCALWindow", "CrosswindCalculatorWindow" })
        {
            main.OpenWindowByName(name);
            Dispatcher.UIThread.RunJobs();
            var window = main.ChildWindows.Single(w => main.ChildWindowName(w) == name);
            if (window is KillWindow k) k.SetCallsign("CES100");
            if (window is RestrictedAreaWindow r) r.FindControl<ListBox>("areaBox")!.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
#pragma warning disable CS0618
            window.CaptureRenderedFrame()?.Save(Path.Combine(output, "w-" + name + ".png"));
#pragma warning restore CS0618
            window.Close();
        }
        foreach (var x in Errors.Current) Console.WriteLine($"错误列表：[{x.Source}] {x.Message}");
        main.Close();
        Console.WriteLine("截图在 " + output);
    }

    private static T Open<T>(MainWindow owner) where T : Window
    {
        owner.OpenWindowByName(typeof(T).Name);
        Dispatcher.UIThread.RunJobs();
        return owner.ChildWindows.OfType<T>().Single();
    }

    private static TextBox Box(Window window, string name) => window.FindControl<TextBox>(name)!;

    private static IEnumerable<T> Descendants<T>(Visual root) where T : Visual =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>();

    private static void Click(Window window, string content) =>
        Descendants<Button>(window).Single(b => Equals(b.Content, content)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Until(Func<bool> done, int seconds, bool soft = false)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); !done(); Thread.Sleep(20))
        {
            Dispatcher.UIThread.RunJobs();
            if (DateTime.UtcNow <= end) continue;
            if (soft) return;
            throw new TimeoutException();
        }
    }

    private static void Assert(bool ok, string name) { if (!ok) throw new Exception("失败：" + name); }
}
