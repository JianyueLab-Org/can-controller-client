using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RadarClient.Extensions;
using RadarClient.ViewModels;
using vatsys;
using VPosition = vatsys.LogicalPositions.Position;

namespace RadarClient.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel Vm => (MainWindowViewModel)DataContext!;
    private readonly DispatcherTimer _trafficTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly NativeCanPlugins _nativeCan = new();
    private CanPluginHost? _pythonCan;
    private CanPluginApi? _pluginApi;
    private bool _shuttingDown, _shutdownComplete, _closeConfirmed;
    internal IEnumerable<string> NativePluginIds => _nativeCan.Ids;
    internal IEnumerable<string> PythonPluginIds => _pythonCan?.RunningIds ?? [];

    public MainWindow()
    {
        InitializeComponent();
        AsdView.AttachWindowKeys(this, Asd);
        NiriFloating.Apply(this);

        InitializeTools();
        DisplayState.TrackPlacement(this, "MainWindow");
        if (ClientSettings.Current.Display.MainMaximized) WindowState = WindowState.Maximized;

        Asd.RangeChanged += (_, _) => Vm.RangeText = Asd.RangeText;
        Asd.StatusChanged += (_, s) => Vm.StatusText = s;

        // 错误同时写入日志文件（每次启动重写），便于排查配置包与插件问题
        Directory.CreateDirectory(Helpers.GetClientDataFolder());
        // 写入前经 Privacy 脱敏（CID、密码、姓名、呼号、用户目录、IP），文件只给当前用户读写（同 can-pilot）
        var log = Account.PrivateFiles.OpenLog(Helpers.GetClientDataFolder(), "error_log");
        Errors.ErrorsChanged += (_, e) =>
        {
            if (e.Removed) return;
            lock (log) log.Write(Account.Privacy.Sanitize(
                $"{DateTime.UtcNow:HH:mm:ss} [{e.Exception.Source}] {e.Exception.Message}{Environment.NewLine}"
                + (e.Exception.InnerException is { } inner ? $"    {inner}{Environment.NewLine}" : "")));
        };

        // 插件等代码在界面线程上抛出的未处理异常：记入错误列表，不让整个程序退出（vatSys 也是这样对待插件异常）
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Errors.Add(new Exception("未处理的异常：" + e.Exception.Message, e.Exception), "程序");
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            lock (log) log.Write(Account.Privacy.Sanitize($"{DateTime.UtcNow:HH:mm:ss} [崩溃] {e.ExceptionObject}{Environment.NewLine}"));
        };

        // vatSys 兼容层的宿主接口：GUI 线程调用、重绘请求
        MMI.HostInvoke = action => Dispatcher.UIThread.Post(action);
        MMI.HostRedrawRequested += (_, _) => Dispatcher.UIThread.Post(RedrawAsd);
        Network.InitializeFsd();
        CanFsd.EnableLocalSharing(); // 多开：几个进程共用一条 FSD 连接
        InitializeMessages();
        CanFsd.StateChanged += OnConnectionChanged;
        _trafficTimer.Tick += (_, _) => UpdateTraffic();
        Windows.StripBoard.SettingsChanged += BuildStripMenu;
        BuildStripMenu();
        AddTrackOptions(HistoryMenu, 9, MMI.HistoryDots, "点", n => { MMI.HistoryDots = n; DisplayState.Remember(); });
        AddTrackOptions(VectorMenu, 15, MMI.VelocityVectors, "分钟", n => { MMI.VelocityVectors = n; DisplayState.Remember(); });
        (ExtendedMenu.IsChecked, SharedMenu.IsChecked) = (MMI.ExtendedLabels, MMI.SharedLabels);
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Vm.PropertyChanged += OnVmPropertyChanged;
        _pluginApi = new CanPluginApi(this);
        _pythonCan = new CanPluginHost(_pluginApi.InvokeAsync, (id, message) =>
            Errors.Add(new Exception($"{id}：{message}"), "CAN 插件"));
        _pluginApi.Publish = _pythonCan.Publish;
        _pluginApi.PublishTo = _pythonCan.PublishTo;
        _pythonCan.PluginStopped += _pluginApi.Release;
        _nativeCan.Load(this, Path.Combine(AppContext.BaseDirectory, "CanPlugins"));
        await _pythonCan.StartAsync();
        if (_shuttingDown) return;
        _ = CheckUpdateQuietlyAsync();
        // 语音（地空 + 内话）：FSD 上线后自动连接，PTT 用全局按键
        Voice.VoiceEngine.Instance.Initialize();
        Voice.PttInput.Start();
        Voice.PttInput.AttachWindow(this);
        await Vm.LoadInitialProfileAsync();
    }

    // ---------- Navigraph（vatSys MainForm 的 NavigraphOIDC 部分） ----------

    private Windows.NavigraphWindow? OpenNavigraph()
    {
        OpenWindow("NavigraphWindow");
        if (!_openWindows.TryGetValue("NavigraphWindow", out var w) || w is not Windows.NavigraphWindow window) return null;
        window.RestartRequested = RestartForNavData;
        return window;
    }

    /// <summary>设置 → Navigraph…：关联 / 取消关联和检查更新都在窗口里。</summary>
    private void OnNavigraph(object? sender, RoutedEventArgs e) => OpenNavigraph();

    /// <summary>
    /// vatSys TryNavigraphSignIn：启动时用保存的令牌静默登录并检查；有新数据时问“下载并重启？”。
    /// 没有关联、离线、出错都不打扰用户（错误窗口里也不记网络错误）。
    /// </summary>
    private async Task NavigraphStartupAsync()
    {
        try
        {
            if (!await Account.Navigraph.SignInSilentlyAsync() || _shuttingDown) return;
            if (await Account.Navigraph.CheckAsync() is not { UpdateAvailable: true } check || _shuttingDown) return;
            var message = $"当前周期 {(vatsys.Airspace2.Cycle.Length > 0 ? vatsys.Airspace2.Description : "无")}\n新周期 {check.Latest.Name}\n\n下载并重启？";
            if (!await Windows.GenericConfirmationWindow.Show(this, "Navigraph 数据有更新", message)) return;
            if (OpenNavigraph() is not { } window) return;
            window.ShowCheck(check);
            await window.InstallAsync();
        }
        catch (Exception ex) when (Account.Navigraph.IsNetworkError(ex)) { }
    }

    /// <summary>新的导航数据装好后重启（vatSys UpdateRestartRequested）。在线时先确认、断开。</summary>
    private async Task<bool> RestartForNavData()
    {
        if (!await ConfirmLeaveOnline("Navigraph", "导航数据已更新，重启后生效。当前仍在线，现在重启会断开连接。确定吗？")) return false;
        _closeConfirmed = true;
        if (CanFsd.State != CanFsdState.Disconnected) await CanFsd.DisconnectAsync();
        MainWindowViewModel.Restart();
        return true;
    }

    /// <summary>启动时后台查一次更新，有新版才弹窗；查不到（离线、服务器没有登记）什么都不显示。</summary>
    private async Task CheckUpdateQuietlyAsync()
    {
        if (await Extensions.UpdateChecker.CheckAsync() is not { } info || _shuttingDown) return;
        var window = new Windows.UpdateWindow();
        window.ShowUpdate(info);
        window.Show(this);
    }

    private async void OnCheckUpdate(object? sender, RoutedEventArgs e)
    {
        var window = new Windows.UpdateWindow();
        window.Show(this);
        await window.CheckAsync();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_shuttingDown || e.PropertyName != nameof(MainWindowViewModel.ProfileLoaded) || !Vm.ProfileLoaded) return;

        Asd.OnProfileLoaded();
        BuildPositionsMenu();
        BuildMapsMenu();
        // 同 vatSys，载入上次的席位；换了配置包或没有这个席位时取第一个 ASD 席位
        var positions = LogicalPositions.Positions.Where(p => p.Type == LogicalPositions.PositionTypes.ASD).OrderBy(p => p.Name).ToList();
        LoadPosition(positions.Find(p => p.Name == ClientSettings.Current.Display.Position) ?? positions.FirstOrDefault());
        OnToolsProfileLoaded();
        LoadPlugins();
        foreach (var t in Traffic.Tracks)
        {
            if (t.GetFDR() is { } fdr) vatsys.Plugin.Plugins.OnUpdateFDR(fdr);
            if (t.GetRadarTrack() is { } rt) vatsys.Plugin.Plugins.OnRadarTrackUpdate(rt);
        }
        _trafficTimer.Start();
        // 启动后默认打开消息、管制员列表、语音面板（同 CRC 默认布局）和全部进程单（用户要求）
        foreach (var name in new[] { "MessagesWindow", "ControllerListWindow", VoicePanelName, "StripWindow" })
            if (!_openWindows.ContainsKey(name)) OpenWindow(name);
        // 与 vatSys 一样，加载过程中有错误就打开错误窗口
        if (Errors.Current.Count > 0) OpenWindow("ErrorWindow");
        // vatSys 在主窗口构造时静默登录 Navigraph；这里等配置包（NavData）载入后再比较周期
        _ = NavigraphStartupAsync();
    }

    /// <summary>加载 vatSys 插件（Windows 版本）。在 GUI 线程进行：插件构造函数里常会建 WinForms 控件。</summary>
    private void LoadPlugins()
    {
#if WINDOWS
        // 插件的 WinForms 窗口里抛出的异常同样记入错误列表
        System.Windows.Forms.Application.SetUnhandledExceptionMode(System.Windows.Forms.UnhandledExceptionMode.CatchException);
        System.Windows.Forms.Application.ThreadException += (_, e) =>
            Errors.Add(new Exception("插件窗口异常：" + e.Exception.Message, e.Exception), "Plugins");
        PluginMenus.AttachMain(this);
        vatsys.Plugin.Plugins.Load();
#endif
        // 配置包自带的 CAN 插件（<配置包>\CanPlugins\<插件>\plugin.json），随扇区发布
        _nativeCan.Load(this, Path.Combine(vatsys.Profile.DatasetPath, "CanPlugins"));
    }

    /// <summary>vatSys MainForm.SetPosition：未连线时以席位的扇区为管辖扇区（重建动态填充），并按席位设置动态填充开关。</summary>
    private void LoadPosition(VPosition? position)
    {
        if (position is not null)
        {
            MMI.SetPrimePosition(position);
            MMI.DynamicInfill = position.DynamicInfill;
            DynamicInfillMenu.IsChecked = position.DynamicInfill;
        }
        Asd.LoadPosition(position);
        MMI.MainASDCentre = Asd.DisplayCentre;
        Traffic.SetPosition(position);
        Vm.PositionName = PositionText();
        Vm.RangeText = Asd.RangeText;
    }

    /// <summary>地图 → 可见范围圈：在雷达上画中心和可见范围圈（勾选保持显示）。</summary>
    private void OnVisShow(object? sender, RoutedEventArgs e)
    {
        MMI.VisCenters = VisShowMenu.IsChecked;
        Asd.InvalidateVisual();
    }

    /// <summary>点顶部席位 / 呼号：打开席位菜单。</summary>
    private void OnPositionTapped(object? sender, TappedEventArgs e)
    {
        e.Handled = true;
        MainMenu.Open();
        PositionsMenu.Open();
    }

    /// <summary>席位菜单打开时勾选当前席位。</summary>
    private void OnPositionsOpened(object? sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, PositionsMenu)) return;
        foreach (var item in AllItems(PositionsMenu))
            if (item.Tag is VPosition p) item.IsChecked = p == Asd.DisplayPosition;
    }

    private void OnVoiceOpened(object? sender, RoutedEventArgs e)
    {
        // 快捷键标在选中的那个面板上
        var advanced = ClientSettings.Current.AdvancedVoicePanel;
        LandlineMenu.IsChecked = advanced;
        VoiceSwitchMenu.IsChecked = !advanced;
        LandlineMenu.InputGesture = advanced ? VoiceGesture : null;
        VoiceSwitchMenu.InputGesture = advanced ? null : VoiceGesture;
    }

    private static readonly KeyGesture VoiceGesture = new(Key.I, KeyModifiers.Control);

    /// <summary>工具 → 拉线（vatSys brlToolStripMenuItem，方位距离线）。</summary>
    private void OnBrl(object? sender, RoutedEventArgs e) => Asd.BeginBrlFromMenu();

    private void OnClearBrls(object? sender, RoutedEventArgs e) => Asd.ClearBrls();

    private void UpdateTraffic()
    {
        Traffic.Tick(DateTime.UtcNow);
        MMI.MainASDCentre = Asd.DisplayCentre;
        // 可见中心：自动模式固定在席位默认中心（不随平移跑，用户要求），手动模式用可见中心窗口里设的；主中心随 % 发出，其余作为次要中心
        // 经本机主进程联机时可见中心由主进程决定，这里只照着显示；没连线时看看本机有没有主进程可以加入
        bool linked = CanFsd.IsLinked;
        if (CanFsd.State == CanFsdState.Disconnected) _ = CanFsd.JoinLocalAsync();
        VisibilityCenters.UpdateAuto(linked && CanFsd.Current is { } shared ? new Coordinate(shared.Latitude, shared.Longitude)
            : Asd.DisplayPosition?.DefaultCenter ?? Asd.DisplayCentre);
        var centres = VisibilityCenters.Current;
        var centre = centres.Count > 0 ? centres[0] : Asd.DisplayCentre;
        if (!linked && CanFsd.State == CanFsdState.Connected && CanFsd.Current is { } session)
        {
            var frequency = Network.PrimaryMHz;
            if (centre.Latitude != session.Latitude || centre.Longitude != session.Longitude || frequency != session.Frequency)
                CanFsd.UpdatePosition(session.Range, centre.Latitude, centre.Longitude, frequency);
            CanFsd.UpdateSecondaryCenters(centres.Skip(1).Select(c => (c.Latitude, c.Longitude)).ToList());
        }
        Asd.ShowWeather = ClientSettings.Current.ShowRangeWeather;
        if (RestrictedAreas.Tick(DateTime.UtcNow)) RedrawAsd();
        Asd.UpdateWeather();
        Vm.Frequency = FrequencyText();
        if (Telephony.Refresh()) Windows.StripBoard.Notify(); // 呼号表改过：进程单重画
        CheckEmergencies();
    }

    /// <summary>左上角始终显示本席主频率（用户要求），不随语音面板的发射选择变化；观察员、没有频率的席位显示 199.998。</summary>
    private string FrequencyText()
    {
        var mhz = Network.StationFrequency(Asd.DisplayPosition);
        return (mhz > 0 ? mhz : 199.998m).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>左上角：连线后显示登录呼号（用户要求），未连线时显示席位名（vatSys positionToolStripDisplay）。</summary>
    private string PositionText() =>
        CanFsd.State == CanFsdState.Connected && CanFsd.Current is { Callsign.Length: > 0 } login ? login.Callsign
            : Asd.DisplayPosition?.Name ?? "Position";

    private void OnConnectionChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (CanFsd.Current is { } current) Account.Privacy.Protect(current.RealName, current.Callsign, current.Cid);
        ConnectionMenu.Header = CanFsd.State switch
        {
            CanFsdState.Connected => "连接设置 / 断开…",
            CanFsdState.Connecting => "正在连接…",
            _ => "连接…"
        };
        ConnectionMenu.SetValue(ToolTip.TipProperty, CanFsd.Status);
        Vm.PositionName = PositionText();
        Vm.Online = CanFsd.State == CanFsdState.Connected; // vatSys SetPositionNetworkCheck
        Vm.Frequency = FrequencyText();
    });

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _shutdownComplete) return;
        e.Cancel = true;
        if (_shuttingDown) return;
        // 关闭前确认（在线时默认要确认，用户要求；两项都能在 设置 → 常规 里改）
        if (!_closeConfirmed)
        {
            bool online = CanFsd.State != CanFsdState.Disconnected && !CanFsd.IsLinked; // 子进程退出不影响连线
            if ((online ? ClientSettings.Current.ConfirmExitWhileConnected : ClientSettings.Current.ConfirmExit)
                && !await Windows.GenericConfirmationWindow.Show(this, "退出",
                    online ? "当前仍在线，关闭程序会断开连接。确定吗？" : "确定要退出 CAN 雷达管制客户端吗？")) return;
            _closeConfirmed = true;
        }
        _shuttingDown = true;
        ClientSettings.Current.Display.MainMaximized = WindowState == WindowState.Maximized;
        ClientSettings.Current.Save();
        try
        {
            _trafficTimer.Stop();
            await CanFsd.DisconnectAsync();
            await Voice.VoiceEngine.Instance.ShutdownAsync();
            if (_pythonCan != null) await _pythonCan.DisposeAsync();
        }
        finally
        {
            _pluginApi?.Dispose();
            _nativeCan.Dispose();
            _shutdownComplete = true;
            Dispatcher.UIThread.Post(Close);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _trafficTimer.Stop();
        CanFsd.StateChanged -= OnConnectionChanged;
        Windows.StripBoard.SettingsChanged -= BuildStripMenu;
        Vm.PropertyChanged -= OnVmPropertyChanged;
        base.OnClosed(e);
    }

    private void BuildStripMenu()
    {
        StripWindowsMenu.Items.Clear();
        foreach (var (key, title) in Windows.StripBoard.Windows())
        {
            var item = new MenuItem { Header = MenuText(title) };
            item.Click += (_, _) => OpenWindow(key);
            StripWindowsMenu.Items.Add(item);
        }
        var restore = new MenuItem { Header = "恢复隐藏的进程单" };
        restore.Click += (_, _) => Windows.StripBoard.RestoreHidden();
        StripWindowsMenu.Items.Add(new Separator());
        StripWindowsMenu.Items.Add(restore);
    }

    private void OnLabelOption(object? sender, RoutedEventArgs e)
    {
        if (sender == ExtendedMenu) ExtendedMenu.IsChecked = MMI.ExtendedLabels = !MMI.ExtendedLabels;
        if (sender == SharedMenu) SharedMenu.IsChecked = MMI.SharedLabels = !MMI.SharedLabels;
        if (sender == SsrMenu) SsrMenu.IsChecked = MMI.SSRAll = !MMI.SSRAll;
        if (sender == QuicklookAllMenu) QuicklookAllMenu.IsChecked = MMI.QuicklookAll = !MMI.QuicklookAll;
        DisplayState.Remember();
        RedrawAsd();
    }

    /// <summary>工具菜单打开时同步按键改过的开关（快速查看）、当前的按键和抑制列表。</summary>
    private void OnToolsOpened(object? sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, ToolsMenu)) return;
        QuicklookAllMenu.IsChecked = MMI.QuicklookAll;
        QuicklookAllMenu.InputGesture = Gesture("QuickLook");
        BrlMenu.InputGesture = Gesture("BRL");
        FillInhibitedMenu();
        SyncToolChecks();
    }

    /// <summary>按键设置里该命令当前的按键，没有设置或设成鼠标键时不显示。</summary>
    private static KeyGesture? Gesture(string command) =>
        KeyCommands.Get(command) is { Key: not Key.None } k ? new KeyGesture(k.Key, k.Modifiers) : null;

    /// <summary>vatSys UpdateInhibitList：列出被抑制的航班，点击解除抑制。</summary>
    private void FillInhibitedMenu()
    {
        InhibitedMenu.Items.Clear();
        foreach (var fdr in MMI.InhibitedFlights)
        {
            var item = new MenuItem { Header = MenuText(fdr.Callsign) };
            item.Click += (_, _) => { MMI.UnInhibit(fdr); RedrawAsd(); };
            InhibitedMenu.Items.Add(item);
        }
        InhibitedMenu.IsEnabled = InhibitedMenu.Items.Count > 0;
    }

    private void AddTrackOptions(MenuItem menu, int max, int current, string unit, Action<int> select)
    {
        foreach (int value in Enumerable.Range(0, max + 1))
        {
            var item = new MenuItem { Header = value == 0 ? "关" : $"{value} {unit}", ToggleType = MenuItemToggleType.Radio,
                GroupName = menu.Name, IsChecked = value == current };
            item.Click += (_, _) => { select(value); RedrawAsd(); };
            menu.Items.Add(item);
        }
    }

    // ---------- 菜单（与 vatSys MainForm 构建方式一致） ----------

    /// <summary>
    /// 设置 → 切换配置…：重启回到配置包选择页（登录保留）。还在线时先确认，确认后断开再重启。
    /// </summary>
    private async void OnChangeProfile(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmLeaveOnline("切换配置", "当前仍在线，切换配置会断开连接。确定吗？")) return;
        _closeConfirmed = true;
        if (CanFsd.State != CanFsdState.Disconnected) await CanFsd.DisconnectAsync();
        MainWindowViewModel.Restart();
    }

    /// <summary>在线（或正在连接）时弹确认框；未连线直接通过。</summary>
    private async Task<bool> ConfirmLeaveOnline(string title, string message) =>
        CanFsd.State == CanFsdState.Disconnected || CanFsd.IsLinked || await Windows.GenericConfirmationWindow.Show(this, title, message);

    /// <summary>席位菜单：固定项之后，有分组的 ASD 席位放进分组子菜单（按组名排序），无分组的直接列出。</summary>
    private void BuildPositionsMenu()
    {
        int first = PositionsMenu.Items.IndexOf(PositionsSeparator) + 1;
        while (PositionsMenu.Items.Count > first) PositionsMenu.Items.RemoveAt(first);
        foreach (var (group, positions) in PositionGroups.All())
        {
            var target = PositionsMenu.Items;
            if (group.Length > 0)
            {
                var groupItem = new MenuItem { Header = MenuText(group) };
                PositionsMenu.Items.Add(groupItem);
                target = groupItem.Items;
            }
            foreach (var p in positions) target.Add(PositionItem(p));
        }
    }

    private MenuItem PositionItem(VPosition p)
    {
        var item = new MenuItem { Header = MenuText(p.Name), Tag = p, ToggleType = MenuItemToggleType.Radio };
        item.Click += (_, _) =>
        {
            LoadPosition(p);
            ClientSettings.Current.Display.Position = p.Name;
            ClientSettings.Current.Save();
        };
        return item;
    }

    /// <summary>地图：按文件夹分组（无文件夹的直接列出），文件夹和地图各自按名称排序，只列 ASD 类地图。</summary>
    private void BuildMapsMenu()
    {
        // 保留前三个固定项（动态填充、可见范围圈、分隔线）；SectorTheme 插件也按三项算
        while (MapsMenu.Items.Count > 3) MapsMenu.Items.RemoveAt(3);

        var maps = DisplayMaps.Maps.Where(m => m.Category == DisplayMaps.MapCategories.ASD).ToList();
        foreach (var folder in maps.Select(m => m.Folder).Distinct().Order(StringComparer.Ordinal))
        {
            var target = MapsMenu.Items;
            if (!string.IsNullOrEmpty(folder))
            {
                var folderItem = new MenuItem { Header = MenuText(folder) };
                MapsMenu.Items.Add(folderItem);
                target = folderItem.Items;
            }
            foreach (var map in maps.Where(m => m.Folder == folder).OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                var item = new MenuItem { Header = MenuText(map.Name), ToggleType = MenuItemToggleType.CheckBox, StaysOpenOnClick = true, Tag = map };
                item.Click += (_, _) =>
                {
                    Asd.SetMapVisible(map, !Asd.IsMapVisible(map));
                    item.IsChecked = Asd.IsMapVisible(map);
                };
                target.Add(item);
            }
        }
        // 打开菜单时同步勾选状态（切换席位会改变可见地图，可见中心窗口会打开范围圈）
        MapsMenu.SubmenuOpened -= SyncMapChecks;
        MapsMenu.SubmenuOpened += SyncMapChecks;
    }

    private void SyncMapChecks(object? sender, RoutedEventArgs e)
    {
        VisShowMenu.IsChecked = MMI.VisCenters;
        foreach (var item in AllItems(MapsMenu))
            if (item.Tag is DisplayMaps.Map map)
                item.IsChecked = Asd.IsMapVisible(map);
    }

    /// <summary>菜单下各级的全部菜单项（插件可能把地图菜单分成多级，如 SectorTheme）。</summary>
    private static IEnumerable<MenuItem> AllItems(ItemsControl root) =>
        root.Items.OfType<MenuItem>().SelectMany(i => AllItems(i).Prepend(i));

    /// <summary>管辖扇区等全局显示状态变化后重画所有雷达显示。</summary>
    public void RedrawAsd()
    {
        Asd.InvalidateVisual();
        foreach (var w in _openWindows.Values)
            NameScope.GetNameScope(w)?.Find<AsdView>("Asd")?.InvalidateVisual();
    }

    private void OnDynamicInfillClick(object? sender, RoutedEventArgs e)
    {
        MMI.DynamicInfill = !MMI.DynamicInfill;
        DynamicInfillMenu.IsChecked = MMI.DynamicInfill;
    }

    // ---------- 仿 vatSys 子窗口（Views/Windows），每种只开一个 ----------

    private readonly Dictionary<string, Window> _openWindows = [];
    public IReadOnlyCollection<Window> ChildWindows => _openWindows.Values.ToArray();
    public event Action<Window>? ChildWindowOpened;

    private void OnOpenWindow(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string name }) OpenWindow(name);
    }

    /// <summary>按类名打开仿 vatSys 子窗口（子窗口之间互相打开用，如 VSCS 的“设备”）。</summary>
    public void OpenWindowByName(string name) => OpenWindow(name);

    /// <summary>打开（或激活）窗口并返回它，用来接着填内容。</summary>
    internal Window? OpenNamed(string name)
    {
        OpenWindow(name);
        return _openWindows.GetValueOrDefault(name);
    }

    /// <summary>子窗口的名称（OpenWindowByName 用的名称，如 ASMGCSWindow、StripWindow/…），不是本窗口打开的返回 null。</summary>
    public string? ChildWindowName(Window window) => _openWindows.FirstOrDefault(p => p.Value == window).Key;

    /// <summary>vatSys MMI.OpenFPWindow：打开飞行计划窗口并载入该计划。</summary>
    public void OpenFlightPlan(FDP2.FDR? fdr)
    {
        OpenWindow("FlightPlanWindow");
        if (_openWindows.TryGetValue("FlightPlanWindow", out var w) && w is Windows.FlightPlanWindow fp) fp.LoadFDR(fdr);
    }

    /// <summary>打开放行窗口并选中该航班。</summary>
    public void OpenClearance(FDP2.FDR fdr)
    {
        OpenWindow("ClearanceWindow");
        if (_openWindows.TryGetValue("ClearanceWindow", out var w) && w is Windows.ClearanceWindow c) c.Select(fdr);
    }

    /// <summary>选中的语音面板：语音开关（简易）或 Landline（高级）。</summary>
    internal static string VoicePanelName => ClientSettings.Current.AdvancedVoicePanel ? "LandlineWindow" : "VoiceSwitchWindow";

    private void OpenWindow(string name)
    {
        // 语音开关与 Landline 互相替代：打开一个就关掉另一个，并记住选择
        if (name is "VoiceSwitchWindow" or "LandlineWindow")
        {
            var advanced = name == "LandlineWindow";
            if (ClientSettings.Current.AdvancedVoicePanel != advanced)
            {
                ClientSettings.Current.AdvancedVoicePanel = advanced;
                ClientSettings.Current.Save();
                Voice.VoiceEngine.Instance.OnPanelChanged();
            }
            if (_openWindows.TryGetValue(advanced ? "VoiceSwitchWindow" : "LandlineWindow", out var other)) other.Close();
        }
        if (_openWindows.TryGetValue(name, out var existing))
        {
            existing.Activate();
            return;
        }
        var type = typeof(MainWindow).Assembly.GetType("RadarClient.Views.Windows." +
            (name.StartsWith("StripWindow/", StringComparison.Ordinal) ? "StripWindow" : name));
        if (type is null || Activator.CreateInstance(type) is not Window window) return;
        if (window is Windows.StripWindow strips) strips.Configure(name);
        // 第二 ASD（空中）/ 地面窗口：用当前配置包显示真实地图，窗口自己的席位 / 地图菜单（vatSys ASDWindow / ASMGCSWindow）
        if (NameScope.GetNameScope(window)?.Find<AsdView>("Asd") is { } asd && vatsys.Profile.Loaded)
        {
            var ground = name == "ASMGCSWindow";
            asd.IsGround = ground;
            asd.OnProfileLoaded();
            AsdView.AttachWindowKeys(window, asd);
            Voice.PttInput.AttachWindow(window);
            Windows.RadarWindowMenus.Build(window, asd, ground, ground ? null : Asd.DisplayPosition);
        }
#if WINDOWS
        if (window is Windows.ASDWindow or Windows.ASMGCSWindow) PluginMenus.AttachRadar(window);
#endif
        if (window is Windows.IHostWindow hw && (vatsys.Profile.Loaded || window is Windows.PluginCatalogWindow))
            hw.Load(this);
        // 标为可调大小但没有边缘手柄的窗口（没有系统边框，拖不动）补上手柄
        if (window is { CanResize: true, Content: Control content } && !(content is Panel panel && panel.Children.OfType<ResizeGrips>().Any()))
        {
            window.Content = null;
            window.Content = new Panel { Children = { content, new ResizeGrips() } };
        }
        if (window is not Windows.StripWindow) DisplayState.TrackPlacement(window, name);
        window.Closed += (_, _) => _openWindows.Remove(name);
        _openWindows[name] = window;
        window.Show(this);
        ChildWindowOpened?.Invoke(window);
    }

    /// <summary>菜单标题里的下划线会被当成快捷键前缀，要写成两个。</summary>
    private static string MenuText(string s) => s.Replace("_", "__");

    // ---------- 范围输入框（vatSys rangeTextField） ----------

    private void OnRangeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (double.TryParse(RangeBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var range) && range > 0) Asd.SetZoom(range, setExact: true);
        Vm.RangeText = Asd.RangeText;
        Asd.Focus();
        e.Handled = true;
    }

    private void OnRangeLostFocus(object? sender, RoutedEventArgs e) => Vm.RangeText = Asd.RangeText;

    // ---------- 窗口 ----------

    private void OnDragAreaPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1)
            BeginMoveDrag(e);
    }

    private void OnDragAreaDoubleTapped(object? sender, TappedEventArgs e) => ToggleMaximize();

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
}
