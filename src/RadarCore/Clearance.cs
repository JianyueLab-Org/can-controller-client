using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace vatsys;

/// <summary>放行检查的一条结果：Error 必须改正，Warning 提醒。</summary>
public sealed record ClearanceCheck(bool Error, string Message);

/// <summary>离场程序：名称、适用跑道、出口点（最后一个航路点）。来自 NavData sids.txt。</summary>
public sealed record SidProcedure(string Name, IReadOnlyList<string> Runways, string ExitFix);

/// <summary>某架离场航班的放行建议。起始高度、巡航高度和建议高度层的单位见 <see cref="CanClearance.UseFeet"/>。</summary>
public sealed record ClearanceProposal(
    FDP2.FDR Flight, string Runway, string FirstFix, IReadOnlyList<SidProcedure> Sids, SidProcedure Sid,
    int InitialClimb, int Rfl, bool Eastbound, IReadOnlyList<int> SuggestedLevels, IReadOnlyList<ClearanceCheck> Checks)
{
    public bool HasErrors => Checks.Any(c => c.Error);
}

/// <summary>
/// CAN 放行（地面放行席用）：按机场当前离场跑道和航路首点挑离场程序，检查巡航高度是否为该方向的高度层（公制，或配置包规定的英尺），
/// 给出起始高度、应答机，一键写入（跑道与程序写进航路发 $AM，起始高度发 TA，应答机发 BC），并生成放行指令。
/// 数据只用本机 NavData（sids.txt、apts.txt）、配置包和 CAN 自己的设置文件（clearance.json，可在放行窗口里改）。
/// </summary>
public static class CanClearance
{
    // ---------------------------------------------------------------- 单位

    private static bool? useFeet;
    /// <summary>放行用英尺还是米：配置包 Units.txt 写了 level=ft（如日本 RJJJ）时用英尺，否则用米。</summary>
    public static bool UseFeet
    {
        get => useFeet ?? (Profile.Loaded ? (useFeet = ReadUseFeet()).Value : false);
        set => useFeet = value;
    }

