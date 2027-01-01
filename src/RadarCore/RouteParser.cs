using System;
using System.Collections.Generic;
using System.Linq;

namespace vatsys;

/// <summary>
/// 把飞行计划航路字符串解析成航路点坐标（vatSys FDR.ParsedRoute 的简化版，FDP2 未移植）：
/// 起飞机场 → 航路点 / 航路（按前后点截取航路上的点）→ 目的机场。DCT、速度高度组、无法识别的程序名跳过；
/// “点/速度高度”取斜线前的点；同名点取离上一个点最近的。结果按计划缓存，航路字符串变化时重算。
/// procedures = true 时在航路两端加上离场、进场程序的航路点（航路首尾的 “程序/跑道”，NavData sids.txt / stars.txt）；
/// 进程单只列航路上的点，不加。
/// </summary>
public static class RouteParser
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FDP2.FDR, Cache> Caches = new(), FullCaches = new();

    private sealed class Cache
    {
        public string Key = "";
        public List<(string Name, Coordinate Location)> Points = new();
    }

    public static List<(string Name, Coordinate Location)> Points(FDP2.FDR fdr, bool procedures = false)
    {
        var key = $"{fdr.DepAirport}|{fdr.Route}|{fdr.DesAirport}|{fdr.SID?.Name}|{fdr.DepartureRunway?.Name}|{fdr.STAR?.Name}|{fdr.ArrivalRunway?.Name}";
        var cache = (procedures ? FullCaches : Caches).GetValue(fdr, _ => new Cache());
        if (cache.Key != key)
        {
            cache.Points = Parse(fdr, procedures);
            cache.Key = key;
        }
        return cache.Points;
    }

    private static List<(string, Coordinate)> Parse(FDP2.FDR fdr, bool procedures) =>
        ParseRoute(fdr, procedures).Fixes.Select(f => (f.Name, f.Location)).ToList();

    private enum Part { Departure, Sid, Route, Star, Destination }

    /// <summary>航路点及其在航路文字里的出处：Token 是 Parsed.Tokens 的下标；在航路中间的点为航路代号的下标，MidAirway = true。</summary>
    private sealed record Fix(string Name, Coordinate Location, Part Part, int Token = -1, bool MidAirway = false);

    /// <summary>Head / Tail 是航路首尾的程序或机场（“程序/跑道”），Tokens 是中间的部分，都是原文。</summary>
    private sealed record Parsed(List<Fix> Fixes, List<string> Tokens, string Head, string Tail);

    private static string NameOf(string token) => token.Split('/')[0];

    private static Parsed ParseRoute(FDP2.FDR fdr, bool procedures)
    {
        var result = new List<Fix>();
        void Add(Fix fix)
        {
            if (result.Count == 0 || result[^1].Name != fix.Name) result.Add(fix);
            // 程序的出口点又写在航路里：出处改为航路，坐标不变
            else if (fix.Part == Part.Route) result[^1] = fix with { Location = result[^1].Location };
        }
        if (Airspace2.GetAirport(fdr.DepAirport) is { } dep) Add(new(dep.ICAOName, dep.LatLong, Part.Departure));

        var tokens = (fdr.Route ?? "").ToUpperInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
            .Where(t => NameOf(t).Length > 0).ToList();
        string head = "", tail = "";
        if (tokens.Count > 0 && NameOf(tokens[0]) == fdr.DepAirport) { head = tokens[0]; tokens.RemoveAt(0); }
        if (tokens.Count > 0 && NameOf(tokens[^1]) == fdr.DesAirport) { tail = tokens[^1]; tokens.RemoveAt(tokens.Count - 1); }
        List<(string Name, Coordinate Location)> star = new();
        if (procedures)
        {
            string sidName = fdr.SID?.Name ?? CanClearance.RouteSid(fdr), starName = fdr.STAR?.Name ?? CanClearance.RouteStar(fdr);
            bool Enroute(string t) => t != "DCT" && !IsSpeedLevel(t);
            // 程序名不是航路点，从航路里拿掉，换成程序自己的航路点
            if (sidName.Length > 0 && tokens.FindIndex(t => NameOf(t) == sidName) is var at and >= 0)
            {
                head = head.Length > 0 ? head + " " + tokens[at] : tokens[at];
                tokens.RemoveAt(at);
            }
            if (starName.Length > 0 && tokens.FindLastIndex(t => NameOf(t) == starName) is var end and >= 0)
            {
                tail = tail.Length > 0 ? tokens[end] + " " + tail : tokens[end];
                tokens.RemoveAt(end);
            }

            var first = NameOf(tokens.FirstOrDefault(Enroute) ?? "");
            var sid = CanClearance.ProcedurePoints(fdr.DepAirport, sidName, fdr.DepartureRunway?.Name, first, arrival: false);
            // 航路从程序中间的点开始时，后面的部分不飞
            if (sid.FindLastIndex(p => p.Name == first) is var join and >= 0) sid.RemoveRange(join + 1, sid.Count - join - 1);
            foreach (var (name, location) in sid) Add(new(name, location, Part.Sid));

            var last = NameOf(tokens.LastOrDefault(Enroute) ?? "");
            star = CanClearance.ProcedurePoints(fdr.DesAirport, starName, fdr.ArrivalRunway?.Name, last, arrival: true);
            if (star.FindIndex(p => p.Name == last) is var entry and > 0) star.RemoveRange(0, entry);
            // 航路以航路代号结尾、直接接程序：飞到程序的第一个点
            if (star.Count > 0 && tokens.Count > 0 && Airspace2.GetAirway(NameOf(tokens[^1])) != null) tokens.Add(star[0].Name);
        }
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = NameOf(tokens[i]);
            if (token == "DCT" || IsSpeedLevel(token)) continue;
            var near = result.Count > 0 ? result[^1].Location : null;
            if (result.Count > 0 && Airspace2.GetAirway(token) is { } airway && i + 1 < tokens.Count)
            {
                var from = airway.Intersections.FindIndex(p => p.Name == result[^1].Name);
                var exit = NameOf(tokens[i + 1]);
                var to = airway.Intersections.FindIndex(p => p.Name == exit);
                if (from >= 0 && to >= 0)
                {
                    int step = to > from ? 1 : -1;
                    for (int k = from + step; k != to; k += step)
                        Add(new(airway.Intersections[k].Name, airway.Intersections[k].LatLong, Part.Route, i, MidAirway: true));
                    continue;
                }
            }
            // 与进场程序相接的点用程序里的坐标（终端区航路点的名称各机场会重复，导航数据里未必有）
            if (star.Count > 0 && i == tokens.Count - 1 && token == star[0].Name) Add(new(token, star[0].Location, Part.Route, i));
            else if (result.Count > 0 && result[^1].Name == token) Add(new(token, result[^1].Location, Part.Route, i));
            else if (Airspace2.GetIntersection(token, near) is { } fix) Add(new(fix.Name, fix.LatLong, Part.Route, i));
            else if (TryCoordinate(token, out var c)) Add(new(token, c, Part.Route, i));
        }

        foreach (var (name, location) in star) Add(new(name, location, Part.Star));
        if (Airspace2.GetAirport(fdr.DesAirport) is { } des) Add(new(des.ICAOName, des.LatLong, Part.Destination));
        return new(result, tokens, head, tail);
    }

    /// <summary>
    /// 直飞菜单（vatSys MMI.OpenDirectToMenu）：前方可以直飞的点，以及选中后的航路文字：已飞过的部分、当前位置、DCT、该点和它后面的部分。
    /// 离场程序中间的点不列（航路文字写不出“从程序中间开始”）；程序还没飞完就直飞时去掉程序，只留跑道。
    /// </summary>
    public static List<(string Name, string Route)> DirectOptions(FDP2.FDR fdr, Coordinate here, double heading)
    {
        var options = new List<(string, string)>();
        var (fixes, tokens, head, tail) = ParseRoute(fdr, procedures: true);
        if (fixes.Count < 2) return options;
        int next = NextOnRoute(fixes.Select(f => (f.Name, f.Location)).ToList(), here, heading, onGround: false);

        var flown = fixes[next - 1];
        var before = Before(flown, tokens);
        if (flown.Part is Part.Departure or Part.Sid) head = fdr.DepartureRunway is { } runway ? fdr.DepAirport + "/" + runway.Name : "";
        string destination = fdr.ArrivalRunway is { } landing ? fdr.DesAirport + "/" + landing.Name : "";

        int lastSid = fixes.FindLastIndex(f => f.Part == Part.Sid);
        for (int i = next; i < fixes.Count; i++)
        {
            var to = fixes[i];
            if (to.Part == Part.Departure || to.Part == Part.Sid && i != lastSid || Conversions.CalculateDistance(here, to.Location) < 0.5) continue;
            var route = before.Prepend(head).Append(PlanPosition(here)).Append("DCT").Concat(After(to, tokens))
                .Append(to.Part == Part.Destination ? destination : tail);
            options.Add((to.Name, string.Join(" ", route.Where(t => t.Length > 0))));
        }
        return options;
    }

    /// <summary>航路文字里飞到 <paramref name="flown"/> 为止的部分；上一次直飞留下的位置点不累积。</summary>
    private static List<string> Before(Fix flown, List<string> tokens, bool dropPositions = true)
    {
        var before = new List<string>();
        if (flown.Part == Part.Route)
        {
            before.AddRange(tokens.Take(flown.Token + 1));
            if (flown.MidAirway) before.Add(flown.Name);
        }
        else if (flown.Part is Part.Star or Part.Destination) before.AddRange(tokens);
        while (dropPositions && before.Count > 0 && (before[^1] == "DCT" || TryCoordinate(before[^1], out _))) before.RemoveAt(before.Count - 1);
        return before;
    }

    /// <summary>航路文字里从 <paramref name="to"/> 开始的部分。</summary>
    private static IEnumerable<string> After(Fix to, List<string> tokens) => to.Part switch
    {
        Part.Route when to.MidAirway => tokens.Skip(to.Token).Prepend(to.Name),
        Part.Route => tokens.Skip(to.Token),
        Part.Sid => tokens.Prepend(to.Name),
        Part.Star => new[] { to.Name },
        _ => Enumerable.Empty<string>()
    };

    /// <summary>
    /// 在雷达上改航（vatSys StartGraphicReroute）时可以接回的点：前方的航路点，可直飞的规则同 <see cref="DirectOptions"/>。
    /// CanStart = 也可以从这个点开始改（航路上的点和离场程序最后一点；进场程序中间的点航路文字写不出）。
    /// </summary>
    public static List<(string Name, Coordinate Location, bool CanStart)> RerouteFixes(FDP2.FDR fdr, Coordinate here, double heading)
    {
        var fixes = ParseRoute(fdr, procedures: true).Fixes;
        if (fixes.Count < 2) return new();
        int next = NextOnRoute(fixes.Select(f => (f.Name, f.Location)).ToList(), here, heading, onGround: false);
        int lastSid = fixes.FindLastIndex(f => f.Part == Part.Sid);
        return fixes.Select((f, i) => (Fix: f, Index: i))
            .Where(x => x.Index >= next && x.Fix.Part != Part.Departure && (x.Fix.Part != Part.Sid || x.Index == lastSid))
            .Select(x => (x.Fix.Name, x.Fix.Location, x.Fix.Part is Part.Route or Part.Sid)).ToList();
    }

    /// <summary>
    /// 改航后的航路文字：从当前位置（from = null）或航路点 from 起，依次直飞 via，在 to 接回原航路。接不上（航班已飞过这些点）时为 null。
    /// </summary>
    public static string Reroute(FDP2.FDR fdr, Coordinate here, double heading, string from, IReadOnlyList<(string Name, Coordinate Location)> via, string to)
    {
        var ahead = RerouteFixes(fdr, here, heading);
        if (!ahead.Any(f => f.Name == to) || from != null && !ahead.Any(f => f.Name == from && f.CanStart)) return null;
        var (fixes, tokens, head, tail) = ParseRoute(fdr, procedures: true);
        int next = NextOnRoute(fixes.Select(f => (f.Name, f.Location)).ToList(), here, heading, onGround: false);
        int start = from == null ? next - 1 : fixes.FindIndex(next, f => f.Name == from);
        int end = fixes.FindIndex(start + 1, f => f.Name == to);
        if (end < 0) return null;
        List<string> before;
        Coordinate last;
        if (from == null)
        {
            before = Before(fixes[start], tokens);
            if (fixes[start].Part is Part.Departure or Part.Sid) head = fdr.DepartureRunway is { } runway ? fdr.DepAirport + "/" + runway.Name : "";
            before.Add(PlanPosition(here));
            last = here;
        }
        else
        {
            before = Before(fixes[start], tokens, dropPositions: false); // 起点本身可能就是经纬度点
            if (fixes[start].Part == Part.Sid) before.Add(from);
            last = fixes[start].Location;
        }
        foreach (var (name, location) in via)
        {
            before.Add("DCT");
            before.Add(PlanName(name, location, last));
            last = location;
        }
        before.Add("DCT");
        if (fixes[end].Part == Part.Destination) tail = fdr.ArrivalRunway is { } landing ? fdr.DesAirport + "/" + landing.Name : "";
        return string.Join(" ", before.Prepend(head).Concat(After(fixes[end], tokens)).Append(tail).Where(t => t.Length > 0));
    }

    /// <summary>点名在 near 附近能唯一解析回这个位置时用点名，否则写经纬度。</summary>
    private static string PlanName(string name, Coordinate location, Coordinate near) =>
        !string.IsNullOrEmpty(name) && Airspace2.GetAirway(name) == null && Airspace2.GetIntersection(name, near) is { } fix
            && Conversions.CalculateDistance(fix.LatLong, location) < 1 ? name : PlanPosition(location);

    /// <summary>计划航路里的经纬度点，精确到分，如 3959N11630E（先取整到分再拆，不会出现 60 分）。</summary>
    private static string PlanPosition(Coordinate c)
    {
        int lat = (int)Math.Round(Math.Abs(c.Latitude) * 60), lon = (int)Math.Round(Math.Abs(c.Longitude) * 60);
        return $"{lat / 60:00}{lat % 60:00}{(c.Latitude < 0 ? "S" : "N")}{lon / 60:000}{lon % 60:00}{(c.Longitude < 0 ? "W" : "E")}";
    }

    /// <summary>速度高度组，如 N0450F330、K0830S1010、M082F350。</summary>
    private static bool IsSpeedLevel(string t) =>
        t.Length >= 6 && t[0] is 'N' or 'K' or 'M' && char.IsAsciiDigit(t[1]) && t.Skip(1).Any(c => c is 'F' or 'S' or 'A' or 'M');

    /// <summary>ICAO 经纬度点：4530N12000E 或 45N120E。</summary>
    private static bool TryCoordinate(string t, out Coordinate c)
    {
        c = null;
        var m = System.Text.RegularExpressions.Regex.Match(t, @"^(\d{2})(\d{2})?([NS])(\d{3})(\d{2})?([EW])$");
        if (!m.Success) return false;
        double lat = int.Parse(m.Groups[1].Value) + (m.Groups[2].Success ? int.Parse(m.Groups[2].Value) / 60.0 : 0);
        double lon = int.Parse(m.Groups[4].Value) + (m.Groups[5].Success ? int.Parse(m.Groups[5].Value) / 60.0 : 0);
        c = new Coordinate(m.Groups[3].Value == "S" ? -lat : lat, m.Groups[6].Value == "W" ? -lon : lon);
        return true;
    }

    /// <summary>下一个还没飞过的点：取最近的点，若飞机已在它和下一点之间（离下一点比它更近），从下一点开始。</summary>
    public static int NextPoint(List<(string Name, Coordinate Location)> points, Coordinate here)
    {
        int nearest = 0;
        double best = double.MaxValue;
        for (int i = 0; i < points.Count; i++)
        {
            double d = Conversions.CalculateDistance(here, points[i].Location);
            if (d < best) { best = d; nearest = i; }
        }
        if (nearest + 1 < points.Count &&
            Conversions.CalculateDistance(here, points[nearest + 1].Location) < Conversions.CalculateDistance(points[nearest].Location, points[nearest + 1].Location))
            return nearest + 1;
        return nearest;
    }

    /// <summary>
    /// 带进离场程序时的下一个点：取离飞机最近的航段的终点，航向与航段相反时加罚。程序里来回的航段常常并排
    /// （三边、五边），只比到点的距离会跳过还没飞的部分。在地面时：靠近起飞机场从头开始，否则到终点。
    /// </summary>
    public static int NextOnRoute(List<(string Name, Coordinate Location)> points, Coordinate here, double heading, bool onGround)
    {
        if (points.Count < 2) return 0;
        if (onGround)
            return Conversions.CalculateDistance(here, points[0].Location) <= Conversions.CalculateDistance(here, points[^1].Location) ? 1 : points.Count - 1;
        const double reversePenalty = 10; // 海里，航向完全相反时
        double cos = Math.Cos(here.Latitude * Math.PI / 180);
        (double X, double Y) Local(Coordinate c) => (Math.IEEERemainder(c.Longitude - here.Longitude, 360) * cos * 60, (c.Latitude - here.Latitude) * 60);
        int best = 1;
        double least = double.MaxValue;
        var a = Local(points[0].Location);
        for (int i = 1; i < points.Count; i++)
        {
            var b = Local(points[i].Location);
            double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
            double t = length == 0 ? 0 : Math.Clamp(-(a.X * dx + a.Y * dy) / length, 0, 1);
            double x = a.X + t * dx, y = a.Y + t * dy;
            double turn = length == 0 ? 0 : Math.Abs(Math.IEEERemainder(Math.Atan2(dx, dy) * 180 / Math.PI - heading, 360));
            double cost = Math.Sqrt(x * x + y * y) + turn / 180 * reversePenalty;
            if (cost < least) { least = cost; best = i; }
            a = b;
        }
        return best;
    }
}
