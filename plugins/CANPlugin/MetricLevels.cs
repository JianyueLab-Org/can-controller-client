using System.Globalization;

namespace CANPlugin;

/// <summary>
/// 中国公制飞行高度层（RVSM 高度层配备，AIP ENR 1.7 公开表）：米 ↔ 管制用的英尺值。
/// 表内的高度互相换算用表值（8400 米 = 27600 英尺），表外按 1 英尺 = 0.3048 米换算。
/// </summary>
public static class MetricLevels
{
    /// <summary>（米，英尺），从低到高。</summary>
    public static readonly IReadOnlyList<(int Metres, int Feet)> Table =
    [
        (600, 2000), (900, 3000), (1200, 3900), (1500, 4900), (1800, 5900), (2100, 6900), (2400, 7900),
        (2700, 8900), (3000, 9800), (3300, 10800), (3600, 11800), (3900, 12800), (4200, 13800), (4500, 14800),
        (4800, 15700), (5100, 16700), (5400, 17700), (5700, 18700), (6000, 19700), (6300, 20700), (6600, 21700),
        (6900, 22600), (7200, 23600), (7500, 24600), (7800, 25600), (8100, 26600), (8400, 27600), (8900, 29100),
        (9200, 30100), (9500, 31100), (9800, 32100), (10100, 33100), (10400, 34100), (10700, 35100), (11000, 36100),
        (11300, 37100), (11600, 38100), (11900, 39100), (12200, 40100), (12500, 41100), (13100, 43000),
        (13700, 44900), (14300, 46900), (14900, 48900),
    ];

    public static int ToMetres(int feet)
    {
        foreach (var (m, f) in Table) if (f == feet) return m;
        return (int)Math.Round(feet * 0.3048);
    }

    /// <summary>标牌格式：百米三位，四舍五入（8400 米 → 084）。</summary>
    public static string Hectometres(int feet) =>
        Math.Round(ToMetres(feet) / 100.0, MidpointRounding.AwayFromZero).ToString("000", CultureInfo.InvariantCulture);

    /// <summary>ICAO 公制高度层写法：S + 十米四位（8400 米 → S0840）。</summary>
    public static string IcaoText(int metres) => "S" + (metres / 10).ToString("0000", CultureInfo.InvariantCulture);
}
