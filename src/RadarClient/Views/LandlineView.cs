using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadarClient.Voice;
using RadarClient.Views.Windows;
using vatsys;

namespace RadarClient.Views;

/// <summary>
/// Landline（高级语音面板）：地空频率 + 内话，外观照 FAA TRACON / 塔台语音交换触摸屏的实物照片（用户提供）：
/// 黑底、深蓝方键、橙字，选中时键的下沿亮绿条（告警为红条）。缩写 TX / RX / IA / CA / OVR / REL 保留，其余用中文。
/// 与语音开关（简易面板，只有频率、没有内话）互相替代，两者同时只开一个（用户要求）。
/// <list type="bullet">
/// <item>左：每个频率一行（频率、TX 选择、RX 选择、XC 耦合、删除），数据都是 Audio.VSCSFrequencies。∧ / ∨ 或滚轮翻行。</item>
/// <item>右上：拨号显示、来电显示。中：拨号盘，号码是对方的主频率（121.750 拨 121750，可只拨开头几位）或 CAN ID。</item>
/// <item>右：直通键（DA），每个在线管制席位一键；来电整键快闪，去电绿条慢闪，通话绿条常亮。</item>
/// <item>最右：功能键。IA 拨号、CA 应答、OVR 强插（对方自动接通，只对下一次呼叫有效）、扬声器、静音、语音、音频设置、REL 释放。</item>
/// </list>
/// 键只在频率 / 线路的数目变化时重建，其余只改颜色和文字（按住键时收到话音不会丢掉这次点击）。
/// PTT1 / PTT2 发地空（内话接通时发内话），PTT3 / PTT4 发内话。
/// </summary>
public class LandlineView : UserControl
{
    // 触摸屏配色：与界面主题无关
    private static readonly IBrush Screen = Rgb(0x05, 0x07, 0x0B);
    private static readonly IBrush KeyFill = Rgb(0x1B, 0x2B, 0x49);
    private static readonly IBrush KeyHeld = Rgb(0x2D, 0x45, 0x70);
    private static readonly IBrush KeyFrame = Rgb(0x34, 0x49, 0x70);
    private static readonly IBrush KeyText = Rgb(0xF2, 0x9A, 0x3C);
    private static readonly IBrush DimText = Rgb(0x8F, 0x68, 0x3E);
    private static readonly IBrush Lit = Rgb(0x35, 0xB4, 0x2C);
    private static readonly IBrush Alarm = Rgb(0xE8, 0x30, 0x2A);
    private static readonly IBrush Dark = Rgb(0, 0, 0);
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private const double KeyWidth = 56, KeyHeight = 52, LineKeyWidth = 84;
    private const int MaxDigits = 10;

    private readonly StackPanel _frequencies = new();
    private readonly WrapPanel _lines = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _noLines = Text("", DimText, 12);
    private readonly TextBlock _dialDisplay = Text("", KeyText, 15, mono: true), _callerDisplay = Text("", KeyText, 15, mono: true);
    private readonly TextBlock _status = Text("", KeyText, 13, bold: true), _link = Text("", DimText, 11, wrap: true);
    private readonly TouchKey _txLamp, _rxLamp, _add;
    private readonly TouchKey _dial, _answer, _override, _speaker, _mute, _voice, _audio, _release;
    private readonly List<TouchKey> _digits = new();
    private readonly DispatcherTimer _flashTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly List<FrequencyRow> _rows = new();
    private readonly List<(TouchKey Key, VSCSLine Line)> _lineKeys = new();
    private int _tick;
    private bool _hot, _dialing;
    private string _number = "", _notice = "", _lastCaller = "";

    private sealed record FrequencyRow(VSCSFrequency Frequency, TouchKey Name, TouchKey Tx, TouchKey Rx, TouchKey Couple, TouchKey? Delete);

    /// <summary>点“音频设置”。</summary>
    public event EventHandler? DevicesRequested;

