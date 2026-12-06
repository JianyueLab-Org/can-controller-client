using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 语音开关，照 CRC Voice Switch（VoiceSwitchContent / TransceiverSetView），Ctrl+I：
/// 顶部“扩展主频率”“添加次要频率”两个按钮；每个频率一张卡片：第一行青色频率 + “席位 - 名称”，
/// 第二行 TX RX SPKR XC XCA 和删除（主频率不能删）。外观用主题：开 = 按钮 .on，正在发 / 收 = 发射 / 接收色。
/// 排序：主频率在前，其余按名称。数据是 vatsys.Audio.VSCSFrequencies（与 VSCS、顶部频率、插件共用），
/// 规则（发射必接收、耦合须发射）在 VSCSFrequency 里。语音未接入：“扩展主频率”同 CRC 未连语音时不可用，
/// SPKR / XC / XCA 只保存选择，TX / RX 决定频率文字的收发和主频率。
/// </summary>
public sealed class VoiceSwitchWindow : CrcToolWindow, IHostWindow
{
    private readonly StackPanel _cards = new();
    private readonly Button _extend = TopButton("扩展主频率", new Thickness(0, 0, 3, 0));
    private readonly Button _add = TopButton("添加次要频率", new Thickness(3, 0, 0, 0));
    private readonly List<VSCSFrequency> _subscribed = new();

    public VoiceSwitchWindow() : base("语音开关", 260, 300, 237, 115)
    {
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(6, 0, 6, 0) };
        top.Children.Add(_extend);
        Grid.SetColumn(_add, 1);
        top.Children.Add(_add);
        ToolTip.SetTip(_extend, "需要连接语音服务器（尚未接入）");
        _extend.IsEnabled = false;
        _add.Click += (_, _) => new AddFrequencyDialog().ShowDialog(this);
        DockPanel.SetDock(top, Dock.Top);
        var scroll = new ScrollViewer
        {
            Content = _cards, Padding = new Thickness(6, 2, 6, 6),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden
        };
        SetBody(new DockPanel { Children = { top, scroll } });

