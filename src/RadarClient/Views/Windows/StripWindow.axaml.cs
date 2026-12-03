using Avalonia.Controls;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

public partial class StripWindow : Window
{
    private string _key = "StripWindow";
    private bool _queued;
    private List<(string Group, Track? Track)>? _display;

    public StripWindow()
    {
        InitializeComponent();
        Opened += (_, _) => { Traffic.Changed += Queue; StripBoard.SettingsChanged += Queue; Refresh(); };
        Closed += (_, _) => { Traffic.Changed -= Queue; StripBoard.SettingsChanged -= Queue; };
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
        if (_display != null && next.SequenceEqual(_display))
        {
            foreach (var card in Rows.Children.OfType<StripCard>()) card.InvalidateVisual();
            return;
        }
        _display = next;
        Rows.Children.Clear();
        foreach (var (group, t) in next)
            Rows.Children.Add(t == null ? new TextBlock { Text = group, Margin = new Avalonia.Thickness(2, 4, 0, 2) } : new StripCard(t));
        if (next.Count == 0) Rows.Children.Add(new TextBlock { Text = "请在进程单设置中选择分区。" });
    }
}
