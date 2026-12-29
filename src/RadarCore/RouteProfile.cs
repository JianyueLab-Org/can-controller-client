using System;
using System.Collections.Generic;
using System.Globalization;

namespace vatsys;

/// <summary>
/// 航路显示上的垂直剖面点，移植自用户自己的 vatSys 扇区插件 LevelTools（lpxlpx7/my-vatsys-sector 的 Profile.cs）：
/// 升、降、平飞看 RadarTrack.VerticalTrend（有迟滞），升降率取平滑后的值，免得高度小幅起伏时标记时有时无、来回跳。
/// TC（爬升顶点）/ BOD（下降到位）= 按升降率和地速到达许可高度（没有许可高度用 RFL）的位置；
/// TD（下降顶点）= 目的地前 (巡航高度 − 机场标高，千英尺) × 3 + 10 海里，已在下降或已飞过就不显示。
/// </summary>
public static class RouteProfile
{
    /// <summary>LevelFeet：该点的高度，0 = 不显示。</summary>
    public sealed record Marker(string Kind, Coordinate Position, double DistanceNm, int LevelFeet);

    /// <param name="path">飞机当前位置、前方各航路点、目的机场（或进近跑道入口）。</param>
    public static List<Marker> Markers(FDP2.FDR fdr, RDP.RadarTrack radar, IReadOnlyList<Coordinate> path)
    {
        var result = new List<Marker>();
        if (path.Count < 2 || radar.Coasting || radar.OnGround || radar.CorrectedAltitude < 0 || radar.GroundSpeed <= 30) return result;
        var along = new double[path.Count];
        for (int i = 1; i < path.Count; i++) along[i] = along[i - 1] + Conversions.CalculateDistance(path[i - 1], path[i]);
        double now = radar.CorrectedAltitude, vs = radar.Vertical.SteadyRate;
        int trend = radar.VerticalTrend;
        int target = fdr.CFLUpper > 0 && !fdr.CFLVisual ? fdr.CFLUpper : Math.Max(0, fdr.RFL);

        if (target > 0 && trend != 0 && vs * trend > 0 && (target - now) * trend >= 100)
        {
            double nm = radar.GroundSpeed * (target - now) / vs / 60;
            if (At(path, along, nm) is { } at) result.Add(new(trend > 0 ? "TC" : "BOD", at, nm, target));
        }

        // 航路末端必须在目的机场（机场基准点或跑道入口），否则剩余距离没有意义
        if (trend < 0 || Airspace2.GetAirport(fdr.DesAirport) is not { } airport
            || Conversions.CalculateDistance(path[^1], airport.LatLong) > 5) return result;
        double cruise = trend > 0 && target > now ? target : now;
        double height = cruise - Math.Max(0, airport.Elevation);
        double descent = along[^1] - (height / 1000 * 3 + 10);
        if (height >= 3000 && descent > 0 && At(path, along, descent) is { } top) result.Add(new("TD", top, descent, 0));
        return result;
    }

    /// <summary>沿航路给定距离处的位置，超出两端为 null。</summary>
    private static Coordinate At(IReadOnlyList<Coordinate> path, double[] along, double nm)
    {
        if (double.IsNaN(nm) || nm < 0 || nm > along[^1]) return null;
        int i = 1;
        while (i < path.Count - 1 && along[i] < nm) i++;
        double leg = along[i] - along[i - 1];
        return leg <= 0 ? path[i] : Conversions.CalculateLLFromBearingRange(path[i - 1], nm - along[i - 1], Conversions.CalculateTrack(path[i - 1], path[i]));
    }

    /// <summary>“TC 0890 45KM” / “TC 290 24NM”；单位随配置包（CanClearance.UseFeet）。</summary>
    public static string Text(Marker m)
    {
        bool feet = CanClearance.UseFeet;
        var inv = CultureInfo.InvariantCulture;
        string level = m.LevelFeet <= 0 ? "" : feet ? (m.LevelFeet / 100).ToString("000", inv) + " " : (Metres(m.LevelFeet) / 10).ToString("0000", inv) + " ";
        return $"{m.Kind} {level}{Math.Round(feet ? m.DistanceNm : m.DistanceNm * 1.852).ToString("0", inv)}{(feet ? "NM" : "KM")}";
    }

    private static int Metres(int feet) => CanClearance.ToMetricLevel(feet) is var m and > 0 ? m : (int)Math.Round(feet * 0.3048);
}
