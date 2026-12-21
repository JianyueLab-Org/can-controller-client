using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadarClient.Voice;
using RadarClient.Views.Windows;
using vatsys;

namespace RadarClient.Views;

/// <summary>
/// Landline（高级语音面板）：地空频率 + 内话，外观仿 FAA NAS 终端区（TRACON）语音交换触摸屏（RDVS / ETVS 的 TED）：
/// 黑底、灰框方键，选中为绿色实心，来电快闪、去电慢闪；文字汉化。与语音开关（简易面板，只有频率、没有内话）互相替代，
/// 两者同时只开一个（用户要求）。
/// <list type="bullet">
/// <item>顶部状态条：语音连接、传输方式与延迟，TX / RX 指示灯。</item>
/// <item>地空：每个频率一个模块（频率、席位名，TX / RX / 耦合 / 删除；TX、RX 保留原名，用户要求），“+ 次要频率”添加。
/// 规则同语音开关（发射必接收、耦合须发射），数据都是 Audio.VSCSFrequencies。</item>
/// <item>内话：每个在线管制席位一键。先选“振铃”（对方接听）或“强插”（对方自动接通，只对下一次呼叫有效），再按席位键；
/// 来电按闪烁的键接听，通话中的键再按一下挂断。</item>
/// <item>功能键：振铃、强插、全部释放、扬声器、静音、语音（连接 / 断开）、音频设置。</item>
/// </list>
/// PTT1 / PTT2 发地空（内话接通时发内话），PTT3 / PTT4 发内话。
/// </summary>
public class LandlineView : UserControl
{
    // 触摸屏配色：与界面主题无关（仿 TRACON 风格）
    private static readonly IBrush Screen = new SolidColorBrush(Color.FromRgb(0, 0, 0));
    private static readonly IBrush KeyFill = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
    private static readonly IBrush KeyFrame = new SolidColorBrush(Color.FromRgb(0x6E, 0x6E, 0x6E));
    private static readonly IBrush KeyText = new SolidColorBrush(Color.FromRgb(0xD8, 0xD8, 0xD8));
    private static readonly IBrush DimText = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
    private static readonly IBrush Lit = new SolidColorBrush(Color.FromRgb(0x00, 0xC0, 0x00));
    private static readonly IBrush LitText = new SolidColorBrush(Color.FromRgb(0, 0, 0));
    private static readonly IBrush Amber = new SolidColorBrush(Color.FromRgb(0xE0, 0xA0, 0x00));
    private static readonly IBrush Alarm = new SolidColorBrush(Color.FromRgb(0xE0, 0x30, 0x30));
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly WrapPanel _frequencies = new() { Orientation = Orientation.Horizontal };
    private readonly WrapPanel _lines = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _status = Label("", KeyText, 13, bold: true);
    private readonly TextBlock _link = Label("", DimText, 12);
    private readonly Border _txLamp = Lamp("TX"), _rxLamp = Lamp("RX");
    private readonly Button _ring, _override, _release, _speaker, _mute, _voice, _audio;
    private readonly DispatcherTimer _flashTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly List<(Button Key, VSCSLine Line)> _lineKeys = new();
    private readonly List<VSCSFrequency> _watched = new();
    private int _tick;
    private bool _hot;

    /// <summary>点“音频设置”。</summary>
    public event EventHandler? DevicesRequested;