    private static bool ReadUseFeet()
    {
        try
        {
            var path = Path.Combine(Profile.DatasetPath, "Units.txt");
            return File.Exists(path) && File.ReadLines(path).Any(l => l.Replace(" ", "").Equals("level=ft", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) { Errors.Add(new Exception("单位设置读取失败：" + ex.Message), "Units.txt"); return false; }
    }

    /// <summary>放行单位的高度 → 英尺。</summary>
    public static int ToFeet(int level) => UseFeet ? level : MetricToFeet(level);

    /// <summary>高度层的写法：8900 米 / FL290。</summary>
    public static string LevelText(int level) => UseFeet ? $"FL{level / 100:000}" : $"{level} 米";

    // ---------------------------------------------------------------- 英尺高度层（ICAO 附件 2 RVSM：东向单数、西向双数，FL410 以上间隔 2000 英尺）

    private static readonly int[] FeetLevels = Enumerable.Range(1, 41).Select(n => n * 1000).Concat(new[] { 43000, 45000, 47000, 49000 }).ToArray();

    public static bool IsFeetLevel(int feet) => Array.IndexOf(FeetLevels, feet) >= 0;

    public static bool IsEastboundFeetLevel(int feet) => feet <= 41000 ? feet / 1000 % 2 == 1 : feet is 45000 or 49000;

    // ---------------------------------------------------------------- 公制高度层（AIP ENR 1.7）

    /// <summary>中国 RVSM 公制高度层（米），从低到高；按顺序西向（180°~359°）、东向（0°~179°）交替。</summary>
    public static readonly int[] MetricLevels =
    {
        600, 900, 1200, 1500, 1800, 2100, 2400, 2700, 3000, 3300, 3600, 3900, 4200, 4500, 4800, 5100, 5400, 5700,
        6000, 6300, 6600, 6900, 7200, 7500, 7800, 8100, 8400, 8900, 9200, 9500, 9800, 10100, 10400, 10700, 11000,
        11300, 11600, 11900, 12200, 12500, 13100, 13700, 14300, 14900,
    };

    private static readonly int[] MetricFeet =
    {
        2000, 3000, 3900, 4900, 5900, 6900, 7900, 8900, 9800, 10800, 11800, 12800, 13800, 14800, 15700, 16700, 17700, 18700,
        19700, 20700, 21700, 22600, 23600, 24600, 25600, 26600, 27600, 29100, 30100, 31100, 32100, 33100, 34100, 35100, 36100,
        37100, 38100, 39100, 40100, 41100, 43000, 44900, 46900, 48900,
    };

    public static bool IsEastboundLevel(int metres) => Array.IndexOf(MetricLevels, metres) % 2 == 1;

    /// <summary>英尺 → 公制高度层（表内按表值，表外 1 英尺 = 0.3048 米，-1 表示不是高度层）。</summary>
    public static int ToMetricLevel(int feet)
    {
        int i = Array.IndexOf(MetricFeet, feet);
        if (i >= 0) return MetricLevels[i];
        int metres = (int)Math.Round(feet * 0.3048);
        return MetricLevels.FirstOrDefault(m => Math.Abs(m - metres) <= 30, -1);
    }

    public static int MetricToFeet(int metres)
    {
        int i = Array.IndexOf(MetricLevels, metres);
        return i >= 0 ? MetricFeet[i] : (int)Math.Round(metres / 0.3048 / 100) * 100;
    }

    /// <summary>起飞机场到目的地机场的真航线角（大圆起始方位），东向 = 0°~179°。</summary>
    public static bool IsEastbound(Coordinate from, Coordinate to) =>
        Conversions.CalculateTrack(from, to) is var t && (t % 360 + 360) % 360 < 180;

    /// <summary>与 RFL 最接近的、方向正确的高度层（上下各一个）。</summary>
    public static IReadOnlyList<int> SuggestLevels(int rfl, bool eastbound)
    {
        var ok = (UseFeet ? FeetLevels.Where(f => IsEastboundFeetLevel(f) == eastbound) : MetricLevels.Where(m => IsEastboundLevel(m) == eastbound)).ToList();
        var below = ok.LastOrDefault(m => m < rfl);
        var above = ok.FirstOrDefault(m => m > rfl);
        return new[] { below, above }.Where(m => m > 0).ToList();
    }

    // ---------------------------------------------------------------- 离场程序（NavData sids.txt）

    private static Dictionary<string, List<SidProcedure>> sids;
    private static readonly object SidLock = new();
    private static string sidPath, starPath;
    private static readonly Dictionary<(string Airport, bool Arrival), List<ProcedureLeg>> legs = new();

    /// <summary>某机场的全部离场程序（首次调用时读取 sids.txt）。</summary>
    public static IReadOnlyList<SidProcedure> GetSids(string airport)
    {
        lock (SidLock) sids ??= LoadSids(sidPath ??= Path.Combine(Helpers.GetNavDataFolder(), "sids.txt"));
        return sids.TryGetValue(airport ?? "", out var list) ? list : Array.Empty<SidProcedure>();
    }

    /// <summary>测试用：从指定文件读取离场程序。</summary>
    internal static void UseSidFile(string path)
    {
        lock (SidLock) { sids = LoadSids(sidPath = path); legs.Clear(); }
    }

    private static Dictionary<string, List<SidProcedure>> stars;

    /// <summary>某机场的全部进场程序（stars.txt；ExitFix 在这里是进场点 = 程序第一个航路点）。</summary>
    public static IReadOnlyList<SidProcedure> GetStars(string airport)
    {
        lock (SidLock) stars ??= LoadSids(starPath ??= Path.Combine(Helpers.GetNavDataFolder(), "stars.txt"), entry: true);
        return stars.TryGetValue(airport ?? "", out var list) ? list : Array.Empty<SidProcedure>();
    }

    internal static void UseStarFile(string path)
    {
        lock (SidLock) { stars = LoadSids(starPath = path, entry: true); legs.Clear(); }
    }

    // ---------------------------------------------------------------- 程序的航路点（航路显示用）

    private sealed record ProcedureLeg(string Procedure, string Transition, string[] Runways, string Fix, Coordinate Location);

    /// <summary>
    /// 程序的航路点，按飞行顺序：离场 = 跑道段、公共段、过渡段；进场 = 过渡段、公共段、跑道段。没有坐标的航向 / 航迹段跳过。
    /// 跑道不明时，程序只有一条跑道就用它，否则不含跑道段。enroute = 航路上与程序相接的点，用来选过渡段。
    /// </summary>
    public static List<(string Name, Coordinate Location)> ProcedurePoints(string airport, string name, string runway, string enroute, bool arrival)
    {
        var result = new List<(string Name, Coordinate Location)>();
        if (string.IsNullOrEmpty(airport) || string.IsNullOrEmpty(name)) return result;
        var procedure = (arrival ? GetStars(airport) : GetSids(airport)).FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (procedure == null) return result;
        if (string.IsNullOrEmpty(runway) && procedure.Runways.Count == 1) runway = procedure.Runways[0];

        List<ProcedureLeg> all;
        lock (SidLock)
            if (!legs.TryGetValue((airport, arrival), out all))
                legs[(airport, arrival)] = all = LoadLegs(arrival ? starPath : sidPath, airport, arrival);
        var own = all.Where(l => l.Procedure == procedure.Name).ToList();
        var common = own.Where(l => l.Transition == "" && l.Runways.Length == 0);
        var atRunway = own.Where(l => l.Transition == "" && l.Runways.Contains(runway, StringComparer.OrdinalIgnoreCase));
        var transition = own.Where(l => l.Transition != "" && l.Transition == enroute);
        foreach (var leg in arrival ? transition.Concat(common).Concat(atRunway) : atRunway.Concat(common).Concat(transition))
            if (result.Count == 0 || result[^1].Name != leg.Fix) result.Add((leg.Fix, leg.Location));
        return result;
    }

    /// <summary>
    /// 只读一个机场的段。行为 “程序 航路点 [/航段] 高度 跑道 纬度 经度”，跑道 --- = 公共段；
    /// 过渡段的程序名：离场 “程序.过渡”，进场 “过渡.程序”（同 vatSys CreateSIDSTARsFromData）。
    /// </summary>
    private static List<ProcedureLeg> LoadLegs(string path, string airport, bool arrival)
    {
        var result = new List<ProcedureLeg>();
        if (!File.Exists(path)) return result;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        bool inside = false;
        foreach (var raw in File.ReadLines(path))
        {
            if (raw.Length == 0 || raw[0] == ';') continue;
            if (raw[0] == '[')
            {
                if (inside) break;
                inside = raw.Trim('[', ']', ' ').Equals(airport, StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inside) continue;
            var f = raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 6 || f[0] == "T" || f[1].StartsWith('/')) continue;
            int r = f[2].Contains('/') ? 4 : 3;
            if (f.Length < r + 3 || !double.TryParse(f[r + 1], inv, out var lat) || !double.TryParse(f[r + 2], inv, out var lon)) continue;
            string name = f[0], transition = "";
            if (name.Split('.') is { Length: 2 } parts) (name, transition) = arrival ? (parts[1], parts[0]) : (parts[0], parts[1]);
            result.Add(new(name, transition, f[r] == "---" ? Array.Empty<string>() : f[r].Split(','), f[1], new Coordinate(lat, lon)));
        }
        return result;
    }

    /// <summary>
    /// sids.txt：[机场] 段内 “T 名称 名称 跑道,跑道 ; 类型” 声明程序，随后各行为 “程序 航路点 高度 跑道 纬度 经度”，
    /// 以 / 开头的是航向 / 航迹段；出口点取程序最后一个航路点。
    /// </summary>
    private static Dictionary<string, List<SidProcedure>> LoadSids(string path, bool entry = false)
    {
        var result = new Dictionary<string, List<SidProcedure>>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return result;
        string airport = null;
        var runways = new Dictionary<string, List<string>>();
        var exit = new Dictionary<string, string>();
        var order = new List<string>();
        void Flush()
        {
            if (airport == null) return;
            result[airport] = order.Select(n => new SidProcedure(n, runways[n], exit.GetValueOrDefault(n, ""))).ToList();
            runways.Clear(); exit.Clear(); order.Clear();
        }
        foreach (var raw in File.ReadLines(path))
        {
            if (raw.Length == 0 || raw[0] == ';') continue;
            if (raw[0] == '[')
            {
                Flush();
                airport = raw.Trim('[', ']', ' ');
                continue;
            }
            if (airport == null) continue;
            var f = raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length >= 4 && f[0] == "T")
            {
                if (runways.ContainsKey(f[1])) continue;
                runways[f[1]] = f[3].Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
                order.Add(f[1]);
            }
            else if (f.Length >= 2 && runways.ContainsKey(f[0]) && !f[1].StartsWith('/') && !(entry && exit.ContainsKey(f[0])))
                exit[f[0]] = f[1];
        }
        Flush();
        return result;
    }

    // ---------------------------------------------------------------- 设置（clearance.json）

    public sealed class AirportSettings
    {
        /// <summary>当前离场跑道。</summary>
        public string Runway { get; set; } = "";
        /// <summary>各跑道的起始高度（米）；没有单独设置的跑道用 Default。</summary>
        public Dictionary<string, int> InitialClimb { get; set; } = new();
        public int Default { get; set; } = 900;
        /// <summary>同上，用英尺的配置包（见 UseFeet）另存，不与米混用。</summary>
        public Dictionary<string, int> InitialClimbFeet { get; set; } = new();
        public int DefaultFeet { get; set; } = 3000;
        /// <summary>离地后联系的席位：中文名称、英文名称、频率（如 北京进近 / Beijing Approach / 120.6）。</summary>
        public string NextZh { get; set; } = "";
        public string NextEn { get; set; } = "";
        public string NextFreq { get; set; } = "";
        /// <summary>只用于 "*"（米）、"*ft"（英尺）项：放行指令模板，空 = 默认。</summary>
        public string PhraseZh { get; set; } = "";
        public string PhraseEn { get; set; } = "";
    }

    private static Dictionary<string, AirportSettings> settings;
    public static string SettingsPath { get; set; } = Path.Combine(
        Environment.GetEnvironmentVariable("CAN_CLIENT_DATA") is { Length: > 0 } d ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CanRadarClient"), "clearance.json");

    public static AirportSettings Settings(string airport)
    {
        airport = (airport ?? "").ToUpperInvariant();
        if (settings == null)
        {
            try
            {
                settings = File.Exists(SettingsPath)
                    ? JsonSerializer.Deserialize<Dictionary<string, AirportSettings>>(File.ReadAllText(SettingsPath)) ?? new()
                    : new();
            }
            catch (Exception ex) { Errors.Add(new Exception("放行设置读取失败：" + ex.Message), "clearance.json"); settings = new(); }
        }
        if (!settings.TryGetValue(airport, out var s)) settings[airport] = s = new AirportSettings();
        return s;
    }

    public static void SaveSettings()
    {
        if (settings == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Errors.Add(new Exception("放行设置保存失败：" + ex.Message), "clearance.json"); }
    }

    public static int InitialClimb(string airport, string runway)
    {
        var s = Settings(airport);
        return (UseFeet ? s.InitialClimbFeet : s.InitialClimb).TryGetValue(runway ?? "", out var m) && m > 0 ? m : UseFeet ? s.DefaultFeet : s.Default;
    }

    /// <summary>设起始高度（单位见 UseFeet）；runway 为空时设机场默认值。</summary>
    public static void SetInitialClimb(string airport, string runway, int level)
    {
        var s = Settings(airport);
        if (!string.IsNullOrEmpty(runway)) (UseFeet ? s.InitialClimbFeet : s.InitialClimb)[runway] = level;
        else if (UseFeet) s.DefaultFeet = level;
        else s.Default = level;
        SaveSettings();
    }

    // ---------------------------------------------------------------- 航路拆分

    /// <summary>航路的第一个航路点（跳过 机场/跑道、离场程序名、DCT、速度高度组）。</summary>
    public static string FirstFix(FDP2.FDR fdr)
    {
        var sidNames = GetSids(fdr.DepAirport).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var token in Tokens(fdr.Route))
        {
            if (token.Contains('/') || token == "DCT" || sidNames.Contains(token) || token == fdr.DepAirport) continue;
            if (System.Text.RegularExpressions.Regex.IsMatch(token, "^[NKM]\\d{3,4}[AFSM]\\d{3,4}$")) continue;
            return token;
        }
        return "";
    }

    private static IEnumerable<string> Tokens(string route) =>
        (route ?? "").ToUpperInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// 机场是否在本席管制范围内：位置在管辖扇区（含下属扇区）的水平范围里，不看高度；
    /// 没有空域边界的席位（如部分塔台）按呼号的四字码认机场。
    /// </summary>
    public static bool InControlArea(string icao)
    {
        if (string.IsNullOrEmpty(icao)) return false;
        var location = Airspace2.GetAirport(icao)?.LatLong;
        var seen = new HashSet<SectorsVolumes.Sector>(ReferenceEqualityComparer.Instance);
        bool Covers(SectorsVolumes.Sector s) => seen.Add(s) &&
            (string.Equals((s.Callsign ?? "").Split('_')[0], icao, StringComparison.OrdinalIgnoreCase)
             || location != null && s.IsInSector(location, -1)
             || s.SubSectors.Any(Covers));
        return MMI.SectorsControlled.Any(Covers);
    }

    /// <summary>航路里写着的离场程序（若有）：开头 “SID/跑道”，或旧写法里单独的 SID。</summary>
    public static string RouteSid(FDP2.FDR fdr)
    {
        var names = GetSids(fdr.DepAirport).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Tokens(fdr.Route).Take(4).Select(t => t.Split('/')[0]).FirstOrDefault(names.Contains) ?? "";
    }

    /// <summary>航路里写着的进场程序（若有）：末尾 “STAR/跑道”，或单独的 STAR。</summary>
    public static string RouteStar(FDP2.FDR fdr)
    {
        var names = GetStars(fdr.DesAirport).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Tokens(fdr.Route).TakeLast(4).Select(t => t.Split('/')[0]).LastOrDefault(names.Contains) ?? "";
    }

    /// <summary>
    /// 新航路（Navigraph / vatSys 写法）：开头为 “离场程序/跑道”（没有程序时 “起飞机场/跑道”），再接原航路
    /// （去掉原有的跑道、程序和开头的 DCT）；末尾的 STAR/跑道 或 目的地/跑道 保留。
    /// </summary>
    public static string BuildRoute(FDP2.FDR fdr, string runway, string sid)
    {
        var names = GetSids(fdr.DepAirport).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tokens = Tokens(fdr.Route).ToList();
        int i = 0;
        while (i < tokens.Count && (tokens[i].StartsWith(fdr.DepAirport + "/", StringComparison.Ordinal) || tokens[i] == fdr.DepAirport ||
                                    names.Contains(tokens[i].Split('/')[0]) || tokens[i] == "DCT"))
            i++;
        var head = new List<string>();
        if (!string.IsNullOrEmpty(runway)) head.Add((string.IsNullOrEmpty(sid) ? fdr.DepAirport : sid) + "/" + runway);
        else if (!string.IsNullOrEmpty(sid)) head.Add(sid);
        return string.Join(" ", head.Concat(tokens.Skip(i)));
    }

    // ---------------------------------------------------------------- 检查与建议

    public static ClearanceProposal Propose(FDP2.FDR fdr, string runway = null, string sidOverride = null)
    {
        var checks = new List<ClearanceCheck>();
        var dep = Airspace2.GetAirport(fdr.DepAirport ?? "");
        var des = Airspace2.GetAirport(fdr.DesAirport ?? "");
        runway = !string.IsNullOrEmpty(runway) ? runway
            : fdr.DepartureRunway?.Name is { Length: > 0 } set ? set
            : Settings(fdr.DepAirport).Runway;
        if (dep == null) checks.Add(new(true, $"起飞机场 {fdr.DepAirport} 不在导航数据里"));
        if (string.IsNullOrEmpty(runway)) checks.Add(new(true, "未选离场跑道"));
        else if (dep != null && dep.Runways.Count > 0 && !dep.Runways.Any(r => r.Name == runway))
            checks.Add(new(true, $"{fdr.DepAirport} 没有跑道 {runway}"));
        if (des == null) checks.Add(new(false, $"目的地 {fdr.DesAirport} 不在导航数据里"));
        if (fdr.FlightRules is not ("I" or "Y")) checks.Add(new(false, $"飞行规则为 {fdr.FlightRules}，不是仪表飞行"));

        // 离场程序：适用该跑道、出口点为航路首点
        var firstFix = FirstFix(fdr);
        var all = GetSids(fdr.DepAirport);
        var forRunway = all.Where(s => string.IsNullOrEmpty(runway) || s.Runways.Contains(runway)).ToList();
        var matching = forRunway.Where(s => s.ExitFix == firstFix).ToList();
        SidProcedure sid = null;
        if (!string.IsNullOrEmpty(sidOverride)) sid = all.FirstOrDefault(s => s.Name == sidOverride);
        else
        {
            var inRoute = RouteSid(fdr);
            sid = matching.FirstOrDefault(s => s.Name == inRoute) ?? matching.FirstOrDefault();
        }
        if (all.Count == 0) checks.Add(new(false, $"导航数据里没有 {fdr.DepAirport} 的离场程序"));
        else if (firstFix == "") checks.Add(new(true, "航路为空，无法选离场程序"));
        else if (matching.Count == 0)
        {
            var other = all.Where(s => s.ExitFix == firstFix).SelectMany(s => s.Runways).Distinct().ToList();
            checks.Add(new(true, other.Count > 0
                ? $"航路首点 {firstFix} 的离场程序只适用跑道 {string.Join("/", other)}"
                : $"航路首点 {firstFix} 不是 {fdr.DepAirport} 任何离场程序的出口点"));
        }
        if (sid != null && !string.IsNullOrEmpty(runway) && !sid.Runways.Contains(runway))
            checks.Add(new(true, $"程序 {sid.Name} 不适用跑道 {runway}"));

        // 巡航高度：高度层、方向
        bool east = dep != null && des != null && IsEastbound(dep.LatLong, des.LatLong);
        int rfl = fdr.RFL <= 0 ? -1 : !UseFeet ? ToMetricLevel(fdr.RFL) : IsFeetLevel(fdr.RFL) ? fdr.RFL : -1;
        IReadOnlyList<int> suggested = Array.Empty<int>();
        if (fdr.RFL <= 0) checks.Add(new(true, "没有巡航高度"));
        else if (rfl < 0)
        {
            suggested = SuggestLevels(UseFeet ? fdr.RFL : (int)Math.Round(fdr.RFL * 0.3048), east);
            checks.Add(new(true, $"巡航高度 {fdr.RFL} 英尺不是{(UseFeet ? "" : "公制")}高度层"));
        }
        else if (dep != null && des != null && (UseFeet ? IsEastboundFeetLevel(rfl) : IsEastboundLevel(rfl)) != east)
        {
            suggested = SuggestLevels(rfl, east);
            checks.Add(new(true, $"巡航高度 {LevelText(rfl)}{(UseFeet ? " " : "")}与航向不符（{(east ? "东" : "西")}向应使用{(east ? "单" : "双")}数高度层）"));
        }

        int climb = InitialClimb(fdr.DepAirport, runway);
        if (rfl > 0 && climb > rfl) climb = rfl;
        if (fdr.AssignedSSRCode <= 0) checks.Add(new(false, "尚未分配应答机编码"));
        if (Qnh(fdr.DepAirport) == null) checks.Add(new(false, "没有修正海压（未连线取不到 METAR 时可手动填写）"));
        var next = Settings(fdr.DepAirport);
        if (next.NextZh.Length == 0 && next.NextEn.Length == 0) checks.Add(new(false, "未设置离地后联系的席位"));
        return new ClearanceProposal(fdr, runway ?? "", firstFix, matching.Count > 0 ? matching : forRunway, sid,
            climb, rfl, east, suggested, checks);
    }

    // ---------------------------------------------------------------- 放行状态（本席）

    private static readonly HashSet<string> cleared = new(StringComparer.OrdinalIgnoreCase);
    public static event Action<string> ClearedChanged;

    public static bool IsCleared(FDP2.FDR fdr) => fdr != null && cleared.Contains(fdr.Callsign);

    public static void SetCleared(FDP2.FDR fdr, bool value)
    {
        if (fdr == null) return;
        if (value ? cleared.Add(fdr.Callsign) : cleared.Remove(fdr.Callsign)) ClearedChanged?.Invoke(fdr.Callsign);
    }

    /// <summary>
    /// 执行放行：跑道和程序写进航路（联机发 $AM），起始高度为 CFL（发 TA），没有编码时自动分配（发 BC），标记已放行。
    /// 须本席跟踪或无人跟踪。
    /// </summary>
    public static async Task IssueAsync(ClearanceProposal p, int initialClimb, int squawk = -1)
    {
        var fdr = p.Flight;
        if (Network.IsObserver) throw new InvalidOperationException(Network.ObserverMessage);
        if (!fdr.HavePermission) throw new InvalidOperationException("本席没有修改该航班的权限（他席跟踪中）。");
        var route = BuildRoute(fdr, p.Runway, p.Sid?.Name);
        if (route != fdr.Route)
        {
            if (Traffic.IsNetworkTraffic) await CanFsd.AmendRouteAsync(fdr.Callsign, route);
            await RunOnGui(() => { fdr.Route = route; FDP2.ParseRunways(fdr); Traffic.NotifyChanged(); fdr.OnPropertyChanged("Route"); });
        }
        await RunOnGui(() =>
        {
            if (squawk > 0 && squawk != fdr.AssignedSSRCode) FDP2.SetASSR(fdr, squawk);
            else if (fdr.AssignedSSRCode <= 0) FDP2.SetASSR(fdr);
            int feet = ToFeet(initialClimb);
            if (feet > 0 && fdr.CFLUpper != feet) FDP2.SetCFL(fdr, -1, feet, false);
            SetCleared(fdr, true);
        });
    }

    /// <summary>只改巡航高度：联机以 $AM 发服务器（其余字段沿用服务器的计划），确认后改本地。</summary>
    public static async Task SetRflAsync(FDP2.FDR fdr, int feet)
    {
        if (Network.IsObserver) throw new InvalidOperationException(Network.ObserverMessage);
        if (!fdr.HavePermission) throw new InvalidOperationException("本席没有修改该航班的权限（他席跟踪中）。");
        if (Traffic.IsNetworkTraffic)
        {
            var fields = new string[15];
            fields[6] = feet.ToString(CultureInfo.InvariantCulture);
            await CanFsd.AmendPlanAsync(fdr.Callsign, fields);
        }
        await RunOnGui(() => { fdr.RFL = feet; fdr.OnPropertyChanged("RFL"); Traffic.NotifyChanged(); });
    }

    private static Task RunOnGui(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MMI.HostInvoke(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        });
        return done.Task;
    }

