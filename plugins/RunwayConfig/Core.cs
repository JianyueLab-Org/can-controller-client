using System.Text.RegularExpressions;

namespace RunwayConfig;

/// <summary>风：真向（度）、稳定风和阵风（米 / 秒）。Forecast 表示 METAR 报 VRB、改用了 TAF 的风。</summary>
public sealed record Wind(bool Valid = false, bool Variable = false, int Dir = 0, double Speed = 0, double Gust = 0, bool Stale = false, bool Forecast = false);

public sealed record RunwayEnd(string Name, double Bearing, bool Dep = false, bool Arr = false);

/// <summary>Ends 按跑道号排列，第一个（小号）是方向的基准。</summary>
public sealed record Airport(string Icao, IReadOnlyList<RunwayEnd> Ends)
{
    public string List(bool dep) => string.Join(" ", Ends.Where(e => dep ? e.Dep : e.Arr).Select(e => e.Name));
}

/// <summary>对当前运行跑道的判断：灰、正常、黄、红。</summary>
public enum Status { Unknown, Ok, Over, Exceeded }

/// <summary>Direction：建议的方向，-1 = 没有建议。Tailwind：当前运行跑道里最大的顺风分量。</summary>
public sealed record Advice(Status Status, double Tailwind, int Direction);

/// <summary>跑道推荐规则，移植自 EuroScope 插件 ES-Auto-RWY 的 core.hpp。不依赖客户端，由 tools/RunwayCheck 测试。</summary>
public static class Core
{
    public static readonly Wind NoWind = new();
    private const double MaxCrosswind = 10, MaxTailwind = 5, Eps = 1e-6; // 侧风上限来自 ZUTF 的 SOP

    // ---------------------------------------------------------------- 报文

    /// <summary>报文只写日、时、分：取离 now 前后三天内的那一天；没有则为 null。</summary>
    private static DateTime? At(DateTime now, string day, string hour, string minute)
    {
        for (int k = -3; k <= 3; k++)
            if (now.Date.AddDays(k) is var d && d.Day == int.Parse(day)) return d.AddHours(int.Parse(hour)).AddMinutes(int.Parse(minute));
        return null;
    }

    /// <summary>观测时间不在近 3 小时内（服务器有时给出几天前的报文）。</summary>
    public static bool IsStale(string metar, DateTime now)
    {
        var m = Regex.Match(metar, @"\b(\d{2})(\d{2})(\d{2})Z\b");
        return !m.Success || At(now, m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value) is not { } at
            || now - at > TimeSpan.FromHours(3) || at - now > TimeSpan.FromHours(1);
    }