    public LandlineView()
    {
        Background = Screen;

        // ---------- 左：地空频率 ----------
        var radioScroll = Scroller(_frequencies);
        _txLamp = new TouchKey(KeyWidth, 34, "TX") { Focusable = false, IsHitTestVisible = false };
        _rxLamp = new TouchKey(KeyWidth, 34, "RX") { Focusable = false, IsHitTestVisible = false };
        _add = new TouchKey(96, 34, "添加频率") { Pressed = AddFrequency };
        ToolTip.SetTip(_add, "添加次要频率（配置包席位、在线管制员或自定义）");
        var radioHeader = Row(_add, _txLamp, _rxLamp,
            ScrollKey("∧", "上翻频率", radioScroll, -1), ScrollKey("∨", "下翻频率", radioScroll, 1));

        // ---------- 右上：拨号 / 来电显示 ----------
        var displays = new StackPanel { Children = { Display(_dialDisplay, "拨号显示"), Display(_callerDisplay, "来电显示") } };

        // ---------- 中：拨号盘 ----------
        var pad = new WrapPanel { Width = 3 * (KeyWidth + 2), HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (letters, digit) in new[]
                 {
                     ("", "1"), ("ABC", "2"), ("DEF", "3"), ("GHI", "4"), ("JKL", "5"), ("MNO", "6"),
                     ("PQRS", "7"), ("TUV", "8"), ("WXYZ", "9"), ("退格", "*"), ("", "0"), ("拨出", "#")
                 })
        {
            var key = new TouchKey(KeyWidth, KeyHeight, letters, digit) { Pressed = () => PressDigit(digit) };
            if (digit == "*") ToolTip.SetTip(key, "删去最后一位");
            if (digit == "#") ToolTip.SetTip(key, "拨出");
            _digits.Add(key);
            pad.Children.Add(key);
        }
        var info = new StackPanel { Width = pad.Width - 6, Margin = new Thickness(3, 8, 3, 0), Spacing = 3, HorizontalAlignment = HorizontalAlignment.Left, Children = { _status, _link } };
        var middle = new StackPanel { Children = { pad, info } };

        // ---------- 右：直通键 ----------
        var lineScroll = Scroller(new StackPanel { Children = { _noLines, _lines } });
        _noLines.Margin = new Thickness(4, 8);

        // ---------- 最右：功能键 ----------
        _dial = Function("IA", "拨号", "拨号呼叫：输入对方主频率（121.750 拨 121750）或 CAN ID，再按一次 IA 或 # 拨出", PressDial);
        _answer = Function("CA", "应答", "接听最先响的来电", () =>
        {
            if (Audio.VSCSLines.FirstOrDefault(l => l.State == VSCSLineStates.Inbound) is { } line) Audio.Answer(line);
        });
        _override = Function("OVR", "强插", "强插：对方自动接通，只对下一次呼叫有效；再按取消", () => { _hot = !_hot; Refresh(); });
        _speaker = Function("扬声器", "", "声音改走扬声器（关 = 耳机），设备在音频设置里选", () =>
        {
            Audio.VSCSAllToSpeaker = !Audio.VSCSAllToSpeaker;
            _ = VoiceEngine.Instance.ApplyOutputAsync();
            Refresh();
        });
        _mute = Function("静音", "", "麦克风静音：任何 PTT 都不发", () => Audio.MuteInput = !Audio.MuteInput);
        _voice = Function("语音", "连接", "连接 / 断开语音服务器（与 FSD 同一个 CAN 账号）", () =>
        {
            var engine = VoiceEngine.Instance;
            _ = engine.IsConnected || engine.IsConnecting ? engine.DisconnectAsync() : engine.ConnectAsync();
        });
        _audio = Function("音频", "设置", "设备、音量、降噪、麦克风校准", () => DevicesRequested?.Invoke(this, EventArgs.Empty));
        _release = Function("REL", "释放", "挂断所有内话线路，清除拨号", () =>
        {
            foreach (var line in Audio.VSCSLines.Where(l => l.State != VSCSLineStates.Closed)) Audio.HangUp(line);
            EndDial("");
            _hot = false;
            Refresh();
        });
        var functions = new StackPanel { Children = { _dial, _answer, _override, _speaker, _mute, _voice, _audio, _release } };

        var root = new Grid
        {
            Margin = new Thickness(8),
            RowDefinitions = new RowDefinitions("Auto,*"),
            ColumnDefinitions = new ColumnDefinitions("332,12,Auto,12,*,8,Auto")
        };
        Place(root, radioHeader, 0, 0);
        Place(root, displays, 0, 2, 5);
        Place(root, radioScroll, 1, 0);
        Place(root, middle, 1, 2);
        Place(root, lineScroll, 1, 4);
        Place(root, functions, 1, 6);
        Content = root;

        _flashTimer.Tick += (_, _) => { _tick++; PaintLines(); };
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
            Refresh();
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
            ClearRows();
            _flashTimer.Stop();
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Refresh);
    private void OnEngineChanged() => Dispatcher.UIThread.Post(Refresh);

