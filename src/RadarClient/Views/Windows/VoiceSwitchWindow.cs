using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 语音开关（简易语音面板：只有频率、没有内话），照 CRC Voice Switch（VoiceSwitchContent / TransceiverSetView），Ctrl+I。
/// 与 Landline（高级面板：频率 + 内话）互相替代，同时只开一个：
/// 顶部“添加次要频率”按钮（CRC 的“扩展主频率”按用户要求不做）；每个频率一张卡片：第一行青色频率 + “席位 - 名称”，
/// 第二行 TX RX SPKR XC XCA 和删除（主频率不能删）。外观用主题：开 = 按钮 .on，正在发 / 收 = 发射 / 接收色。
/// 排序：主频率在前，其余按名称。数据是 vatsys.Audio.VSCSFrequencies（与 VSCS、顶部频率、插件共用），
/// 规则（发射必接收、耦合须发射）在 VSCSFrequency 里。TX / RX / XC 经语音模块（RadarClient/Voice）同步到语音服务器，
/// 同时决定频率文字的收发和主频率；SPKR 只保存选择（语音引擎只有一路输出，全部改扬声器用内话面板的 SPKR）。
/// 底部一行是语音连接状态。
/// </summary>
public sealed class VoiceSwitchWindow : CrcToolWindow, IHostWindow
{
    private readonly StackPanel _cards = new();
    private readonly Button _add = TopButton("添加次要频率", new Thickness(0));
    private readonly List<VSCSFrequency> _subscribed = new();
    private readonly TextBlock _voiceStatus = new() { Margin = new Thickness(8, 2, 8, 6), TextWrapping = TextWrapping.Wrap, FontSize = 11 };

    public VoiceSwitchWindow() : base("语音开关", 260, 300, 237, 115)
    {
        var top = new Grid { Margin = new Thickness(6, 0, 6, 0) }; // “扩展主频率”已按用户要求去掉
        top.Children.Add(_add);
        _add.Click += (_, _) => new AddFrequencyDialog().ShowDialog(this);
        DockPanel.SetDock(top, Dock.Top);
        var scroll = new ScrollViewer
        {
            Content = _cards, Padding = new Thickness(6, 2, 6, 6),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden
        };
        DockPanel.SetDock(_voiceStatus, Dock.Bottom);
        SetBody(new DockPanel { Children = { top, _voiceStatus, scroll } });

        Audio.VSCSFrequenciesChanged += OnChanged;
        Audio.TransmittingChanged += OnChanged;
        Network.ValidATCChanged += OnChanged;
        VoiceHost.StateChanged += OnChanged;
        Closed += (_, _) =>
        {
            VoiceHost.StateChanged -= OnChanged;
            Audio.VSCSFrequenciesChanged -= OnChanged;
            Audio.TransmittingChanged -= OnChanged;
            Network.ValidATCChanged -= OnChanged;
            Unsubscribe();
        };
        Rebuild();
    }

    public void Load(MainWindow owner) { }

