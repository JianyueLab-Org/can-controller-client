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

    private static List<(string, Coordinate)> Parse(FDP2.FDR fdr, bool procedures)
    {
        var result = new List<(string Name, Coordinate Location)>();
        void Add(string name, Coordinate c)
        {
            if (result.Count > 0 && result[^1].Name == name) return;
            result.Add((name, c));
        }
        if (Airspace2.GetAirport(fdr.DepAirport) is { } dep) Add(dep.ICAOName, dep.LatLong);

        var tokens = (fdr.Route ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Split('/')[0].ToUpperInvariant()).Where(t => t.Length > 0).ToList();
        List<(string Name, Coordinate Location)> star = new();
        if (procedures)
        {
            string sidName = fdr.SID?.Name ?? CanClearance.RouteSid(fdr), starName = fdr.STAR?.Name ?? CanClearance.RouteStar(fdr);
            bool Enroute(string t) => t != "DCT" && !IsSpeedLevel(t) && t != fdr.DepAirport && t != fdr.DesAirport;
            // 程序名不是航路点，从航路里拿掉，换成程序自己的航路点
            if (sidName.Length > 0 && tokens.FindIndex(t => t == sidName) is var at and >= 0) tokens.RemoveAt(at);
            if (starName.Length > 0 && tokens.FindLastIndex(t => t == starName) is var end and >= 0) tokens.RemoveAt(end);

            var first = tokens.FirstOrDefault(Enroute) ?? "";
            var sid = CanClearance.ProcedurePoints(fdr.DepAirport, sidName, fdr.DepartureRunway?.Name, first, arrival: false);
            // 航路从程序中间的点开始时，后面的部分不飞
            if (sid.FindLastIndex(p => p.Name == first) is var join and >= 0) sid.RemoveRange(join + 1, sid.Count - join - 1);
            foreach (var (name, location) in sid) Add(name, location);

            var last = tokens.LastOrDefault(Enroute) ?? "";
            star = CanClearance.ProcedurePoints(fdr.DesAirport, starName, fdr.ArrivalRunway?.Name, last, arrival: true);
            if (star.FindIndex(p => p.Name == last) is var entry and > 0) star.RemoveRange(0, entry);
            // 航路以航路代号结尾、直接接程序：飞到程序的第一个点
            if (star.Count > 0 && tokens.Count > 0 && Airspace2.GetAirway(tokens[^1]) != null) tokens.Add(star[0].Name);
        }
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token == "DCT" || IsSpeedLevel(token)) continue;
            var near = result.Count > 0 ? result[^1].Location : null;
            if (result.Count > 0 && Airspace2.GetAirway(token) is { } airway && i + 1 < tokens.Count)
            {
                var from = airway.Intersections.FindIndex(p => p.Name == result[^1].Name);
                var exit = tokens[i + 1].Split('/')[0];
                var to = airway.Intersections.FindIndex(p => p.Name == exit);
                if (from >= 0 && to >= 0)
                {
                    int step = to > from ? 1 : -1;
                    for (int k = from + step; k != to; k += step)
                        Add(airway.Intersections[k].Name, airway.Intersections[k].LatLong);
                    continue;
                }
            }
            if (Airspace2.GetIntersection(token, near) is { } fix) Add(fix.Name, fix.LatLong);
            else if (TryCoordinate(token, out var c)) Add(token, c);
        }

        foreach (var (name, location) in star) Add(name, location);
        if (Airspace2.GetAirport(fdr.DesAirport) is { } des) Add(des.ICAOName, des.LatLong);
        return result;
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