    // ---------------------------------------------------------------- 放行指令

    public static string SquawkText(int code) => code > 0 ? Convert.ToString(code, 8).PadLeft(4, '0') : "----";

    /// <summary>放行指令（中文 / 英文）。</summary>
    public const string DefaultPhraseZh =
        "{CALLSIGN}，可以按计划航路放行去{DEST}，使用跑道{RWY}，[{SID}离场，]起始上修正海压{CLIMB}m，[修正海压{QNH}，][离地{NEXTFREQ}，]应答机{SQUAWK}。";
    public const string DefaultPhraseEn =
        "{CALLSIGN}, cleared to {DESTNAME} flight plan route, departure runway {RWY}, [{SID} departure, ]initial climb {CLIMB} meters, [QNH{QNH}, ][dep{NEXTFREQ}. ]squawk {SQUAWK}.";
    /// <summary>用英尺的配置包（见 UseFeet）的默认指令。</summary>
    public static readonly string DefaultPhraseZhFeet = DefaultPhraseZh.Replace("{CLIMB}m", "{CLIMB}英尺");
    public static readonly string DefaultPhraseEnFeet = DefaultPhraseEn.Replace("{CLIMB} meters", "{CLIMB} feet");
    public static string DefaultPhrase(bool english) => UseFeet ? english ? DefaultPhraseEnFeet : DefaultPhraseZhFeet : english ? DefaultPhraseEn : DefaultPhraseZh;
    private static AirportSettings PhraseSettings => Settings(UseFeet ? "*ft" : "*");
    /// <summary>模板里可用的占位符（说明给模板编辑框用）。</summary>
    public static string PhraseHelp =>
        "{CALLSIGN} 呼号  {DEP} 起飞机场  {DEST} 目的地  {DESTNAME} 目的地名称  {SID} 离场程序（读法，如 AVBOX-9X）  {SIDCODE} 程序代码（AVBO9X）  {FIX} 首点  {RWY} 跑道  " +
        (UseFeet ? "{CLIMB} 起始高度（英尺）  {RFL} 巡航高度（英尺）" : "{CLIMB} 起始高度（米）  {RFL} 巡航高度（米）") + "  {QNH} 修正海压  {NEXT} / {NEXTEN} 离地后联系（中 / 英）  {NEXTFREQ} 其频率  {SQUAWK} 应答机。[ ] 里的内容在其中占位符为空时整段省略。";