    private static Button TopButton(string text, Thickness margin) => new()
    {
        Content = text, Margin = margin, HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center
    };

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Rebuild);

    private void Unsubscribe()
    {
        foreach (var f in _subscribed)
        {
            f.TransmitChanged -= OnChanged;
            f.ReceiveChanged -= OnChanged;
            f.ReceivingChanged -= OnChanged;
            f.SpeakerChanged -= OnChanged;
        }
        _subscribed.Clear();
    }

    private void Rebuild()
    {
        Unsubscribe();
        _cards.Children.Clear();
        _add.IsEnabled = Network.IsConnected;
        _voiceStatus.Text = (AFV.IsConnected ? "语音已连接" : "语音未连接") + (VoiceHost.StatusText.Length > 0 ? "：" + VoiceHost.StatusText : "");
        _voiceStatus.Foreground = AFV.IsConnected ? Frequency : Muted;
        var list = Audio.VSCSFrequencies;
        var primary = list.FirstOrDefault();
        foreach (var f in list.OrderBy(f => f == primary ? 0 : 1).ThenBy(Label, StringComparer.Ordinal))
        {
            f.TransmitChanged += OnChanged;
            f.ReceiveChanged += OnChanged;
            f.ReceivingChanged += OnChanged;
            f.SpeakerChanged += OnChanged;
            _subscribed.Add(f);
            _cards.Children.Add(Card(f, f == primary));
        }
        if (list.Count == 0)
            _cards.Children.Add(new TextBlock
            {
                Text = Network.IsConnected ? "没有找到本席的台站频率，请添加次要频率。" : "连线后按登录呼号载入主频率。",
                Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6)
            });
    }

    /// <summary>CRC PositionLabel：“设施 - 席位名”。这里是呼号前缀 - 扇区全名（没有全名时为呼号）。</summary>
    private static string Label(VSCSFrequency f)
    {
        var prefix = f.Name.Split('_')[0];
        return f.FriendlyName.Length > 0 ? $"{prefix} - {f.FriendlyName}" : f.Name;
    }

    private Control Card(VSCSFrequency f, bool primary)
    {
        var freq = new TextBlock
        {
            Text = Conversions.FrequencyToString(f.Frequency), Width = 60, Margin = new Thickness(2, 0),
            Foreground = Frequency, FontFamily = Mono, VerticalAlignment = VerticalAlignment.Center
        };
        var label = new TextBlock { Text = Label(f), Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(label, f.Name);
        var head = new DockPanel { Children = { freq, label } };
        DockPanel.SetDock(freq, Dock.Left);

        bool transmitting = f.Transmit && Audio.Transmitting;
        var tx = Switch("TX", transmitting ? "tx" : f.Transmit ? "on" : null, () => f.Transmit = !f.Transmit, "发射（同时接收）");
        var rx = Switch("RX", f.Receiving && !transmitting ? "rx" : f.Receive ? "on" : null, () => f.Receive = !f.Receive, "接收");
        var spkr = Switch("SPKR", f.Speaker ? "on" : null, () => f.Speaker = !f.Speaker, "按频率走扬声器（暂只保存选择；全部改扬声器用内话面板的 SPKR）");
        var xc = Switch("XC", f.CrossCouple ? "on" : null, () => f.CrossCouple = !f.CrossCouple, "Cross-couple 交叉耦合");
        var xca = Switch("XCA", f.CrossCoupleAcross ? "on" : null, () => f.CrossCoupleAcross = !f.CrossCoupleAcross, "跨频率交叉耦合");
        var delete = Switch("", null, () => Audio.RemoveFrequency(f), "删除这个次要频率");
        delete.Classes.AddRange(new[] { "ghost", "icon", "danger" });
        delete.MinWidth = 0;
        delete.Content = new PathIcon { Classes = { "close" } };
        delete.IsVisible = !primary;

        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto,Auto,Auto,Auto") };
        var all = new[] { tx, rx, spkr, xc, xca, delete };
        for (int i = 0; i < all.Length; i++)
        {
            all[i].Margin = new Thickness(i == 0 ? 0 : 2, 6, i == all.Length - 1 ? 0 : 2, 0);
            all[i].IsEnabled = Network.IsConnected && !(Network.IsObserver && (all[i] == tx || all[i] == xc || all[i] == xca)); // 观察员只能收听
            Grid.SetColumn(all[i], i);
            buttons.Children.Add(all[i]);
        }
        var grid = new StackPanel { Margin = new Thickness(8, 6), Children = { head, buttons } };
        return new Border { Classes = { "inset" }, Margin = new Thickness(0, 4, 0, 0), Child = grid };
    }

    /// <summary>开关按钮：主题按钮，state 为 on / tx / rx（null = 关）。</summary>
    private static Button Switch(string text, string? state, Action click, string tip)
    {
        var b = new Button
        {
            Content = text, MinWidth = 34, Padding = new Thickness(4, 0), FontFamily = Mono,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center
        };
        if (state != null) b.Classes.Add(state);
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>
/// 添加次要频率对话框，照 CRC AddTransceiverSetDialog：“设施”下拉（分组和顺序同顶栏“席位”菜单，另有“在线管制员”“其他”和“自定义”），
/// “席位”下拉（名称 - 频率，已在开关里的同频率不列），“添加次要频率”“取消”。
/// 选“自定义”时改为填名称和频率（118.000~136.990），名称可空（用频率作名称）。
/// </summary>
public sealed class AddFrequencyDialog : Window
{
    private const string Online = "在线管制员", Custom = "自定义", Others = "其他";
    private sealed record SectorChoice(string Name, SectorsVolumes.Sector Sector);
    private readonly Dictionary<string, List<SectorChoice>> _groups = new();
    private sealed record Choice(string Callsign, string Text)
    {
        public override string ToString() => Text;
    }

    private readonly ComboBox _facility = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 3, 0, 0) };
    private readonly ComboBox _position = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 3, 0, 0) };
    private readonly Button _ok = new() { Content = "添加", Margin = new Thickness(0, 0, 6, 0), IsDefault = true, Classes = { "primary" } };
    private readonly TextBox _customName = new() { Margin = new Thickness(0, 3, 0, 0), PlaceholderText = "如 ZSSS_APP 或 内话" };
    private readonly TextBox _customFrequency = new() { Margin = new Thickness(0, 3, 0, 0), PlaceholderText = "如 121.500" };
    private readonly StackPanel _listFields = new(), _customFields = new() { IsVisible = false };
    private readonly TextBlock _error = new() { Foreground = CrcToolWindow.Danger, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };

    public AddFrequencyDialog()
    {
        Title = "添加次要频率";
        Width = 320;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Classes.Add("vatsys");

        // 设施与顶栏“席位”菜单同一套分组和顺序；没有分组的席位、没有对应席位的扇区归“其他”
        var others = new List<SectorChoice>();
        foreach (var (group, positions) in PositionGroups.All())
        {
            var stations = positions.Select(p => (p.Name, Sector: PositionGroups.Station(p)))
                .Where(p => p.Sector != null).Select(p => new SectorChoice(p.Name, p.Sector!)).ToList();
            if (stations.Count == 0) continue;
            if (group.Length == 0) others.AddRange(stations);
            else _groups[group] = stations;
        }
        var listed = _groups.Values.SelectMany(g => g).Concat(others).Select(c => c.Sector).ToHashSet();
        others.AddRange(SectorsVolumes.Sectors.Where(s => s.Frequency > 0 && s.Callsign.Length > 0 && !listed.Contains(s))
            .OrderBy(s => s.Callsign, StringComparer.Ordinal).Select(s => new SectorChoice(s.Callsign, s)));
        var facilities = _groups.Keys.ToList();
        if (others.Count > 0) { _groups[Others] = others; facilities.Add(Others); }
        if (Network.GetOnlineATCs.Count > 0) facilities.Insert(0, Online);
        facilities.Add(Custom);
        _facility.ItemsSource = facilities;
        var mine = MMI.PrimePosition?.Group ?? "";
        _facility.SelectedItem = facilities.Contains(mine) ? mine : facilities[0];
        _facility.SelectionChanged += (_, _) => FillPositions();
        _position.SelectionChanged += (_, _) => _ok.IsEnabled = _position.SelectedItem != null;
        _customFrequency.TextChanged += (_, _) => { _ok.IsEnabled = (_customFrequency.Text ?? "").Trim().Length > 0; _error.Text = ""; };
        _listFields.Children.Add(new TextBlock { Text = "席位", Foreground = CrcToolWindow.Muted, Margin = new Thickness(0, 10, 0, 0) });
        _listFields.Children.Add(_position);
        _customFields.Children.Add(new TextBlock { Text = "名称", Foreground = CrcToolWindow.Muted, Margin = new Thickness(0, 10, 0, 0) });
        _customFields.Children.Add(_customName);
        _customFields.Children.Add(new TextBlock { Text = "频率", Foreground = CrcToolWindow.Muted, Margin = new Thickness(0, 10, 0, 0) });
        _customFields.Children.Add(_customFrequency);
        _ok.Click += (_, _) => Add();
        var cancel = new Button { Content = "取消", IsCancel = true };
        cancel.Click += (_, _) => Close();

        var bar = new TitleBar { Title = Title };
        Content = new StackPanel
        {
            Children =
            {
                bar,
                new StackPanel
                {
                    Margin = new Thickness(16, 10, 16, 16),
                    Children =
                    {
                        new TextBlock { Text = "设施", Foreground = CrcToolWindow.Muted }, _facility,
                        _listFields, _customFields,
                        _error,
                        new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { _ok, cancel } }
                    }
                }
            }
        };
        FillPositions();
        Opened += (_, _) => { if (_customFields.IsVisible) _customName.Focus(); else _position.Focus(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    /// <summary>CRC HandleFacilitySelected：列出该设施有频率的席位；已在开关里的同频率不列。</summary>
    private void FillPositions()
    {
        var used = Audio.VSCSFrequencies.Select(f => f.Frequency).ToHashSet();
        var facility = _facility.SelectedItem as string ?? "";
        bool custom = facility == Custom;
        _listFields.IsVisible = !custom;
        _customFields.IsVisible = custom;
        _error.Text = "";
        if (custom)
        {
            _ok.IsEnabled = (_customFrequency.Text ?? "").Trim().Length > 0;
            return;
        }
        IEnumerable<Choice> items = facility == Online
            ? Network.GetOnlineATCs
                .Select(a => (a.Callsign, Fsd: a.Frequencies.FirstOrDefault(f => f is > 0 and < 99998)))
                .Where(a => a.Fsd > 0 && !used.Contains((uint)(100000 + a.Fsd) * 1000u))
                .OrderBy(a => a.Callsign, StringComparer.Ordinal)
                .Select(a => new Choice(a.Callsign, $"{a.Callsign} - {(100 + a.Fsd / 1000m).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}"))
            : _groups.GetValueOrDefault(facility, []).Where(c => !used.Contains(c.Sector.Frequency))
                .Select(c => new Choice(c.Sector.Callsign, $"{c.Name} - {Conversions.FrequencyToString(c.Sector.Frequency)}"));
        var list = items.ToList();
        _position.ItemsSource = list;
        _position.SelectedItem = list.FirstOrDefault();
        _ok.IsEnabled = _position.SelectedItem != null;
    }

    private void Add()
    {
        if (_customFields.IsVisible)
        {
            if (Audio.TryLoadFrequency((_customName.Text ?? "").Trim(), (_customFrequency.Text ?? "").Trim(), out var customError)) Close();
            else _error.Text = customError;
            return;
        }
        if (_position.SelectedItem is not Choice choice) return;
        if (Audio.TryLoadFrequency(choice.Callsign, "", out var error)) Close();
        else _error.Text = error;
    }
}
