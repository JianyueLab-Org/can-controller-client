using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RadarClient.Extensions;
using RadarClient.Voice;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 常规设置，照 CRC General Settings（GeneralSettingsDialog）：姓名、退出 / 断开确认、提示音、消息窗口和管制员列表、音频、PTT；
/// 另照 can-pilot 的网络设置页，FSD 和语音各选一台服务器。没有账号密码：启动时登录，只留在内存里。
/// CRC 里本程序没有对应功能的项不放（Discord、数字键盘反转、显示页保存提示、音频 API、无线电音效）。
/// 姓名和 FSD 服务器存 connection.json（与连接窗口共用），语音和音频存 voice.json，PTT 存 keys.json，其余存 client-settings.json。
/// </summary>
public partial class GeneralSettingsWindow : Window
{
    private static readonly string[] IpFamilies = ["auto", "ipv4", "ipv6"];
    private static readonly VoiceServer AutoVoice = new("自动（目录里的第一台）", "", VoiceDirectory.Fallback.Port);

    private readonly record struct Capture(Button Button, bool AllowModifiers, Func<KeyBinding, string?> Assign);

    private Capture? _capture;
    private Key _pendingModifier = Key.None;
    private Key _selectKey;
    private bool _closed, _resetWeather;

    public GeneralSettingsWindow()
    {
        InitializeComponent();
        var s = ClientSettings.Current;
        var prefs = ConnectPreferences.Load();
        var voice = VoiceEngine.Instance.Settings;

        LanguageBox.ItemsSource = new[] { "中文", "English" };
        LanguageBox.SelectedIndex = Lang.English ? 1 : 0;
        RealNameBox.Text = prefs.RealName;
        SetFsdServers(ServerDirectory.Fallback, prefs.Host, prefs.Port);
        SetVoiceServers([VoiceDirectory.Fallback], voice.ServerHost, voice.ServerPort);
        IpFamilyBox.ItemsSource = new[] { "自动", "IPv4", "IPv6" };
        IpFamilyBox.SelectedIndex = Math.Max(0, Array.IndexOf(IpFamilies, voice.IpFamily));
        AutoConnectBox.IsChecked = voice.AutoConnect;

        ConfirmDisconnectBox.IsChecked = s.ConfirmDisconnect;
        ConfirmExitBox.IsChecked = s.ConfirmExit;
        ConfirmExitOnlineBox.IsChecked = s.ConfirmExitWhileConnected;
        SoundsBox.IsChecked = s.SoundsEnabled;
        HandoffSoundsBox.IsChecked = s.HandoffSounds;
        AtcChatBox.IsChecked = s.AtcChatSound;
        HandoffSoundsBox.IsEnabled = AtcChatBox.IsEnabled = s.SoundsEnabled;
        SoundsBox.IsCheckedChanged += (_, _) => HandoffSoundsBox.IsEnabled = AtcChatBox.IsEnabled = SoundsBox.IsChecked == true;
        TabClosesBox.IsChecked = s.TabKeyClosesMessages;
        _selectKey = Enum.TryParse<Key>(s.AircraftSelectKey, out var key) && key != Key.None ? key : Key.Tab;
        FillSizes(ControllerFontBox, s.ControllerListFontSize);
        FillSizes(MessagesFontBox, s.MessagesFontSize);
        WeatherFontBox.ItemsSource = new[] { 10, 12, 14, 16, 18, 20, 22, 24, 28, 32, 36 }.Append(s.EffectiveWeatherFontSize).Distinct().Order().ToList();
        WeatherFontBox.SelectedItem = s.EffectiveWeatherFontSize;
        WeatherResetButton.Click += (_, _) => { _resetWeather = true; WeatherResetButton.IsEnabled = false; };

        // 录入按键时不能经过输入法（否则中文输入法下都是 ImeProcessed）
        foreach (var button in new[] { SelectKeyButton, Ptt1Set, Ptt2Set }) InputMethod.SetIsInputMethodEnabled(button, false);
        SelectKeyButton.Click += (_, _) => Toggle(new(SelectKeyButton, false, k => { _selectKey = k.Key; return null; }));
        Ptt1Set.Click += (_, _) => Toggle(new(Ptt1Set, true, k => KeyCommands.Set("PTT1", k)));
        Ptt2Set.Click += (_, _) => Toggle(new(Ptt2Set, true, k => KeyCommands.Set("PTT2", k)));
        Ptt1Clear.Click += (_, _) => { EndCapture(); KeyCommands.Set("PTT1", KeyBinding.None); };
        Ptt2Clear.Click += (_, _) => { EndCapture(); KeyCommands.Set("PTT2", KeyBinding.None); };
        AddHandler(KeyDownEvent, OnCaptureKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnCaptureKeyUp, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnCapturePointerPressed, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => EndCapture();
        KeyCommands.Changed += ShowKeys;
        ShowKeys();

        RefreshButton.Click += async (_, _) => await RefreshServersAsync();
        SaveButton.Click += async (_, _) => await SaveAsync();
        CancelButton.Click += (_, _) => Close();
        Closed += (_, _) => { _closed = true; KeyCommands.Changed -= ShowKeys; };
        _ = RefreshServersAsync();
    }

    private static void FillSizes(ComboBox box, int current)
    {
        var sizes = Enumerable.Range(9, 10).Append(current).Distinct().Order().ToList();
        box.ItemsSource = sizes;
        box.SelectedItem = current;
    }

    // ---------- 服务器（照 can-pilot 的网络设置页：先列内置和当前的，再从服务器目录刷新） ----------

    private void SetFsdServers(IReadOnlyList<FsdServer> list, string host, int? port)
    {
        var (items, selected) = ServerDirectory.Choices(list, host, port);
        FsdBox.ItemsSource = items;
        FsdBox.SelectedItem = selected;
    }

    private void SetVoiceServers(IReadOnlyList<VoiceServer> list, string host, int port)
    {
        var items = list.Prepend(AutoVoice).ToList();
        var selected = items.FirstOrDefault(v => v.Host.Equals(host, StringComparison.OrdinalIgnoreCase) && (host.Length == 0 || v.Port == port));
        if (selected == null) items.Add(selected = new VoiceServer("上次使用的服务器", host, port));
        VoiceBox.ItemsSource = items;
        VoiceBox.SelectedItem = selected;
    }

    private async Task RefreshServersAsync()
    {
        RefreshButton.IsEnabled = false;
        ServerStatus.Text = "正在获取服务器列表……";
        var fsdTask = ServerDirectory.FetchFsdAsync();
        var voiceTask = VoiceDirectory.FetchServersAsync();
        var fsd = await fsdTask;
        var voice = await voiceTask;
        if (_closed) return;
        RefreshButton.IsEnabled = true;
        ServerStatus.Text = fsd == null ? "获取失败，保留当前可选服务器。" : "";
        if (fsd != null && FsdBox.SelectedItem is FsdServer f) SetFsdServers(fsd, f.Host, f.Port);
        if (VoiceBox.SelectedItem is VoiceServer v) SetVoiceServers(voice, v.Host, v.Port);
    }

    // ---------- 按键录入（规则同按键设置：Esc 取消，单独的 Shift / Ctrl 在松开时录入） ----------

    private void ShowKeys()
    {
        SelectKeyLabel.Text = new KeyBinding(_selectKey, KeyModifiers.None).ToString();
        static string Name(string command) => KeyCommands.Get(command) is var k && k == KeyBinding.None ? "未设置" : k.ToString();
        Ptt1Label.Text = Name("PTT1");
        Ptt2Label.Text = Name("PTT2");
    }

    private void Toggle(Capture capture)
    {
        bool same = _capture?.Button == capture.Button;
        EndCapture();
        if (same) return;
        _capture = capture;
        capture.Button.Content = "取消";
        capture.Button.Focus();
        StatusLabel.Text = capture.AllowModifiers ? "请按下要使用的键或鼠标键，Esc 取消。" : "请按下要使用的键，Esc 取消。";
    }

    private void EndCapture()
    {
        if (_capture is not { } capture) return;
        capture.Button.Content = "设置";
        _capture = null;
        _pendingModifier = Key.None;
        StatusLabel.Text = "";
    }

    private void OnCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (_capture is not { } capture) return;
        e.Handled = true; // 录入时回车、空格、Tab 都不触发按钮或切换焦点
        var key = KeyBinding.EffectiveKey(e);
        switch (key)
        {
            case Key.None or Key.ImeProcessed: return;
            case Key.Escape: EndCapture(); return;
            case Key.LWin or Key.RWin or Key.LeftAlt or Key.RightAlt:
                StatusLabel.Text = $"不能用 {key}，请换一个键。";
                return;
            case Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl:
                if (capture.AllowModifiers) _pendingModifier = key;
                return;
        }
        _pendingModifier = Key.None;
        // 航空器选择键不看修饰键；回车是发送键，不能用
        if (!capture.AllowModifiers && key == Key.Enter) { StatusLabel.Text = "回车用来发送消息，请换一个键。"; return; }
        Assign(capture, new KeyBinding(key, capture.AllowModifiers ? KeyBinding.Normalize(key, e.KeyModifiers) : KeyModifiers.None));
    }

