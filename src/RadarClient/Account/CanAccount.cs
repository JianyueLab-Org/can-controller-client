using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace RadarClient.Account;

/// <summary>登录结果。成功时 <see cref="Cid"/> 为登录的 CAN ID，失败时 <see cref="Error"/> 是给用户看的原因。</summary>
public sealed record SignInResult(bool Success, string Cid = "", string? Error = null);

/// <summary>
/// CAN 账号：登录时用 POST /api/v1/public/auth 校验 CID / 密码（网络自己的密码检查，不建网页会话）。
/// 账号服务器连不上时仍可进入（离线使用），<see cref="Verified"/> 为 false，密码由 FSD 在连线时验证。
/// 密码只留在本次运行的内存里（<see cref="Password"/>，连 FSD 和语音都用它），不写文件、不进系统凭据库、不进命令行参数，程序关掉或重启就没了；
/// 只走 HTTPS、密码放请求体，不跟随重定向。成功的回包里带着密码原文，所以回包和请求都不写日志。
/// </summary>
public static class CanAccount
{
    private const string AuthUrl = "https://api.ceruleanavi.net/api/v1/public/auth";

    /// <summary>本次运行登录的 CID；未登录为 null。</summary>
    public static string? CurrentCid { get; private set; }

    /// <summary>本次登录的密码，只在内存里；没有登录为 null。不对插件公开。</summary>
    internal static string? Password { get; private set; }

    /// <summary>密码是否已由账号服务器确认。</summary>
    public static bool Verified { get; private set; }

    public static bool IsSignedIn => CurrentCid is not null;

    public static async Task<SignInResult> SignInAsync(string cid, string password, CancellationToken cancellation = default)
    {
        cid = cid.Trim();
        if (cid.Length is 0 or > 7 || !cid.All(char.IsAsciiDigit))
            return new SignInResult(false, Error: "CAN ID 应为 1~7 位数字。");
        if (password.Length == 0)
            return new SignInResult(false, Error: "请输入密码。");
        Privacy.Protect(cid, password);

        var result = await VerifyAsync(cid, password, cancellation);
        if (result is (false, null)) result = await VerifyAsync(cid, password, cancellation); // 网络瞬断重试一次
        var (verified, error) = result;
        cancellation.ThrowIfCancellationRequested();
        if (error is not null) return new SignInResult(false, Error: error);
        CurrentCid = cid;
        Password = password;
        Verified = verified;
        return new SignInResult(true, cid);
    }

    private static async Task<(bool Verified, string? Error)> VerifyAsync(string cid, string password, CancellationToken cancellation)
    {
        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"CanRadarClient/{Extensions.UpdateChecker.CurrentVersion}");
            using var response = await client.PostAsJsonAsync(AuthUrl, new { cid, password }, cancellation);
            var body = response.StatusCode == HttpStatusCode.BadRequest ? await response.Content.ReadAsStringAsync(cancellation) : "";
            return Judge(response.StatusCode, body, response.Headers.RetryAfter?.Delta);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
                                   || ex is OperationCanceledException && !cancellation.IsCancellationRequested) // 超时
        {
            return (false, null);
        }
    }

    /// <summary>服务器明确拒绝时返回原因；服务器故障等其他情况当作没有验证。</summary>
    internal static (bool Verified, string? Error) Judge(HttpStatusCode status, string body, TimeSpan? retryAfter)
    {
        switch (status)
        {
            case HttpStatusCode.OK: return (true, null);
            case HttpStatusCode.Unauthorized: return (false, "CAN ID 或密码不正确。");
            case HttpStatusCode.TooManyRequests:
                return (false, retryAfter is { TotalSeconds: > 0 } wait
                    ? $"尝试次数过多，请 {Math.Ceiling(wait.TotalMinutes):0} 分钟后再试。" : "尝试次数过多，请稍后再试。");
            case HttpStatusCode.BadRequest:
                string? message = null;
                try
                {
                    using var json = JsonDocument.Parse(body);
                    if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("message", out var m)
                        && m.ValueKind == JsonValueKind.String) message = m.GetString();
                }
                catch (JsonException) { }
                return (false, message == "User Not Allowed" ? "这个账号不能连接网络（已关闭或被停用）。" : "CAN ID 或密码不正确。");
            default: return (false, null);
        }
    }

    /// <summary>测试（CAN_SKIP_LOGIN=1）或加入本机已连线的客户端时跳过登录窗口：没有密码，要连线须在连接窗口里“重新登录”。</summary>
    public static void SkipSignIn() => CurrentCid = "0";
}
