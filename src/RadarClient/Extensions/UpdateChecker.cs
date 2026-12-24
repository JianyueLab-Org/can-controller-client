using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace RadarClient.Extensions;

/// <summary>服务器提供的新版本。<see cref="Sha256"/> 为小写十六进制；<see cref="Size"/> 为字节数，未知为 null。</summary>
internal sealed record UpdateInfo(string ClientId, string Version, Uri Download, string Sha256, long? Size);

/// <summary>
/// 检查更新（同 can-pilot 的 UpdateChecker）。本程序的客户端 ID 为 can-sector，扇区包另用 can-sector-data（<see cref="SectorPackages"/>）。
/// 任何失败（包括服务器还没登记这个 ID，404）都返回 null，不影响使用：
/// <code>
/// GET /api/v1/clients/latest?client=can-sector&amp;version=&lt;本地版本&gt;
///   → update.latest（是否更新由本地 IsNewer 判断：服务器的比较把 0.1.0-beta.27 当成比 0.1.0 新）
///   → apps["can-sector"].download / sha256 / size
/// GET /api/v1/clients/download/can-sector?v=&lt;版本&gt;
/// </code>
/// 回包可以直接是上面的对象，也可以包在 data 里（同 /servers）。download 缺省时用下载接口。
/// 只走 HTTPS；下载的文件必须与 sha256（和 size，如有）一致才保留，没有 sha256 的版本不下载。
/// 只下载到程序目录的 Updates 文件夹，不自动替换程序。
/// </summary>
internal static class UpdateChecker
{
    public const string ClientId = "can-sector";
    public static readonly Uri ApiBase = new("https://api.ceruleanavi.net/api/v1/clients/");

    /// <summary>本地版本：InformationalVersion 去掉 +提交号（如 0.1.0-beta.12）。</summary>
    public static string CurrentVersion { get; } =
        typeof(UpdateChecker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(UpdateChecker).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static string DownloadFolder => Path.Combine(AppContext.BaseDirectory, "Updates");

    public static Task<UpdateInfo?> CheckAsync(CancellationToken cancellation = default) => CheckAsync(ClientId, CurrentVersion, cancellation);

    /// <summary>clientId 有没有比 current 新的版本。</summary>
    public static async Task<UpdateInfo?> CheckAsync(string clientId, string current, CancellationToken cancellation = default)
    {
        try
        {
            using var client = CreateClient(TimeSpan.FromSeconds(10));
            var url = new Uri(ApiBase, $"latest?client={Uri.EscapeDataString(clientId)}&version={Uri.EscapeDataString(current)}");
            using var response = await client.GetAsync(url, cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
            return Read(document.RootElement, current, clientId);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException or UriFormatException)
        {
            return null;
        }
    }

    internal static UpdateInfo? Read(JsonElement root, string current, string clientId = ClientId)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object) root = data;

        if (!root.TryGetProperty("update", out var verdict) || verdict.ValueKind != JsonValueKind.Object)
            return null;
        var version = Str(verdict, "latest");
        if (version.Length == 0 || !IsNewer(version, current)) return null;

        JsonElement app = default;
        if (root.TryGetProperty("apps", out var apps) && apps.ValueKind == JsonValueKind.Object) apps.TryGetProperty(clientId, out app);
        var sha = Str(app, "sha256").ToLowerInvariant();
        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit)) return null; // 没有校验值不提供下载
        long? size = app.ValueKind == JsonValueKind.Object && app.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number
                     && s.TryGetInt64(out var bytes) && bytes > 0 ? bytes : null;

        var download = Str(app, "download") is { Length: > 0 } link && Uri.TryCreate(ApiBase, link, out var u)
            ? u : new Uri(ApiBase, $"download/{Uri.EscapeDataString(clientId)}?v={Uri.EscapeDataString(version)}");
        if (download.Scheme != Uri.UriSchemeHttps) return null;
        return new UpdateInfo(clientId, version, download, sha, size);
    }

    /// <summary>
    /// 下载到 Updates 文件夹，校验大小和 SHA-256，通过后返回文件路径；不一致时删除并抛 InvalidDataException。
    /// progress 报 0~1（大小未知时不报）。
    /// </summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress = null, CancellationToken cancellation = default)
    {
        Directory.CreateDirectory(DownloadFolder);
        using var client = CreateClient(TimeSpan.FromMinutes(30));
        using var response = await client.GetAsync(info.Download, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } final && final.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("下载地址不是 HTTPS。");

        var name = SafeFileName(response.Content.Headers.ContentDisposition?.FileNameStar
                                ?? response.Content.Headers.ContentDisposition?.FileName)
                   ?? $"{info.ClientId}-{SafeFileName(info.Version) ?? "update"}.zip";
        var target = Path.Combine(DownloadFolder, name);
        var temp = target + ".part";
        long total = info.Size ?? response.Content.Headers.ContentLength ?? 0;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long read = 0;
            await using (var input = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false))
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                int n;
                while ((n = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
                {
                    read += n;
                    if (info.Size is { } limit && read > limit) throw new InvalidDataException("下载的文件比服务器声明的大。");
                    hash.AppendData(buffer, 0, n);
                    await output.WriteAsync(buffer.AsMemory(0, n), cancellation).ConfigureAwait(false);
                    if (total > 0) progress?.Report(Math.Min(1, (double)read / total));
                }
            }
            if (info.Size is { } size && read != size) throw new InvalidDataException("下载的文件大小与服务器声明的不一致。");
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != info.Sha256) throw new InvalidDataException("下载的文件校验失败（SHA-256 不一致）。");
            File.Move(temp, target, overwrite: true);
            return target;
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>按数值逐段比较（0.1.10 &gt; 0.1.9）；数字相同时正式版高于 beta 等预发布版本。</summary>
    public static bool IsNewer(string candidate, string current)
    {
        static List<long> Numbers(string s) => System.Text.RegularExpressions.Regex.Matches(s, @"\d+")
            .Select(m => long.TryParse(m.Value, out var x) ? x : 0).ToList();
        static int Compare(List<long> a, List<long> b)
        {
            for (int i = 0; i < Math.Max(a.Count, b.Count); i++)
            {
                long left = i < a.Count ? a[i] : 0, right = i < b.Count ? b[i] : 0;
                if (left != right) return left.CompareTo(right);
            }
            return 0;
        }
        var a = candidate.Trim().TrimStart('v', 'V').Split('+')[0].Split('-', 2);
        var b = current.Trim().TrimStart('v', 'V').Split('+')[0].Split('-', 2);
        int main = Compare(Numbers(a[0]), Numbers(b[0]));
        if (main != 0) return main > 0;
        if (a.Length == 1 || b.Length == 1) return a.Length == 1 && b.Length > 1; // 正式版 > 同号预发布版
        return Compare(Numbers(a[1]), Numbers(b[1])) > 0; // beta.12 > beta.9
    }

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"CanRadarClient/{CurrentVersion}");
        return client;
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";

    private static string? SafeFileName(string? name)
    {
        name = Path.GetFileName(name?.Trim('"', ' ') ?? "");
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.StartsWith('.')) return null;
        return name;
    }
}