    // ---------- 刷新 ----------

    private void Refresh()
    {
        if (!_flashTimer.IsEnabled) return; // 已从界面移除，还有排队中的刷新
        SyncRows();
        SyncLineKeys();

        var engine = VoiceEngine.Instance;
        var online = AFV.IsConnected;
        var connected = Network.IsConnected;
        _status.Text = online ? "语音已连接" : engine.IsConnecting ? "正在连接语音" : "语音未连接";
        _status.Foreground = online ? Lit : engine.IsConnecting ? KeyText : Alarm;
        _link.Text = online
            ? $"{Network.Callsign}\n{(engine.Transport.Length > 0 ? engine.Transport : "—")}{(engine.LatencyMs is { } ms ? $"  延迟 {ms} 毫秒" : "")}"
              + (VoiceHost.StatusText.Length > 0 ? "\n" + VoiceHost.StatusText : "")
            : VoiceHost.StatusText.Length > 0 ? VoiceHost.StatusText
            : connected ? "按“语音 连接”连接语音服务器" : "连线 FSD 后自动连接语音（可在 设置 → 常规 里关闭）";

        foreach (var row in _rows)
        {
            var f = row.Frequency;
            row.Name.Bar = f.Transmit && Audio.Transmitting ? Alarm : f.Receiving ? Lit : null;
            row.Tx.Bar = f.Transmit ? Lit : null;
            row.Rx.Bar = f.Receive ? Lit : null;
            row.Couple.Bar = f.CrossCouple ? Lit : null;
            foreach (var key in new[] { row.Rx, row.Delete }) key?.SetEnabled(connected);
            foreach (var key in new[] { row.Tx, row.Couple }) key.SetEnabled(connected && !Network.IsObserver); // 观察员只能收听
        }
        _add.SetEnabled(connected);
        _txLamp.Bar = Audio.Transmitting ? Alarm : null;
        _rxLamp.Bar = Audio.VSCSFrequencies.Any(f => f.Receiving) ? Lit : null;

        var lines = Audio.VSCSLines;
        var mayCall = online && !Network.IsObserver;
        foreach (var key in _digits) key.SetEnabled(mayCall);
        _dial.SetEnabled(mayCall);
        _dial.Bar = _dialing ? Lit : null;
        _answer.SetEnabled(lines.Any(l => l.State == VSCSLineStates.Inbound));
        _override.SetEnabled(mayCall);
        _override.Bar = _hot ? Alarm : null;
        _speaker.Bar = Audio.VSCSAllToSpeaker ? Lit : null;
        _mute.Bar = Audio.MuteInput ? Alarm : null;
        _voice.SetEnabled(connected && VoiceEngine.Available);
        _voice.Bar = online ? Lit : null;
        _voice.SetText(1, online || engine.IsConnecting ? "断开" : "连接");
        _release.SetEnabled(_dialing || _hot || lines.Any(l => l.State != VSCSLineStates.Closed));

        if (lines.FirstOrDefault(l => l.State == VSCSLineStates.Inbound) is { } caller) _lastCaller = caller.Name.ToUpperInvariant();
        _callerDisplay.Text = _lastCaller;
        _dialDisplay.Text = _notice.Length > 0 ? _notice : _dialing && _number.Length == 0 ? "_" : _number;
        PaintLines();
    }

    // ---------- 地空 ----------

    private void ClearRows()
    {
        foreach (var f in _rows.Select(r => r.Frequency))
        {
            f.TransmitChanged -= OnChanged;
            f.ReceiveChanged -= OnChanged;
            f.ReceivingChanged -= OnChanged;
            f.SpeakerChanged -= OnChanged;
        }
        _rows.Clear();
        _frequencies.Children.Clear();
    }

