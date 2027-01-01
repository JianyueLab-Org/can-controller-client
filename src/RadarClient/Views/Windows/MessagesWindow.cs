using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 消息窗口，照 CRC Messages Area（MessagesAreaContent / MainTabView / ChatTabView）：
/// 上方一排标签（选中高亮、有新消息用 Info 色、私聊页带关闭 ×），下方消息（“[HH:mm:ss] 内容”，按类型着色），
/// 最下面命令行（等宽字体）；外观用主题令牌，与其他子窗口一致；主页命令行左边是已选航空器框（跟随雷达 / 进程单上选中的航班，没选中为空）。Ctrl+Tab / Ctrl+Shift+Tab 切换，Ctrl+W 关闭私聊页。
/// 标题同 CRC：“消息 - 已连线：呼号” / “消息 - 未连线”。数据在 <see cref="MessageCenter"/>，关掉窗口不丢。
/// </summary>
public sealed class MessagesWindow : CrcToolWindow, IHostWindow
{
    private readonly WrapPanel _tabStrip = new() { Orientation = Orientation.Horizontal };
    private readonly SelectableTextBlock _text = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 2) };
    private readonly ScrollViewer _scroll;
    private readonly TextBox _commandLine = new();
    private readonly Border _aircraftBox;
    private readonly TextBlock _aircraft = new()
    {
        Foreground = Text, FontFamily = Mono, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(6, 0)
    };
    private CrcTab? _shown;
    private Key _selectKey = Key.Tab;

    public MessagesWindow() : base("消息", 640, 220, 200, 90)
    {
        var tabs = new Border { Margin = new Thickness(6, 0, 6, 0), Child = _tabStrip };
        DockPanel.SetDock(tabs, Dock.Top);

        _scroll = new ScrollViewer { Content = _text, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var log = new Border { Classes = { "inset" }, Margin = new Thickness(6, 0, 6, 0), CornerRadius = new CornerRadius(0, 4, 4, 4), Child = _scroll };
        _commandLine.Classes.Add("mono");
        _commandLine.PlaceholderText = "输入消息或命令（.开头）";
        _commandLine.AddHandler(KeyDownEvent, OnCommandKey, RoutingStrategies.Tunnel);

        _aircraftBox = new Border
        {
            Classes = { "inset" }, MinWidth = 70, Margin = new Thickness(0, 0, 6, 0), Child = _aircraft
        };
        DockPanel.SetDock(_aircraftBox, Dock.Left);
        var bottom = new DockPanel { Margin = new Thickness(6), Children = { _aircraftBox, _commandLine } };
        DockPanel.SetDock(bottom, Dock.Bottom);

        SetBody(new DockPanel { Children = { tabs, bottom, log } });

        MessageCenter.TabsChanged += OnTabsChanged;
        MessageCenter.EntryAdded += OnEntryAdded;
        MessageCenter.TabReset += OnTabReset;
        MessageCenter.SelectedAircraftChanged += OnAircraftChanged;
        CanFsd.StateChanged += OnConnection;
        ClientSettings.Applied += ApplySettings;
        Lang.Changed += OnLanguage;
        Opened += (_, _) => { MessageCenter.WindowShown(); FocusCommandLine(); };
        Activated += (_, _) => FocusCommandLine();
        Closed += (_, _) =>
        {
            MessageCenter.WindowVisible = false;
            MessageCenter.TabsChanged -= OnTabsChanged;
            MessageCenter.EntryAdded -= OnEntryAdded;
            MessageCenter.TabReset -= OnTabReset;
            MessageCenter.SelectedAircraftChanged -= OnAircraftChanged;
            CanFsd.StateChanged -= OnConnection;
            ClientSettings.Applied -= ApplySettings;
            Lang.Changed -= OnLanguage;
        };
        ApplySettings();
        UpdateTitle();
        OnAircraftChanged();
        OnTabsChanged();
    }

    public void Load(MainWindow owner) { }

    public void FocusCommandLine() => Dispatcher.UIThread.Post(() => _commandLine.Focus(), DispatcherPriority.Input);

    /// <summary>常规设置：字号、航空器选择键。</summary>
    private void ApplySettings()
    {
        _text.FontSize = _commandLine.FontSize = _aircraft.FontSize = Math.Clamp(ClientSettings.Current.MessagesFontSize, 8, 24);
        _selectKey = Enum.TryParse<Key>(ClientSettings.Current.AircraftSelectKey, out var key) && key != Key.None ? key : Key.Tab;
        ToolTip.SetTip(_aircraftBox, $"已选航空器（{new KeyBinding(_selectKey, KeyModifiers.None)} 选择，Esc 清除）");
    }

    private void OnLanguage() { if (_shown != null) Render(_shown); }

    private void OnConnection() => Dispatcher.UIThread.Post(UpdateTitle);

    /// <summary>CRC SetTitle。</summary>
    private void UpdateTitle() => SetTitle(CanFsd.State == CanFsdState.Connected
        ? "消息 - 已连线：" + (CanFsd.Current?.Callsign ?? "")
        : "消息 - 未连线");

    // ---------- 标签 ----------

    private void OnTabsChanged()
    {
        _tabStrip.Children.Clear();
        foreach (var tab in MessageCenter.Tabs) _tabStrip.Children.Add(TabHeader(tab));
        var selected = MessageCenter.Selected;
        _aircraftBox.IsVisible = selected.IsMain;
        if (selected != _shown)
        {
            _shown = selected;
            Render(selected);
        }
    }

    private Control TabHeader(CrcTab tab)
    {
        bool selected = tab == MessageCenter.Selected;
        var header = new TextBlock
        {
            Text = tab.Header,
            Padding = tab.IsMain ? new Thickness(12, 4, 12, 4) : new Thickness(12, 4, 5, 4),
            Foreground = tab.Waiting ? Info : selected ? Text : Muted,
            Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand)
        };
        header.PointerPressed += (_, e) =>
        {
            var p = e.GetCurrentPoint(header).Properties;
            if (p.IsMiddleButtonPressed && !tab.IsMain) MessageCenter.Close(tab);
            else if (p.IsLeftButtonPressed) { MessageCenter.Select(tab); FocusCommandLine(); }
            e.Handled = true;
        };
        var dock = new DockPanel();
        if (!tab.IsMain)
        {
            var close = new TextBlock
            {
                Text = "✕", FontSize = 8, Foreground = Muted, Padding = new Thickness(2, 1, 2, 0), Margin = new Thickness(3, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand)
            };
            close.PointerEntered += (_, _) => close.Foreground = Danger;
            close.PointerExited += (_, _) => close.Foreground = Muted;
            close.PointerPressed += (_, e) => { MessageCenter.Close(tab); e.Handled = true; };
            DockPanel.SetDock(close, Dock.Right);
            dock.Children.Add(close);
        }
        dock.Children.Add(header);
        var border = new Border
        {
            BorderThickness = new Thickness(1, 1, 1, 0), BorderBrush = selected ? Line : Brushes.Transparent,
            CornerRadius = new CornerRadius(4, 4, 0, 0), Margin = new Thickness(0, 0, 2, 0),
            Background = selected ? Surface : Brushes.Transparent, Child = dock
        };
        if (!selected)
        {
            border.PointerEntered += (_, _) => border.Background = Hover;
            border.PointerExited += (_, _) => border.Background = Brushes.Transparent;
        }
        return border;
    }

    // ---------- 消息 ----------

    private void OnEntryAdded(CrcTab tab, CrcMessage entry)
    {
        if (tab != _shown) return;
        Append(entry);
        ScrollToEnd();
    }

    private void OnTabReset(CrcTab tab)
    {
        if (tab == _shown) Render(tab);
    }

    private void Render(CrcTab tab)
    {
        _text.Inlines!.Clear();
        foreach (var e in tab.Entries) Append(e);
        ScrollToEnd();
    }

    private void Append(CrcMessage e)
    {
        var inlines = _text.Inlines!;
        if (inlines.Count > 0) inlines.Add(new LineBreak());
        // 只翻译程序自己的提示，收发的消息原样显示
        bool own = e.Type is CrcMessageType.Error || e.Type is CrcMessageType.Info && !e.Text.StartsWith("Private message", StringComparison.Ordinal);
        inlines.Add(new Run($"[{e.Time:HH:mm:ss}] {(own ? Lang.T(e.Text) : e.Text)}") { Foreground = e.Brush });
    }

    private void ScrollToEnd() => Dispatcher.UIThread.Post(() => _scroll.ScrollToEnd(), DispatcherPriority.Background);

    // ---------- 命令行 ----------

    private void OnAircraftChanged() => _aircraft.Text = MessageCenter.SelectedAircraft;

    private void OnCommandKey(object? sender, KeyEventArgs e)
    {
        var tab = MessageCenter.Selected;
        // CRC 航空器选择键（默认 Tab，设置 → 常规），只在主页
        if (tab.IsMain && e.Key == _selectKey && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if ((_commandLine.Text ?? "").TrimStart().StartsWith('.'))
            {
                var command = _commandLine.Text ?? "";
                _commandLine.Text = "";
                MessageCenter.ProcessWithAircraft(tab, command);
            }
            else if (MessageCenter.SelectAircraft(_commandLine.Text ?? "")) _commandLine.Text = "";
            return;
        }
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                var text = _commandLine.Text ?? "";
                _commandLine.Text = "";
                MessageCenter.Process(tab, text);
                break;
            case Key.Tab when e.KeyModifiers == KeyModifiers.Control:
                e.Handled = true;
                MessageCenter.SelectNext(1);
                break;
            case Key.Tab when e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift):
                e.Handled = true;
                MessageCenter.SelectNext(-1);
                break;
            case Key.Tab when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;
                if (ClientSettings.Current.TabKeyClosesMessages) Close();
                break;
            case Key.W when e.KeyModifiers == KeyModifiers.Control:
                e.Handled = true;
                MessageCenter.Close(tab);
                break;
            case Key.Escape:
                // CRC HandleClearKey：先清命令行，再清已选航空器
                e.Handled = true;
                if (!string.IsNullOrEmpty(_commandLine.Text)) _commandLine.Text = "";
                else if (MessageCenter.SelectedAircraft.Length > 0) MessageCenter.SetSelectedAircraft("");
                break;
        }
    }
}
