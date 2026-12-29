using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 进程单窗口（vatSys StripWindow）：颜色用客户端主题（StripTheme）；大小按“进程单设置”或 Ctrl + 滚轮调，也可随窗口宽度缩放；
/// 四边和四角都能拖动，窗口变宽时进程单伸展占满（多显示航路点和文字，字号不变），变高时多显示几张；
/// 每个窗口的位置和大小各自记住。选中航迹时滚动到它的进程单。
/// </summary>
public partial class StripWindow : Window
{
    private string _key = "StripWindow";
    private bool _queued;
    private List<(string Group, Track? Track)>? _display;

    public StripWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            Traffic.Changed += Queue; Lang.Changed += Queue; StripBoard.SettingsChanged += Queue; StripBoard.SizeChanged += ApplySize;
            MMI.SelectedTrackChanged += OnSelectedTrackChanged;
            RestorePlacement();
            Refresh();
        };
        Closing += (_, _) => SavePlacement();
        Closed += (_, _) =>
        {
            Traffic.Changed -= Queue; Lang.Changed -= Queue; StripBoard.SettingsChanged -= Queue; StripBoard.SizeChanged -= ApplySize;
            MMI.SelectedTrackChanged -= OnSelectedTrackChanged;
            Extended.IsOpen = false;
        };
        Scroll.SizeChanged += (_, _) => ApplySize();
        Extended.Closed += (_, _) => Extended.Child = null;
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
    }

    // ---------------------------------------------------------------- 大小与位置

    /// <summary>进程单可用的宽度：留出边距和竖滚动条，滚动条出现或消失时大小不变。</summary>
    private double RowWidth => Math.Max(0, Scroll.Bounds.Width - Rows.Margin.Left - Rows.Margin.Right - 14);

    private double CurrentScale()
    {
        if (!StripBoard.FitWidth) return StripBoard.Scale;
        double width = RowWidth;
        return width <= 0 ? StripBoard.Scale : Math.Clamp(width / (StripLayoutTemplate.Get(false).Size.Width + 2), StripBoard.MinScale, StripBoard.MaxScale);
    }

    private void ApplySize()
    {
        double scale = CurrentScale(), available = StripBoard.FitWidth ? 0 : RowWidth;
        Rows.Spacing = StripBoard.Spacing;
        foreach (var card in Rows.Children.OfType<StripCard>()) (card.Scale, card.AvailableWidth) = (scale, available);
        if (Extended.Child is StripCard extended) (extended.Scale, extended.AvailableWidth) = (scale, available);
    }

    /// <summary>Ctrl + 滚轮：每格 5%；正在随窗口宽度变化时改为固定大小，从当前大小开始调。</summary>
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0) return;
        StripBoard.SetSize(CurrentScale() + Math.Sign(e.Delta.Y) * 0.05, StripBoard.Spacing, false);
        e.Handled = true;
    }

    private void RestorePlacement()
    {
        if (!ClientSettings.Current.StripWindows.TryGetValue(_key, out var p)) return;
        if (p.Width >= MinWidth && p.Height >= MinHeight) (Width, Height) = (p.Width, p.Height);
        // 标题栏还在某个屏幕上才恢复位置（可能换了显示器）
        if (Screens.All.Any(s => s.WorkingArea.Contains(new PixelPoint(p.X + 60, p.Y + 10)))) Position = new PixelPoint(p.X, p.Y);
    }

    private void SavePlacement()
    {
        if (WindowState == WindowState.Normal)
            ClientSettings.Current.StripWindows[_key] = new(Position.X, Position.Y, Bounds.Width, Bounds.Height);
        ClientSettings.Current.Save();
    }

    // ---------------------------------------------------------------- 选中、展开

    private void OnSelectedTrackChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        foreach (var card in Rows.Children.OfType<StripCard>())
        {
            card.InvalidateVisual();
            if (card.Track == MMI.SelectedTrack) card.BringIntoView();
        }
    });

    private void OnExtend(StripCard card)
    {
        if (card == Extended.Child) { Extended.IsOpen = false; return; }
        Extended.IsOpen = false;
        var extended = new StripCard(card.Track, card) { Scale = CurrentScale(), AvailableWidth = card.AvailableWidth };
        extended.ExtendRequested += OnExtend;
        Extended.PlacementTarget = card;
        Extended.Child = extended;
        Extended.IsOpen = true;
    }

    private StripCard NewCard(Track track)
    {
        var card = new StripCard(track);
        card.ExtendRequested += OnExtend;
        card.Released += Queue;
        return card;
    }

    internal void Configure(string key) => _key = key;
    private void Queue()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Queue); return; }
        if (_queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() => { _queued = false; if (IsVisible) Refresh(); }, DispatcherPriority.Background);
    }
    private void Refresh()
    {
        Caption.Title = Title = StripBoard.Windows().FirstOrDefault(w => w.Key == _key).Title ?? "进程单";
        var next = new List<(string Group, Track? Track)>();
        var flights = Traffic.Tracks.Where(t => !StripBoard.IsHidden(t) && t.GetFDR() is { Inhibited: false }).ToList();
        void AddGroup(string title, IEnumerable<Track> group)
        {
            next.Add((title, null));
            var sorted = StripBoard.Sort switch
            {
                StripBoard.SortOrder.Level => group.OrderByDescending(t => t.GetFDR().CFLLower >= 0 ? t.GetFDR().CFLLower : t.GetFDR().CFLUpper),
                StripBoard.SortOrder.Time => group.OrderByDescending(t => t.GetFDR().ETD),
                _ => group.OrderBy(t => t.Callsign, StringComparer.Ordinal)
            };
            foreach (var t in sorted.ThenBy(t => t.Callsign, StringComparer.Ordinal)) next.Add((title, t));
        }
        bool all = _key == "StripWindow";
        if (!all || !StripBoard.BeaconMode)
            foreach (var g in StripBoard.Groups)
                if (all ? StripBoard.Visible.Contains(g.State) : _key == "StripWindow/" + g.State)
                    AddGroup(g.Title, flights.Where(t => t.State == g.State));
        if (!all || StripBoard.BeaconMode)
            for (int i = 0; i < StripBoard.Filters.Length; i++)
                if (StripBoard.Filters[i] is { } f && (all || _key == "StripWindow/" + i))
                    AddGroup(f.Title, flights.Where(t => f.Matches(t.GetFDR())));
        var cards = Rows.Children.OfType<StripCard>().ToList();
        // 按住鼠标时不重排，否则这次点击会丢；松开后（Released）再刷新
        if (_display != null && (next.SequenceEqual(_display) || cards.Any(c => c.IsDepressed)))
        {
            foreach (var card in cards) card.InvalidateVisual();
            Extended.Child?.InvalidateVisual();
            return;
        }
        var old = _display;
        _display = next;
        Scroll.Background = StripTheme.Window;
        // 沿用还在的进程单，只移动、增加、删除有变化的，打开着的菜单不受影响
        var reuse = new Dictionary<(string, Track), StripCard>();
        if (old != null)
            foreach (var ((group, track), card) in old.Where(o => o.Track != null).Zip(cards)) reuse[(group, track!)] = card;
        var wanted = new List<Control>();
        foreach (var (group, t) in next)
        {
            if (t != null) wanted.Add(reuse.TryGetValue((group, t), out var card) ? card : NewCard(t));
            else if (all) wanted.Add(Heading(group)); // 单个分区的窗口标题已经是分区名
        }
        if (next.Count == 0) wanted.Add(Heading("请在进程单设置中选择分区。"));
        foreach (var child in Rows.Children.Where(c => !wanted.Contains(c)).ToList()) Rows.Children.Remove(child);
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < Rows.Children.Count && Rows.Children[i] == wanted[i]) continue;
            Rows.Children.Remove(wanted[i]);
            Rows.Children.Insert(i, wanted[i]);
        }
        if (Extended.IsOpen && !wanted.Contains((Control)Extended.PlacementTarget!)) Extended.IsOpen = false;
        ApplySize();
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text, Classes = { "caption" }, FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, 6, 0, 0)
    };
}