    private void SyncRows()
    {
        var all = Audio.VSCSFrequencies;
        var primary = all.FirstOrDefault();
        var list = all.OrderBy(f => f == primary ? 0 : 1).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
        if (_rows.Select(r => r.Frequency).SequenceEqual(list)) return;
        ClearRows();
        foreach (var f in list)
        {
            f.TransmitChanged += OnChanged;
            f.ReceiveChanged += OnChanged;
            f.ReceivingChanged += OnChanged;
            f.SpeakerChanged += OnChanged;
            var name = new TouchKey(96, KeyHeight, f.Name, (f.Frequency / 1000000m).ToString("0.000", CultureInfo.InvariantCulture)) { Passive = true };
            name.Style(0, 10, DimText);
            name.Style(1, 15, KeyText);
            ToolTip.SetTip(name, (f.FriendlyName.Length > 0 ? f.FriendlyName : f.Name) + "\n绿条：正在收到话音；红条：正在发射");
            var row = new FrequencyRow(f, name,
                Mini("TX", "选择", "发射（同时接收）", () => f.Transmit = !f.Transmit),
                Mini("RX", "选择", "接收", () => f.Receive = !f.Receive),
                Mini("XC", "耦合", "Cross-couple 交叉耦合：把这个频率和其他打开 XC 的频率连在一起，一个频率上收到的话音会转发到其他频率（须先打开 TX）", () => f.CrossCouple = !f.CrossCouple),
                f == primary ? null : Mini("删除", "", "删除这个次要频率", () => Audio.RemoveFrequency(f)));
            _rows.Add(row);
            var panel = Row(row.Name, row.Tx, row.Rx, row.Couple);
            if (row.Delete != null) panel.Children.Add(row.Delete);
            _frequencies.Children.Add(panel);
        }
    }

    private void AddFrequency()
    {
        if (TopLevel.GetTopLevel(this) is Window owner) _ = new AddFrequencyDialog().ShowDialog(owner);
    }

    // ---------- 拨号 ----------

    private void PressDial()
    {
        if (_dialing && _number.Length > 0) { DialNumber(); return; }
        _dialing = !_dialing;
        _number = _notice = "";
        Refresh();
    }

    private void PressDigit(string digit)
    {
        if (digit == "#") { DialNumber(); return; }
        _notice = "";
        _dialing = true;
        if (digit == "*") _number = _number.Length > 0 ? _number[..^1] : "";
        else if (_number.Length < MaxDigits) _number += digit;
        Refresh();
    }

    private void EndDial(string notice)
    {
        _dialing = false;
        _number = "";
        _notice = notice;
    }

    private void DialNumber()
    {
        if (_number.Length == 0) return;
        var found = MatchNumber(_number, Audio.VSCSLines, l => PrimaryKhz(l)?.ToString(CultureInfo.InvariantCulture) ?? "",
            l => l.Cid.Length > 0 ? l.Cid : VoiceEngine.Instance.CidOf(l.Name));
        if (found.Count == 1)
        {
            var line = found[0];
            var idle = line.State == VSCSLineStates.Closed;
            EndDial(idle ? line.Name.ToUpperInvariant() : $"{line.Name.ToUpperInvariant()} 占线");
            if (idle) PlaceCall(line);
        }
        else EndDial(found.Count == 0 ? $"{_number} 无此席位" : $"{_number} 有 {found.Count} 个席位");
        Refresh();
    }

    /// <summary>按号码找席位：先比 CAN ID（完全相同），再比主频率（千赫，至少 3 位，开头相同；完全相同的优先）。</summary>
    internal static List<T> MatchNumber<T>(string number, IEnumerable<T> lines, Func<T, string> frequency, Func<T, string> cid)
    {
        var all = lines.ToList();
        var found = all.Where(l => cid(l) == number).ToList();
        if (found.Count == 0) found = all.Where(l => frequency(l) == number).ToList();
        if (found.Count == 0 && number.Length >= 3) found = all.Where(l => frequency(l).StartsWith(number, StringComparison.Ordinal)).ToList();
        return found;
    }

    private static int? PrimaryKhz(VSCSLine line) =>
        (line.ATCInfo as NetworkATC)?.Frequencies.FirstOrDefault(f => f is > 0 and < 99998) is int fsd and > 0 ? 100000 + fsd : null;

    private void PlaceCall(VSCSLine line)
    {
        Audio.Call(line, _hot);
        _hot = false;
        if (Network.IsObserver) EndDial("观察员不能拨号");
    }

