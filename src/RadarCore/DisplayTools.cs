using System;
using System.Collections.Generic;
using System.Linq;

namespace vatsys;

/// <summary>应答机过滤（vatSys SSRCodeFilter）：八进制起止编码，只写两位时表示整段（21 = 2100）。</summary>
public partial class SSRCodeFilter
{
    public int StartCode { get; set; }
    public int EndCode { get; set; }

    public SSRCodeFilter(string startCode, string endCode)
    {
        StartCode = Parse(startCode);
        EndCode = Parse(endCode);
        if (EndCode < StartCode) throw new ArgumentException("应答机过滤的结束编码小于开始编码。");
    }

    private static int Parse(string code)
    {
        code = (code ?? "").Trim();
        if (code.Length is not (2 or 4) || code.Any(c => c is < '0' or > '7')) throw new ArgumentException("应答机编码应为 2 位或 4 位八进制数字。");
        return Convert.ToInt32(code, 8) * (code.Length == 2 ? 64 : 1);
    }

    public bool IsMatch(int ssrCode) => ssrCode >= StartCode && ssrCode <= EndCode;
}

/// <summary>雷达显示工具的全局状态：短期航路探测（SRP）、罗盘、管制员列表、标牌过滤、地形高度。</summary>
public static partial class MMI
{
    public enum SRPTypes { Time, Distance, Global }
    public enum SRPVisibilities { Global, Off, On }

    public static SRPTypes SRPType { get; set; } = SRPTypes.Time;
    public static int SRPValue { get; set; } = 10;
    public static bool SRPDefaultOn { get; set; }

    /// <summary>全部航迹的探测方式：时间（分钟）或距离（海里）；defOn = 默认显示。</summary>
    public static void SetGlobalShortRouteProbe(SRPTypes type, int value, bool defOn)
    {
        if (type == SRPTypes.Global || value <= 0) return;
        (SRPType, SRPValue, SRPDefaultOn) = (type, value, defOn);
        RequestRedraw();
    }

    /// <summary>vatSys SetSelectedTrackShortRouteProbe：只改选中的航迹；type = Global 时恢复跟随全局。</summary>
    public static void SetSelectedTrackShortRouteProbe(SRPTypes type, int value, SRPVisibilities visible)
    {
        if (SelectedTrack is not { } t) return;
        (t.SRPType, t.SRPValue, t.SRPVisible) = (type, value, visible);
        RequestRedraw();
    }

    public static bool CompassRose { get; set; }
    public static bool ATCList { get; set; }
    public static bool ATCList2 { get; set; }
    public static bool ATCListFilterNonATC { get; set; }
    public static bool TerrainHeights { get; set; }

    /// <summary>标牌高度过滤（英尺），0 / 99900 = 不限。过滤只在本次运行有效。</summary>
    public static int LowerLevelFilter { get; set; }
    public static int UpperLevelFilter { get; set; } = 99900;
    public static SSRCodeFilter SSRCodeFilter1 { get; set; }
    public static SSRCodeFilter SSRCodeFilter2 { get; set; }
    public static bool FiltersActive => LowerLevelFilter > 0 || UpperLevelFilter < 99900 || SSRCodeFilter1 != null || SSRCodeFilter2 != null;

    /// <summary>
    /// vatSys PaintASDLabel 的过滤：只对非管辖、没有单独快速查看的航迹隐藏标牌，航迹符号照画；快速查看全部时不过滤。
    /// 紧急应答机不过滤。
    /// </summary>
    public static bool IsFiltered(Track track)
    {
        if (!FiltersActive || QuicklookAll || track.IQL || track.State != HMIStates.NonJurisdiction || track.GetRadarTrack() is not { } radar) return false;
        int code = radar.ActualAircraft?.TransponderCode ?? -1;
        if (code is 0xF40 or 0xF80 or 0xFC0) return false; // 7500 / 7600 / 7700
        int altitude = radar.CorrectedAltitude; // 高度未知（-1）或正好在边界上的不隐藏
        if (LowerLevelFilter > 0 && altitude >= 0 && altitude < LowerLevelFilter) return true;
        if (UpperLevelFilter < 99900 && altitude > UpperLevelFilter) return true;
        return SSRCodeFilter1?.IsMatch(code) == true || SSRCodeFilter2?.IsMatch(code) == true;
    }
}