    private void OnCapturePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // 航空器选择键只能用键盘；单独的左、右键留给界面
        if (_capture is not { AllowModifiers: true } capture) return;
        var key = KeyBinding.FromMouse(e.GetCurrentPoint(this).Properties.PointerUpdateKind.GetMouseButton(), e.KeyModifiers);
        if (key.Mouse == MouseButton.None || key is { Mouse: MouseButton.Left or MouseButton.Right, Modifiers: KeyModifiers.None }) return;
        e.Handled = true;
        Assign(capture, key);
    }

    private void OnCaptureKeyUp(object? sender, KeyEventArgs e)
    {
        if (_capture is not { } capture) return;
        e.Handled = true;
        if (_pendingModifier == Key.None || e.Key != _pendingModifier) return;
        Assign(capture, new KeyBinding(e.Key, KeyBinding.Normalize(e.Key, e.KeyModifiers)));
    }

    private void Assign(Capture capture, KeyBinding key)
    {
        _pendingModifier = Key.None;
        if (capture.Assign(key) is { } owner)
        {
            StatusLabel.Text = $"{key} 已用于 {owner}，请换一个键。";
            return;
        }
        EndCapture();
        ShowKeys();
    }

    // ---------- 保存 ----------

    private async Task SaveAsync()
    {
        EndCapture();
        var name = RealNameBox.Text?.Trim() ?? "";
        if (name.Contains(':') || name.Any(char.IsControl))
        {
            StatusLabel.Text = "姓名不能含半角冒号或控制字符。";
            return;
        }

        var s = ClientSettings.Current;
        s.ConfirmDisconnect = ConfirmDisconnectBox.IsChecked == true;
        s.ConfirmExit = ConfirmExitBox.IsChecked == true;
        s.ConfirmExitWhileConnected = ConfirmExitOnlineBox.IsChecked == true;
        s.SoundsEnabled = SoundsBox.IsChecked == true;
        s.HandoffSounds = HandoffSoundsBox.IsChecked == true;
        s.AtcChatSound = AtcChatBox.IsChecked == true;
        s.TabKeyClosesMessages = TabClosesBox.IsChecked == true;
        s.AircraftSelectKey = _selectKey.ToString();
        if (ControllerFontBox.SelectedItem is int listSize) s.ControllerListFontSize = listSize;
        if (MessagesFontBox.SelectedItem is int messagesSize) s.MessagesFontSize = messagesSize;
        if (WeatherFontBox.SelectedItem is int weatherSize) s.WeatherFontSize = weatherSize;
        if (_resetWeather) s.WeatherX = s.WeatherY = ClientSettings.DefaultWeatherPosition;
        _resetWeather = false;
        WeatherResetButton.IsEnabled = true;
        s.Save();
        Lang.Set(LanguageBox.SelectedIndex == 1);
        ClientSettings.NotifyApplied();

        var prefs = ConnectPreferences.Load();
        var fsd = FsdBox.SelectedItem as FsdServer;
        var updated = prefs with { RealName = name, Host = fsd?.Host ?? prefs.Host, Port = fsd?.Port ?? prefs.Port };
        bool saved = updated == prefs || updated.TrySave();
        if (saved) ConnectPreferences.NotifyChanged();
        bool fsdLater = CanFsd.State != CanFsdState.Disconnected && (updated.Host, updated.Port) != (prefs.Host, prefs.Port);

        var old = VoiceEngine.Instance.Settings;
        await Audio.SaveAsync(v =>
        {
            v.AutoConnect = AutoConnectBox.IsChecked == true;
            v.IpFamily = IpFamilies[Math.Max(0, IpFamilyBox.SelectedIndex)];
            if (VoiceBox.SelectedItem is VoiceServer server) (v.ServerHost, v.ServerPort) = (server.Host, server.Port);
        });
        var now = VoiceEngine.Instance.Settings;
        bool voiceLater = VoiceEngine.Instance.IsConnected
            && (old.ServerHost, old.ServerPort, old.IpFamily) != (now.ServerHost, now.ServerPort, now.IpFamily);

        if (!saved) StatusLabel.Text = "姓名和 FSD 服务器未能保存（无法写入 connection.json）。";
        else if (fsdLater || voiceLater)
            StatusLabel.Text = $"已保存。{(fsdLater ? "FSD" : "")}{(fsdLater && voiceLater ? "和" : "")}{(voiceLater ? "语音" : "")}服务器在下次连接时生效。";
        else Close();
    }
}