    // ---------- 直通键 ----------

    private void SyncLineKeys()
    {
        var lines = Audio.VSCSLines;
        _noLines.IsVisible = lines.Count == 0;
        _noLines.Text = Network.IsConnected ? "没有在线的管制席位" : "未连线";
        if (_lineKeys.Select(k => k.Line).SequenceEqual(lines)) return;
        _lines.Children.Clear();
        _lineKeys.Clear();
        foreach (var line in lines)
        {
            // ZSSS_APP 分两行：ZSSS / APP
            var name = line.Name.ToUpperInvariant();
            var cut = name.LastIndexOf('_');
            var key = new TouchKey(LineKeyWidth, 60, cut > 0 ? name[..cut] : name, cut > 0 ? name[(cut + 1)..] : "", " ") { Pressed = () => PressLine(line) };
            key.Style(2, 10, DimText);
            _lineKeys.Add((key, line));
            _lines.Children.Add(key);
        }
    }

    private void PressLine(VSCSLine line)
    {
        switch (line.State)
        {
            case VSCSLineStates.Inbound: Audio.Answer(line); break;
            case VSCSLineStates.Outbound or VSCSLineStates.Open: Audio.HangUp(line); break;
            default:
                EndDial("");
                PlaceCall(line);
                Refresh();
                break;
        }
    }

    private void PaintLines()
    {
        var fast = _tick % 2 == 0;      // 250 ms：来电快闪
        var slow = _tick / 2 % 2 == 0;  // 500 ms：去电慢闪
        foreach (var (key, line) in _lineKeys)
        {
            key.SetEnabled(AFV.IsConnected && !Network.IsObserver || line.State != VSCSLineStates.Closed);
            key.Inverted = line.State == VSCSLineStates.Inbound && fast;
            key.Bar = line.State == VSCSLineStates.Open || line.State == VSCSLineStates.Outbound && slow ? Lit : null;
            key.SetText(2, line.State switch
            {
                VSCSLineStates.Inbound => "来电",
                VSCSLineStates.Outbound => line.Hot ? "强插中" : "振铃中",
                VSCSLineStates.Open => "通话中",
                _ => PrimaryKhz(line) is { } khz ? (khz / 1000m).ToString("0.000", CultureInfo.InvariantCulture) : "",
            });
            var tip = line.Name + "\n" + line.State switch
            {
                VSCSLineStates.Inbound => "来电：按下接听",
                VSCSLineStates.Outbound => "呼叫中：按下取消",
                VSCSLineStates.Open => "通话中：按下挂断（PTT3 / PTT4 讲话，通话中 PTT1 / PTT2 也发内话）",
                _ => _hot ? "强插：对方自动接通" : "按下呼叫，等对方接听",
            };
            if (ToolTip.GetTip(key) as string != tip) ToolTip.SetTip(key, tip);
        }
        _answer.Inverted = _lineKeys.Any(k => k.Line.State == VSCSLineStates.Inbound) && fast;
    }

    // ---------- 控件 ----------

    private static IBrush Rgb(byte r, byte g, byte b) => new SolidColorBrush(Color.FromRgb(r, g, b)).ToImmutable();