    /// <summary>放行指令模板（clearance.json 的 "*" 项，英尺为 "*ft"；空 = 默认）。</summary>
    public static string PhraseTemplate(bool english)
    {
        var g = PhraseSettings;
        var t = english ? g.PhraseEn : g.PhraseZh;
        return string.IsNullOrWhiteSpace(t) ? DefaultPhrase(english) : t;
    }

    public static void SetPhraseTemplate(bool english, string template)
    {
        var g = PhraseSettings;
        template = (template ?? "").Trim();
        if (template == DefaultPhrase(english)) template = "";
        if (english) g.PhraseEn = template; else g.PhraseZh = template;
        SaveSettings();
    }

    public static string Phraseology(ClearanceProposal p, int initialClimb, int squawk, bool english) =>
        FillTemplate(PhraseTemplate(english), p, initialClimb, squawk);

    /// <summary>
    /// 程序的读法：NavData 简称是 出口点前几个字母 + 数字 + 字母（AVBO9X），读作 出口点-数字字母（AVBOX-9X）；对不上时原样。
    /// </summary>
    public static string SpokenName(SidProcedure p)
    {
        var m = Regex.Match(p.Name ?? "", @"^([A-Z]+)(\d[A-Z]*)$");
        if (!m.Success || p.ExitFix.Length == 0 || !p.ExitFix.StartsWith(m.Groups[1].Value, StringComparison.Ordinal)) return p.Name ?? "";
        return p.ExitFix + "-" + m.Groups[2].Value;
    }

