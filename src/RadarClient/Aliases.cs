using System.Globalization;
using System.Text.RegularExpressions;
using vatsys;

namespace RadarClient;

/// <summary>
/// 快捷短语（alias），文件格式同 CRC（%LOCALAPPDATA%\CRC\Aliases\*.txt）：
/// <list type="bullet">
/// <item>每行“.名称 替换文字”，名称是字母数字下划线；不以“.”开头的行（如“;”注释）忽略。</item>
/// <item>替换文字里 $1、$2… 是参数，按顺序取名称后面的词；没给的参数为空。</item>
/// <item>替换结果里可以再用别的快捷短语（从右往左展开，防自引用死循环）；结果以“.”开头时当作命令执行，否则作为频率文字发出。</item>
/// <item>$变量：$callsign $com1 $myrealname $time $aircraft $squawk $dep $arr $cruise $calt $alt $temp $route $fullroute $sid $star $type
///   以及 $metar(机场) $altim(机场) $wind(机场) $freq(呼号) $radioname(呼号) $dist(点) $bear(点) $oclock(点) $uc(文字) $lc(文字) $urlescape(文字)。
///   航班相关的变量取已选航空器（消息窗口左下框）。取不到时为“----”。</item>
/// </list>
/// 文件：程序目录 Aliases\Alias.txt（启动时读，“.reloadaliases”重读）。
/// </summary>
public static class Aliases
{
    private const string Missing = "----";
    private sealed record Alias(int ArgumentCount, string[] Replacement);

    private static readonly Dictionary<string, Alias> Map = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex LineRegex = new(@"^(\.\w+)\s+(.+)$", RegexOptions.Compiled);
    private static readonly string[] SimpleVars =
    [
        "$squawk", "$arr", "$dep", "$cruise", "$calt", "$callsign", "$com1", "$myrealname", "$time", "$alt", "$temp",
        "$aircraft", "$route", "$fullroute", "$sid", "$star", "$type"
    ];
    private static readonly string[] FunctionVars =
    [
        "$metar", "$altim", "$wind", "$radioname", "$freq", "$dist", "$bear", "$oclock", "$uc", "$lc", "$urlescape"
    ];

    public static string Folder => Path.Combine(Helpers.GetProgramFolder(), "Aliases");
    public static string FilePath => Path.Combine(Folder, "Alias.txt");
    public static int Count => Map.Count;