    private static void Place(Grid grid, Control child, int row, int column, int span = 1)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        Grid.SetColumnSpan(child, span);
        if (row == 0) child.Margin = new Thickness(0, 0, 0, 8);
        grid.Children.Add(child);
    }

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        row.Children.AddRange(children);
        return row;
    }

    private static ScrollViewer Scroller(Control content) => new()
    {
        Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static TouchKey ScrollKey(string text, string tip, ScrollViewer target, int direction)
    {
        var key = new TouchKey(36, 34, text)
        {
            Pressed = () => target.Offset = target.Offset.WithY(Math.Clamp(target.Offset.Y + direction * (KeyHeight + 2), 0,
                Math.Max(0, target.Extent.Height - target.Viewport.Height)))
        };
        ToolTip.SetTip(key, tip);
        return key;
    }

    private static TouchKey Mini(string first, string second, string tip, Action click)
    {
        var key = new TouchKey(KeyWidth, KeyHeight, first, second) { Pressed = click };
        ToolTip.SetTip(key, tip);
        return key;
    }

    private static TouchKey Function(string first, string second, string tip, Action click)
    {
        var key = new TouchKey(68, KeyHeight, first, second) { Pressed = click };
        ToolTip.SetTip(key, tip);
        return key;
    }

    /// <summary>右上角的一行显示：蓝底右对齐的内容 + 黑底标题（照片里的 IA DISPLAY / CALLER ID）。</summary>
    private static Control Display(TextBlock value, string title)
    {
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        var label = Text(title, KeyText, 13, bold: true);
        label.Width = 68;
        label.VerticalAlignment = VerticalAlignment.Center;
        var dock = new DockPanel { Height = 24, Margin = new Thickness(1) };
        DockPanel.SetDock(label, Dock.Right);
        dock.Children.Add(label);
        dock.Children.Add(new Border { Background = KeyFill, Padding = new Thickness(6, 0), Margin = new Thickness(0, 0, 8, 0), Child = value });
        return dock;
    }

    private static TextBlock Text(string text, IBrush brush, double size, bool bold = false, bool mono = false, bool wrap = false)
    {
        var block = new TextBlock
        {
            Text = text, Foreground = brush, FontSize = size, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap
        };
        if (mono) block.FontFamily = Mono;
        return block;
    }

    /// <summary>触摸屏方键：几行居中的文字，下沿一条指示灯。自带模板，不受界面主题的悬停 / 禁用样式影响。</summary>
    private sealed class TouchKey : Button
    {
        private readonly Border _face;
        private readonly Border _bar = new() { Height = 7, Margin = new Thickness(9, 0, 9, 3), VerticalAlignment = VerticalAlignment.Bottom };
        private readonly List<(TextBlock Block, IBrush Brush)> _texts = new();
        private bool _inverted;

        // 不用主题里的 Button 样式
        protected override Type StyleKeyOverride => typeof(TouchKey);

        public Action? Pressed { get; init; }

        /// <summary>只显示、按下没有反应（频率名）。</summary>
        public bool Passive { get; init; }

        public TouchKey(double width, double height, params string[] texts)
        {
            Width = width;
            Height = height;
            Margin = new Thickness(1);
            Focusable = false;
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            // 高键给下沿的指示灯留位置
            if (height > 40) stack.Margin = new Thickness(2, 0, 2, 8);
            foreach (var text in texts.Where(t => t.Length > 0))
            {
                var block = Text(text, KeyText, 13, bold: true);
                block.HorizontalAlignment = HorizontalAlignment.Center;
                _texts.Add((block, KeyText));
                stack.Children.Add(block);
            }
            if (height <= 40) { _bar.Height = 4; _bar.Margin = new Thickness(6, 0, 6, 2); }
            _face = new Border
            {
                Background = KeyFill, BorderBrush = KeyFrame, BorderThickness = new Thickness(1), ClipToBounds = true,
                Child = new Panel { Children = { stack, _bar } }
            };
            Template = new FuncControlTemplate<TouchKey>((key, _) => key._face);
        }

        /// <summary>指示灯颜色，null = 灭。</summary>
        public IBrush? Bar { set => _bar.Background = value; }

        /// <summary>整键反色（来电闪烁）。</summary>
        public bool Inverted
        {
            set
            {
                if (_inverted == value) return;
                _inverted = value;
                Paint();
            }
        }

        public void SetText(int index, string text)
        {
            if (index < _texts.Count && _texts[index].Block.Text != text) _texts[index].Block.Text = text;
        }

        public void Style(int index, double size, IBrush brush)
        {
            if (index >= _texts.Count) return;
            _texts[index].Block.FontSize = size;
            _texts[index] = (_texts[index].Block, brush);
            Paint();
        }

        public void SetEnabled(bool enabled)
        {
            if (IsEnabled == enabled) return;
            IsEnabled = enabled;
            Paint();
        }

        private void Paint()
        {
            _face.Background = _inverted ? KeyText : IsPressed && !Passive ? KeyHeld : KeyFill;
            foreach (var (block, brush) in _texts) block.Foreground = _inverted ? Dark : IsEnabled ? brush : DimText;
        }

        protected override void OnClick()
        {
            base.OnClick();
            Pressed?.Invoke();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsPressedProperty && _face != null) Paint();
        }
    }
}
