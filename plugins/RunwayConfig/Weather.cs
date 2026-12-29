using RadarClient;
using vatsys;

namespace RunwayConfig;

/// <summary>各机场的风：METAR 从 FSD 取；METAR 报 VRB 时改用 aviationweather.gov 的 TAF（FSD 没有 TAF）。</summary>
internal sealed class Weather
{
    private static readonly HttpClient Http = CreateHttp();
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(10);
    private readonly Dictionary<string, DateTime> metarAsked = new(), tafAsked = new();
    private readonly Dictionary<string, string> tafs = new();
    private DateTime lastRequest;
    private bool downloading;

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1_000_000 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("taf-client/1.0");
        return http;
    }

    public Wind Wind(string icao)
    {
        var metar = MetarWind(icao);
        if (!metar.Variable || !tafs.TryGetValue(icao, out var taf)) return metar;
        var forecast = Core.ParseTafWind(taf, DateTime.UtcNow);
        return forecast is { Valid: true, Variable: false, Speed: > 0 } ? forecast with { Forecast = true } : metar;
    }

    private static Wind MetarWind(string icao)
    {
        var report = CanClearance.Metar(icao);
        return report == "" ? Core.NoWind : Core.IsStale(report, DateTime.UtcNow) ? new Wind(Stale: true) : Core.ParseWind(report);
    }

    /// <summary>
    /// 每次最多请求一个机场的 METAR，每个机场 10 分钟一次。can-fsd 每个连接每分钟限 8 次，“机场天气”开着时已经用掉 6 次，
    /// 这里就放慢到每分钟 1 次，只补它没取到的机场。
    /// </summary>
    public void RequestMetars(IEnumerable<string> airports)
    {
        var now = DateTime.UtcNow;
        if (!Network.IsConnected) { metarAsked.Clear(); return; }
        bool shared = ClientSettings.Current.ShowRangeWeather;
        if (now - lastRequest < TimeSpan.FromSeconds(shared ? 60 : 10)) return;
        var next = airports.FirstOrDefault(a => (!metarAsked.TryGetValue(a, out var at) || now - at >= Retry)
            && (!shared || MetarWind(a) is { Valid: false }));
        if (next == null) return;
        lastRequest = metarAsked[next] = now;
        CanClearance.RequestMetar(next);
    }

    /// <summary>取 METAR 报 VRB 的机场的 TAF，每个机场 10 分钟一次。返回是否取到了新的。</summary>
    public async Task<bool> UpdateTafsAsync(IEnumerable<string> airports)
    {
        var now = DateTime.UtcNow;
        if (downloading) return false;
        var ids = airports.Where(a => MetarWind(a).Variable && (!tafAsked.TryGetValue(a, out var at) || now - at >= Retry)).ToList();
        if (ids.Count == 0) return false;
        foreach (var id in ids) tafAsked[id] = now;
        downloading = true;
        try
        {
            var text = await Http.GetStringAsync("https://aviationweather.gov/api/data/taf?format=raw&ids=" + string.Join(",", ids));
            foreach (var (icao, taf) in Core.SplitTafs(text)) tafs[icao] = taf;
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; } // 取不到就保持 VRB，10 分钟后再试
        finally { downloading = false; }
    }
}