    /// <summary>读取 Aliases\Alias.txt。返回读到的条数；文件不存在时为 0。</summary>
    public static int Load()
    {
        Map.Clear();
        if (!File.Exists(FilePath)) return 0;
        try
        {
            foreach (var raw in File.ReadAllLines(FilePath))
            {
                var line = raw.Trim();
                if (!line.StartsWith('.') || line.Length < 4) continue;
                var m = LineRegex.Match(line);
                if (!m.Success) continue;
                var replacement = m.Groups[2].Value;
                int args = 0;
                while (replacement.Contains("$" + (args + 1), StringComparison.Ordinal)) args++;
                Map[m.Groups[1].Value] = new Alias(args, Tokenize(replacement));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Errors.Add(new Exception("读取快捷短语失败：" + ex.Message), "快捷短语");
        }
        return Map.Count;
    }

    public static bool IsAlias(string name) => Map.ContainsKey(name);

    private static string[] Tokenize(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>展开快捷短语和 $变量（CRC AliasParser.Parse）。</summary>
    public static string Expand(string text, string? aircraft)
    {
        var tokens = Tokenize(text).ToList();
        if (tokens.Count == 0) return text;
        int passes = 1000;
        for (int n = tokens.Count - 1; n >= 0; n--)
        {
            if (--passes <= 0) throw new ArgumentException("快捷短语无限递归（可能引用了自己）。");
            if (!Map.TryGetValue(tokens[n], out var alias)) continue;
            var parameters = new List<string>();
            int taken = 0;
            for (int i = 0; i < alias.ArgumentCount; i++)
            {
                if (n + 1 + i < tokens.Count) { parameters.Add(tokens[n + 1 + i]); taken++; }
                else parameters.Add("");
            }
            var result = alias.Replacement.ToArray();
            for (int p = 0; p < parameters.Count; p++)
                for (int i = 0; i < result.Length; i++)
                    result[i] = result[i].Replace("$" + (p + 1), parameters[p], StringComparison.Ordinal);
            tokens.RemoveRange(n, taken + 1);
            tokens.InsertRange(n, result.SelectMany(Tokenize));
            n = tokens.Count;
        }
        return Variables(string.Join(" ", tokens), aircraft);
    }

    // ---------- $变量 ----------

    private static string Variables(string input, string? aircraft)
    {
        var track = string.IsNullOrEmpty(aircraft) ? null
            : Traffic.Tracks.FirstOrDefault(t => string.Equals(t.Callsign, aircraft, StringComparison.OrdinalIgnoreCase));
        var fdr = track?.GetFDR();
        foreach (var name in SimpleVars)
            input = Regex.Replace(input, Regex.Escape(name) + @"(?=\W|$)", _ => Simple(name, aircraft, track, fdr));
        foreach (var name in FunctionVars)
            input = Regex.Replace(input, Regex.Escape(name) + @"\((.*?)\)", m => Function(name, m.Groups[1].Value, track));
        return input;
    }

    private static string Or(string? s) => string.IsNullOrWhiteSpace(s) ? Missing : s.Trim();

    private static string Altitude(int feet) => feet < 0 ? Missing
        : feet >= 18000 ? "FL" + (feet / 100).ToString("000", CultureInfo.InvariantCulture) : feet.ToString(CultureInfo.InvariantCulture);

    private static string Simple(string name, string? aircraft, Track? track, FDP2.FDR? fdr)
    {
        var route = fdr?.Route?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        return name switch
        {
            "$callsign" => Or(Network.Callsign),
            "$com1" => Network.PrimaryFrequencySet ? Network.PrimaryMHz.ToString("0.000", CultureInfo.InvariantCulture) : Missing,
            "$myrealname" => Or(CanFsd.Current?.RealName),
            "$time" => DateTime.UtcNow.ToString("HH:mm", CultureInfo.InvariantCulture),
            "$aircraft" => Or(aircraft),
            "$squawk" => fdr?.AssignedSSRCode is int code and >= 0 ? Convert.ToString(code, 8).PadLeft(4, '0') : Missing,
            "$dep" => Or(fdr?.DepAirport),
            "$arr" => Or(fdr?.DesAirport),
            "$cruise" => fdr == null ? Missing : Altitude(fdr.RFL),
            "$calt" => track?.GetRadarTrack() is { } r ? Altitude(r.CorrectedAltitude) : Missing,
            "$alt" => fdr == null ? Missing : Altitude(fdr.CFLUpper >= 0 ? fdr.CFLUpper : fdr.RFL),
            "$temp" => fdr == null ? Missing : Altitude(fdr.CFLUpper),
            "$route" => Or(fdr?.Route),
            "$fullroute" => fdr == null ? Missing : $"{fdr.DepAirport} {fdr.Route} {fdr.DesAirport}".Trim(),
            "$sid" => Or(fdr?.SID?.Name ?? (route.Length > 1 ? route[0].Split('/')[0] : null)),
            "$star" => Or(fdr?.STAR?.Name ?? (route.Length > 1 ? route[^1].Split('/')[0] : null)),
            "$type" => Or(fdr?.AircraftType),
            _ => Missing
        };
    }

    private static Coordinate? Locate(string name)
    {
        name = name.Trim().ToUpperInvariant();
        if (name.Length == 0) return null;
        var p = Airspace2.GetIntersection(name);
        return p?.LatLong;
    }

    private static string Function(string name, string argument, Track? track)
    {
        var arg = argument.Trim();
        var here = track?.GetRadarTrack()?.LatLong;
        switch (name)
        {
            case "$uc": return arg.ToUpperInvariant();
            case "$lc": return arg.ToLowerInvariant();
            case "$urlescape": return Uri.EscapeDataString(arg);
            case "$metar": return Or(CanClearance.Metar(arg));
            case "$altim": return CanClearance.Qnh(arg) is int q ? q.ToString(CultureInfo.InvariantCulture) : Missing;
            case "$wind":
            {
                var m = Regex.Match(CanClearance.Metar(arg), @"\b(\d{3}|VRB)(\d{2,3})(G\d{2,3})?(KT|MPS)\b");
                return m.Success ? m.Value : "unknown";
            }
            case "$freq":
            case "$radioname":
            {
                var callsign = arg.Length == 0 ? Network.Callsign : arg.ToUpperInvariant();
                var sector = SectorsVolumes.Sectors.FirstOrDefault(s => string.Equals(s.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
                if (name == "$radioname") return Or(sector?.FullName is { Length: > 0 } full ? full : callsign);
                if (sector is { Frequency: > 0 }) return Conversions.FrequencyToString(sector.Frequency);
                var atc = Network.GetOnlineATCs.FirstOrDefault(a => string.Equals(a.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
                return atc?.Frequencies.FirstOrDefault(f => f is > 0 and < 99998) is int f and > 0
                    ? (100 + f / 1000m).ToString("0.000", CultureInfo.InvariantCulture) : Missing;
            }
            case "$dist":
            case "$bear":
            case "$oclock":
            {
                if (here == null || Locate(arg) is not { } target) return Missing;
                if (name == "$dist") return Math.Round(Conversions.CalculateDistance(here, target)).ToString(CultureInfo.InvariantCulture);
                double bearing = Bearing(here, target);
                if (name == "$bear") return ((int)Math.Round(bearing) % 360).ToString("000", CultureInfo.InvariantCulture);
                double heading = track?.GetRadarTrack()?.Heading ?? 0;
                int clock = (int)Math.Round(((bearing - heading) % 360 + 360) % 360 / 30.0) % 12;
                return (clock == 0 ? 12 : clock).ToString(CultureInfo.InvariantCulture);
            }
            default: return Missing;
        }
    }

    private static double Bearing(Coordinate a, Coordinate b)
    {
        double dLon = b.LongitudeRads - a.LongitudeRads;
        double y = Math.Sin(dLon) * b.CosLatitudeRads;
        double x = a.CosLatitudeRads * b.SinLatitudeRads - a.SinLatitudeRads * b.CosLatitudeRads * Math.Cos(dLon);
        return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
    }
}
