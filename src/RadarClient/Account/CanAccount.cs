namespace RadarClient.Account;

/// <summary>登录结果。成功时 <see cref="Cid"/> 为登录的 CAN ID，失败时 <see cref="Error"/> 是给用户看的原因。</summary>
public sealed record SignInResult(bool Success, string Cid = "", string? Error = null);

/// <summary>
/// CAN 账号接口（预留）。服务器的账号 / 配置包管理 API 还没改好，这里只做本地检查：
/// CID 为 1~7 位数字、密码不为空即视为登录成功。真正的校验在连接 FSD 时由服务器完成。
/// API 好了之后只改这个类（SignInAsync 换成服务器请求，ListProfilesAsync 等接到配置包管理页），界面不用动。
/// 密码只留在本次运行的内存里（<see cref="Password"/>，连 FSD 和语音都用它），不写文件、不进系统凭据库、不进命令行参数，程序关掉或重启就没了；接 API 时只走 HTTPS、密码放请求体不放 URL，
/// 请求和返回都不写日志；返回的令牌也只留在内存。
/// </summary>
public static class CanAccount
{
    /// <summary>本次运行登录的 CID；未登录为 null。</summary>
    public static string? CurrentCid { get; private set; }

    /// <summary>本次登录的密码，只在内存里；没有登录为 null。不对插件公开。</summary>
    internal static string? Password { get; private set; }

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
        Password = password;
        Privacy.Protect(cid, password);
        return Task.FromResult(new SignInResult(true, cid));
    }

    /// <summary>测试（CAN_SKIP_LOGIN=1）跳过登录窗口：没有密码，要连线须在连接窗口里“重新登录”。</summary>
    public static void SkipSignIn() => CurrentCid = "0";

    /// <summary>配置包管理（预留）：服务器上可安装的配置包。API 未就绪，返回 null 表示不可用。</summary>
    public static Task<IReadOnlyList<string>?> ListAvailableProfilesAsync(CancellationToken cancellation = default) =>
        Task.FromResult<IReadOnlyList<string>?>(null); // TODO(API)
}
