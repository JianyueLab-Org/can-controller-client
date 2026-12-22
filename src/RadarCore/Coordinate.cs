using System;
using System.Collections.Generic;
using System.Globalization;

namespace vatsys;

/// <summary>
/// 经纬度坐标，移植自 vatSys Coordinate（缓存弧度与纬度正余弦，供立体投影使用）。
/// ISO 字符串格式：±DD.ddd±DDD.ddd、±DDMM.mm±DDDMM.mm 或 ±DDMMSS.sss±DDDMMSS.sss。
/// </summary>
public sealed partial class Coordinate
{
    private double _latitudeRads;
    private double _longitudeRads;

    public static Coordinate Empty { get; } = new();
    public static Coordinate Zero { get; } = new(0.0, 0.0);

    public double Latitude
    {
        get => Conversions.RadiansToDegrees(_latitudeRads);
        set
        {
            _latitudeRads = Conversions.DegreesToRadians(value);
            SinLatitudeRads = Math.Sin(_latitudeRads);
            CosLatitudeRads = Math.Cos(_latitudeRads);
        }
    }

    public double Longitude
    {
        get => Conversions.RadiansToDegrees(_longitudeRads);
        set => _longitudeRads = Conversions.DegreesToRadians(value);
    }

    public double LatitudeRads => _latitudeRads;
    public double LongitudeRads => _longitudeRads;
    public double SinLatitudeRads { get; private set; }
    public double CosLatitudeRads { get; private set; } = 1;

    /// <summary>地心直角坐标（海里，与 vatSys SphericalToCartesian 相同，经 float 截断），用于点在多边形内判断。</summary>
    public Vec3 CartesianVector => new(
        (float)(3440.0 * Math.Cos(_longitudeRads) * CosLatitudeRads),
        (float)(3440.0 * Math.Sin(_longitudeRads) * CosLatitudeRads),
        (float)(3440.0 * SinLatitudeRads));

    /// <summary>与 vatSys 一致：经纬度弧度差都小于 0.0001 视为同一点。</summary>
    public override bool Equals(object obj) =>
        obj is Coordinate c && Math.Abs(c._latitudeRads - _latitudeRads) < 0.0001 && Math.Abs(c._longitudeRads - _longitudeRads) < 0.0001;

    public override int GetHashCode() => (_latitudeRads + _longitudeRads).GetHashCode();

    public Coordinate() { }
    public Coordinate(float lat, float lon) : this((double)lat, (double)lon) { }

    // vatSys 在这里先转成 float，保持一致
    public Coordinate(double lat, double lon)
    {
        Latitude = (float)lat;
        Longitude = (float)lon;
    }

    public Coordinate(string isoString) => ParseIsoString(isoString);

    public void ParseIsoString(string isoStr)
    {
        isoStr = isoStr.Replace("\r", "").Replace("\n", "").Replace("/", "").Trim();
        if (isoStr.Length < 15)
            return;

        var parts = isoStr.Split('+', '-');
        var dot = parts.Length is >= 3 and <= 4 && parts[0].Length == 0 ? parts[1].IndexOf('.') : -1;
        if (dot is not (2 or 4 or 6) || dot != parts[2].IndexOf('.') - 1)
            throw new FormatException($"无效坐标：{isoStr}");

        var inv = NumberFormatInfo.InvariantInfo;
        float lat, lon;
        switch (dot)
        {
            case 2:
                lat = float.Parse(parts[1], inv) * 3600f;
                lon = float.Parse(parts[2], inv) * 3600f;
                break;
            case 4:
                lat = float.Parse(parts[1][..2], inv) * 3600f + float.Parse(parts[1][2..], inv) * 60f;
                lon = float.Parse(parts[2][..3], inv) * 3600f + float.Parse(parts[2][3..], inv) * 60f;
                break;
            default:
                lat = float.Parse(parts[1][..2], inv) * 3600f + float.Parse(parts[1].Substring(2, 2), inv) * 60f + float.Parse(parts[1][4..], inv);
                lon = float.Parse(parts[2][..3], inv) * 3600f + float.Parse(parts[2].Substring(3, 2), inv) * 60f + float.Parse(parts[2][5..], inv);
                break;
        }
        if (isoStr[0] == '-') lat = -lat;
        if (isoStr[parts[1].Length + 1] == '-') lon = -lon;

        Latitude = lat / 3600.0;
        Longitude = lon / 3600.0;
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Latitude:0.0000} {Longitude:0.0000}");
}

/// <summary>三维向量（double），对应 vatSysServer.Models.Vector3。</summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3 Normalize(Vec3 a)
    {
        var len = Math.Sqrt(Dot(a, a));
        return new Vec3(a.X / len, a.Y / len, a.Z / len);
    }
}