    public LandlineView()
    {
        Background = Screen;
        _ring = FunctionKey("振铃", "冷线：对方振铃后接听", () => { _hot = false; Refresh(); });
        _override = FunctionKey("强插", "热线：对方自动接通，只对下一次呼叫有效", () => { _hot = true; Refresh(); });
        _release = FunctionKey("全部释放", "挂断所有内话线路", () =>
        {
            foreach (var line in Audio.VSCSLines.Where(l => l.State != VSCSLineStates.Closed)) Audio.HangUp(line);
        });
        _speaker = FunctionKey("扬声器", "声音改走扬声器（关 = 耳机），设备在音频设置里选", () =>
        {
            Audio.VSCSAllToSpeaker = !Audio.VSCSAllToSpeaker;
            _ = VoiceEngine.Instance.ApplyOutputAsync();
            Refresh();
        });
        _mute = FunctionKey("静音", "麦克风静音：任何 PTT 都不发", () => Audio.MuteInput = !Audio.MuteInput);
        _voice = FunctionKey("语音", "连接 / 断开语音服务器（与 FSD 同一个 CAN 账号）", () =>
        {
            var engine = VoiceEngine.Instance;
            _ = engine.IsConnected || engine.IsConnecting ? engine.DisconnectAsync() : engine.ConnectAsync();
        });
        _audio = FunctionKey("音频设置", "设备、音量、降噪、麦克风校准", () => DevicesRequested?.Invoke(this, EventArgs.Empty));

        var header = new DockPanel { Margin = new Thickness(6, 6, 6, 4) };
        var lamps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _txLamp, _rxLamp } };
        DockPanel.SetDock(lamps, Dock.Right);
        header.Children.Add(lamps);
        header.Children.Add(new StackPanel { Children = { _status, _link } });

        var body = new StackPanel
        {
            Children =
            {
                Section("地空频率"), _frequencies,
                Section("内话"), _lines,
            }
        };
        var scroll = new ScrollViewer
        {
            Content = body, Padding = new Thickness(4, 0, 4, 4),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var functions = new UniformGrid
        {
            Rows = 1, Margin = new Thickness(6, 4, 6, 6),
            Children = { _ring, _override, _release, _speaker, _mute, _voice, _audio }
        };
        var top = Rule();
        var bottom = Rule();
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(functions, Dock.Bottom);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(top);
        root.Children.Add(functions);
        root.Children.Add(bottom);
        root.Children.Add(scroll);
        Content = root;

        _flashTimer.Tick += (_, _) => { _tick++; PaintLineKeys(); };
        AttachedToVisualTree += (_, _) => Subscribe(true);
        DetachedFromVisualTree += (_, _) => Subscribe(false);
    }

    private void Subscribe(bool on)
    {
        if (on)
        {
            Audio.VSCSLinesChanged += OnChanged;
            Audio.TransmittingChanged += OnChanged;
            Audio.MuteInputChanged += OnChanged;
            Audio.VSCSFrequenciesChanged += OnChanged;
            Network.ValidATCChanged += OnChanged;
            VoiceHost.StateChanged += OnChanged;
            VoiceEngine.Instance.Changed += OnEngineChanged;
            _flashTimer.Start();
            Rebuild();
        }
        else
        {
            Audio.VSCSLinesChanged -= OnChanged;
            Audio.TransmittingChanged -= OnChanged;
            Audio.MuteInputChanged -= OnChanged;
            Audio.VSCSFrequenciesChanged -= OnChanged;
            Network.ValidATCChanged -= OnChanged;
            VoiceHost.StateChanged -= OnChanged;
            VoiceEngine.Instance.Changed -= OnEngineChanged;
            Unwatch();
            _flashTimer.Stop();
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Rebuild);
    private void OnEngineChanged() => Dispatcher.UIThread.Post(Refresh);

    private void Unwatch()
    {
        foreach (var f in _watched)
        {
            f.TransmitChanged -= OnChanged;
            f.ReceiveChanged -= OnChanged;
            f.ReceivingChanged -= OnChanged;
            f.SpeakerChanged -= OnChanged;
        }
        _watched.Clear();
    }

    // ---------- 重建 ----------

    private void Rebuild()
    {
        Unwatch();
        _frequencies.Children.Clear();
        var list = Audio.VSCSFrequencies;
        var primary = list.FirstOrDefault();
        foreach (var f in list.OrderBy(f => f == primary ? 0 : 1).ThenBy(f => f.Name, StringComparer.Ordinal))
        {
            f.TransmitChanged += OnChanged;
            f.ReceiveChanged += OnChanged;
            f.ReceivingChanged += OnChanged;
            f.SpeakerChanged += OnChanged;
            _watched.Add(f);
            _frequencies.Children.Add(FrequencyModule(f, f == primary));
        }
        _frequencies.Children.Add(AddFrequencyKey());

        _lines.Children.Clear();
        _lineKeys.Clear();
        var lines = Audio.VSCSLines;
        foreach (var line in lines)
        {
            var key = LineKey(line);
            _lineKeys.Add((key, line));
            _lines.Children.Add(key);
        }
        if (lines.Count == 0)
            _lines.Children.Add(Label(Network.IsConnected ? "没有在线的管制席位" : "未连线", DimText, 12, margin: new Thickness(4, 8)));
        Refresh();
    }

    /// <summary>状态条、功能键、内话键颜色。</summary>
    private void Refresh()
    {
        var engine = VoiceEngine.Instance;
        var online = AFV.IsConnected;
        _status.Text = (online ? "语音已连接" : engine.IsConnecting ? "正在连接语音" : "语音未连接")
                       + (Network.IsConnected ? "    " + Network.Callsign : "");
        _status.Foreground = online ? Lit : engine.IsConnecting ? Amber : Alarm;
        _link.Text = online
            ? $"{(engine.Transport.Length > 0 ? engine.Transport : "—")}  {(engine.LatencyMs is { } ms ? $"延迟 {ms} 毫秒" : "")}"
            : VoiceHost.StatusText.Length > 0 ? VoiceHost.StatusText
            : Network.IsConnected ? "按“连接语音”连接语音服务器" : "连线 FSD 后自动连接语音（可在音频设置里关闭）";
        SetLamp(_txLamp, Audio.Transmitting);
        SetLamp(_rxLamp, Audio.VSCSFrequencies.Any(f => f.Receiving));
        SetKey(_ring, !_hot, enabled: true);
        SetKey(_override, _hot, enabled: true);
        SetKey(_release, false, enabled: Audio.VSCSLines.Any(l => l.State != VSCSLineStates.Closed));
        SetKey(_speaker, Audio.VSCSAllToSpeaker, enabled: true);
        SetKey(_mute, Audio.MuteInput, enabled: true, alarm: true);
        SetKey(_voice, online, enabled: Network.IsConnected && VoiceEngine.Available);
        if (_voice.Content is TextBlock voice) voice.Text = online || engine.IsConnecting ? "断开语音" : "连接语音";
        SetKey(_audio, false, enabled: true);
        PaintLineKeys();
    }

    // ---------- 地空 ----------

    private Control FrequencyModule(VSCSFrequency f, bool primary)
    {
        var transmitting = f.Transmit && Audio.Transmitting;
        var freq = Label(Conversions.FrequencyToString(f.Frequency), transmitting ? Amber : f.Receiving ? Lit : KeyText, 15, bold: true, mono: true);
        var name = Label(f.FriendlyName.Length > 0 ? f.FriendlyName : f.Name, DimText, 11);
        ToolTip.SetTip(name, f.Name);
        var enabled = Network.IsConnected;
        var keys = new UniformGrid
        {
            Rows = 1, Margin = new Thickness(0, 4, 0, 0),
            Children =
            {
                MiniKey("TX", f.Transmit, enabled, () => f.Transmit = !f.Transmit, "发射（同时接收）"),
                MiniKey("RX", f.Receive, enabled, () => f.Receive = !f.Receive, "接收"),
                MiniKey("耦合", f.CrossCouple, enabled, () => f.CrossCouple = !f.CrossCouple, "交叉耦合（须在发射）"),
            }
        };
        if (!primary) keys.Children.Add(MiniKey("删除", false, enabled, () => Audio.RemoveFrequency(f), "删除这个次要频率"));
        return new Border
        {
            Width = 196, Margin = new Thickness(3), Padding = new Thickness(6, 4), Background = KeyFill,
            BorderBrush = primary ? KeyText : KeyFrame, BorderThickness = new Thickness(1),
            Child = new StackPanel { Children = { freq, name, keys } }
        };
    }

    private Control AddFrequencyKey()
    {
        var key = new Button
        {
            Content = Label("+ 次要频率", KeyText, 12), Width = 104, Height = 74, Margin = new Thickness(3),
            Background = KeyFill, BorderBrush = KeyFrame, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Focusable = false, IsEnabled = Network.IsConnected
        };
        ToolTip.SetTip(key, "添加次要频率（配置包席位、在线管制员或自定义）");
        key.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner) _ = new AddFrequencyDialog().ShowDialog(owner);
        };
        return key;
    }

    // ---------- 内话 ----------

    private Button LineKey(VSCSLine line)
    {
        var atc = line.ATCInfo as NetworkATC;
        var freq = atc?.Frequencies.FirstOrDefault(f => f is > 0 and < 99998) is int fsd and > 0
            ? (100 + fsd / 1000m).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "";
        var state = line.State switch
        {
            VSCSLineStates.Inbound => line.Hot ? "强插来电" : "来电",
            VSCSLineStates.Outbound => line.Hot ? "强插中" : "振铃中",
            VSCSLineStates.Open => "通话中",
            _ => "",
        };
        var panel = new StackPanel
        {
            Spacing = 1,
            Children =
            {
                Label(line.Name.ToUpperInvariant(), KeyText, 12, bold: true, mono: true, center: true),
                Label(freq, DimText, 11, mono: true, center: true, dim: true),
                Label(state, DimText, 11, center: true, dim: true),
            }
        };
        var key = new Button
        {
            Content = panel, Width = 116, Height = 62, Margin = new Thickness(3), Padding = new Thickness(2),
            Background = KeyFill, BorderBrush = KeyFrame, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Focusable = false
        };
        ToolTip.SetTip(key, line.State switch
        {
            VSCSLineStates.Inbound => "来电：按下接听",
            VSCSLineStates.Outbound => "呼叫中：按下取消",
            VSCSLineStates.Open => "通话中：按下挂断（PTT3 / PTT4 讲话，通话中 PTT1 / PTT2 也发内话）",
            _ => _hot ? "强插：对方自动接通" : "振铃：等对方接听",
        });
        key.Click += (_, _) =>
        {
            switch (line.State)
            {
                case VSCSLineStates.Inbound: Audio.Answer(line); break;
                case VSCSLineStates.Outbound or VSCSLineStates.Open: Audio.HangUp(line); break;
                default:
                    Audio.Call(line, _hot);
                    _hot = false;
                    break;
            }
        };
        return key;
    }

    private void PaintLineKeys()
    {
        var fast = _tick % 2 == 0;      // 250 ms：来电快闪
        var slow = _tick / 2 % 2 == 0;  // 500 ms：去电慢闪
        foreach (var (key, line) in _lineKeys)
        {
            var (fill, text) = line.State switch
            {
                VSCSLineStates.Open => (Lit, LitText),
                VSCSLineStates.Inbound => fast ? (Lit, LitText) : (KeyFill, Lit),
                VSCSLineStates.Outbound => slow ? (Lit, LitText) : (KeyFill, Lit),
                _ => (KeyFill, KeyText),
            };
            key.Background = fill;
            if (key.Content is StackPanel panel)
                foreach (var t in panel.Children.OfType<TextBlock>())
                    t.Foreground = t.Tag as string == "dim" && fill == KeyFill ? DimText : text;
            key.IsEnabled = AFV.IsConnected || line.State != VSCSLineStates.Closed;
        }
    }

    // ---------- 控件 ----------

    private static Control Section(string text) => new Border
    {
        Margin = new Thickness(3, 8, 3, 2), BorderBrush = KeyFrame, BorderThickness = new Thickness(0, 0, 0, 1),
        Child = Label(text, DimText, 12, bold: true)
    };

    private static Border Rule() => new() { Height = 1, Background = KeyFrame, Margin = new Thickness(6, 0) };

    private static Button MiniKey(string text, bool lit, bool enabled, Action click, string tip)
    {
        var key = new Button
        {
            Content = Label(text, lit ? LitText : enabled ? KeyText : DimText, 11, center: true),
            Height = 24, MinHeight = 0, Margin = new Thickness(1), Padding = new Thickness(0),
            Background = lit ? Lit : KeyFill, BorderBrush = KeyFrame, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, Focusable = false, IsEnabled = enabled
        };
        ToolTip.SetTip(key, tip);
        key.Click += (_, _) => click();
        return key;
    }

    private static Button FunctionKey(string text, string tip, Action click)
    {
        var key = new Button
        {
            Content = Label(text, KeyText, 12, bold: true, center: true),
            Height = 34, Margin = new Thickness(2), Padding = new Thickness(2, 0), Background = KeyFill, BorderBrush = KeyFrame,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false
        };
        ToolTip.SetTip(key, tip);
        key.Click += (_, _) => click();
        return key;
    }

    private static void SetKey(Button key, bool lit, bool enabled, bool alarm = false)
    {
        key.IsEnabled = enabled;
        key.Background = lit ? alarm ? Alarm : Lit : KeyFill;
        if (key.Content is TextBlock t) t.Foreground = !enabled ? DimText : lit ? LitText : KeyText;
    }

    private static TextBlock Label(string text, IBrush brush, double size, bool bold = false, bool mono = false, bool center = false,
        bool dim = false, Thickness? margin = null)
    {
        var label = new TextBlock
        {
            Text = text, Foreground = brush, FontSize = size, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left, Tag = dim ? "dim" : null,
            Margin = margin ?? default
        };
        if (mono) label.FontFamily = Mono; // 频率、呼号用等宽字；中文用界面字体
        return label;
    }

    private static Border Lamp(string text) => new()
    {
        Width = 34, Height = 24, BorderBrush = KeyFrame, BorderThickness = new Thickness(1), Background = KeyFill,
        Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.Bold, Foreground = DimText,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
    };

    private static void SetLamp(Border lamp, bool on)
    {
        lamp.Background = on ? Lit : KeyFill;
        if (lamp.Child is TextBlock t) t.Foreground = on ? LitText : DimText;
    }
}
