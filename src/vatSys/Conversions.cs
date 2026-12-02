using System;
using System.Collections.Generic;
using System.Globalization;
namespace vatsys;

/// <summary>大圆计算，移植自 vatSys Conversions（只保留地图显示用到的部分，公式保持一致）。距离单位海里。</summary>
public static partial class Conversions
{
    public static double DegreesToRadians(double degrees) => degrees / 180.0 * Math.PI;

    public static double RadiansToDegrees(double rads) => rads * 180.0 / Math.PI;

    public static double CalculateTrack(Coordinate a, Coordinate b) => RadiansToDegrees(CalculateTrackRads(a, b));

    public static double CalculateTrackRads(Coordinate a, Coordinate b)
    {
        double lat1 = a.LatitudeRads, lon1 = -a.LongitudeRads;
        double lat2 = b.LatitudeRads, lon2 = -b.LongitudeRads;
        var t = Math.Atan2(Math.Sin(lon1 - lon2) * Math.Cos(lat2),
                    Math.Cos(lat1) * Math.Sin(lat2) - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(lon1 - lon2)) % (Math.PI * 2.0);
        return t < 0 ? t + Math.PI * 2.0 : t;
    }

    public static double CalculateDistance(Coordinate a, Coordinate b) => CalculateDistanceRads(a, b) * 10800.0 / Math.PI;

    public static double CalculateDistanceRads(Coordinate a, Coordinate b)
    {
        var dLat = Math.Pow(Math.Sin((a.LatitudeRads - b.LatitudeRads) / 2.0), 2.0);
        var dLon = Math.Pow(Math.Sin((a.LongitudeRads - b.LongitudeRads) / 2.0), 2.0);
        return 2.0 * Math.Asin(Math.Sqrt(dLat + Math.Cos(a.LatitudeRads) * Math.Cos(b.LatitudeRads) * dLon));
    }

    public static Coordinate CalculateLLFromFractionOfRoute(Coordinate a, Coordinate b, double fraction)
    {
        if (fraction == 0.0) return a;
        if (fraction == 1.0) return b;
        if (fraction is > 1.0 or < 0.0) return null;

        double lat1 = a.LatitudeRads, lat2 = b.LatitudeRads, lon1 = a.LongitudeRads, lon2 = b.LongitudeRads;
        var d = CalculateDistanceRads(a, b);
        var f1 = Math.Sin((1.0 - fraction) * d) / Math.Sin(d);
        var f2 = Math.Sin(fraction * d) / Math.Sin(d);
        var x = f1 * Math.Cos(lat1) * Math.Cos(lon1) + f2 * Math.Cos(lat2) * Math.Cos(lon2);
        var y = f1 * Math.Cos(lat1) * Math.Sin(lon1) + f2 * Math.Cos(lat2) * Math.Sin(lon2);
        var lat = Math.Atan2(f1 * Math.Sin(lat1) + f2 * Math.Sin(lat2), Math.Sqrt(x * x + y * y));
        return CheckLLExtents(new Coordinate(RadiansToDegrees(lat), RadiansToDegrees(Math.Atan2(y, x))));
    }

    /// <summary>两点相距超过 1.5 × scale 海里时，每 scale 海里插一个大圆中间点（不含两端）。</summary>
    public static List<Coordinate> CreateGreatCircleSegments(Coordinate a, Coordinate b, int scale = 100)
    {
        var list = new List<Coordinate>();
        var dist = CalculateDistance(a, b);
        if (dist > scale * 1.5)
        {
            var n = dist / scale;
            for (var i = 1; i < Math.Round(n); i++)
                if (CalculateLLFromFractionOfRoute(a, b, i * scale / dist) is { } p)
                    list.Add(p);
        }
        return list;
    }

    public static double Mod(double y, double x) => y - x * Math.Floor(y / x);

    public static Coordinate CalculateLLFromBearingRange(Coordinate ll, double distNm, double heading)
    {
        var lat1 = ll.LatitudeRads;
        heading = DegreesToRadians(heading);
        var d = distNm * Math.PI / 10800.0;
        var lat = Math.Asin(Math.Sin(lat1) * Math.Cos(d) + Math.Cos(lat1) * Math.Sin(d) * Math.Cos(heading));
        var dLon = Math.Atan2(Math.Sin(heading) * Math.Sin(d) * Math.Cos(lat1), Math.Cos(d) - Math.Sin(lat1) * Math.Sin(lat));
        var lon = Mod(ll.LongitudeRads + dLon - Math.PI, Math.PI * 2.0) - Math.PI;
        return CheckLLExtents(new Coordinate(RadiansToDegrees(lat), RadiansToDegrees(lon)));
    }

    public static Coordinate CheckLLExtents(Coordinate ll)
    {
        if (Math.Abs(ll.Latitude) > 90.0)
            ll.Latitude = RadiansToDegrees(Math.Asin(ll.SinLatitudeRads));
        ll.Longitude = (ll.Longitude % 360.0 + 540.0) % 360.0 - 180.0;
        return ll;
    }

