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
/// 第二行 TX RX SPKR XC XCA 和红色删除（主频率不能删）。按钮颜色同 CRC：关 #151515、开 深绿、正在收 / 发 深橙。
/// 排序：主频率在前，其余按名称。数据是 vatsys.Audio.VSCSFrequencies（与 VSCS、顶部频率、插件共用），
/// 规则（发射必接收、耦合须发射）在 VSCSFrequency 里。语音未接入：“扩展主频率”同 CRC 未连语音时不可用，
/// SPKR / XC / XCA 只保存选择，TX / RX 决定频率文字的收发和主频率。
/// </summary>
public sealed class VoiceSwitchWindow : CrcToolWindow, IHostWindow
{
    private static readonly IBrush OffBrush = new SolidColorBrush(Color.FromRgb(21, 21, 21));
    private static readonly IBrush OnBrush = new SolidColorBrush(Colors.DarkGreen);
    private static readonly IBrush ActiveBrush = new SolidColorBrush(Colors.DarkOrange);
    private static readonly IBrush DeleteBrush = new SolidColorBrush(Color.FromRgb(0x8B, 0, 0));
    private static readonly IBrush CardBackground = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
    private static readonly IBrush CardBorder = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A));

    private readonly StackPanel _cards = new();
    private readonly Button _extend = TopButton("扩展主频率", new Thickness(0, 0, 3, 0));
    private readonly Button _add = TopButton("添加次要频率", new Thickness(3, 0, 0, 0));
    private readonly List<VSCSFrequency> _subscribed = new();

    public VoiceSwitchWindow() : base("语音开关", 260, 300, 237, 115)
    {
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(5, 8, 5, 0) };
        top.Children.Add(_extend);
        Grid.SetColumn(_add, 1);
        top.Children.Add(_add);
        ToolTip.SetTip(_extend, "需要连接语音服务器（尚未接入）");
        _extend.IsEnabled = false;
        _add.Click += (_, _) => new AddFrequencyDialog().ShowDialog(this);
        DockPanel.SetDock(top, Dock.Top);
        var scroll = new ScrollViewer
        {
            Content = _cards, Padding = new Thickness(5),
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
        Content = text, FontSize = 10, Margin = margin, HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center, MinHeight = 22, Padding = new Thickness(4, 2)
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
                Foreground = Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6)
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
            Text = Conversions.FrequencyToString(f.Frequency), Width = 55, Margin = new Thickness(2, 0),
            Foreground = Brushes.Cyan, VerticalAlignment = VerticalAlignment.Center
        };
        var label = new TextBlock { Text = Label(f), Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(label, f.Name);
        var head = new DockPanel { Children = { freq, label } };
        DockPanel.SetDock(freq, Dock.Left);

        bool transmitting = f.Transmit && Audio.Transmitting;
        var tx = Switch("TX", transmitting ? ActiveBrush : f.Transmit ? OnBrush : OffBrush, () => f.Transmit = !f.Transmit, "发射（同时接收）");
        var rx = Switch("RX", f.Receiving && !transmitting ? ActiveBrush : f.Receive ? OnBrush : OffBrush, () => f.Receive = !f.Receive, "接收");
        var spkr = Switch("SPKR", f.Speaker ? OnBrush : OffBrush, () => f.Speaker = !f.Speaker, "声音走扬声器（关 = 耳机）");
        var xc = Switch("XC", f.CrossCouple ? OnBrush : OffBrush, () => f.CrossCouple = !f.CrossCouple, "交叉耦合");
        var xca = Switch("XCA", f.CrossCoupleAcross ? OnBrush : OffBrush, () => f.CrossCoupleAcross = !f.CrossCoupleAcross, "跨频率交叉耦合");
        var delete = Switch("✕", DeleteBrush, () => Audio.RemoveFrequency(f), "删除这个次要频率");
        delete.MinWidth = 10;
        delete.Padding = new Thickness(3);
        delete.FontSize = 11;
        delete.IsVisible = !primary;

        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto,Auto,Auto,Auto") };
        var all = new[] { tx, rx, spkr, xc, xca, delete };
        for (int i = 0; i < all.Length; i++)
        {
            all[i].Margin = new Thickness(i == 0 ? 0 : 2, 5, i == all.Length - 1 ? 0 : 2, 0);
            all[i].IsEnabled = Network.IsConnected;
            Grid.SetColumn(all[i], i);
            buttons.Children.Add(all[i]);
        }
        var grid = new StackPanel { Margin = new Thickness(5), Children = { head, buttons } };
        return new Border
        {
            CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 4), Background = CardBackground,
            BorderThickness = new Thickness(1), BorderBrush = CardBorder, Child = grid
        };
    }

    /// <summary>CRC voiceSwitchButtonStyle：黑色 1 像素边框、白字、手形光标，底色表示状态。</summary>
    private static Button Switch(string text, IBrush background, Action click, string tip)
    {
        var b = new Button
        {
            Content = text, MinWidth = 34, Background = background, Foreground = Brushes.White,
            BorderBrush = Brushes.Black, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0),
            Padding = new Thickness(2), HorizontalContentAlignment = HorizontalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand), MinHeight = 22
        };
        b.Classes.Add("crcswitch");
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>
/// 添加次要频率对话框，照 CRC AddTransceiverSetDialog：“设施”下拉（配置包扇区按呼号前缀分组，另有“在线管制员”），
/// “席位”下拉（名称 - 频率，已在开关里的同频率不列），“添加次要频率”“取消”。
/// </summary>
public sealed class AddFrequencyDialog : Window
{
    private const string Online = "在线管制员";
    private sealed record Choice(string Callsign, string Text)
    {
        public override string ToString() => Text;
    }