public partial class Track
{
    public MMI.SRPTypes SRPType = MMI.SRPTypes.Global;
    public int SRPValue;
    public MMI.SRPVisibilities SRPVisible;

    /// <summary>是否画短期航路探测。</summary>
    public bool ShowsSRP => SRPVisible == MMI.SRPVisibilities.On || SRPVisible == MMI.SRPVisibilities.Global && MMI.SRPDefaultOn;

    /// <summary>vatSys SRP 键：切换这架的显示。</summary>
    public void ToggleSRP() => SRPVisible = ShowsSRP ? MMI.SRPVisibilities.Off : MMI.SRPVisibilities.On;
}

/// <summary>
/// 航班前方的预计航迹：沿计划航路（含进离场程序）按当前地速匀速飞。vatSys 用 FDP2 的 Trajectory，这里没有移植爬升、风和性能，
/// 所以时间与航路显示上的过点时间一致，但不考虑加减速。
/// </summary>
public sealed class TrackPath
{
    private readonly List<Coordinate> points;
    private readonly double[] along;
    public string Callsign { get; }
    public double GroundSpeed { get; }
    public double Length => along[^1];
    public IReadOnlyList<Coordinate> Points => points;

    public TrackPath(string callsign, IEnumerable<Coordinate> path, double groundSpeed)
    {
        Callsign = callsign;
        GroundSpeed = groundSpeed;
        points = path.ToList();
        if (points.Count == 0) throw new ArgumentException("航迹为空。");
        along = new double[points.Count];
        for (int i = 1; i < points.Count; i++) along[i] = along[i - 1] + Conversions.CalculateDistance(points[i - 1], points[i]);
    }

    /// <summary>没有雷达航迹、没有可用航路或地速太低（≤30）时为 null。</summary>
    public static TrackPath From(Track track)
    {
        if (track?.GetFDR() is not { } fdr || track.GetRadarTrack() is not { LatLong: { } here, GroundSpeed: > 30 } radar) return null;
        var route = RouteParser.Points(fdr, procedures: true);
        if (route.Count < 2) return null;
        int next = RouteParser.NextOnRoute(route, here, radar.Heading, radar.OnGround);
        return new TrackPath(track.Callsign, ApproachPath.Extend(fdr, radar, route, next).Select(p => p.Item2).Prepend(here), radar.GroundSpeed);
    }

    /// <summary>沿航迹 nm 海里处；超出终点时停在终点。</summary>
    public Coordinate At(double nm)
    {
        if (nm <= 0 || points.Count == 1) return points[0];
        if (nm >= Length) return points[^1];
        int i = Array.FindIndex(along, a => a >= nm);
        double leg = along[i] - along[i - 1];
        return leg <= 0 ? points[i] : Conversions.CalculateLLFromFractionOfRoute(points[i - 1], points[i], (nm - along[i - 1]) / leg);
    }

    /// <summary>从起点到 nm 海里处的折线。</summary>
    public List<Coordinate> Until(double nm)
    {
        var result = points.Where((_, i) => i == 0 || along[i] < nm).ToList();
        result.Add(At(nm));
        return result;
    }

    public DateTime TimeAt(double nm, DateTime now) => now.AddHours(nm / GroundSpeed);
}

/// <summary>
/// 冲突区域（vatSys LATC）：两架前方航路上，离对方航路不到给定距离的部分。只比水平距离，不看高度和时间，
/// 每段标出该机进入和离开的时间，由管制员判断。
/// </summary>
public sealed class ConflictArea
{
    public sealed record Segment(string Callsign, List<Coordinate> Points, DateTime Start, DateTime End);
    public List<Segment> Segments { get; } = new();
    public int Value { get; }

    /// <summary>配置包 Misc.xml 没有 LATCValues 时可选的距离（海里）。</summary>
    public static readonly int[] DefaultValues = { 15, 22, 29, 38, 45, 61, 72, 89, 115, 165 };

    public static int[] LoadValues()
    {
        try
        {
            var doc = new System.Xml.XmlDocument();
            doc.Load(System.IO.Path.Combine(Profile.DatasetPath, "Misc.xml"));
            var values = (doc.DocumentElement?["LATCValues"]?.InnerText ?? "").Split(',')
                .Select(s => int.TryParse(s.Trim(), out var v) ? v : 0).Where(v => v > 0).Distinct().Order().ToArray();
            return values.Length > 0 ? values : DefaultValues;
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.Xml.XmlException or UnauthorizedAccessException or ArgumentException) { return DefaultValues; }
    }

