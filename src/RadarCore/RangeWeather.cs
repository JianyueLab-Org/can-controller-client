using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace vatsys;

/// <summary>
/// 雷达左上角的简易天气：连线时自动向服务器取可见范围内各机场的 METAR，只留风和修正海压（用户要求）。
/// 机场取配置包 Airspace.xml 列出的（没有列时用导航数据的），有席位的机场在前，再按离可见中心的远近排；范围同可见范围圈。
/// 每 10 秒最多请求一个机场（can-fsd 每个连接每分钟只接受 8 次，留两次给手动请求），每个机场 10 分钟更新一次；服务器没有该机场天气时不提示。
/// </summary>
public static class RangeWeather
{
    /// <summary>最多取这么多个机场（有席位的、近的优先）。</summary>
    public const int MaxAirports = 40;
    internal static readonly TimeSpan Refresh = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Spacing = TimeSpan.FromSeconds(10), Expire = TimeSpan.FromMinutes(90);
    private static readonly Dictionary<string, DateTime> asked = new();
    private static readonly List<string> wanted = new();
    private static DateTime lastRequest;

    /// <summary>排到自动请求的最前面（用户新加的机场、本机其他进程要的机场）。界面线程。</summary>
    public static void Want(string icao)
    {
        if (!wanted.Contains(icao)) wanted.Add(icao);
    }

    /// <summary>要显示的行，如 “ZSPD 09005MPS Q1018”；未连线或关闭时为空。</summary>
    public static IReadOnlyList<string> Lines { get; private set; } = Array.Empty<string>();

    /// <summary>
    /// 主窗口每秒调用一次。added 是用户自己加的机场（不限范围，排在最后，没有天气也列出），hidden 是用户删掉的。返回显示内容是否变了。
    /// </summary>
    public static bool Tick(bool enabled, DateTime now, IReadOnlyCollection<string> added, IReadOnlyCollection<string> hidden)
    {
        var lines = new List<string>();
        if (Network.IsConnected && CanFsd.Current is { } login)
        {
            var airports = !enabled ? new() : InRange(VisibilityCenters.Current, VisibilityCenters.RadioRange(login.Range, login.Facility))
                .Except(hidden).Except(added).Concat(added).ToList();
            if (now - lastRequest >= Spacing)
            {
                var next = wanted.FirstOrDefault();
                if (next != null) wanted.RemoveAt(0);
                else next = airports.FirstOrDefault(a => !asked.TryGetValue(a, out var at) || now - at >= Refresh);
                if (next != null)
                {
                    lastRequest = asked[next] = now;
                    CanClearance.RequestMetar(next);
                }
            }
            lines.AddRange(airports.Select(a => Line(a, CanClearance.Metar(a, now - Expire)) is { Length: > 0 } l ? l
                : added.Contains(a) ? a + " --" : "").Where(l => l != ""));
        }
        else { asked.Clear(); wanted.Clear(); } // 重新连线后马上重新取
        if (lines.SequenceEqual(Lines)) return false;
        Lines = lines;
        return true;
    }

    internal static List<string> InRange(IReadOnlyList<Coordinate> centers, int range)
    {
        if (centers.Count == 0) return new();
        IEnumerable<Airspace2.Airport> all = Airspace2.SystemAirports.Count > 0
            ? Airspace2.SystemAirports.Select(Airspace2.GetAirport).Where(a => a != null)
            : Airspace2.Airports.Values;
        var staffed = SectorsVolumes.Sectors.Select(s => (s.Callsign ?? "").Split('_')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return all.Select(a => (a.ICAOName, Distance: centers.Min(c => Conversions.CalculateDistance(c, a.LatLong))))
            .Where(a => a.Distance <= range)
            .OrderBy(a => staffed.Contains(a.ICAOName) ? 0 : 1).ThenBy(a => a.Distance).ThenBy(a => a.ICAOName, StringComparer.Ordinal)
            .Take(MaxAirports).Select(a => a.ICAOName).ToList();
    }

    /// <summary>METAR → “机场 风 修压”，按报文原样（MPS / KT，Q 或 A）；两样都没有时为空。</summary>
    internal static string Line(string icao, string report)
    {
        // 趋势（BECMG / TEMPO）和 RMK 后面的风不是当前的
        report = Regex.Split(report ?? "", @"\s(?:BECMG|TEMPO|RMK)\b")[0];
        var wind = Regex.Match(report, @"(?<!\S)(?:\d{3}|VRB|///)(?:P?\d{2,3}|//)(?:GP?\d{2,3})?(?:KT|MPS|KMH)(?!\S)");
        var qnh = Regex.Match(report, @"(?<!\S)[QA]\d{4}(?![0-9])");
        if (!wind.Success && !qnh.Success) return "";
        return $"{icao} {(wind.Success ? wind.Value : "-")} {(qnh.Success ? qnh.Value : "-")}";
    }
}
