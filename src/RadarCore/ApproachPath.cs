using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace vatsys;

/// <summary>
/// 航路显示末段的 ILS 进近（NavData apps.txt）：计划有落地跑道（航路末尾 “程序/跑道” 或 “目的地/跑道”）时，
/// 把目的机场换成 起始进近点 → 中间点 → 最后进近点 → 跑道入口。没有落地跑道或该跑道没有 ILS 时不变。
/// 过渡段优先取与 STAR 最后一点相接的，否则取从航路最后一点飞过去总距离最短的；复飞段不画。
/// </summary>
public static class ApproachPath
{
    internal sealed record Fix(string Name, Coordinate Location);

    /// <summary>Transitions：起始进近点 → 该过渡段的点（含起始点）；Final：中间进近点到跑道入口。</summary>
    internal sealed record Procedure(string Runway, string Ident, Dictionary<string, List<Fix>> Transitions, List<Fix> Final);

    /// <summary>StarEnds：“程序/跑道” → STAR 最后一个点；不分跑道的程序键为 “程序/---”。</summary>
    internal sealed record AirportData(List<Procedure> Ils, Dictionary<string, Fix> StarEnds);

    private static readonly Dictionary<string, Task<AirportData>> Airports = new(StringComparer.OrdinalIgnoreCase);
    private static string folder;

    /// <summary>测试用：指定导航数据目录。</summary>
    internal static void UseFolder(string path)
    {
        lock (Airports) { folder = path; Airports.Clear(); }
    }

    /// <summary>apps.txt 有三十多兆，按机场在后台读一次；还没读完时返回 null，读完后通知重画。</summary>
    internal static Task<AirportData> LoadAsync(string airport)
    {
        lock (Airports)
        {
            if (Airports.TryGetValue(airport, out var task)) return task;
            var path = folder ?? Helpers.GetNavDataFolder();
            Airports[airport] = task = Task.Run(() =>
            {
                try { return Load(path, airport); }
                catch (Exception ex)
                {
                    Errors.Add(new Exception($"{airport} 进近数据读取失败：{ex.Message}"), "NavData");
                    return new AirportData(new(), new());
                }
            });
            task.ContinueWith(_ => MMI.HostInvoke(Traffic.NotifyChanged), TaskScheduler.Default);
            return task;
        }
    }

