using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadarClient.Views.Windows;
using vatsys;

namespace RadarClient.Views;

/// <summary>
/// 消息菜单与 CRC 样式的工具窗口：消息（<see cref="MessagesWindow"/>，Ctrl+M）、管制员列表（Ctrl+L）、语音开关（Ctrl+I）。
/// 消息数据在 <see cref="MessageCenter"/>：“主”页收频率文字、管制员频道和系统消息，每个私聊一页。
/// 未读：只有对应的菜单项和标签页亮；“消息”菜单本身在有未读时只把自己的标题变色，不影响子项。
/// 私聊对象列在分隔线后，左键打开该页，中键关闭；“发送”子菜单为呼号输入和在线管制员列表。
/// 声音：移交、紧急应答机（CRC 的 HandoffRequest / HandoffAccepted / SpecialCode）。
/// </summary>
public partial class MainWindow
{
    private readonly TextBlock _messagesHeader = new() { Text = "消息" };
    private readonly HashSet<string> _emergencies = new(StringComparer.OrdinalIgnoreCase);
    // 应答机编码按八进制存（Convert.ToInt32(code, 8)）
    private static readonly int[] EmergencyCodes = [Convert.ToInt32("7500", 8), Convert.ToInt32("7600", 8), Convert.ToInt32("7700", 8)];

    private void InitializeMessages()
    {
        MessageCenter.Initialize();
        Aliases.Load();
        MessagesMenu.Header = _messagesHeader;
        MMI.HostOpenPMWindow = callsign => MessageCenter.OpenChat(callsign);
        AsdView.QuickTextRequested = () => ShowMessages(null);
        MessageCenter.ShowRequested += () => OpenWindow("MessagesWindow");
        MessageCenter.TabsChanged += SyncPartners;
        SendMenu.SubmenuOpened += (_, _) => FillSendMenu();
        MessagesMenu.SubmenuOpened += (_, _) => MessagesAreaMenu.IsChecked = _openWindows.ContainsKey("MessagesWindow");

        Traffic.HandoffRequested += _ => Sounds.Play(ClientSound.HandoffRequest);
        Traffic.HandoffAccepted += _ => Sounds.Play(ClientSound.HandoffAccepted);

        // CRC 快捷键（Ctrl+M / Ctrl+L / Ctrl+I）。在隧道阶段处理，输入框里也有效。
        AddHandler(KeyDownEvent, (_, e) => HandleCrcShortcut(e), RoutingStrategies.Tunnel);

        SyncClientSettings();
        ClientSettings.Applied += SyncClientSettings;
        Closed += (_, _) => ClientSettings.Applied -= SyncClientSettings;
        SyncPartners();
    }

    /// <summary>菜单勾选与 client-settings.json 一致（启动时、常规设置保存后）。</summary>
    private void SyncClientSettings()
    {
        var s = ClientSettings.Current;
        MMI.FlashPostJurisdiction = PostFlashMenu.IsChecked = s.FlashPostJurisdiction;
        WeatherMenu.IsChecked = s.ShowRangeWeather;
        SoundsMenu.IsChecked = s.SoundsEnabled;
        HandoffSoundsMenu.IsChecked = s.HandoffSounds;
        AtcChatSoundMenu.IsChecked = s.AtcChatSound;
    }