    public static Wind ParseWind(string metar)
    {
        foreach (var token in Tokens(metar))
        {
            if (token is "TEMPO" or "BECMG" or "RMK") break; // 后面的风属于趋势，不是观测
            var m = Regex.Match(token, @"^(\d{3}|VRB)P?(\d{2,3})(?:GP?(\d{2,3}))?(MPS|KT|KMH)$");
            if (!m.Success) continue;
            double unit = m.Groups[4].Value switch { "MPS" => 1, "KT" => 1852.0 / 3600, _ => 1 / 3.6 };
            bool variable = m.Groups[1].Value == "VRB";
            return new Wind(true, variable, variable ? 0 : int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value) * unit,
                m.Groups[3].Success ? int.Parse(m.Groups[3].Value) * unit : 0);
        }
        return NoWind;
    }

    /// <summary>一次回复里的多份 TAF，按机场分开。</summary>
    public static Dictionary<string, string> SplitTafs(string text)
    {
        var tafs = new Dictionary<string, string>();
        string icao = "";
        foreach (var token in Tokens(text))
        {
            if (token == "TAF") icao = "";
            else if (icao == "" && IsMainland(token)) tafs[icao = token] = "";
            else if (icao != "") tafs[icao] += token + " ";
        }
        return tafs;
    }

    /// <summary>TAF 在 now 的主导风；TEMPO、PROB 不算。</summary>
    public static Wind ParseTafWind(string taf, DateTime now)
    {
        var wind = NoWind;
        bool started = false, applies = false, becoming = false;
        foreach (var token in Tokens(taf))
        {
            if (token == "RMK") break;
            if (token is "BECMG" or "TEMPO" || token.StartsWith("PROB", StringComparison.Ordinal))
            {
                becoming = token == "BECMG";
                applies = false;
            }
            else if (Regex.Match(token, @"^(\d{2})(\d{2})/(\d{2})(\d{2})$") is { Success: true } p)
            {
                var begin = At(now, p.Groups[1].Value, p.Groups[2].Value, "0");
                var end = At(now, p.Groups[3].Value, p.Groups[4].Value, "0");
                // 新 TAF 提前几小时发布并取代旧的，还没生效时用它的起始风
                if (!started && (begin == null || begin > now.AddHours(6) || end <= now)) return NoWind;
                applies = !started || (becoming && end <= now); // 变化到时段结束才算完成
                started = true;
            }
            else if (Regex.Match(token, @"^FM(\d{2})(\d{2})(\d{2})$") is { Success: true } f)
                applies = started && At(now, f.Groups[1].Value, f.Groups[2].Value, f.Groups[3].Value) <= now;
            else if (applies && ParseWind(token) is { Valid: true } w) wind = w;
        }
        return wind;
    }

    private static string[] Tokens(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    // ---------------------------------------------------------------- 程序图

    /// <summary>
    /// 一个机场的程序图里着陆跑道 runways 要显示的：RNAV 进场程序（“STAR … · 名称 跑道…”，跑道没有 RNAV 的才用传统的 conventional），以及 ILS Z 进近（“IAP · 跑道 ILS Z”），
    /// 只有一种盲降、不分 X / Y / Z 的跑道用 “ILS”。进场过渡段（“STAR CONV · ESBAG.SASAN7”）没写跑道，跟着它的程序。
    /// </summary>
    public static HashSet<string> ArrivalMaps(IReadOnlyCollection<string> names, IReadOnlySet<string> conventional, IReadOnlyCollection<string> runways)
    {
        var result = new HashSet<string>();
        var stars = names.Where(n => n.StartsWith("STAR ", StringComparison.Ordinal) && n.Contains(" · ")).Select(n => (Map: n, Words: Tokens(n.Split(" · ")[1]))).ToList();
        var used = runways.SelectMany(r =>
        {
            var all = stars.Where(s => s.Words.Skip(1).Contains(r)).ToList();
            var rnav = all.Where(s => !conventional.Contains(s.Map)).ToList();
            return rnav.Count > 0 ? rnav : all;
        }).ToList();
        result.UnionWith(used.Select(s => s.Map));
        var procedures = used.Select(s => s.Words[0]).ToHashSet();
        result.UnionWith(stars.Where(s => s.Words is [var name] && name.Split('.') is [_, var main] && procedures.Contains(main)).Select(s => s.Map));
        foreach (var runway in runways)
            if (new[] { $"IAP · {runway} ILS Z", $"IAP · {runway} ILS" }.FirstOrDefault(names.Contains) is { } ils) result.Add(ils);
        return result;
    }

    /// <summary>
    /// 是否传统进场。旧配置包图名里的 RNAV / CONV 有错（浦东、虹桥标反，广州、深圳全标 CONV），所以先看航路点：
    /// 没有 RNAV 航路点（PD201）又经过径向 / DME 定位点（D202X、TAN32）或在导航台（两三个字母）结束的是传统；
    /// 不经过定位点、在 RNAV 航路点结束的是 RNAV；其余按图名。
    /// </summary>
    public static bool IsConventional(string name, IEnumerable<string> lines)
    {
        var segments = lines.Select(l => l.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Where(s => s.Length > 0).ToList();
        var ends = segments.Select(s => s[^1]).Except(segments.Select(s => s[0])).ToList();
        static bool Rnav(string p) => Regex.IsMatch(p, @"^[A-Z]{2}\d{1,3}$");
        bool rnav = segments.SelectMany(s => s).Any(Rnav);
        bool fixes = segments.SelectMany(s => s).Any(p => Regex.IsMatch(p, @"^(D\d{3}[A-Z]|[A-Z]{3}\d{2})$"));
        if (!rnav && (fixes || ends.Any(p => Regex.IsMatch(p, "^[A-Z]{1,3}$")))) return true;
        if (rnav && !fixes && ends.All(Rnav)) return false;
        return name.StartsWith("STAR CONV", StringComparison.Ordinal);
    }

    /// <summary>
    /// 延长线图里属于着陆跑道 runways 的线段序号。图里每个跑道端是一条长线和跟在后面的几条短刻度，没写跑道：
    /// 用长线靠近入口的一端认跑道（横向偏差最小），远端偏得多，平行跑道会认错。
    /// </summary>
    public static HashSet<int> FinalLines(IReadOnlyList<((double Lat, double Lon) A, (double Lat, double Lon) B)> lines,
        IReadOnlyCollection<(string Name, double Lat, double Lon, double Bearing)> ends, IReadOnlyCollection<string> runways)
    {
        static (double X, double Y) Offset((double Lat, double Lon) from, (double Lat, double Lon) to) =>
            ((to.Lon - from.Lon) * 60 * Cos(from.Lat), (to.Lat - from.Lat) * 60); // 海里
        static double Length((double X, double Y) v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);

        var result = new HashSet<int>();
        bool wanted = false;
        for (int i = 0; i < lines.Count; i++)
        {
            var (a, b) = lines[i];
            if (Length(Offset(a, b)) > 3)
            {
                var nearest = ends.Select(e =>
                {
                    var (toA, toB) = (Offset((e.Lat, e.Lon), a), Offset((e.Lat, e.Lon), b));
                    var p = Length(toA) < Length(toB) ? toA : toB;
                    double final = -(p.X * Cos(90 - e.Bearing) + p.Y * Cos(e.Bearing)); // 入口往进近方向
                    return (e.Name, Out: final, Side: Math.Abs(p.X * Cos(e.Bearing) - p.Y * Cos(90 - e.Bearing)));
                }).Where(e => e.Out is > -0.2 and < 3 && e.Side < 0.2).OrderBy(e => e.Side).FirstOrDefault();
                wanted = nearest.Name != null && runways.Contains(nearest.Name);
            }
            if (wanted) result.Add(i);
        }
        return result;
    }

    // ---------------------------------------------------------------- 跑道与规则

    /// <summary>中国大陆各飞行情报区的机场。</summary>
    public static bool IsMainland(string icao) => icao.Length == 4 && icao[0] == 'Z' && "BGHJLPSUWY".Contains(icao[1]);

    /// <summary>有固定分工的跑道，没写的混合起降。Cross 是与其他跑道交叉、只用于起飞的跑道，风合适时才加入。</summary>
    private sealed record Roles(string Dep, string Arr, string Cross = "")
    {
        public static bool Has(string? list, string name) => list != null && list.Split(' ').Contains(name);
    }

    // 来源：各飞行情报区 SOP；ZJHK、ZLLL、ZLXY、ZSFZ、ZWWW 取自 NAIP 2613
    private static readonly Dictionary<string, Roles> RoleTable = new()
    {
        ["ZBAA"] = new("18L 36R", "01 19"),
        ["ZBAD"] = new("17L 35R", "01L 19R 17R 35L", "11L"),
        ["ZBTJ"] = new("16R 34L", "16L 34R"),
        ["ZGGG"] = new("01R 19L 02L 20R", "01L 19R 02R 20L"),
        ["ZGHA"] = new("18R 36L", "18L 36R"),
        ["ZGSZ"] = new("16L 34R", "16R 34L"),
        ["ZHHH"] = new("05L 23R", "05R 23L"),
        ["ZJHK"] = new("10 28", "09 27"),
        ["ZLLL"] = new("18L 36R", "01 19"),
        ["ZLXY"] = new("06L 24R", "06R 24L"),
        ["ZSFZ"] = new("04 22", "03 21"),
        ["ZSPD"] = new("17L 16R 35R 34L", "17R 16L 35L 34R"),
        ["ZSSS"] = new("18R 36L", "18L 36R"),
        ["ZUCK"] = new("02R 20L 03L 21R", "02L 20R 03R 21L"),
        ["ZUGY"] = new("01L 19L", "01R 19R"),
        ["ZUTF"] = new("", "", "11"),
        ["ZWWW"] = new("08R 26L", "08L 26R"),
    };

    public static bool HasRoles(string icao) => RoleTable.ContainsKey(icao);

    /// <summary>顺风上限（米 / 秒，干跑道）。</summary>
    public static double TailwindLimit(string icao) => icao switch
    {
        "ZHCC" => 2.5,
        "ZGHA" or "ZGSZ" => 3,
        "ZSNJ" => 3.5,
        _ => icao.StartsWith("ZS", StringComparison.Ordinal) ? 3 : 3.5
    };

    /// <summary>真航向（METAR 的风是真向）。平面近似，跑道长度内足够。</summary>
    public static double Bearing(double lat1, double lon1, double lat2, double lon2) =>
        (Math.Atan2((lon2 - lon1) * Cos(lat1), lat2 - lat1) * 180 / Math.PI + 360) % 360;

    /// <summary>由跑道入口坐标建机场：航向取到对头入口的方位。</summary>
    public static Airport Build(string icao, IEnumerable<(string Name, double Lat, double Lon)> thresholds)
    {
        var all = thresholds.Where(t => Regex.IsMatch(t.Name, @"^\d{2}[LCR]?$")).DistinctBy(t => t.Name)
            .OrderBy(t => t.Name, StringComparer.Ordinal).ToDictionary(t => t.Name);
        return new Airport(icao, all.Values.Select(t => new RunwayEnd(t.Name,
            all.TryGetValue(Opposite(t.Name), out var o) ? Bearing(t.Lat, t.Lon, o.Lat, o.Lon)
                : int.Parse(t.Name[..2]) * 10)).ToList()); // shortcut: 数据缺对头入口时用跑道号的磁向，差几度；要更准就在配置包里补入口坐标
    }

    private static string Opposite(string name) => ((int.Parse(name[..2]) + 17) % 36 + 1).ToString("00")
        + (name[2..] switch { "L" => "R", "R" => "L", var s => s });

    private static double Cos(double degrees) => Math.Cos(degrees * Math.PI / 180);

    private static double Tailwind(Wind w, double bearing) => -w.Speed * Cos(w.Dir - bearing);

    /// <summary>0 = 与第一条跑道（小号）同向，1 = 反向，-1 = 交叉。</summary>
    private static int DirectionOf(Airport a, RunwayEnd e)
    {
        double c = Cos(e.Bearing - a.Ends[0].Bearing);
        return Math.Abs(c) < 0.5 ? -1 : c > 0 ? 0 : 1;
    }

    /// <summary>没有风的资料时交叉跑道保持原样。</summary>
    private static bool CrossUsable(Airport a, RunwayEnd e, Wind w) =>
        !w.Valid ? e.Dep
        : w.Variable ? w.Speed <= TailwindLimit(a.Icao)
        : Tailwind(w, e.Bearing) <= TailwindLimit(a.Icao) && Math.Abs(Tailwind(w, e.Bearing + 90)) <= MaxCrosswind;

    public static Airport ConfigFor(Airport a, int direction, Wind w)
    {
        var roles = RoleTable.GetValueOrDefault(a.Icao);
        return a with
        {
            Ends = a.Ends.Select(e => DirectionOf(a, e) is var d && d < 0
                ? e with { Dep = Roles.Has(roles?.Cross, e.Name) && CrossUsable(a, e, w), Arr = false }
                : e with { Dep = d == direction && !Roles.Has(roles?.Arr, e.Name), Arr = d == direction && !Roles.Has(roles?.Dep, e.Name) }).ToList()
        };
    }

    /// <summary>跑道更接近东西向：按东向 / 西向选，否则按北向 / 南向。</summary>
    public static bool IsEastWest(Airport a) => Math.Abs(Cos(a.Ends[0].Bearing)) < 0.5;

    /// <summary>向北（东）或向南（西）起降的配置。</summary>
    public static Airport HeadingConfig(Airport a, bool north, Wind w)
    {
        double b = a.Ends[0].Bearing;
        bool firstIsNorth = Cos(IsEastWest(a) ? b - 90 : b) > 0;
        return ConfigFor(a, north == firstIsNorth ? 0 : 1, w);
    }

    public static bool IsActive(Airport a) => a.Ends.Any(e => e.Dep || e.Arr);

    public static HashSet<int> ActiveDirections(Airport a) =>
        a.Ends.Where(e => e.Dep || e.Arr).Select(e => DirectionOf(a, e)).Where(d => d >= 0).ToHashSet();

    /// <summary>next 启用了现在没在用的方向，需要管制员确认。</summary>
    public static bool IsReversal(Airport now, Airport next) =>
        ActiveDirections(now) is { Count: > 0 } from && !ActiveDirections(next).IsSubsetOf(from);

    public static bool SameConfig(Airport a, Airport b) => a.Ends.SequenceEqual(b.Ends);

    public static Advice Advise(Airport a, Wind w)
    {
        var active = ActiveDirections(a);
        int keep = active.Count == 1 ? active.Single() : -1;
        if (!w.Valid || w.Variable) return new(Status.Unknown, 0, keep);

        int best = Tailwind(w, a.Ends[0].Bearing) <= 0 ? 0 : 1; // 静风为 0
        if (active.Count == 0) return new(Status.Unknown, 0, best);

        var used = a.Ends.Where(e => e.Dep || e.Arr).ToList();
        double worst = used.Max(e => Tailwind(w, e.Bearing));
        // 交叉跑道顺风时去掉它即可，不是换向的理由
        double main = used.Where(e => DirectionOf(a, e) >= 0).Max(e => Tailwind(w, e.Bearing));
        double limit = TailwindLimit(a.Icao) + Eps;
        return new(worst > MaxTailwind + Eps ? Status.Exceeded : worst > limit ? Status.Over : Status.Ok, worst, main > limit ? best : keep);
    }

    /// <summary>推荐的配置；没有推荐或已经是这样时为 null。</summary>
    public static Airport? Recommend(Airport now, Wind w) =>
        Advise(now, w).Direction is >= 0 and var d && ConfigFor(now, d, w) is var next && !SameConfig(now, next) ? next : null;
}
