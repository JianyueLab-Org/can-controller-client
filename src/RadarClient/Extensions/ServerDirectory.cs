using System.Net.Http;
using System.Text.Json;

namespace RadarClient.Extensions;

/// <summary>一台 FSD 服务器。界面只显示名称和地点（不显示地址）。</summary>
internal sealed record FsdServer(string Name, string Host, int Port, string Location = "")
{
    public override string ToString() => Location.Length > 0 ? $"{Name} · {Location}" : Name;
}

/// <summary>
/// CAN 公共服务器目录（同 can-pilot-client 的 ServerDirectory）：GET https://api.ceruleanavi.net/api/v1/servers，
/// 取 data.fsd 里 kind = fsd 的条目；只接受主机名 / IP（不含协议、空白），端口 1~65535，同一地址只取一次。
/// 取不到时返回 null，由调用方用内置列表。
/// </summary>
internal static class ServerDirectory
{
    public const string Url = "https://api.ceruleanavi.net/api/v1/servers";

    /// <summary>API 取不到时的内置列表。</summary>
    public static readonly FsdServer[] Fallback =
    [
        new("CAN", "fsd.ceruleanavi.net", 6809), new("CAN备用", "208.68.182.8", 6809), new("Sweatbox", "208.68.182.70", 6809)
    ];

    /// <summary>列表里没有上次用的服务器时补在末尾；返回选项和应选中的那台。</summary>
    public static (List<FsdServer> Items, FsdServer? Selected) Choices(IReadOnlyList<FsdServer> list, string host, int? port)
    {
        var items = list.ToList();
        bool SameHost(FsdServer s) => string.Equals(s.Host, host, StringComparison.OrdinalIgnoreCase);
        var selected = items.FirstOrDefault(s => SameHost(s) && (port == null || s.Port == port)) ?? items.FirstOrDefault(SameHost);
        if (selected == null && !string.IsNullOrEmpty(host))
        {
            selected = Fallback.FirstOrDefault(SameHost) ?? new FsdServer("上次使用的服务器", host, port ?? 6809);
            items.Add(selected);
        }
        return (items, selected ?? items.FirstOrDefault());
    }

    public static async Task<IReadOnlyList<FsdServer>?> FetchFsdAsync(CancellationToken cancellation = default)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CanRadarClient/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            await using var stream = await client.GetStreamAsync(Url, cancellation).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
            var list = Parse(document.RootElement);
            return list.Count > 0 ? list : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException or IOException)
        {
            return null;
        }
    }

    internal static List<FsdServer> Parse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number || status.GetInt32() != 200
            || !payload.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new FormatException("服务器目录格式无效");
        var list = new List<FsdServer>();
        if (!data.TryGetProperty("fsd", out var rows) || rows.ValueKind != JsonValueKind.Array) return list;
        var seen = new HashSet<(string, int)>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            if (!row.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String || k.GetString() != "fsd") continue;
            string Text(string name) => row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
            var name = Text("name");
            var host = Text("host");
            if (name.Length == 0 || host.Length == 0 || host.Any(char.IsWhiteSpace) || host.Contains("://")) continue;
            if (!row.TryGetProperty("port", out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out var port)
                || port is < 1 or > 65535) continue;
            if (!seen.Add((host.ToLowerInvariant(), port))) continue;
            list.Add(new FsdServer(name, host, port, Text("location")));
        }
        return list;
    }
}