    private static IEnumerable<string[]> Section(string path, string airport)
    {
        if (!File.Exists(path)) yield break;
        bool inside = false;
        string header = "[" + airport.ToUpperInvariant() + "]";
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length > 0 && line[0] == '[')
            {
                if (inside) yield break;
                inside = line.TrimEnd() == header;
            }
            else if (inside && line.Length > 0 && line[0] != ';')
                yield return line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        }
    }

    /// <summary>从第 start 列起找相邻的纬度、经度两列，返回纬度所在列；没有为 -1（航向段、雷达引导段）。</summary>
    private static int FindPosition(string[] f, int start, out Coordinate position)
    {
        for (int i = start; i + 1 < f.Length; i++)
            if (f[i].Contains('.') && f[i + 1].Contains('.')
                && double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                && double.TryParse(f[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
            {
                position = new Coordinate(lat, lon);
                return i;
            }
        position = null;
        return -1;
    }

    private static AirportData Load(string path, string airport)
    {
        // 跑道 程序 航路点 [类型 / 过渡段] 高度 纬度 经度 过渡段名（---- = 最后段）；MAP 之后是复飞
        var procedures = new List<Procedure>();
        var missed = new HashSet<Procedure>();
        foreach (var f in Section(Path.Combine(path, "apps.txt"), airport))
        {
            if (f.Length < 6 || !f[1].StartsWith("ILS", StringComparison.Ordinal)) continue;
            var p = procedures.Find(x => x.Runway == f[0] && x.Ident == f[1]);
            if (p == null) procedures.Add(p = new Procedure(f[0], f[1], new(), new()));
            // “/T085/UD14.5” 一类是按台的航向和距离飞，坐标是台的位置，不是要飞过的点
            if (missed.Contains(p) || f[2][0] == '/' || f[3][0] == '/') continue;
            int at = FindPosition(f, 3, out var location);
            if (at < 0 || at + 2 >= f.Length) continue;
            var fix = new Fix(f[2], location);
            string transition = f[at + 2];
            if (transition == "----")
            {
                p.Final.Add(fix);
                if (f[3] == "MAP") missed.Add(p);
            }
            else
            {
                if (!p.Transitions.TryGetValue(transition, out var list)) p.Transitions[transition] = list = new();
                list.Add(fix);
            }
        }
        procedures.RemoveAll(p => p.Final.Count == 0);

        // 程序 航路点 高度 跑道 纬度 经度
        var ends = new Dictionary<string, Fix>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Section(Path.Combine(path, "stars.txt"), airport))
            if (f.Length >= 6 && f[0] != "T" && f[2][0] != '/' && FindPosition(f, 4, out var location) == 4)
                ends[f[0] + "/" + f[3]] = new Fix(f[1], location);
        return new AirportData(procedures, ends);
    }

    /// <summary>选 ILS 和过渡段，返回要飞的点；没有合适的为空。</summary>
    internal static List<Fix> Select(AirportData data, string runway, string star, Coordinate from)
    {
        // 同一跑道有几条 ILS 时按 Z、不带字母、Y、X… 的次序
        var candidates = data.Ils.Where(p => p.Runway == runway)
            .OrderBy(p => p.Ident == "ILSZ" ? "" : p.Ident == "ILS" ? "0" : new string((char)('Z' - p.Ident[^1] + '1'), 1), StringComparer.Ordinal).ToList();
        if (candidates.Count == 0) return new();
        Fix end = null;
        if (!string.IsNullOrEmpty(star) && !data.StarEnds.TryGetValue(star + "/" + runway, out end)) data.StarEnds.TryGetValue(star + "/---", out end);
        if (end != null)
        {
            foreach (var p in candidates)
                if (p.Transitions.TryGetValue(end.Name, out var joined)) return Join(joined, p.Final);
            foreach (var p in candidates)
                if (p.Final.FindIndex(f => f.Name == end.Name) is >= 0 and var i) return p.Final.Skip(i).ToList();
            from = end.Location;
        }
        var best = candidates[0];
        return best.Transitions.Count == 0 ? best.Final.ToList()
            : best.Transitions.Values.Select(t => Join(t, best.Final)).MinBy(path => Length(from, path));
    }

    private static List<Fix> Join(List<Fix> transition, List<Fix> final)
    {
        var path = transition.ToList();
        path.AddRange(path[^1].Name == final[0].Name ? final.Skip(1) : final);
        return path;
    }

    private static double Length(Coordinate from, List<Fix> path)
    {
        double total = from == null ? 0 : Conversions.CalculateDistance(from, path[0].Location);
        for (int i = 1; i < path.Count; i++) total += Conversions.CalculateDistance(path[i - 1].Location, path[i].Location);
        return total;
    }

    // ---------------------------------------------------------------- 已飞到进近的哪一点

    private sealed class Progress
    {
        public string Key = "";
        public List<Fix> Path = new();
        /// <summary>下一个要飞的点。只增不减，转弯或三边经过跑道旁时航路不会来回跳；复飞离开后归零。</summary>
        public int Next;
    }

    private static readonly ConditionalWeakTable<FDP2.FDR, Progress> Flights = new();

    /// <summary>距跑道入口这么近（海里）才判断进近飞到哪里。</summary>
    private const double Terminal = 60;

    /// <summary>
    /// 把还没飞的航路点（最后一个是目的机场）接上 ILS 进近；没有进近可画时原样返回。
    /// </summary>
    /// <param name="route">完整航路，最后一点为目的机场。</param>
    /// <param name="next">下一个航路点在 route 里的位置。</param>
    public static List<(string Name, Coordinate Location)> Extend(FDP2.FDR fdr, RDP.RadarTrack radar,
        List<(string Name, Coordinate Location)> route, int next)
    {
        var ahead = route.Skip(next).ToList();
        if (fdr.ArrivalRunway?.Name is not { Length: > 0 } runway || route.Count == 0 || route[^1].Name != fdr.DesAirport) return ahead;
        if (LoadAsync(fdr.DesAirport) is not { IsCompletedSuccessfully: true } loaded) return ahead;

        var progress = Flights.GetValue(fdr, _ => new Progress());
        string key = $"{fdr.DesAirport}|{runway}|{fdr.STAR?.Name}|{fdr.Route}";
        if (progress.Key != key)
        {
            progress.Key = key;
            progress.Path = Select(loaded.Result, runway, fdr.STAR?.Name, route.Count > 1 ? route[^2].Location : radar.LatLong);
            progress.Next = 0;
        }
        var path = progress.Path;
        if (path.Count == 0) return ahead;
        Advance(progress, radar);

        // 已在进近上就不再回头画航路点；最后一个航路点就是起始进近点时不重复
        var result = progress.Next > 0 ? new() : ahead.Take(ahead.Count - 1).ToList();
        foreach (var fix in path.Skip(progress.Next))
            if (result.Count == 0 || result[^1].Name != fix.Name) result.Add((fix.Name, fix.Location));
        return result;
    }

    private static void Advance(Progress progress, RDP.RadarTrack radar)
    {
        var path = progress.Path;
        var threshold = path[^1].Location;
        double toThreshold = Conversions.CalculateDistance(radar.LatLong, threshold);
        if (radar.OnGround || radar.GroundSpeed <= 30 || toThreshold > Terminal) return;
        if (progress.Next == path.Count - 1 && toThreshold > 2
            && Turn(Conversions.CalculateTrack(radar.LatLong, threshold), radar.Heading) > 90)
        {
            progress.Next = 0;
            return;
        }
        // 从最后一段往前找飞机正沿着飞的航段：在段内、偏离不到 2 海里、航向相差不到 45°
        for (int i = path.Count - 1; i > progress.Next; i--)
        {
            var (a, b) = (path[i - 1].Location, path[i].Location);
            double leg = Conversions.CalculateDistance(a, b), track = Conversions.CalculateTrack(a, b);
            if (leg < 0.1 || Turn(track, radar.Heading) > 45) continue;
            double distance = Conversions.CalculateDistance(a, radar.LatLong);
            double angle = Conversions.DegreesToRadians(Conversions.CalculateTrack(a, radar.LatLong) - track);
            double along = distance * Math.Cos(angle), across = Math.Abs(distance * Math.Sin(angle));
            if (along < 0 || along > leg || across > 2) continue;
            progress.Next = i;
            return;
        }
    }

    private static double Turn(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);
}