    /// <summary>CRC 工具窗口快捷键：Ctrl+M 消息（再按关闭）、Ctrl+L 管制员、Ctrl+I 语音开关。子窗口里按也有效。</summary>
    public void HandleCrcShortcut(KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.Control) return;
        string? name = e.Key switch { Key.M => "MessagesWindow", Key.L => "ControllerListWindow", Key.I => VoicePanelName, _ => null };
        if (name == null) return;
        e.Handled = true;
        ToggleWindow(name);
    }

    private void ToggleWindow(string name)
    {
        if (_openWindows.TryGetValue(name, out var w)) { w.Close(); Asd.Focus(); }
        else OpenWindow(name);
    }

    /// <summary>打开消息窗口并切到某页（null = 主），焦点到命令行（Quicktext 键、请求监督员）。</summary>
    public void ShowMessages(string? tab)
    {
        if (tab == null) MessageCenter.ShowMain();
        else MessageCenter.OpenChat(tab);
        if (_openWindows.TryGetValue("MessagesWindow", out var w) && w is MessagesWindow m) { m.Activate(); m.FocusCommandLine(); }
    }

    private void OnMessagesAreaClick(object? sender, RoutedEventArgs e) => ToggleWindow("MessagesWindow");

    private void OnMainMessagesClick(object? sender, RoutedEventArgs e) => ShowMessages(null);

    // ---------- 菜单未读显示 ----------

    private static IBrush? Brush(string key) =>
        Application.Current?.TryFindResource(key, out var v) == true ? v as IBrush : null;

    private void SetItem(MenuItem item, string title, bool waiting)
    {
        item.Header = MenuText(title);
        // 只给这一项着色：前景色会被子菜单继承，所以不能设在父菜单上
        if (waiting && Brush("Brush.Warning") is { } b) item.Foreground = b;
        else item.ClearValue(ForegroundProperty);
    }

    private void UpdateMessageHeaders()
    {
        SetItem(MainMessagesMenu, "主（频率 / 管制员 / 系统）", MessageCenter.Main.Waiting);
        foreach (var item in MessagesMenu.Items.OfType<MenuItem>())
            if (item.Tag is string callsign) SetItem(item, callsign, MessageCenter.Find(callsign)?.Waiting == true);
        if (MessageCenter.AnyWaiting && Brush("Brush.Warning") is { } w) _messagesHeader.Foreground = w;
        else _messagesHeader.ClearValue(TextBlock.ForegroundProperty);
    }

    // ---------- 私聊对象（菜单项与消息窗口的标签页一一对应） ----------

    private MenuItem? PartnerItem(string callsign) => MessagesMenu.Items.OfType<MenuItem>()
        .FirstOrDefault(i => i.Tag is string t && string.Equals(t, callsign, StringComparison.OrdinalIgnoreCase));

    /// <summary>标签页变化（新建 / 关闭 / 未读）时同步菜单里的私聊项。</summary>
    private void SyncPartners()
    {
        var chats = MessageCenter.Tabs.Where(t => !t.IsMain).Select(t => t.Key).ToList();
        foreach (var item in MessagesMenu.Items.OfType<MenuItem>().Where(i => i.Tag is string t && !chats.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList())
            MessagesMenu.Items.Remove(item);
        foreach (var callsign in chats)
        {
            if (PartnerItem(callsign) != null) continue;
            var item = new MenuItem { Header = MenuText(callsign), Tag = callsign };
            item.Click += (_, _) => { ShowMessages(callsign); MessagesMenu.Close(); };
            // vatSys pm_MouseUp：中键删除这个私聊（同时关闭消息窗口里的标签页）。
            item.AddHandler(PointerReleasedEvent, (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Middle) return;
                e.Handled = true;
                if (MessageCenter.Find(callsign) is { } tab) MessageCenter.Close(tab);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            MessagesMenu.Items.Insert(MessagesMenu.Items.IndexOf(PrivateMessagesSeparator) + 1, item);
        }
        UpdateMessageHeaders();
    }

    /// <summary>vatSys sendToolStripMenuItem：呼号输入 + 在线管制员（ATIS 除外）。</summary>
    private void FillSendMenu()
    {
        while (SendMenu.Items.Count > 1) SendMenu.Items.RemoveAt(1);
        var atcs = Network.GetOnlineATCs.Where(a => !a.Callsign.EndsWith("_ATIS", StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Callsign).OrderBy(c => c, StringComparer.Ordinal).ToList();
        if (atcs.Count > 0) SendMenu.Items.Add(new Separator());
        foreach (var callsign in atcs)
        {
            var item = new MenuItem { Header = MenuText(callsign) };
            item.Click += (_, _) => OpenPrivateChat(callsign);
            SendMenu.Items.Add(item);
        }
    }

    private void OpenPrivateChat(string callsign) => ShowMessages(callsign.Trim().ToUpperInvariant() is { Length: > 0 } c ? c : null);

    /// <summary>vatSys pmCallsignTextField：输入呼号回车打开私聊（消息区里也可以用 .chat 呼号）。</summary>
    private void OnNewPrivateMessage(object? sender, RoutedEventArgs e)
    {
        var box = new TextBox { Width = 140, MaxLength = 10, PlaceholderText = "呼号" };
        var dialog = new Window
        {
            Title = "私聊", Classes = { "vatsys" }, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel
            {
                Children = { new TitleBar { Title = "私聊", [DockPanel.DockProperty] = Dock.Top }, new Border { Padding = new(6), Child = box } }
            }
        };
        box.KeyDown += (_, k) =>
        {
            if (k.Key == Key.Enter) { k.Handled = true; var text = box.Text ?? ""; dialog.Close(); OpenPrivateChat(text); }
            else if (k.Key == Key.Escape) { k.Handled = true; dialog.Close(); }
        };
        dialog.Opened += (_, _) => box.Focus();
        dialog.Show(this);
    }

    // ---------- 设置：声音、移交后闪烁 ----------

    private void OnSoundOption(object? sender, RoutedEventArgs e)
    {
        var s = ClientSettings.Current;
        if (sender == SoundsMenu) SoundsMenu.IsChecked = s.SoundsEnabled = !s.SoundsEnabled;
        if (sender == HandoffSoundsMenu) HandoffSoundsMenu.IsChecked = s.HandoffSounds = !s.HandoffSounds;
        if (sender == AtcChatSoundMenu) AtcChatSoundMenu.IsChecked = s.AtcChatSound = !s.AtcChatSound;
        s.Save();
    }

    private void OnWeatherClick(object? sender, RoutedEventArgs e)
    {
        var s = ClientSettings.Current;
        WeatherMenu.IsChecked = s.ShowRangeWeather = !s.ShowRangeWeather;
        s.Save();
        UpdateTraffic();
    }

    private void OnPostFlashClick(object? sender, RoutedEventArgs e)
    {
        var s = ClientSettings.Current;
        PostFlashMenu.IsChecked = MMI.FlashPostJurisdiction = s.FlashPostJurisdiction = !s.FlashPostJurisdiction;
        s.Save();
        RedrawAsd();
    }

    /// <summary>点顶部频率：打开选中的语音面板（语音开关或 Landline）。</summary>
    private void OnFrequencyPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        OpenWindow(VoicePanelName);
    }

    /// <summary>新出现的紧急应答机（7500 / 7600 / 7700）响一次 CRC SpecialCode。</summary>
    private void CheckEmergencies()
    {
        var now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in Traffic.Tracks)
            if (t.GetRadarTrack()?.ActualAircraft?.TransponderCode is { } code && EmergencyCodes.Contains(code))
                now.Add(t.Callsign);
        if (now.Any(c => !_emergencies.Contains(c))) Sounds.Play(ClientSound.SpecialCode);
        _emergencies.Clear();
        _emergencies.UnionWith(now);
    }
}
