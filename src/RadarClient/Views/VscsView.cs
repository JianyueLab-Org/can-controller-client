using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views;

/// <summary>
/// VSCS 面板，移植自 vatSys VSCSControlDX（原为 Direct2D 自绘）：
/// 左侧频率按钮（按列排，超出高度换列）→ 菜单按钮列（设置 / 协调 / 文字 / 合并）→ 当前页面。
/// 页面：设置（设备、扬声器、加 / 删频率、监听 ATIS、静音）、协调（内话热线 / 冷线）、监听、直接文字、频率配置（空闲 / 接收 / 发射 / 删除）。
/// 按钮 80×60、四周 3 像素间距，按下时下凹，松开时执行（只响应左键，与 vatSys 相同）；线路呼入 / 呼出时 500 ms 闪烁。
/// 页面内容可横向滚动（窗口底部滚动条或滚轮，步长 40）。
/// 外观按用户要求用 can-client-ui 的主题（扁平、圆角、主题色令牌），不用 vatSys 的灰色凸起按钮；布局与按钮逻辑仍照 vatSys。
/// 目前不连接任何服务器：频率和内话线路为空，需要服务器的按钮显示为不可用。
/// </summary>
public class VscsView : Panel
{
    public enum PageTypes
    {
        Setup, SetupAddFreq, SetupEditFreq, SetupSelectEditFreq, SetupSelectAddFreq, SetupRemoveFreq,
        Coord, Monitor, DirectText, FreqConfig,
    }

    private enum Action
    {
        PageSetup, PageCoord, PageDirectText, PageMonitor, Freq, Line, Clear, Setup, Group, SetupDevices,
        SetupSelectFreq, SpeakerAll, SpeakerTones, MuteInput, FreqIdle, FreqRecv, FreqTrans, FreqRemove, MonitorAtis,
    }

    private sealed record Clickspot(Rect Area, Action Type, object? Id = null, object? Value = null);

    private static readonly Size ButtonSize = new(80, 60);
    private const double Pad = 3; // vatSys buttonPadding = new Padding(3)

    private readonly List<Clickspot> _clickspots = [];
    private readonly Surface _surface;

    /// <summary>按钮层：铺满面板、在文字页 / 加频率面板之下，绘制交给 VscsView。</summary>
    private sealed class Surface(VscsView owner) : Control
    {
        public override void Render(DrawingContext ctx) => owner.RenderSurface(ctx);
    }
    private readonly DispatcherTimer _flashTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _flash;
    private bool _mouseDown;
    private Point _mouseDownLocation;
    private bool _controlLockout;
    private VSCSFrequency? _selectedFrequency;
    private PageTypes _page = PageTypes.Coord;
    private PageTypes _previousPage = PageTypes.Coord;
    private int _scrollValue;
    private int _paintedPageRight;
    private double _paintOffset; // 当前绘制的横向平移（滚动页面时为 -滚动值），用于判断按下的是哪个按钮

    // 直接文字页（vatSys insetPanel1 / textHistoryBox / textMessageBox / textSendButton / textScrollBar）
    private readonly Border _textPanel;
    private readonly TextBox _textHistory;
    private readonly TextBox _textMessage;
    private readonly Button _textSend;
    private int _textPanelStartCol = -1;

    // 加 / 改频率面板（vatSys addFreqPanel）
    private readonly Grid _addFreqPanel;
    private readonly ComboBox _addFreqName;
    private readonly CheckBox _addFreqGroup;
    private readonly TextBox _addFreqValue;
    private readonly TextBlock _addFreqError;
    private readonly Button _addFreqConfirm;
    private int _addPanelStartCol = -1;

    private readonly Typeface _fontSmall;
    private readonly Typeface _fontVerySmall;
    private const double FontSmallSize = 13;     // vatSys 为 Terminus 16px（eurofont_winsml）；这里用界面字体
    private const double FontVerySmallSize = 11; // vatSys 为 Terminus 14px（eurofont_winverysml）

    /// <summary>页面宽度变化（窗口据此配置横向滚动条）。</summary>
    public event EventHandler? PageWidthUpdated;

    /// <summary>点“设备”（vatSys 打开音频设置窗口）。</summary>
    public event EventHandler? DevicesRequested;

