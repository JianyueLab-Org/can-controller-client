using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace RadarClient.Voice;

/// <summary>服务器目录里的一台语音服务器。</summary>
public sealed record VoiceServer(string Name, string Host, int Port, string Location = "")
{
    public override string ToString() => Location.Length > 0 ? $"{Name} · {Location}" : Name;
}

/// <summary>数据源里一个在线的飞行员或管制席位（距离静音、内话查 CID 用）。</summary>
public sealed record NetworkPeer(string Cid, string Callsign, bool IsController, int Facility, double? Latitude, double? Longitude)
{
    public bool HasPosition => Latitude is { } lat && Longitude is { } lon
        && double.IsFinite(lat) && double.IsFinite(lon) && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180;
}

/// <summary>
/// 语音用到的两份公开数据：
/// <list type="bullet">
/// <item>服务器目录 https://api.ceruleanavi.net/api/v1/servers 的 data.audio（kind = audio），同 can-audio-client 的 ServerDirectory；</item>
/// <item>数据源 https://data.ceruleanavi.net/v1/data.json：呼号 → CID（内话按 CID 找对方）、坐标（距离静音），
/// 同 can-audio-client 的 NetworkDirectory。</item>
/// </list>
/// </summary>
public static class VoiceDirectory
{
    public const string ServersUrl = "https://api.ceruleanavi.net/api/v1/servers";
    public const string FeedUrl = "https://data.ceruleanavi.net/v1/data.json";
    public static readonly VoiceServer Fallback = new("CAN", "audio.ceruleanavi.net", 64738);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("CanRadarClient/1.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return http;
    }

    /// <summary>语音服务器列表；取不到时返回只有内置那一台的列表。</summary>
    public static async Task<IReadOnlyList<VoiceServer>> FetchServersAsync(CancellationToken cancellation = default)
    {
        try
        {
            await using var stream = await Http.GetStreamAsync(ServersUrl, cancellation).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
            var list = ParseServers(doc.RootElement);
            return list.Count > 0 ? list : [Fallback];
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException or IOException)
        {
            VoiceLog.Info("服务器列表读取失败：" + ex.Message);
            return [Fallback];
        }
    }

    internal static List<VoiceServer> ParseServers(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number || status.GetInt32() != 200
            || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new FormatException("服务器目录格式无效");
        var servers = new List<VoiceServer>();
        if (!data.TryGetProperty("audio", out var rows) || rows.ValueKind != JsonValueKind.Array) return servers;
        var seen = new HashSet<(string, int)>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Text(row, "kind") != "audio") continue;
            var name = Text(row, "name").Trim();
            var host = Text(row, "host").Trim();
            if (name.Length == 0 || host.Length == 0 || host.Any(char.IsWhiteSpace) || host.Contains("://")) continue;
            if (!row.TryGetProperty("port", out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out var port)
                || port is < 1 or > 65535) continue;
            if (!seen.Add((host.ToLowerInvariant(), port))) continue;
            servers.Add(new(name, host, port, Text(row, "location")));
        }
        return servers;
    }

    /// <summary>读一次数据源：在线的人（含坐标，过期坐标当没有）。</summary>
    public static async Task<List<NetworkPeer>> FetchPeersAsync(CancellationToken cancellation = default)
    {
        await using var stream = await Http.GetStreamAsync(FeedUrl, cancellation).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
        return ParsePeers(doc.RootElement);
    }

    internal static List<NetworkPeer> ParsePeers(JsonElement root)
    {
        var peers = new List<NetworkPeer>();
        var feedTime = root.TryGetProperty("general", out var general) && general.ValueKind == JsonValueKind.Object
            && general.TryGetProperty("update_timestamp", out var stamp) && stamp.TryGetDouble(out var seconds)
            ? seconds : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        foreach (var group in new[] { "pilots", "controllers" })
        {
            if (!root.TryGetProperty(group, out var entries) || entries.ValueKind != JsonValueKind.Array) continue;
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var cid = entry.TryGetProperty("cid", out var c) ? c.ToString().Trim() : "";
                var callsign = entry.TryGetProperty("callsign", out var n) ? n.ToString().Trim() : "";
                if (cid.Length == 0) continue;
                var controller = group == "controllers";
                var lat = Number(entry, "latitude");
                var lon = Number(entry, "longitude");
                if (lat is not { } a || lon is not { } b || !double.IsFinite(a) || !double.IsFinite(b)
                    || Math.Abs(a) > 90 || Math.Abs(b) > 180 || a == 0 && b == 0)
                    lat = lon = null;
                if (Number(entry, controller ? "send_time" : "position_time") is not { } at
                    || !double.IsFinite(at) || feedTime - at > RangeAudio.PositionMaxAge.TotalSeconds)
                    lat = lon = null;
                peers.Add(new(cid, callsign, controller, (int)(Number(entry, "facility") ?? RangeAudio.Observer), lat, lon));
            }
        }
        return peers;
    }

    private static double? Number(JsonElement entry, string name)
    {
        if (!entry.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)) return number;
        return null;
    }

    private static string Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}