        Audio.VSCSFrequenciesChanged += OnChanged;
        Audio.TransmittingChanged += OnChanged;
        Network.ValidATCChanged += OnChanged;
        Closed += (_, _) =>
        {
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
        var spkr = Switch("SPKR", f.Speaker ? "on" : null, () => f.Speaker = !f.Speaker, "声音走扬声器（关 = 耳机）");
        var xc = Switch("XC", f.CrossCouple ? "on" : null, () => f.CrossCouple = !f.CrossCouple, "交叉耦合");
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
            all[i].IsEnabled = Network.IsConnected;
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
/// 添加次要频率对话框，照 CRC AddTransceiverSetDialog：“设施”下拉（配置包扇区按呼号前缀分组，另有“在线管制员”），
/// “席位”下拉（名称 - 频率，已在开关里的同频率不列），“添加次要频率”“取消”。
/// 设施选“自定义”时改为输入名称和频率（CRC 没有，本程序加的）。
/// </summary>
public sealed class AddFrequencyDialog : Window
{
    private const string Online = "在线管制员";
    private const string Custom = "自定义";
    private sealed record Choice(string Callsign, string Text)
    {
        public override string ToString() => Text;
    }

    private readonly ComboBox _facility = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 3, 0, 0) };
    private readonly ComboBox _position = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 3, 0, 0) };
    private readonly Button _ok = new() { Content = "添加", Margin = new Thickness(0, 0, 6, 0), IsDefault = true, Classes = { "primary" } };
    private readonly TextBox _customName = new() { Margin = new Thickness(0, 3, 0, 0), PlaceholderText = "可不填，默认用频率作名称" };
    private readonly TextBox _customFreq = new() { Margin = new Thickness(0, 3, 0, 0), PlaceholderText = "118.000~136.990" };
    private readonly StackPanel _positionPanel = new();
    private readonly StackPanel _customPanel = new() { IsVisible = false };
    private readonly TextBlock _error = new() { Foreground = CrcToolWindow.Danger, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };

    public AddFrequencyDialog()
    {
        Title = "添加次要频率";
        Width = 320;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Classes.Add("vatsys");

        var facilities = SectorsVolumes.Sectors.Where(s => s.Frequency > 0 && s.Callsign.Length > 0)
            .Select(s => s.Callsign.Split('_')[0].ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal).ToList();
        if (Network.GetOnlineATCs.Count > 0) facilities.Insert(0, Online);
        facilities.Add(Custom);
        _facility.ItemsSource = facilities;
        var mine = Network.Callsign.Split('_')[0].ToUpperInvariant();
        _facility.SelectedItem = facilities.Contains(mine) ? mine : facilities.FirstOrDefault();
        _facility.SelectionChanged += (_, _) => FillPositions();
        _position.SelectionChanged += (_, _) => UpdateOk();
        _customFreq.TextChanged += (_, _) => UpdateOk();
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
                        _positionPanel, _customPanel,
                        _error,
                        new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { _ok, cancel } }
                    }
                }
            }
        };
        _positionPanel.Children.Add(new TextBlock { Text = "席位", Foreground = CrcToolWindow.Muted, Margin = new Thickness(0, 10, 0, 0) });
        _positionPanel.Children.Add(_position);
        _customPanel.Children.Add(new TextBlock { Text = "名称", Foreground = CrcToolWindow.Muted, Margin = new Thickness(0, 10, 0, 0) });
        _customPanel.Children.Add(_customName);
        _customPanel.Children.Add(new TextBlock { Text = "频率", Foreground = CrcToolWindow.Muted, Margin = new Thickness(0, 10, 0, 0) });
        _customPanel.Children.Add(_customFreq);
        FillPositions();
        Opened += (_, _) => { if (IsCustom) _customFreq.Focus(); else _position.Focus(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    /// <summary>CRC HandleFacilitySelected：列出该设施有频率的席位；已在开关里的同频率不列。</summary>
    private void FillPositions()
    {
        var used = Audio.VSCSFrequencies.Select(f => f.Frequency).ToHashSet();
        var facility = _facility.SelectedItem as string ?? "";
        _customPanel.IsVisible = IsCustom;
        _positionPanel.IsVisible = !IsCustom;
        _error.Text = "";
        if (IsCustom) { _position.ItemsSource = null; UpdateOk(); _customFreq.Focus(); return; }
        IEnumerable<Choice> items = facility == Online
            ? Network.GetOnlineATCs
                .Select(a => (a.Callsign, Fsd: a.Frequencies.FirstOrDefault(f => f is > 0 and < 99998)))
                .Where(a => a.Fsd > 0 && !used.Contains((uint)(100000 + a.Fsd) * 1000u))
                .OrderBy(a => a.Callsign, StringComparer.Ordinal)
                .Select(a => new Choice(a.Callsign, $"{a.Callsign} - {(100 + a.Fsd / 1000m).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}"))
            : SectorsVolumes.Sectors
                .Where(s => s.Frequency > 0 && s.Callsign.Split('_')[0].Equals(facility, StringComparison.OrdinalIgnoreCase) && !used.Contains(s.Frequency))
                .OrderBy(s => s.FullName, StringComparer.Ordinal)
                .Select(s => new Choice(s.Callsign, $"{(s.FullName.Length > 0 ? s.FullName : s.Callsign)} - {Conversions.FrequencyToString(s.Frequency)}"));
        var list = items.ToList();
        _position.ItemsSource = list;
        _position.SelectedItem = list.FirstOrDefault();
        UpdateOk();
    }

    private bool IsCustom => _facility.SelectedItem as string == Custom;

    private void UpdateOk() => _ok.IsEnabled = IsCustom
        ? (_customFreq.Text ?? "").Trim().Length > 0
        : _position.SelectedItem != null;

    private void Add()
    {
        string error;
        if (IsCustom)
        {
            if (Audio.TryLoadFrequency(_customName.Text ?? "", _customFreq.Text ?? "", out error)) Close();
            else _error.Text = error;
            return;
        }
        if (_position.SelectedItem is not Choice choice) return;
        if (Audio.TryLoadFrequency(choice.Callsign, "", out error)) Close();
        else _error.Text = error;
    }
}