    public VscsView()
    {
        ClipToBounds = true;
        Focusable = true;
        Background = Brushes.Transparent; // 没有背景的面板收不到鼠标
        var family = Application.Current?.TryFindResource("Font.UI", out var f) == true && f is FontFamily ff ? ff : FontFamily.Default;
        _fontSmall = new Typeface(family, FontStyle.Normal, FontWeight.SemiBold);
        _fontVerySmall = new Typeface(family, FontStyle.Normal, FontWeight.Normal);

        _textHistory = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
            Classes = { "wtext" },
        };
        _textPanel = new Border { Classes = { "inset" }, Child = _textHistory, IsVisible = false };
        _textMessage = new TextBox { Classes = { "wfield" }, IsVisible = false, IsEnabled = false };
        _textSend = new Button { Content = "发送", Classes = { "wbutton" }, Width = 73, Height = 25, IsVisible = false, IsEnabled = false };
        _textSend.Click += (_, _) => SendTextMessage();
        _textMessage.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) SendTextMessage();
        };

        _addFreqName = new ComboBox { Classes = { "wcombo" }, Width = 150, Height = 25, IsEditable = true, VerticalAlignment = VerticalAlignment.Center };
        _addFreqGroup = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        // 配置包和在线管制员里都找不到的席位，填频率即可自定义（如 118.100）。
        _addFreqValue = new TextBox { Classes = { "wfield" }, Width = 150, Height = 25, PlaceholderText = "自动（席位频率）", VerticalAlignment = VerticalAlignment.Center };
        _addFreqError = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 240, IsVisible = false };
        _addFreqError.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Brush.Danger"));
        _addFreqName.SelectionChanged += (_, _) => ShowKnownFrequency();
        _addFreqName.KeyUp += (_, _) => ShowKnownFrequency();
        _addFreqValue.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; AddFreqConfirm(); } };
        _addFreqName.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; AddFreqConfirm(); } };
        _addFreqConfirm = new Button { Content = "添加", Classes = { "wbutton" }, Width = 80, Height = 28, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", Classes = { "wbutton" }, Width = 80, Height = 28 };
        _addFreqConfirm.Click += (_, _) => AddFreqConfirm();
        cancel.Click += (_, _) => Page = _previousPage;
        _addFreqPanel = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"),
            ColumnSpacing = 6, RowSpacing = 6, IsVisible = false,
        };
        AddCell(_addFreqPanel, new TextBlock { Text = "呼号", VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right }, 0, 0);
        AddCell(_addFreqPanel, _addFreqName, 0, 1);
        AddCell(_addFreqPanel, new TextBlock { Text = "频率", VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right }, 1, 0);
        AddCell(_addFreqPanel, _addFreqValue, 1, 1);
        AddCell(_addFreqPanel, new TextBlock { Text = "合并？", VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right }, 2, 0);
        AddCell(_addFreqPanel, _addFreqGroup, 2, 1);
        AddCell(_addFreqPanel, _addFreqConfirm, 3, 0);
        AddCell(_addFreqPanel, cancel, 3, 1);
        AddCell(_addFreqPanel, _addFreqError, 4, 1);

        _surface = new Surface(this);
        Children.Add(_surface);
        Children.Add(_textPanel);
        Children.Add(_textMessage);
        Children.Add(_textSend);
        Children.Add(_addFreqPanel);

        _flashTimer.Tick += (_, _) =>
        {
            _flash = !_flash;
            _surface.InvalidateVisual();
        };
    }

    private static void AddCell(Grid grid, Control c, int row, int col)
    {
        Grid.SetRow(c, row);
        Grid.SetColumn(c, col);
        grid.Children.Add(c);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _flashTimer.Start();
        Audio.VSCSLinesChanged += OnAudioChanged;
        Audio.VSCSFrequenciesChanged += OnFrequenciesChanged;
        Audio.TransmittingChanged += OnAudioChanged;
        Audio.MuteInputChanged += OnAudioChanged;
        Audio.FrequencyErrorStateChanged += OnAudioChanged;
        MMI.PrimePositonChanged += OnPrimePositionChanged;
        Network.ValidATCChanged += OnConnectionChanged;
        Network.RadioTextReceived += OnRadioText;
        RefreshMessages();
        LoadAddFreqOptions();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _flashTimer.Stop();
        Audio.VSCSLinesChanged -= OnAudioChanged;
        Audio.VSCSFrequenciesChanged -= OnFrequenciesChanged;
        Audio.TransmittingChanged -= OnAudioChanged;
        Audio.MuteInputChanged -= OnAudioChanged;
        Audio.FrequencyErrorStateChanged -= OnAudioChanged;
        MMI.PrimePositonChanged -= OnPrimePositionChanged;
        Network.ValidATCChanged -= OnConnectionChanged;
        Network.RadioTextReceived -= OnRadioText;
    }

    private void OnAudioChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(InvalidateVisual);

    private void OnRadioText(object? sender, Network.GenericMessageEventArgs e) => Dispatcher.UIThread.Post(RefreshMessages);

    private void RefreshMessages() => _textHistory.Text = string.Join(Environment.NewLine,
        Network.GetRadioMessages.Select(m => $"{m.TimeStamp:HH:mm:ss}  {(m.Sent ? ">>" : m.Address)}  {m.Message}"));

    private void OnConnectionChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        ShowTextPanel(Page == PageTypes.DirectText);
        LoadAddFreqOptions();
        RefreshMessages();
        _surface.InvalidateVisual();
    });

    private void OnPrimePositionChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(LoadAddFreqOptions);

    /// <summary>频率被删掉而正在看它的配置页时，退回上一页（vatSys VSCSFrequenciesChanged）。</summary>
    private void OnFrequenciesChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (Page == PageTypes.FreqConfig && _selectedFrequency != null && !Audio.VSCSFrequencies.Contains(_selectedFrequency))
            Page = _previousPage != PageTypes.FreqConfig ? _previousPage : PageTypes.Coord;
        else
            _surface.InvalidateVisual();
    });

    /// <summary>
    /// 加频率的呼号候选：当前席位的扇区呼号 + 管制员信息里的呼号（vatSys LoadAddFreqOptions），
    /// 再加上在线的其他管制员（ATIS 除外）。
    /// </summary>
    private void LoadAddFreqOptions()
    {
        _addFreqName.Items.Clear();
        var names = new List<string>();
        if (MMI.PrimePosition is { } pos)
            names.AddRange(pos.Sectors.Select(s => s.Callsign).Union((pos.ControllerInfo ?? []).Select(c => c.Callsign)));
        if (!string.IsNullOrEmpty(Network.Callsign)) names.Add(Network.Callsign);
        names.AddRange(Network.GetOnlineATCs.Select(a => a.Callsign).Where(c => !c.EndsWith("_ATIS", StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c, StringComparer.Ordinal));
        foreach (var n in names.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase)) _addFreqName.Items.Add(n);
    }

    /// <summary>输入的呼号能找到频率时在频率框里提示；找不到时提示需要自定义。</summary>
    private void ShowKnownFrequency()
    {
        var name = (_addFreqName.SelectedItem as string ?? _addFreqName.Text ?? "").Trim();
        uint hz = SectorsVolumes.Sectors.FirstOrDefault(s => string.Equals(s.Callsign, name, StringComparison.OrdinalIgnoreCase))?.Frequency ?? 0;
        if (hz == 0 && Network.GetOnlineATCs.FirstOrDefault(a => string.Equals(a.Callsign, name, StringComparison.OrdinalIgnoreCase)) is { } atc &&
            atc.Frequencies.FirstOrDefault(f => f is > 0 and < 99998) is var fsd && fsd > 0)
            hz = (uint)(100000 + fsd) * 1000u;
        _addFreqValue.PlaceholderText = name.Length == 0 ? "自动（席位频率）"
            : hz > 0 ? Conversions.FrequencyToString(hz) + "（自动）" : "找不到该席位，请填写";
        _addFreqError.IsVisible = false;
    }

    // =====================================================================
    // 页面
    // =====================================================================

    public PageTypes Page
    {
        get => _page;
        set => SetPage(value);
    }

    public void SetPage(PageTypes page)
    {
        _previousPage = _page;
        _page = page;
        switch (page)
        {
            case PageTypes.SetupAddFreq:
                ShowTextPanel(false);
                _addFreqPanel.IsVisible = true;
                _addFreqName.Text = "";
                _addFreqValue.Text = "";
                _addFreqError.IsVisible = false;
                LoadAddFreqOptions();
                ShowKnownFrequency();
                _addFreqConfirm.Content = "添加";
                _addFreqName.Focus();
                break;
            case PageTypes.SetupEditFreq:
                ShowTextPanel(false);
                _addFreqPanel.IsVisible = true;
                _addFreqConfirm.Content = "修改";
                if (_selectedFrequency != null)
                {
                    _addFreqName.Text = _selectedFrequency.Name;
                    _addFreqValue.Text = Conversions.FrequencyToString(_selectedFrequency.Frequency);
                }
                _addFreqError.IsVisible = false;
                break;
            case PageTypes.DirectText:
                ShowTextPanel(true);
                _textMessage.Focus();
                break;
            default:
                _addFreqPanel.IsVisible = false;
                ShowTextPanel(false);
                break;
        }
        InvalidateArrange();
        _surface.InvalidateVisual();
        // 换页后页面宽度可能不变（如都为 0），也要让窗口重新判断是否显示滚动条
        Dispatcher.UIThread.Post(() => PageWidthUpdated?.Invoke(this, EventArgs.Empty), DispatcherPriority.Background);
    }

    private void ShowTextPanel(bool show)
    {
        _textPanel.IsVisible = _textMessage.IsVisible = _textSend.IsVisible = show;
        // 未以有效管制员连线时不能发文字（vatSys Network_ValidATCChanged）
        _textMessage.IsEnabled = _textSend.IsEnabled = Network.ValidATC;
    }

    public int ScrollPage
    {
        get => _scrollValue;
        set
        {
            var v = value < 0 ? 0 : PreferredPageWidth - PageWidth > 0 && value > PreferredPageWidth - PageWidth ? PreferredPageWidth - PageWidth : value;
            if (PreferredPageWidth - PageWidth <= 0) v = 0;
            if (_scrollValue == v) return;
            _scrollValue = v;
            _surface.InvalidateVisual();
        }
    }

    private int PaintedPageRight
    {
        get => _paintedPageRight;
        set
        {
            if (_paintedPageRight == value) return;
            _paintedPageRight = value;
            Dispatcher.UIThread.Post(() => PageWidthUpdated?.Invoke(this, EventArgs.Empty));
        }
    }

    public int PreferredPageWidth => _paintedPageRight - (int)Position(2, 0).Left;

    public int PageWidth => (int)Bounds.Width - (int)Position(2, 0).Left;

    // =====================================================================
    // 布局（子控件：文字页、加频率面板）
    // =====================================================================

    protected override Size ArrangeOverride(Size finalSize)
    {
        _surface.Arrange(new Rect(finalSize));

        // 文字页：历史框占满页面区域（右侧留 20 给滚动条），下方输入框 + 发送按钮（vatSys SetTextPanelControlBounds）
        var start = _textPanelStartCol >= 0 ? _textPanelStartCol : 2;
        var p = Position(start, 0);
        const double scroll = 20;
        var w = Math.Max(10, finalSize.Width - p.X - scroll - 4);
        var h = Math.Max(10, finalSize.Height - 25 - 6);
        _textPanel.Arrange(new Rect(p.X, p.Y, w, h));
        _textSend.Arrange(new Rect(p.X + w - 73, p.Y + h + 3, 73, 25));
        _textMessage.Arrange(new Rect(p.X, p.Y + h + 3, Math.Max(10, w - 73 - 3), 25));

        var a = Position(_addPanelStartCol >= 0 ? _addPanelStartCol : 2, 0);
        _addFreqPanel.Arrange(new Rect(a.X, a.Y, Math.Max(10, finalSize.Width - a.X), Math.Max(10, finalSize.Height - a.Y)));
        return finalSize;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var c in Children) c.Measure(availableSize);
        return new Size(double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 262 : availableSize.Height);
    }

    // =====================================================================
    // 绘制
    // =====================================================================

    /// <summary>主题令牌（Styles/Theme/Tokens.axaml）。</summary>
    private static IBrush T(string key) =>
        Application.Current?.TryFindResource(key, out var v) == true && v is IBrush b ? b : Brushes.Magenta;

    private static IBrush ButtonBrush => T("Brush.Bg.Control");
    private static IBrush SelectedBrush => T("Brush.Accent.Subtle");
    private static IBrush DepressedBrush => T("Brush.Bg.Active");
    private static IBrush WarnBrush => T("Brush.Warning");

    /// <summary>实色底（发射 / 接收 / 警告 / 线路），上面的文字用反白。</summary>
    private static bool IsStrong(IBrush b) =>
        b == T("Brush.Tx") || b == T("Brush.Rx") || b == WarnBrush
        || b == T("Brush.Line.Connected") || b == T("Brush.Line.Incoming") || b == T("Brush.Line.Calling");

    private static Rect Position(int column, int row) =>
        new(Pad + column * (ButtonSize.Width + Pad * 2), Pad + row * (ButtonSize.Height + Pad * 2), ButtonSize.Width, ButtonSize.Height);

    /// <summary>按钮层的绘制（Panel.Render 是密封的，所以画在最底层的 Surface 子控件上）。</summary>
    private void RenderSurface(DrawingContext ctx)
    {
        _clickspots.Clear();
        ctx.FillRectangle(T("Brush.Bg.Panel"), new Rect(Bounds.Size));
        var col = PaintFreqButtons(ctx);
        PaintMenuButtons(ctx, ++col);

        var clipStart = Position(2, 0);
        using (ctx.PushClip(new Rect(clipStart.X, clipStart.Y - Pad, Math.Max(0, Bounds.Width - clipStart.X), Bounds.Height)))
        {
            switch (_page)
            {
                case PageTypes.Setup or PageTypes.SetupAddFreq or PageTypes.SetupEditFreq or PageTypes.SetupSelectEditFreq
                    or PageTypes.SetupSelectAddFreq or PageTypes.SetupRemoveFreq:
                    PaintSetupPage(ctx, ++col);
                    if (_addPanelStartCol != col)
                    {
                        _addPanelStartCol = col;
                        Dispatcher.UIThread.Post(InvalidateArrange); // 绘制过程中不能使布局失效
                    }
                    break;
                case PageTypes.Coord:
                    PaintCoordPage(ctx, ++col);
                    break;
                case PageTypes.Monitor:
                    PaintMonitorPage(ctx, ++col);
                    break;
                case PageTypes.DirectText:
                    PaintedPageRight = 0;
                    if (_textPanelStartCol != ++col)
                    {
                        _textPanelStartCol = col;
                        Dispatcher.UIThread.Post(InvalidateArrange); // 绘制过程中不能使布局失效
                    }
                    break;
                case PageTypes.FreqConfig:
                    PaintFreqConfigPage(ctx, ++col);
                    break;
            }
        }
    }

    private int PaintFreqButtons(DrawingContext ctx)
    {
        int col = 0, row = 0;
        foreach (var freq in Audio.VSCSFrequencies)
        {
            var r = Position(col, row++);
            if (r.Bottom > Bounds.Height)
            {
                row = 0;
                col++;
                r = Position(col, row++);
            }
            var text = FreqButtonText(freq, forSetupPage: false, out var sub);
            var brush = FreqButtonBrush(freq);
            PaintButton(ctx, r, brush, brush, text, sub, _page == PageTypes.FreqConfig && _selectedFrequency == freq);
            _clickspots.Add(new Clickspot(r, Action.Freq, freq));
        }
        return col;
    }

    private IBrush FreqButtonBrush(VSCSFrequency freq)
    {
        if (freq.Receiving) return T("Brush.Rx");
        if ((freq.Transmit || freq.Receive) && !AFV.IsConnected) return WarnBrush;
        if (freq.Transmit) return T("Brush.Tx");
        if (freq.Receive) return SelectedBrush;
        return ButtonBrush;
    }

    private void PaintMenuButtons(DrawingContext ctx, int startCol)
    {
        var row = 0;
        var setupPage = _page is PageTypes.Setup or PageTypes.SetupAddFreq or PageTypes.SetupEditFreq or PageTypes.SetupRemoveFreq
            or PageTypes.SetupSelectAddFreq or PageTypes.SetupSelectEditFreq;
        var r = PaintButton(ctx, startCol, row++, Audio.VSCSAllToSpeaker || Audio.VSCSTonesToSpeaker ? SelectedBrush : ButtonBrush, DepressedBrush, "设置", "", setupPage);
        _clickspots.Add(new Clickspot(r, Action.PageSetup));

        var lineActive = Audio.VSCSLines.Any(l => (l.State == VSCSLineStates.Open || l.State == VSCSLineStates.Outbound || (l.State == VSCSLineStates.Inbound && _flash))
                                                  && (l.Type == VSCSLineTypes.Coldline || l.Type == VSCSLineTypes.Hotline));
        r = PaintButton(ctx, startCol, row++, lineActive ? SelectedBrush : ButtonBrush, DepressedBrush, "协调", Audio.MuteInput ? "--静音--" : "",
            _page == PageTypes.Coord, disabled: false, Audio.MuteInput ? WarnBrush : null);
        _clickspots.Add(new Clickspot(r, Action.PageCoord));

        r = PaintButton(ctx, startCol, row++, ButtonBrush, DepressedBrush, "文字", "", _page == PageTypes.DirectText);
        _clickspots.Add(new Clickspot(r, Action.PageDirectText));

        r = PaintButton(ctx, startCol, row++, ButtonBrush, DepressedBrush, "合并", "", Audio.GroupFrequencies && Network.IsRealATC, !Network.IsRealATC || _controlLockout);
        _clickspots.Add(new Clickspot(r, Action.Group));
    }

    private List<VSCSLine> CoordLines() =>
        Audio.VSCSLines.Where(l => l.Type == VSCSLineTypes.Hotline).OrderBy(LineButtonText)
            .Concat(Audio.VSCSLines.Where(l => l.Type == VSCSLineTypes.Coldline).OrderBy(LineButtonText)).ToList();

    private void PaintCoordPage(DrawingContext ctx, int startCol)
    {
        int row = 0, col = startCol;
        _paintOffset = -_scrollValue;
        using (ctx.PushTransform(Matrix.CreateTranslation(-_scrollValue, 0)))
        {
            var r = PaintButton(ctx, col, row++, ButtonBrush, DepressedBrush, "清除", "");
            _clickspots.Add(new Clickspot(r.Translate(new Vector(-_scrollValue, 0)), Action.Clear));
            foreach (var line in CoordLines())
            {
                var p = Position(col, row++);
                if (p.Bottom > Bounds.Height)
                {
                    row = 0;
                    col++;
                    p = Position(col, row++);
                }
                var text = LineButtonText(line, out var sub);
                var brush = LineButtonBrush(line);
                if (_flash && !Mumble_IsConnected && line.State != VSCSLineStates.Closed)
                    PaintButton(ctx, p, WarnBrush, brush, text, sub, depressed: false, disabled: true);
                else
                    PaintButton(ctx, p, brush, brush, text, sub, depressed: false, disabled: !Mumble_IsConnected);
                _clickspots.Add(new Clickspot(p.Translate(new Vector(-_scrollValue, 0)), Action.Line, line));
            }
        }
        _paintOffset = 0;
        PaintedPageRight = (int)Position(col, 0).Right;
    }

    /// <summary>内话服务器（vatSys Mumble）连接状态；未实现，始终未连接。</summary>
    private static bool Mumble_IsConnected => false;

    /// <summary>
    /// 线路颜色（vatSys GetLineButtonBrush 的状态逻辑，配色用 can-client-ui 的内话状态色）：
    /// 通话中 = Line.Connected；来电闪烁 = Line.Incoming；呼出闪烁 = Line.Calling；空闲 = 普通按钮。
    /// </summary>
    private IBrush LineButtonBrush(VSCSLine line)
    {
        if (line.Type == VSCSLineTypes.MonitorIn)
            return line.State == VSCSLineStates.Open || (line.State == VSCSLineStates.Outbound && _flash) ? SelectedBrush : ButtonBrush;
        if (line.Type is not (VSCSLineTypes.Hotline or VSCSLineTypes.Coldline)) return ButtonBrush;
        return line.State switch
        {
            VSCSLineStates.Open => T("Brush.Line.Connected"),
            VSCSLineStates.Inbound when _flash => T("Brush.Line.Incoming"),
            VSCSLineStates.Outbound when _flash => T("Brush.Line.Calling"),
            _ => ButtonBrush,
        };
    }

    private static string LineButtonText(VSCSLine line) => LineButtonText(line, out _);

    private static string LineButtonText(VSCSLine line, out string sub)
    {
        sub = "";
        if (line.Sector != null)
        {
            sub = line.Sector.FullName.Length > 9 ? line.Sector.FullName[..9] : line.Sector.FullName;
            return line.Sector.Name.ToUpperInvariant();
        }
        return line.Name.Replace('_', '\n');
    }

    private void PaintMonitorPage(DrawingContext ctx, int startCol)
    {
        int row = 0, col = startCol;
        _paintOffset = -_scrollValue;
        using (ctx.PushTransform(Matrix.CreateTranslation(-_scrollValue, 0)))
        {
            var r = PaintButton(ctx, col, row++, ButtonBrush, DepressedBrush, "清除", "");
            _clickspots.Add(new Clickspot(r, Action.Clear));
            foreach (var line in Audio.VSCSLines.Where(l => l.Type == VSCSLineTypes.MonitorIn).OrderBy(LineButtonText))
            {
                var p = Position(col, row++);
                if (p.Bottom > Bounds.Height)
                {
                    row = 0;
                    col++;
                    p = Position(col, row++);
                }
                var text = LineButtonText(line, out var sub);
                if (_flash && !Mumble_IsConnected && line.State != VSCSLineStates.Closed)
                    PaintButton(ctx, p, WarnBrush, DepressedBrush, text, sub, depressed: false, disabled: true);
                else
                    PaintButton(ctx, p, LineButtonBrush(line), DepressedBrush, text, sub);
                _clickspots.Add(new Clickspot(p.Translate(new Vector(-_scrollValue, 0)), Action.PageMonitor, line));
            }
        }
        _paintOffset = 0;
        PaintedPageRight = (int)Position(col, 0).Right;
    }

    private void PaintFreqConfigPage(DrawingContext ctx, int startCol)
    {
        if (_selectedFrequency is not { } f) return;
        var first = Position(startCol, 0);
        var last = Position(startCol + 2, 4);
        var text = f.Name + " ";
        if (f.FriendlyName != "") text += "(" + f.FriendlyName + ") ";
        text += Conversions.FrequencyToString(f.Frequency);
        if (f.AliasFrequency != VSCSFrequency.None.AliasFrequency) text += " (" + Conversions.FrequencyToString(f.AliasFrequency) + ")";
        DrawCentered(ctx, text, _fontSmall, FontSmallSize, new Rect(first.X, first.Y, last.Right - first.Left, first.Height), T("Brush.Text.Muted"));

        var state = Position(startCol, 1);
        var loc = new Rect(state.X + (last.Right - first.Left) / 2 - 125 / 2.0, state.Y + state.Height / 2 - 15, 125, 30);
        var brush = FreqButtonBrush(f);
        PaintButton(ctx, loc, brush, brush, !f.Transmit && !f.Receive ? "空闲" : AFV.IsConnected ? "激活" : "无语音", "", depressed: true);

        var r = PaintButton(ctx, startCol, 2, ButtonBrush, DepressedBrush, "空闲", "", !f.Transmit && !f.Receive, _controlLockout);
        _clickspots.Add(new Clickspot(r, Action.FreqIdle, f));
        r = PaintButton(ctx, startCol + 1, 2, ButtonBrush, DepressedBrush, "接收", "", !f.Transmit && f.Receive, _controlLockout);
        _clickspots.Add(new Clickspot(r, Action.FreqRecv, f));
        r = PaintButton(ctx, startCol + 2, 2, ButtonBrush, DepressedBrush, "发射", "", f.Transmit, _controlLockout || !Network.ValidATC);
        _clickspots.Add(new Clickspot(r, Action.FreqTrans, f));
        r = PaintButton(ctx, startCol, 3, ButtonBrush, DepressedBrush, "删除", "", depressed: false, _controlLockout || f.Transmit || f.Receive);
        _clickspots.Add(new Clickspot(r, Action.FreqRemove, f));
        PaintedPageRight = (int)last.Right;
    }

    private void PaintSetupPage(DrawingContext ctx, int startCol)
    {
        switch (_page)
        {
            case PageTypes.Setup:
            {
                var col = startCol;
                var r = PaintButton(ctx, col, 0, ButtonBrush, DepressedBrush, "设备", "");
                _clickspots.Add(new Clickspot(r, Action.SetupDevices));
                r = PaintButton(ctx, col, 1, ButtonBrush, DepressedBrush, "扬声器\n全部", "", Audio.VSCSAllToSpeaker, _controlLockout);
                _clickspots.Add(new Clickspot(r, Action.SpeakerAll));
                r = PaintButton(ctx, col, 2, ButtonBrush, DepressedBrush, "添加频率", "", depressed: false, !Network.IsConnected || _controlLockout);
                _clickspots.Add(new Clickspot(r, Action.Setup, PageTypes.SetupAddFreq));
                r = PaintButton(ctx, col, 3, ButtonBrush, DepressedBrush, "监听\nATIS", "", Audio.VSCSATISMonitor is { Receive: true },
                    Audio.VSCSATISMonitor == null || _controlLockout);
                _clickspots.Add(new Clickspot(r, Action.MonitorAtis));
                r = PaintButton(ctx, ++col, 1, ButtonBrush, DepressedBrush, "扬声器\n提示音", "", Audio.VSCSTonesToSpeaker, _controlLockout);
                _clickspots.Add(new Clickspot(r, Action.SpeakerTones));
                r = PaintButton(ctx, col, 2, ButtonBrush, DepressedBrush, "删除频率", "");
                _clickspots.Add(new Clickspot(r, Action.Setup, PageTypes.SetupRemoveFreq));
                r = PaintButton(ctx, ++col, 1, ButtonBrush, DepressedBrush, "静音输入", "", Audio.MuteInput, _controlLockout);
                _clickspots.Add(new Clickspot(r, Action.MuteInput));
                PaintedPageRight = (int)Position(col, 0).Right;
                break;
            }
            case PageTypes.SetupSelectEditFreq or PageTypes.SetupSelectAddFreq or PageTypes.SetupRemoveFreq:
            {
                int row = 0, col = startCol;
                _paintOffset = -_scrollValue;
                using (ctx.PushTransform(Matrix.CreateTranslation(-_scrollValue, 0)))
                {
                    if (_page == PageTypes.SetupSelectAddFreq)
                    {
                        var a = PaintButton(ctx, col, row++, ButtonBrush, DepressedBrush, "添加新的", "");
                        _clickspots.Add(new Clickspot(a.Translate(new Vector(-_scrollValue, 0)), Action.SetupSelectFreq, _page));
                    }
                    var c = PaintButton(ctx, col, row++, ButtonBrush, DepressedBrush, "取消", "");
                    _clickspots.Add(new Clickspot(c.Translate(new Vector(-_scrollValue, 0)), Action.PageSetup));
                    foreach (var freq in Audio.VSCSFrequencies.OrderBy(f => f.Name))
                    {
                        if (_page == PageTypes.SetupSelectAddFreq) continue;
                        var p = Position(col, row++);
                        if (p.Bottom > Bounds.Height)
                        {
                            row = 0;
                            col++;
                            p = Position(col, row++);
                        }
                        var text = FreqButtonText(freq, forSetupPage: true, out var sub);
                        PaintButton(ctx, p, ButtonBrush, DepressedBrush, text, sub);
                        _clickspots.Add(new Clickspot(p.Translate(new Vector(-_scrollValue, 0)), Action.SetupSelectFreq, _page, freq));
                    }
                }
                _paintOffset = 0;
                PaintedPageRight = (int)Position(col, row).Right;
                break;
            }
        }
    }

    private static string FreqButtonText(VSCSFrequency freq, bool forSetupPage, out string sub)
    {
        var result = Conversions.FrequencyToString(freq.Frequency);
        var name = string.IsNullOrEmpty(freq.FriendlyName) ? freq.Name : freq.FriendlyName;
        if (!forSetupPage && freq.Transmit && Audio.Transmitting)
        {
            sub = "++PTT++";
            return result;
        }
        sub = name.Length > 8 ? name[..8] + "*" : name;
        return result;
    }

    private Rect PaintButton(DrawingContext ctx, int column, int row, IBrush main, IBrush depressedBrush, string text, string sub,
        bool depressed = false, bool disabled = false, IBrush? border = null)
    {
        var r = Position(column, row);
        PaintButton(ctx, r, main, depressedBrush, text, sub, depressed, disabled, border);
        return r;
    }

    /// <summary>
    /// 按钮（vatSys PaintButton 的结构：底色、可选状态边框、主文字 + 副文字），外观为 can-client-ui 风格：
    /// 扁平圆角、1 像素边框；按下 = Bg.Active，选中 = 强调色浅底 + 强调色边框，实色底时文字反白，不可用时文字变暗。
    /// </summary>
    private void PaintButton(DrawingContext ctx, Rect location, IBrush main, IBrush depressedBrush, string text, string sub,
        bool depressed = false, bool disabled = false, IBrush? border = null)
    {
        if (!depressed && _mouseDown && !disabled)
        {
            // 鼠标按在这个按钮上时显示为按下（按下位置要换算到当前平移下）
            if (location.Contains(new Point(_mouseDownLocation.X - _paintOffset, _mouseDownLocation.Y))) depressed = true;
        }
        var fill = depressed && !IsStrong(main) ? depressedBrush : main;
        var edge = border != null ? new Pen(border, 2)
            : main == SelectedBrush ? new Pen(T("Brush.Accent"), 1)
            : new Pen(depressed ? T("Brush.Border.Hover") : T("Brush.Border.Control"), 1);
        var rect = location.Deflate(0.5);
        ctx.DrawRectangle(fill, edge, rect, 4, 4);

        var fore = disabled ? T("Brush.Text.Dim") : IsStrong(fill) ? T("Brush.Text.OnAccent") : T("Brush.Text");
        if (string.IsNullOrEmpty(sub))
        {
            DrawCentered(ctx, text, _fontSmall, FontSmallSize, new Rect(location.X + 2, location.Y, location.Width - 4, location.Height), fore);
        }
        else
        {
            var top = new Rect(location.X + 2, location.Y, location.Width - 4, 0.55 * location.Height);
            DrawCentered(ctx, text, _fontSmall, FontSmallSize, top, fore, VerticalAlignment.Bottom);
            DrawCentered(ctx, sub, _fontVerySmall, FontVerySmallSize,
                new Rect(location.X + 2, top.Bottom + 2, location.Width - 4, location.Height - top.Height - 2),
                disabled ? fore : IsStrong(fill) ? fore : T("Brush.Text.Muted"), VerticalAlignment.Top);
        }
    }

    private static void DrawCentered(DrawingContext ctx, string text, Typeface face, double size, Rect area, IBrush brush,
        VerticalAlignment valign = VerticalAlignment.Center)
    {
        if (string.IsNullOrEmpty(text)) return;
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush)
        {
            TextAlignment = TextAlignment.Center,
            MaxTextWidth = Math.Max(1, area.Width),
            Trimming = TextTrimming.None,
        };
        var y = valign switch
        {
            VerticalAlignment.Top => area.Y,
            VerticalAlignment.Bottom => area.Bottom - ft.Height,
            _ => area.Y + (area.Height - ft.Height) / 2,
        };
        using (ctx.PushClip(area))
            ctx.DrawText(ft, new Point(area.X, y));
    }

    // =====================================================================
    // 鼠标
    // =====================================================================

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _mouseDownLocation = e.GetPosition(this);
        _mouseDown = true;
        _surface.InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _mouseDown = false;
        _surface.InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _mouseDown = false;
        var p = e.GetPosition(this);
        var spot = _clickspots.FirstOrDefault(c => c.Area.Contains(p));
        // vatSys 的 VSCS 点击区只定义了左键功能
        if (spot == null || e.InitialPressMouseButton != MouseButton.Left)
        {
            _surface.InvalidateVisual();
            return;
        }
        Execute(spot);
        _surface.InvalidateVisual();
    }

    private void Execute(Clickspot spot)
    {
        switch (spot.Type)
        {
            case Action.PageSetup: Page = PageTypes.Setup; break;
            case Action.PageCoord: Page = PageTypes.Coord; break;
            case Action.PageDirectText: Page = PageTypes.DirectText; break;
            case Action.PageMonitor: Page = PageTypes.Monitor; break;
            case Action.Freq:
                _selectedFrequency = (VSCSFrequency)spot.Id!;
                SetPage(PageTypes.FreqConfig);
                break;
            case Action.Line:
            {
                var line = (VSCSLine)spot.Id!;
                if (line.State is VSCSLineStates.Open or VSCSLineStates.Outbound) Audio.HangUp(line);
                else if (line.State == VSCSLineStates.Inbound && Mumble_IsConnected) Audio.Answer(line);
                else if (line.State == VSCSLineStates.Closed && Mumble_IsConnected) Audio.Call(line);
                break;
            }
            case Action.Clear:
                foreach (var line in Audio.VSCSLines.Where(l => l.State != VSCSLineStates.Closed && l.State != VSCSLineStates.Inbound))
                {
                    if (_page == PageTypes.Coord && line.Type is VSCSLineTypes.Coldline or VSCSLineTypes.Hotline) Audio.HangUp(line);
                    else if (_page == PageTypes.Monitor && line.Type == VSCSLineTypes.MonitorIn) Audio.HangUp(line);
                }
                break;
            case Action.Setup:
                if ((PageTypes)spot.Id! != PageTypes.SetupAddFreq || (Network.IsConnected && !_controlLockout))
                    Page = (PageTypes)spot.Id!;
                break;
            case Action.Group:
                if (Network.IsRealATC) Locked(() => Audio.GroupFrequencies = !Audio.GroupFrequencies);
                break;
            case Action.SetupDevices:
                DevicesRequested?.Invoke(this, EventArgs.Empty);
                break;
            case Action.SetupSelectFreq:
            {
                var freq = spot.Value as VSCSFrequency;
                switch ((PageTypes)spot.Id!)
                {
                    case PageTypes.SetupSelectEditFreq:
                        _selectedFrequency = freq;
                        Page = PageTypes.SetupEditFreq;
                        break;
                    case PageTypes.SetupRemoveFreq:
                        if (freq != null) Audio.RemoveFrequency(freq);
                        break;
                }
                break;
            }
            case Action.SpeakerAll: Locked(() => Audio.VSCSAllToSpeaker = !Audio.VSCSAllToSpeaker); break;
            case Action.SpeakerTones: Locked(() => Audio.VSCSTonesToSpeaker = !Audio.VSCSTonesToSpeaker); break;
            case Action.MuteInput: Locked(() => Audio.MuteInput = !Audio.MuteInput); break;
            case Action.FreqIdle:
                Locked(() =>
                {
                    _selectedFrequency!.Transmit = false;
                    _selectedFrequency.Receive = false;
                });
                break;
            case Action.FreqRecv:
                Locked(() =>
                {
                    _selectedFrequency!.Transmit = false;
                    _selectedFrequency.Receive = true;
                });
                break;
            case Action.FreqTrans:
                if (Network.ValidATC)
                    Locked(() =>
                    {
                        _selectedFrequency!.Transmit = true;
                        _selectedFrequency.Receive = true;
                    });
                break;
            case Action.FreqRemove:
                Locked(() => Audio.RemoveFrequency(_selectedFrequency!));
                break;
            case Action.MonitorAtis:
                Locked(() =>
                {
                    if (Audio.VSCSATISMonitor != null) Audio.VSCSATISMonitor.Receive = !Audio.VSCSATISMonitor.Receive;
                });
                break;
        }
    }

    /// <summary>vatSys Execute：执行期间锁住按钮，防止重复点击。</summary>
    private void Locked(System.Action action)
    {
        if (_controlLockout) return;
        _controlLockout = true;
        try { action(); }
        finally { _controlLockout = false; }
    }

    // =====================================================================
    // 文字 / 加频率
    // =====================================================================

    /// <summary>直接文字（vatSys SendTextMessage）：在发射中的频率上广播文字。需要网络，未连线时不可用。</summary>
    private async void SendTextMessage()
    {
        if (!Network.ValidATC) return;
        var text = _textMessage.Text?.Trim();
        if (string.IsNullOrEmpty(text) || !_textSend.IsEnabled) return;
        _textSend.IsEnabled = false;
        try
        {
            await Network.BroadcastAsync(text);
            if (_textMessage.Text?.Trim() == text) _textMessage.Text = "";
        }
        catch (Exception ex) { Errors.Add(new Exception("发送频率文字失败：" + ex.Message), "VSCS"); }
        finally { _textSend.IsEnabled = Network.ValidATC; }
    }

    private void AddFreqConfirm()
    {
        var name = (_addFreqName.Text ?? "").Trim();
        var custom = (_addFreqValue.Text ?? "").Trim();
        // 修改：先去掉原来的频率，失败时放回去。
        var old = _page == PageTypes.SetupEditFreq ? _selectedFrequency : null;
        if (old != null) Audio.RemoveFrequency(old);
        if (!Audio.TryLoadFrequency(name, custom, out var error))
        {
            if (old != null) Audio.RestoreFrequency(old);
            _addFreqError.Text = error;
            _addFreqError.IsVisible = true;
            return;
        }
        Page = PageTypes.Setup;
    }
}
