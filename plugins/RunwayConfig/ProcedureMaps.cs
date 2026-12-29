using System.Xml.Linq;
using Avalonia.Threading;
using RadarClient.Views;
using vatsys;

namespace RunwayConfig;

/// <summary>
/// 主雷达自动显示着陆跑道的进场程序和 ILS Z 进近图（配置包 Maps/&lt;机场&gt; PROC），着陆跑道变了跟着换；
/// 连线后再显示已配置起降跑道的机场的跑道道面和跑道延长线。
/// 只在应该显示的图变化时动作：用户自己勾选的不会被关掉，自动打开后手动关掉的不会马上又打开。
/// 显示范围大于 <see cref="MaxRange"/> 时暂时隐藏自动打开的程序图（道面和延长线不隐藏）。
/// </summary>
internal sealed class ProcedureMaps : IDisposable
{
    private const int MaxRange = 300; // 海里，主窗口左上角的数

    public static ProcedureMaps? Current { get; private set; }

    private readonly AsdView asd;
    private readonly Dictionary<string, HashSet<string>> conventional = new(); // 机场 → 传统进场的图名（一次运行只载入一个配置包）
    private HashSet<DisplayMaps.Map> wanted = [];
    private readonly HashSet<DisplayMaps.Map> opened = []; // 由这里打开的，不再需要时只关这些
    private readonly HashSet<DisplayMaps.Map> zoomedOut = []; // opened 里因范围过大暂时隐藏的

    public ProcedureMaps(AsdView asd)
    {
        this.asd = asd;
        Current = this;
        asd.PositionLoaded += OnPosition;
        asd.RangeChanged += OnRange;
        MMI.SectorsControlledChanged += OnChanged;
        Network.Connected += OnChanged;
        Network.Disconnected += OnChanged;
        Update();
    }

    public void Dispose()
    {
        asd.PositionLoaded -= OnPosition;
        asd.RangeChanged -= OnRange;
        MMI.SectorsControlledChanged -= OnChanged;
        Network.Connected -= OnChanged;
        Network.Disconnected -= OnChanged;
        foreach (var map in opened) asd.SetMapVisible(map, false);
        Current = null;
    }

    /// <summary>载入席位时客户端把可见地图换成席位自己的，要重新打开。</summary>
    private void OnPosition(object? sender, EventArgs e) { wanted = []; opened.Clear(); zoomedOut.Clear(); Post(); }
    /// <summary>载入席位时先改范围、后触发 PositionLoaded，要等它清完再处理。</summary>
    private void OnRange(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => { if (Current == this) ApplyRange(); });
    private void OnChanged(object? sender, EventArgs e) => Post();
    private void Post() => Dispatcher.UIThread.Post(() => { if (Current == this) Update(); });

    public void Redraw() => asd.InvalidateVisual();

    public void Update()
    {
        var airports = RunwayStore.Airports();
        var next = airports.SelectMany(Maps).Where(m => m.Name.StartsWith("IAP") ? RunwayStore.Current.ShowIls : RunwayStore.Current.ShowStar).ToHashSet();
        if (Network.IsConnected)
        {
            var active = airports.Where(a => a.Ends.Any(e => e.Dep || e.Arr)).Select(a => a.Icao).ToHashSet();
            next.UnionWith(DisplayMaps.Maps.Where(m => m.Name is "塔台 · 跑道道面" or "进近 · 跑道延长线" && active.Contains(m.Folder)));
        }
        foreach (var map in wanted.Except(next))
            if (opened.Remove(map)) { zoomedOut.Remove(map); asd.SetMapVisible(map, false); }
        foreach (var map in next.Except(wanted))
            if (!asd.IsMapVisible(map)) { asd.SetMapVisible(map, true); opened.Add(map); }
        wanted = next;
        ApplyRange();
    }

    /// <summary>只恢复因范围隐藏的图，用户手动关掉的不会因缩放又打开。</summary>
    private void ApplyRange()
    {
        if (asd.Range > MaxRange)
        {
            foreach (var map in opened.Where(m => m.Folder.EndsWith(" PROC") && asd.IsMapVisible(m)))
            {
                zoomedOut.Add(map);
                asd.SetMapVisible(map, false);
            }
        }
        else
        {
            foreach (var map in zoomedOut) asd.SetMapVisible(map, true);
            zoomedOut.Clear();
        }
    }

    private IEnumerable<DisplayMaps.Map> Maps(Airport airport)
    {
        var maps = DisplayMaps.Maps.Where(m => m.Folder == airport.Icao + " PROC").ToList();
        var names = Core.ArrivalMaps(maps.Select(m => m.Name).ToList(), Conventional(airport.Icao), airport.Ends.Where(e => e.Arr).Select(e => e.Name).ToList());
        return maps.Where(m => names.Contains(m.Name));
    }

    /// <summary>DisplayMaps 只留坐标，要从地图文件里取航路点名称。</summary>
    private HashSet<string> Conventional(string icao)
    {
        if (conventional.TryGetValue(icao, out var names)) return names;
        names = [];
        var folder = Path.Combine(Profile.DatasetPath, "Maps", icao + " PROC");
        try
        {
            if (Directory.Exists(folder))
                names = Directory.GetFiles(folder, "*.xml").SelectMany(f => XDocument.Load(f).Descendants("Map"))
                    .Where(m => Core.IsConventional((string?)m.Attribute("Name") ?? "", m.Elements("Line").Select(l => l.Value))).Select(m => (string?)m.Attribute("Name") ?? "").ToHashSet();
        }
        catch (Exception ex) { Errors.Add(new Exception($"{icao} 程序图读取失败：{ex.Message}"), "跑道配置"); }
        return conventional[icao] = names;
    }
}