    public ConflictArea(TrackPath a, TrackPath b, int nm, DateTime now)
    {
        Value = nm;
        Add(a, b, now);
        Add(b, a, now);
    }

    private void Add(TrackPath flight, TrackPath other, DateTime now)
    {
        // 对方航路切成不超过 25 海里的小段：点到段的距离在该点附近的平面上算，长段的大圆弯曲会带来误差
        var pieces = Split(other);
        const double step = 1;
        double start = -1;
        for (double d = 0; ; d += step)
        {
            double at = Math.Min(d, flight.Length);
            bool inside = Distance(flight.At(at), pieces) <= Value;
            if (inside && start < 0) start = at;
            bool last = at >= flight.Length;
            if (start >= 0 && (!inside || last))
            {
                var points = new List<Coordinate>();
                for (double p = start; p < at; p += 5) points.Add(flight.At(p));
                points.Add(flight.At(at));
                Segments.Add(new(flight.Callsign, points, flight.TimeAt(start, now), flight.TimeAt(at, now)));
                start = -1;
            }
            if (last) break;
        }
    }

    private static List<Coordinate> Split(TrackPath path)
    {
        var result = new List<Coordinate> { path.Points[0] };
        for (int i = 1; i < path.Points.Count; i++)
        {
            var (a, b) = (path.Points[i - 1], path.Points[i]);
            int n = (int)Math.Ceiling(Conversions.CalculateDistance(a, b) / 25);
            for (int k = 1; k < n; k++) result.Add(Conversions.CalculateLLFromFractionOfRoute(a, b, (double)k / n));
            result.Add(b);
        }
        return result;
    }

    /// <summary>点到折线的距离（海里），以该点为原点的局部平面。</summary>
    internal static double Distance(Coordinate at, IReadOnlyList<Coordinate> line)
    {
        double cos = at.CosLatitudeRads;
        (double X, double Y) Local(Coordinate c) => (Math.IEEERemainder(c.Longitude - at.Longitude, 360) * cos * 60, (c.Latitude - at.Latitude) * 60);
        var a = Local(line[0]);
        double best = Math.Sqrt(a.X * a.X + a.Y * a.Y);
        for (int i = 1; i < line.Count; i++)
        {
            var b = Local(line[i]);
            double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
            double t = length == 0 ? 0 : Math.Clamp(-(a.X * dx + a.Y * dy) / length, 0, 1);
            double x = a.X + t * dx, y = a.Y + t * dy;
            best = Math.Min(best, Math.Sqrt(x * x + y * y));
            a = b;
        }
        return best;
    }
}

/// <summary>最接近点（vatSys TimeOfPassing）：两架沿各自航路按当前地速飞，水平距离最小的时刻和位置。先到终点的一架不再参与。</summary>
public sealed class ClosestApproach
{
    public string Callsign1 { get; }
    public string Callsign2 { get; }
    public Coordinate Position1 { get; }
    public Coordinate Position2 { get; }
    public double DistanceNm { get; } = double.MaxValue;
    public DateTime Time { get; }

    public ClosestApproach(TrackPath a, TrackPath b, DateTime now)
    {
        (Callsign1, Callsign2) = (a.Callsign, b.Callsign);
        double end = Math.Min(a.Length / a.GroundSpeed, b.Length / b.GroundSpeed) * 3600, best = 0;
        void Search(double from, double to, double step)
        {
            double least = double.MaxValue;
            for (double s = Math.Max(0, from); s <= Math.Min(end, to); s += step)
            {
                double d = Conversions.CalculateDistance(a.At(a.GroundSpeed * s / 3600), b.At(b.GroundSpeed * s / 3600));
                if (d < least) { least = d; best = s; }
            }
        }
        Search(0, end, 20);
        Search(best - 20, best + 20, 1);
        Position1 = a.At(a.GroundSpeed * best / 3600);
        Position2 = b.At(b.GroundSpeed * best / 3600);
        DistanceNm = Conversions.CalculateDistance(Position1, Position2);
        Time = now.AddSeconds(best);
    }
}
