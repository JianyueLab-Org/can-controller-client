namespace RadarClient.Account;

/// <summary>登录结果。成功时 <see cref="Cid"/> 为登录的 CAN ID，失败时 <see cref="Error"/> 是给用户看的原因。</summary>
public sealed record SignInResult(bool Success, string Cid = "", string? Error = null);

/// <summary>
/// CAN 账号接口（预留）。服务器的账号 / 配置包管理 API 还没改好，这里只做本地检查：
/// CID 为 1~7 位数字、密码不为空即视为登录成功。真正的校验在连接 FSD 时由服务器完成。
/// API 好了之后只改这个类（SignInAsync 换成服务器请求，ListProfilesAsync 等接到配置包管理页），界面不用动。
/// 密码安全照 can-pilot：这里只保存 CID，不在内存里留密码；接 API 时只走 HTTPS、密码放请求体不放 URL，
/// 请求和返回都不写日志；返回的令牌同样只存系统凭据库（<see cref="Views.Windows.CredentialStore"/> 的做法）。
/// </summary>
public static class CanAccount
{
    /// <summary>本次运行登录的 CID；未登录为 null。</summary>
    public static string? CurrentCid { get; private set; }

    public static bool IsSignedIn => CurrentCid is not null;

    public static Task<SignInResult> SignInAsync(string cid, string password, CancellationToken cancellation = default)
    {
        cid = cid.Trim();
        if (cid.Length is 0 or > 7 || !cid.All(char.IsAsciiDigit))
            return Task.FromResult(new SignInResult(false, Error: "CAN ID 应为 1~7 位数字。"));
        if (password.Length == 0)
            return Task.FromResult(new SignInResult(false, Error: "请输入密码。"));
        // TODO(API)：向 CAN 账号服务器验证 CID / 密码
        CurrentCid = cid;
        return Task.FromResult(new SignInResult(true, cid));
    }

    /// <summary>重启（切换配置包）后沿用上次的登录，不再弹登录窗口。</summary>
    public static void Resume(string cid) => CurrentCid = cid;

    /// <summary>配置包管理（预留）：服务器上可安装的配置包。API 未就绪，返回 null 表示不可用。</summary>
    public static Task<IReadOnlyList<string>?> ListAvailableProfilesAsync(CancellationToken cancellation = default) =>
        Task.FromResult<IReadOnlyList<string>?>(null); // TODO(API)
}