/// <summary>
/// 距离静音（照 can-audio-client 的 RangeAudio，协议见 can-audio 的 range_audio_protocol.md）：
/// 收听范围由收听者决定，管制员按席位 TWR 及以下 100、APP 300、CTR 600、FSS 2000 海里；管制员之间不设限。
/// 判断不了就放行（快照里没有的 CID 引擎默认允许）。
/// </summary>
public static class RangeAudio
{
    private const double EarthRadiusNm = 3440.065;
    public static readonly TimeSpan PositionMaxAge = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan PolicyLifetime = TimeSpan.FromMinutes(2);
    public const int Observer = 0, Fss = 1, Delivery = 2, Ground = 3, Tower = 4, Approach = 5, Center = 6;

    public static double RangeNm(bool isController, int facility) => !isController ? 200 : facility switch
    {
        Fss => 2000,
        Center => 600,
        Approach => 300,
        _ => 100,
    };

    public static double DistanceNm(double lat1, double lon1, double lat2, double lon2)
    {
        static double Rad(double deg) => deg * Math.PI / 180;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
              + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusNm * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>引擎要的只是被静音的 CID（没列出的默认放行），管道只有几 KB，不发整份。</summary>
    public static Dictionary<string, bool> ToWire(IReadOnlyDictionary<string, bool> policy) =>
        policy.Where(pair => !pair.Value).ToDictionary(pair => pair.Key, _ => false);

    public static Dictionary<string, bool> BuildPolicy(string myCid, IEnumerable<NetworkPeer> peers, out string? unavailable)
    {
        var policy = new Dictionary<string, bool>();
        var byCid = peers.Where(p => p.Cid.Length > 0).GroupBy(p => p.Cid).ToDictionary(g => g.Key, g => g.ToList());
        unavailable = "本人不在数据源里";
        if (!byCid.TryGetValue(myCid, out var mine)) return policy;
        var listenerIsController = mine.Any(p => p.IsController);
        unavailable = "本人位置未知或已过期";
        if (mine.Any(p => p.IsController == listenerIsController && !p.HasPosition)) return policy;
        var listeners = mine.Where(p => p.IsController == listenerIsController && p.HasPosition).ToList();
        if (listeners.Count == 0) return policy;
        unavailable = null;
        foreach (var (cid, entries) in byCid)
        {
            if (cid == myCid) continue;
            if (listenerIsController && entries.Any(p => p.IsController)) { policy[cid] = true; continue; }
            var located = entries.Where(p => p.HasPosition).ToList();
            if (located.Count == 0) continue;
            policy[cid] = listeners.Any(me => located.Any(them =>
                DistanceNm(me.Latitude!.Value, me.Longitude!.Value, them.Latitude!.Value, them.Longitude!.Value)
                <= RangeNm(me.IsController, me.Facility)));
        }
        return policy;
    }

    public static bool SameAs(IReadOnlyDictionary<string, bool> a, IReadOnlyDictionary<string, bool> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var value) && value == pair.Value);
}
