using System.Text.Json;
using vatsys;

namespace RunwayConfig;

/// <summary>各机场现在的起降跑道和窗口设置，存 runway-config.json（与 clearance.json 同目录）。客户端本身没有“使用跑道”这项数据。</summary>
internal static class RunwayStore
{
    public sealed class Use
    {
        public List<string> Dep { get; set; } = [];
        public List<string> Arr { get; set; } = [];
    }

    public sealed class Data
    {
        public Dictionary<string, Use> Airports { get; set; } = new();
        public bool HideNoMetar { get; set; }
        public bool Collapsed { get; set; }
        /// <summary>主雷达自动显示着陆跑道的进场图。</summary>
        public bool ShowStar { get; set; } = true;
        /// <summary>主雷达自动显示着陆跑道的 ILS Z 进近图。</summary>
        public bool ShowIls { get; set; } = true;
        /// <summary>改过的程序图颜色：STAR / SID / APP → #RRGGBB。</summary>
        public Dictionary<string, string> Colours { get; set; } = new();
        public int? X { get; set; }
        public int? Y { get; set; }
    }

    private static string FilePath => Path.Combine(Path.GetDirectoryName(CanClearance.SettingsPath)!, "runway-config.json");

    private static Data? current;
    public static Data Current => current ??= Load();

    private static Data Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception ex) { Errors.Add(new Exception("跑道配置读取失败：" + ex.Message), "runway-config.json"); }
        return new();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Errors.Add(new Exception("跑道配置保存失败：" + ex.Message), "runway-config.json"); }
    }

    /// <summary>本席管制范围内、配置包 SystemRunways 列出的大陆机场，带现在的配置。</summary>
    public static List<Airport> Airports() =>
        Airspace2.SystemAirports.Where(a => Core.IsMainland(a) && CanClearance.InControlArea(a))
            .Select(a => Core.Build(a, Airspace2.GetAirport(a)?.Runways.Select(r => (r.Name, r.LatLong.Latitude, r.LatLong.Longitude)) ?? []))
            .Where(a => a.Ends.Count > 0)
            .Select(a => Current.Airports.TryGetValue(a.Icao, out var use)
                ? a with { Ends = a.Ends.Select(e => e with { Dep = use.Dep.Contains(e.Name), Arr = use.Arr.Contains(e.Name) }).ToList() }
                : a).ToList();

    public static void Apply(IEnumerable<Airport> airports)
    {
        foreach (var a in airports)
        {
            var dep = a.Ends.Where(e => e.Dep).Select(e => e.Name).ToList();
            Current.Airports[a.Icao] = new Use { Dep = dep, Arr = a.Ends.Where(e => e.Arr).Select(e => e.Name).ToList() };
            // 放行窗口只有一条离场跑道：已经是其中之一就不动，否则换成第一条
            var clearance = CanClearance.Settings(a.Icao);
            if (dep.Count == 0 || dep.Contains(clearance.Runway)) continue;
            clearance.Runway = dep[0];
            CanClearance.SaveSettings();
        }
        Save();
        ProcedureMaps.Current?.Update();
    }
}
