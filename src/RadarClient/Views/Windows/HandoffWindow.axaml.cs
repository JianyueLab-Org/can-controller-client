using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys HandoffWindow：列出可移交的扇区（在线的排前、未在线的灰字），点击即向该席位提出移交；
/// “无”释放航班，“其他”切换到不在扇区列表里的在线管制员；超过 88 个按钮时分页。
/// 移交的阶段（提出 → 对方接受 / 拒绝 / 撤回）按 EuroScope，由 Traffic 处理。
/// </summary>
public partial class HandoffWindow : Window
{
    private const int MaxButtons = 88;
    private readonly Track? _track;
    private readonly List<(string Name, string Callsign)> _sectors = [];
    private int _page;
    private bool _onlineOnly;

    public HandoffWindow() : this(null) { }

    public HandoffWindow(Track? track)
    {
        InitializeComponent();
        _track = track;
        if (track == null) return;
        Title = titleBar.Title = track.Callsign;
        var online = Network.GetOnlineATCs;
        _sectors.AddRange(SectorsVolumes.Sectors
            .Where(s => s.HandoffEligible && s.Callsign.Length > 0 && !Traffic.IsLocalController(s.Callsign))
            .OrderByDescending(s => IsOnline(s.Callsign))
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => (s.Name, s.Callsign)));
        Load();
    }

    private static bool IsOnline(string callsign) =>
        Network.GetOnlineATCs.Any(a => string.Equals(a.Callsign, callsign, StringComparison.OrdinalIgnoreCase));

    private void Load()
    {
        var entries = _onlineOnly
            ? Network.GetOnlineATCs.Where(a => a.IsRealATC && !Traffic.IsLocalController(a.Callsign) &&
                    !_sectors.Any(s => string.Equals(s.Callsign, a.Callsign, StringComparison.OrdinalIgnoreCase)))
                .Select(a => (Name: a.Callsign, a.Callsign)).OrderBy(a => a.Name).ToList()
            : _sectors;
        flowLayoutPanel1.Children.Clear();
        int perPage = entries.Count > MaxButtons ? MaxButtons - 2 : MaxButtons;
        foreach (var (name, callsign) in entries.Skip(_page * perPage).Take(perPage))
        {
            var button = Make(name.ToUpperInvariant(), _onlineOnly ? 120 : 60);
            if (!IsOnline(callsign) && Application.Current?.TryFindResource("Brush.Text.Dim", out var dim) == true && dim is IBrush brush)
                button.Foreground = brush;
            button.Click += (_, _) => Submit(CanTrackAction.Offer, callsign);
            flowLayoutPanel1.Children.Add(button);
        }
        var none = Make("无", 60);
        none.Click += (_, _) => Submit(CanTrackAction.Release, "");
        var other = Make(_onlineOnly ? "扇区" : "其他", 60);
        other.Click += (_, _) => { _page = 0; _onlineOnly = !_onlineOnly; Load(); };
        flowLayoutPanel1.Children.Add(none);
        flowLayoutPanel1.Children.Add(other);
        if (entries.Count > MaxButtons)
        {
            int last = (entries.Count - 1) / perPage;
            var prev = Make("上一页", 60);
            prev.IsEnabled = _page > 0;
            prev.Click += (_, _) => { _page--; Load(); };
            var next = Make("下一页", 60);
            next.IsEnabled = _page < last;
            next.Click += (_, _) => { _page++; Load(); };
            flowLayoutPanel1.Children.Add(prev);
            flowLayoutPanel1.Children.Add(next);
        }
    }

    private static Button Make(string text, double width)
    {
        var button = new Button { Content = text.Replace("_", "__"), Width = width, Height = 23, Margin = new Thickness(0) };
        button.Classes.Add("wbutton");
        return button;
    }

    private async void Submit(CanTrackAction action, string target)
    {
        var track = _track;
        Close();
        if (track == null || !Traffic.CanCoordinate(track, action)) return;
        try { await Traffic.CoordinateAsync(track, action, target); }
        catch (Exception ex)
        {
            Errors.Add(ex, "接管和移交");
            for (var w = Owner as Window; w != null; w = w.Owner as Window)
                if (w is MainWindow host) { host.OpenWindowByName("ErrorWindow"); break; }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape) Close();
    }
}