    private readonly ComboBox _facility = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 3, 0, 0) };
    private readonly ComboBox _position = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 3, 0, 0) };
    private readonly Button _ok = new() { Content = "添加次要频率", FontSize = 14, Margin = new Thickness(0, 0, 5, 0), IsDefault = true, Classes = { "primary" } };
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };

    public AddFrequencyDialog()
    {
        Title = "添加次要频率";
        Width = 320;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = CrcToolWindow.Black;
        BorderBrush = CrcToolWindow.Chrome;
        BorderThickness = new Thickness(1);
        Foreground = CrcToolWindow.LightGray;

        var facilities = SectorsVolumes.Sectors.Where(s => s.Frequency > 0 && s.Callsign.Length > 0)
            .Select(s => s.Callsign.Split('_')[0].ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal).ToList();
        if (Network.GetOnlineATCs.Count > 0) facilities.Insert(0, Online);
        _facility.ItemsSource = facilities;
        var mine = Network.Callsign.Split('_')[0].ToUpperInvariant();
        _facility.SelectedItem = facilities.Contains(mine) ? mine : facilities.FirstOrDefault();
        _facility.SelectionChanged += (_, _) => FillPositions();
        _position.SelectionChanged += (_, _) => _ok.IsEnabled = _position.SelectedItem != null;
        _ok.Click += (_, _) => Add();
        var cancel = new Button { Content = "取消", FontSize = 14, IsCancel = true };
        cancel.Click += (_, _) => Close();

        var title = new TextBlock { Text = Title, Foreground = Brushes.White, FontSize = 11, Margin = new Thickness(4, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center };
        var bar = new Border { Height = 16, Background = CrcToolWindow.Chrome, Child = title };
        bar.PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
        Content = new StackPanel
        {
            Children =
            {
                bar,
                new StackPanel
                {
                    Margin = new Thickness(15),
                    Children =
                    {
                        new TextBlock { Text = "设施：" }, _facility,
                        new TextBlock { Text = "席位：", Margin = new Thickness(0, 10, 0, 0) }, _position,
                        _error,
                        new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0), Children = { _ok, cancel } }
                    }
                }
            }
        };
        FillPositions();
        Opened += (_, _) => _position.Focus();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    /// <summary>CRC HandleFacilitySelected：列出该设施有频率的席位；已在开关里的同频率不列。</summary>
    private void FillPositions()
    {
        var used = Audio.VSCSFrequencies.Select(f => f.Frequency).ToHashSet();
        var facility = _facility.SelectedItem as string ?? "";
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
        _ok.IsEnabled = _position.SelectedItem != null;
    }

    private void Add()
    {
        if (_position.SelectedItem is not Choice choice) return;
        if (Audio.TryLoadFrequency(choice.Callsign, "", out var error)) Close();
        else _error.Text = error;
    }
}