    public static string ConvertToFlightplanLatLong(Coordinate ll)
    {
        var lat = Math.Abs(ll.Latitude);
        var latDeg = Math.Floor(lat);
        var latMin = Math.Round((lat - latDeg) * 60.0);
        var lonDeg = Math.Floor(Math.Abs(ll.Longitude));
        var lonMin = Math.Round((Math.Abs(ll.Longitude) - lonDeg) * 60.0);
        return $"{latDeg:00}{latMin:00}{(ll.Latitude < 0 ? "S" : "N")}{lonDeg:000}{lonMin:00}{(ll.Longitude < 0 ? "W" : "E")}";
    }

    /// <summary>点是否在球面多边形内：从该点沿经线向极点做大圆弧，数与各边的交点个数。</summary>
    public static bool IsLatlonInPoly(Coordinate latlon, IList<Coordinate> poly)
    {
        if (latlon is null || poly is null || poly.Count == 0) return false;
        var count = 0;
        var a0 = latlon.CartesianVector;
        var a1 = new Vec3(0.0, 0.0, latlon.Latitude < 0.0 ? 1 : -1);
        var a0Xa1 = Vec3.Cross(a0, a1);
        for (var i = 1; i < poly.Count; i++)
        {
            var b0 = poly[i - 1].CartesianVector;
            var b1 = poly[i].CartesianVector;
            if (Intersects(a0, a1, a0Xa1, b0, b1, Vec3.Cross(b0, b1))) count++;
        }
        return count % 2 != 0;
    }

    private static bool Intersects(Vec3 a0, Vec3 a1, Vec3 a0Xa1, Vec3 b0, Vec3 b1, Vec3 b0Xb1)
    {
        var right = Vec3.Normalize(Vec3.Cross(a0Xa1, b0Xb1));
        var v1 = Math.Sign(Vec3.Dot(Vec3.Cross(a0Xa1, a0), right));
        var v2 = Math.Sign(Vec3.Dot(Vec3.Cross(a1, a0Xa1), right));
        var v3 = Math.Sign(Vec3.Dot(Vec3.Cross(b0Xb1, b0), right));
        var v4 = Math.Sign(Vec3.Dot(Vec3.Cross(b1, b0Xb1), right));
        if (v1 != -1 || v2 != -1 || v3 != -1 || v4 != -1)
            return v1 == 1 && v2 == 1 && v3 == 1 && v4 == 1;
        return true;
    }

    /// <summary>"124.350" → 124350000（Hz）。25 kHz 间隔的 .x20 / .x70 补成 .x25 / .x75；非 5 kHz 整数倍抛异常。</summary>
    public static uint FrequencyToUInt(string freq)
    {
        var hz = (uint)Math.Round(double.Parse(Normalize25KhzFrequency(freq.Trim()), System.Globalization.CultureInfo.InvariantCulture) * 1000000.0);
        CheckFrequencyValid(hz);
        return hz;
    }

    public static uint Normalize25KhzFrequency(uint freq)
    {
        if (freq < 100000000) return freq;
        return freq % 100000 is 20000 or 70000 ? freq + 5000 : freq;
    }

    public static string Normalize25KhzFrequency(string freq)
    {
        if (freq.IndexOf('.') < 3) return freq;
        var hz = Convert.ToUInt32(freq.Replace(".", "")) * (uint)Math.Pow(10.0, 9 - (freq.Length - 1));
        var text = Normalize25KhzFrequency(hz).ToString();
        return text[..3] + "." + text[3..];
    }

    public static void CheckFrequencyValid(uint freq)
    {
        var rem = freq % 100000;
        if (rem != 0 && rem % 5000 != 0) throw new ArgumentException("无效频率");
    }

    public static string ConvertToReadableLatLongDDDMMSS(Coordinate latlon)
    {
        var lat = Math.Abs(latlon.Latitude);
        var d = Math.Floor(lat);
        var m = (lat - d) * 60.0;
        var mm = Math.Floor(m);
        var ss = Math.Round((m - mm) * 60.0);
        var text = $"{d,2:00} {mm,2:00} {ss,2:00}" + (latlon.Latitude < 0.0 ? "S" : "N");
        d = Math.Floor(Math.Abs(latlon.Longitude));
        var m2 = (Math.Abs(latlon.Longitude) - d) * 60.0;
        mm = Math.Floor(m2);
        ss = Math.Round((m2 - mm) * 60.0);
        return text + " " + $"{d,3:000} {mm,2:00} {ss,2:00}" + (latlon.Longitude < 0.0 ? "W" : "E");
    }

    public static string FSDFrequencyToString(int freq) => "1" + (freq / 1000.0).ToString("00.0##", CultureInfo.InvariantCulture);

    public static string FrequencyToString(uint freq) => (freq / 1000000.0).ToString("0.0##", CultureInfo.InvariantCulture);

    public static uint FSDFrequencyToVSCSFrequency(uint freq) => (freq + 100000) * 1000;

    public static uint FSDFrequencyToVSCSFrequency(int freq) => FSDFrequencyToVSCSFrequency((uint)freq);

    public static int VSCSFrequencyToFSDFrequency(uint freq) => (int)(freq / 1000 - 100000);
}