    public static string FillTemplate(string template, ClearanceProposal p, int initialClimb, int squawk)
    {
        var f = p.Flight;
        var des = Airspace2.GetAirport(f.DesAirport);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CALLSIGN"] = f.Callsign,
            ["DEP"] = f.DepAirport,
            ["DEST"] = f.DesAirport,
            ["DESTNAME"] = des?.FullName is { Length: > 0 } n ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(n.ToLowerInvariant()) : f.DesAirport,
            ["SID"] = p.Sid == null ? "" : SpokenName(p.Sid),
            ["SIDCODE"] = p.Sid?.Name ?? "",
            ["FIX"] = p.FirstFix ?? "",
            ["RWY"] = p.Runway ?? "",
            ["CLIMB"] = initialClimb > 0 ? initialClimb.ToString(CultureInfo.InvariantCulture) : "",
            ["RFL"] = p.Rfl > 0 ? p.Rfl.ToString(CultureInfo.InvariantCulture) : "",
            ["SQUAWK"] = squawk >= 0 ? SquawkText(squawk) : "",
            ["QNH"] = Qnh(f.DepAirport) is int q ? q.ToString(CultureInfo.InvariantCulture) : "",
        };
        var next = Settings(f.DepAirport);
        values["NEXTEN"] = next.NextEn.Length > 0 ? next.NextEn : next.NextZh;
        values["NEXT"] = next.NextZh.Length > 0 ? next.NextZh : next.NextEn;
        values["NEXTFREQ"] = next.NextFreq;
        string Replace(string text, out bool anyEmpty)
        {
            bool empty = false;
            var r = Regex.Replace(text, @"\{([A-Za-z]+)\}", m =>
            {
                if (!values.TryGetValue(m.Groups[1].Value, out var v)) return m.Value;
                if (v.Length == 0) empty = true;
                return v;
            });
            anyEmpty = empty;
            return r;
        }
        // [ … ]：里面有占位符为空就整段省略
        var withOptional = Regex.Replace(template ?? "", @"\[([^\[\]]*)\]", m =>
        {
            var inner = Replace(m.Groups[1].Value, out var empty);
            return empty ? "" : inner;
        });
        return Replace(withOptional, out _);
    }

    // ---------------------------------------------------------------- 修正海压（METAR）

    private static readonly Dictionary<string, (string Report, DateTime At)> metars = new();
    private static readonly Dictionary<string, DateTime> metarRequested = new();
    /// <summary>用户点按钮请求、还没有回复的机场：只有这些才显示“找不到天气资料”。</summary>
    private static readonly HashSet<string> metarManual = new();
    private static bool lastMetarManual;
    private static readonly Dictionary<string, int> qnhOverride = new();
    private static bool listening;
    /// <summary>收到某机场的 METAR（在界面线程）。</summary>
    public static event Action<string> MetarChanged;

    public static string Metar(string airport)
    {
        lock (metars) return metars.TryGetValue((airport ?? "").ToUpperInvariant(), out var m) ? m.Report : "";
    }

    /// <summary>同上，但只要 since 之后收到的。</summary>
    internal static string Metar(string airport, DateTime since)
    {
        lock (metars) return metars.TryGetValue((airport ?? "").ToUpperInvariant(), out var m) && m.At >= since ? m.Report : "";
    }

    /// <summary>从 METAR 取 QNH（百帕）：Qxxxx，或 Axxxx（英寸汞柱）换算。</summary>
    public static int? ParseQnh(string report)
    {
        var m = Regex.Match(report ?? "", @"(?<![A-Z0-9])Q(\d{4})(?![0-9])");
        if (m.Success) return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        m = Regex.Match(report ?? "", @"(?<![A-Z0-9])A(\d{4})(?![0-9])");
        if (m.Success) return (int)Math.Round(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 100.0 * 33.8639);
        return null;
    }

    /// <summary>该机场的 QNH：手动填写优先，否则取最近的 METAR。</summary>
    public static int? Qnh(string airport)
    {
        airport = (airport ?? "").ToUpperInvariant();
        lock (qnhOverride) if (qnhOverride.TryGetValue(airport, out var q)) return q;
        return ParseQnh(Metar(airport));
    }

    /// <summary>手动设置 QNH；null 清除，恢复用 METAR。</summary>
    public static void SetQnh(string airport, int? qnh)
    {
        airport = (airport ?? "").ToUpperInvariant();
        lock (qnhOverride) { if (qnh is int q) qnhOverride[airport] = q; else qnhOverride.Remove(airport); }
    }

    /// <summary>
    /// 联机时请求 METAR；同一机场 5 分钟内只请求一次。force 表示用户手动请求：不受 5 分钟限制，失败时提示；
    /// 其余都是程序自动请求，失败不提示。扇区插件也调用，签名不要改。
    /// </summary>
    public static void RequestMetar(string airport, bool force = false)
    {
        airport = (airport ?? "").ToUpperInvariant();
        if (airport.Length != 4 || !Network.IsConnected) return;
        ListenForMetars();
        lock (metarRequested)
        {
            if (!force && metarRequested.TryGetValue(airport, out var at) && DateTime.UtcNow - at < TimeSpan.FromMinutes(5)) return;
            metarRequested[airport] = DateTime.UtcNow;
            MarkMetarRequest(airport, force);
        }
        _ = Send();
        async Task Send()
        {
            try { await CanFsd.RequestMetarAsync(airport); }
            catch (Exception) when (!force) { }
            catch (Exception ex) { MMI.HostInvoke(() => Errors.Add(new Exception("METAR 请求失败：" + ex.Message), airport)); }
        }
    }

    internal static void ListenForMetars()
    {
        if (listening) return;
        listening = true;
        CanFsd.IgnoreError = IsSilentMetarError;
        CanFsd.MetarReceived += (icao, report) => MMI.HostInvoke(() => StoreMetar(icao, report));
    }

    /// <summary>收到不久的 METAR（新加入的本机进程用）。</summary>
    internal static List<(string Airport, string Report)> RecentMetars()
    {
        lock (metars) return metars.Where(m => DateTime.UtcNow - m.Value.At < TimeSpan.FromMinutes(30)).Select(m => (m.Key, m.Value.Report)).ToList();
    }

    internal static void MarkMetarRequest(string airport, bool manual)
    {
        lock (metarRequested)
        {
            lastMetarManual = manual;
            if (manual) metarManual.Add(airport);
        }
    }

    /// <summary>
    /// 天气错误（$ER 9）是否来自自动请求。can-fsd 的机场字段是空的，机场只在说明里（“No METAR available for ZBAA”）；
    /// 请求太频繁、服务器忙的错误没有机场，但都是立即回复，按最近一次请求算。
    /// </summary>
    internal static bool IsSilentMetarError(string packet)
    {
        var fields = packet.Split(':', 5);
        if (fields.Length < 4 || fields[2].TrimStart('0') != "9") return false;
        var airport = fields[3].Trim().ToUpperInvariant();
        if (airport == "" && fields.Length == 5) airport = Regex.Match(fields[4], @"\bfor ([A-Z0-9]{4})\s*$").Groups[1].Value;
        lock (metarRequested) return airport == "" ? !lastMetarManual : !metarManual.Remove(airport);
    }

    internal static void StoreMetar(string icao, string report)
    {
        icao = icao.ToUpperInvariant();
        lock (metars) metars[icao] = (report, DateTime.UtcNow);
        lock (metarRequested) metarManual.Remove(icao);
        MetarChanged?.Invoke(icao);
    }
}
