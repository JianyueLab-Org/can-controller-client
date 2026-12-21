using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RadarClient.Views.Windows;
using vatsys;

namespace RadarClient.Account;

/// <summary>Navigraph 提供的一套导航数据（一个 package）。</summary>
internal sealed record NavigraphPackage(string Cycle, string Revision, string Description, string Status, IReadOnlyList<NavigraphFile> Files)
{
    /// <summary>与 <see cref="Airspace2.Description"/> 同样的写法（周期 r 修订号）。</summary>
    public string Name => Description.Length > 0 ? Description : Cycle + "r" + Revision;
}

/// <summary>package 里的文件：key 是放进 NavData 的文件名，hash 为 SHA-256，signed_url 只短时间有效。</summary>
internal sealed record NavigraphFile(string Key, string Sha256, Uri Url);

/// <summary>设备码登录的第一步结果：请用户在浏览器打开 VerificationUri 并输入 UserCode。</summary>
internal sealed record NavigraphDeviceCode(string UserCode, Uri VerificationUri, Uri? VerificationUriComplete,
    DateTime Expires, int Interval, string DeviceCodeValue, string Verifier);

/// <summary>检查结果：UpdateAvailable 为 false 表示已是最新；ValidFrom / ValidTo 取自包里的 cycle_info.txt（没读到为 null）。</summary>
internal sealed record NavigraphCheck(NavigraphPackage Latest, bool UpdateAvailable, DateTime? ValidFrom, DateTime? ValidTo);

/// <summary>
/// 关联 Navigraph 账号、下载导航数据，流程照 vatSys NavigraphOIDC：
/// <list type="number">
/// <item>启动时用保存的刷新令牌静默登录，登录后静默检查更新；有新周期就问用户“下载并重启？”。</item>
/// <item>设置 → Navigraph → 关联账号 / 取消关联、检查导航数据更新（没有新数据时提示已是最新）。</item>
/// <item>取 format=vatsys_v1、package_status=current,outdated 的 package，优先 current；与已装的
/// <see cref="Airspace2.Description"/> 不同时读包里的 cycle_info.txt，比 vatSys 的同样条件决定是否更新。</item>
/// <item>文件按 key 写进 Files\NavData（zip 会解开），然后重启程序重新加载（vatSys 也是重启后生效）。</item>
/// </list>
/// 与 vatSys 的不同：
/// <list type="bullet">
/// <item>登录用 Navigraph 推荐给桌面程序的设备码流程（Device Authorization + PKCE），不用 vatSys 的 vatsys:// 自定义协议
/// （那要写注册表且只能在 Windows 上用）；Linux / macOS 同样可用。</item>
/// <item>signed_url 只短时间有效，所以确认后立即下载，不像 vatSys 记下网址、重启时在启动画面里下载。</item>
/// <item>每个文件都按 hash 校验 SHA-256，先下载到 NavData.download，全部通过才替换 NavData；失败时原数据不动。</item>
/// <item>刷新令牌存系统凭据库（<see cref="CredentialStore.Navigraph"/>），不写设置文件。</item>
/// </list>
/// 客户端 ID / 密钥要由 CAN 向 Navigraph 申请（需开通 fmsdata 范围和 vatsys_v1 格式），不能借用 vatSys 的。
/// 编译时用 <c>-p:NavigraphClientId=… -p:NavigraphClientSecret=…</c> 写进程序集元数据，或运行时用环境变量
/// CAN_NAVIGRAPH_CLIENT_ID / CAN_NAVIGRAPH_CLIENT_SECRET（测试用）；都没有时功能不可用（<see cref="IsConfigured"/>）。
/// </summary>
internal static class Navigraph
{
    private static readonly Uri Identity = new("https://identity.api.navigraph.com/connect/");
    private static readonly Uri Packages = new("https://api.navigraph.com/v1/navdata/packages");
    private const string Scope = "openid fmsdata offline_access";

    // ↓↓↓ CAN 在 Navigraph 申请到的客户端，申请下来后填在这里（留空 = Navigraph 功能不可用）。
    //     需要开通 fmsdata 范围和 vatsys_v1 数据格式。编译参数 / 环境变量（见上）优先于这里。
    private const string DefaultClientId = "";
    private const string DefaultClientSecret = "";

    public static string ClientId { get; } = Setting("CAN_NAVIGRAPH_CLIENT_ID", "NavigraphClientId") is { Length: > 0 } id ? id : DefaultClientId;
    private static string ClientSecret { get; } = Setting("CAN_NAVIGRAPH_CLIENT_SECRET", "NavigraphClientSecret") is { Length: > 0 } s ? s : DefaultClientSecret;

    /// <summary>数据格式，默认 vatsys_v1（Airspace2 读的就是这种 txt）。</summary>
    public static string Format { get; } = Setting("CAN_NAVIGRAPH_FORMAT", "NavigraphFormat") is { Length: > 0 } f ? f : "vatsys_v1";

    public static bool IsConfigured => ClientId.Length > 0;

    private static readonly SemaphoreSlim TokenLock = new(1, 1);
    private static readonly HttpClient Http = CreateClient();
    private static string? _access;
    private static DateTime _accessExpires;

    public static bool SignedIn { get; private set; }
    public static bool SigningIn { get; private set; }
    public static string SignedInAs { get; private set; } = "";

    /// <summary>SignedIn / SigningIn / SignedInAs 改变（可能在后台线程触发）。</summary>
    public static event EventHandler? StateChanged;

    private static void SetState(bool signingIn, bool signedIn, string? user = null)
    {
        SigningIn = signingIn;
        SignedIn = signedIn;
        if (user is not null) SignedInAs = user;
        if (!signedIn) SignedInAs = "";
        StateChanged?.Invoke(null, EventArgs.Empty);
    }

    // ---------- 登录 ----------

    /// <summary>vatSys SignIn(silently: true)：有保存的刷新令牌就换新令牌；失败或没有令牌时保持未登录，不打扰用户。</summary>
    public static async Task<bool> SignInSilentlyAsync(CancellationToken cancellation = default)
    {
        if (!IsConfigured) return false;
        string? refresh;
        try { refresh = CredentialStore.Read(CredentialStore.Navigraph); }
        catch (IOException) { return false; }
        if (refresh is null) return false;
        Privacy.Protect(refresh);
        SetState(true, false);
        try
        {
            await TokenLock.WaitAsync(cancellation).ConfigureAwait(false);
            try { await RefreshAsync(refresh, cancellation).ConfigureAwait(false); }
            finally { TokenLock.Release(); }
            return SignedIn;
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            SetState(false, false);
            return false;
        }
    }

    /// <summary>设备码登录第一步：向 Navigraph 申请用户码。</summary>
    public static async Task<NavigraphDeviceCode> BeginSignInAsync(CancellationToken cancellation = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("本版本未配置 Navigraph 客户端，不能关联账号。");
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var json = await PostAsync("deviceauthorization", new()
        {
            ["client_id"] = ClientId, ["client_secret"] = ClientSecret,
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["scope"] = Scope,
        }, cancellation).ConfigureAwait(false);
        var root = json.RootElement;
        if (Error(root) is { } error) throw new NavigraphException("Navigraph 拒绝了登录请求：" + error);
        var code = Str(root, "user_code");
        var device = Str(root, "device_code");
        if (code.Length == 0 || device.Length == 0 || !Uri.TryCreate(Str(root, "verification_uri"), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
            throw new NavigraphException("Navigraph 返回的登录信息不完整。");
        Uri.TryCreate(Str(root, "verification_uri_complete"), UriKind.Absolute, out var complete);
        if (complete is not null && complete.Scheme != Uri.UriSchemeHttps) complete = null;
        var expires = DateTime.UtcNow.AddSeconds(Int(root, "expires_in", 1800));
        return new NavigraphDeviceCode(code, uri, complete, expires, Math.Max(1, Int(root, "interval", 5)), device, verifier);
    }

    /// <summary>设备码登录第二步：按 interval 轮询，直到用户在浏览器里同意（成功）、拒绝或过期（抛异常）。</summary>
    public static async Task CompleteSignInAsync(NavigraphDeviceCode code, CancellationToken cancellation = default)
    {
        var interval = code.Interval;
        SetState(true, false);
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(interval), cancellation).ConfigureAwait(false);
                if (DateTime.UtcNow > code.Expires) throw new NavigraphException("登录码已过期，请重新关联。");
                using var json = await PostAsync("token", new()
                {
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code", ["device_code"] = code.DeviceCodeValue,
                    ["code_verifier"] = code.Verifier, ["client_id"] = ClientId, ["client_secret"] = ClientSecret, ["scope"] = Scope,
                }, cancellation).ConfigureAwait(false);
                var root = json.RootElement;
                switch (Error(root))
                {
                    case null:
                        await TokenLock.WaitAsync(cancellation).ConfigureAwait(false);
                        try { Accept(root); }
                        finally { TokenLock.Release(); }
                        return;
                    case "authorization_pending": continue;
                    case "slow_down": interval += 5; continue; // RFC 8628：每次 slow_down 间隔加 5 秒
                    case "access_denied": throw new NavigraphException("已在 Navigraph 页面拒绝授权。");
                    case "expired_token": throw new NavigraphException("登录码已过期，请重新关联。");
                    case var other: throw new NavigraphException("Navigraph 登录失败：" + other);
                }
            }
        }
        finally
        {
            if (SigningIn) SetState(false, SignedIn, SignedInAs);
        }
    }

    /// <summary>
    /// 取消关联：删掉本机保存的令牌。vatSys 还会在浏览器里打开 Navigraph 的注销页；
    /// 设备码登录没有浏览器会话需要结束，所以只在本机清除。
    /// </summary>
    public static void SignOut()
    {
        try { CredentialStore.Save(CredentialStore.Navigraph, null); }
        catch (IOException ex) { Errors.Add(new Exception("无法清除保存的 Navigraph 令牌：" + ex.Message, ex), "Navigraph"); }
        _access = null;
        SetState(false, false);
    }

    /// <summary>刷新令牌只能用一次，每次都把新的存回凭据库（同 vatSys）。调用方持有 TokenLock。</summary>
    private static async Task RefreshAsync(string refresh, CancellationToken cancellation)
    {
        using var json = await PostAsync("token", new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = ClientId, ["client_secret"] = ClientSecret,
        }, cancellation).ConfigureAwait(false);
        if (Error(json.RootElement) is { } error)
        {
            // invalid_grant：令牌已失效（在别处撤销、过期），作废并回到未关联
            Errors.Add(new Exception("Navigraph 登录已失效，请重新关联账号（" + error + "）。"), "Navigraph");
            try { CredentialStore.Save(CredentialStore.Navigraph, null); }
            catch (IOException) { }
            _access = null;
            SetState(false, false);
            return;
        }
        Accept(json.RootElement);
    }

    private static void Accept(JsonElement root)
    {
        var access = Str(root, "access_token");
        var refresh = Str(root, "refresh_token");
        if (access.Length == 0) throw new NavigraphException("Navigraph 没有返回访问令牌。");
        Privacy.Protect(access, refresh);
        _access = access;
        _accessExpires = DateTime.UtcNow.AddSeconds(Math.Max(60, Int(root, "expires_in", 3600)) - 60);
        if (refresh.Length > 0)
        {
            try { CredentialStore.Save(CredentialStore.Navigraph, refresh); }
            catch (IOException ex)
            {
                // 同 FSD 密码：凭据库不可用就不保存（本次运行仍可用），绝不改存明文
                Errors.Add(new Exception("系统凭据库不可用，Navigraph 关联只在本次运行有效：" + ex.Message, ex), "Navigraph");
            }
        }
        var user = UserName(Str(root, "id_token")) ?? UserName(access) ?? "";
        Privacy.Protect(user);
        SetState(false, true, user);
    }

    /// <summary>有效的访问令牌；过期前用刷新令牌换新的。未关联时返回 null。</summary>
    private static async Task<string?> AccessTokenAsync(CancellationToken cancellation)
    {
        await TokenLock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (_access is not null && DateTime.UtcNow < _accessExpires) return _access;
            string? refresh;
            try { refresh = CredentialStore.Read(CredentialStore.Navigraph); }
            catch (IOException) { refresh = null; }
            if (refresh is null)
            {
                if (SignedIn) SetState(false, false);
                return null;
            }
            await RefreshAsync(refresh, cancellation).ConfigureAwait(false);
            return SignedIn ? _access : null;
        }
        finally { TokenLock.Release(); }
    }

    // ---------- 导航数据 ----------

    /// <summary>
    /// vatSys CheckForUpdates + ProcessDataset：取最新的 package，决定是否需要更新。
    /// 未关联返回 null；没有可用数据（账号没有 Navigraph 数据订阅等）抛 NavigraphException。
    /// </summary>
    public static async Task<NavigraphCheck?> CheckAsync(CancellationToken cancellation = default)
    {
        if (await AccessTokenAsync(cancellation).ConfigureAwait(false) is not { } access) return null;
        var url = new Uri(Packages + "?package_status=current,outdated&format=" + Uri.EscapeDataString(Format));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new("Bearer", access);
        using var response = await Http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new NavigraphException("此 Navigraph 账号没有导航数据权限（需要 Navigraph 数据订阅）。");
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
        var root = json.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)) root = data;
        var packages = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().Select(ReadPackage).OfType<NavigraphPackage>().ToList() : [];
        // vatSys：先找 current，没有就取第一个（outdated）
        var latest = packages.FirstOrDefault(p => p.Status == "current") ?? packages.FirstOrDefault(p => p.Status == "outdated")
                     ?? throw new NavigraphException("Navigraph 没有可用的 " + Format + " 导航数据。");

        if (IsInstalled(latest)) return new NavigraphCheck(latest, false, null, null);
        DateTime? from = null, to = null;
        if (latest.Files.FirstOrDefault(f => f.Key.Equals("cycle_info.txt", StringComparison.OrdinalIgnoreCase)) is { } info)
        {
            var text = await Http.GetStringAsync(info.Url, cancellation).ConfigureAwait(false);
            (from, to) = ParseValidity(text.Split('\r', '\n'));
        }
        // vatSys：周期不同时，新数据必须有效期更晚且已经生效；同一周期（修订号不同）直接更新
        var sameCycle = latest.Cycle == Airspace2.Cycle;
        var update = sameCycle || Airspace2.Cycle.Length == 0
                     || (from is { } f && to is { } t ? t > Airspace2.ValidTo && DateTime.UtcNow > f : IsLaterCycle(latest.Cycle, Airspace2.Cycle));
        return new NavigraphCheck(latest, update, from, to);
    }

    /// <summary>与已装数据相同：vatSys 比较 description；这里同时认周期 + 修订号。</summary>
    private static bool IsInstalled(NavigraphPackage p) =>
        Airspace2.Cycle.Length > 0
        && (p.Description == Airspace2.Description || (p.Cycle == Airspace2.Cycle && p.Revision.Length > 0 && p.Revision == Airspace2.Version));

    private static bool IsLaterCycle(string candidate, string current) =>
        int.TryParse(candidate, out var a) && int.TryParse(current, out var b) ? a > b : candidate != current;

    /// <summary>
    /// 下载 package 的全部文件到 NavData.download，逐个校验 SHA-256（zip 解开），确认有 cycle_info.txt 后替换 NavData。
    /// NavData 里 package 没有的文件保留（vatSys 也只覆盖同名文件）。progress 报 0~1。
    /// </summary>
    public static async Task InstallAsync(NavigraphPackage package, IProgress<double>? progress = null, CancellationToken cancellation = default)
    {
        var target = Path.GetFullPath(Helpers.GetNavDataFolder());
        var staging = target.TrimEnd(Path.DirectorySeparatorChar) + ".download";
        var old = target.TrimEnd(Path.DirectorySeparatorChar) + ".old";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        try
        {
            for (int i = 0; i < package.Files.Count; i++)
            {
                var file = package.Files[i];
                var index = i;
                var path = SafePath(staging, file.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await DownloadFileAsync(file, path, new Progress<double>(p => progress?.Report((index + p) / package.Files.Count)), cancellation)
                    .ConfigureAwait(false);
                if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    ZipFile.ExtractToDirectory(path, Path.GetDirectoryName(path)!, overwriteFiles: true); // .NET 会拒绝解到目录外的条目
                    File.Delete(path);
                }
            }
            // 有的包把文件放在 zip 里的一层子目录中：把 cycle_info.txt 所在目录当作数据根目录
            var root = File.Exists(Path.Combine(staging, "cycle_info.txt")) ? staging
                : Directory.EnumerateFiles(staging, "cycle_info.txt", SearchOption.AllDirectories).Select(Path.GetDirectoryName).FirstOrDefault()
                  ?? throw new NavigraphException("下载的数据里没有 cycle_info.txt，不是本程序可用的导航数据格式。");
            cancellation.ThrowIfCancellationRequested();

            // 替换：NavData → NavData.old，新数据 → NavData，再把旧目录里新包没有的文件拷回来
            if (Directory.Exists(old)) Directory.Delete(old, true);
            if (Directory.Exists(target)) Directory.Move(target, old);
            try { Directory.Move(root!, target); }
            catch
            {
                if (Directory.Exists(old) && !Directory.Exists(target)) Directory.Move(old, target);
                throw;
            }
            if (Directory.Exists(old))
            {
                foreach (var file in Directory.EnumerateFiles(old, "*", SearchOption.AllDirectories))
                {
                    var dest = Path.Combine(target, Path.GetRelativePath(old, file));
                    if (File.Exists(dest)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(file, dest);
                }
                Directory.Delete(old, true);
            }
            progress?.Report(1);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task DownloadFileAsync(NavigraphFile file, string path, IProgress<double> progress, CancellationToken cancellation)
    {
        using var response = await Http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } final && final.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("下载地址不是 HTTPS。");
        var total = response.Content.Headers.ContentLength ?? 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var input = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false))
        await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, n);
                await output.WriteAsync(buffer.AsMemory(0, n), cancellation).ConfigureAwait(false);
                read += n;
                if (total > 0) progress.Report(Math.Min(1, (double)read / total));
            }
        }
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256)
            throw new InvalidDataException($"{file.Key} 校验失败（SHA-256 不一致）。");
    }

    /// <summary>key 只能落在 NavData 里面（防止 ..\ 之类写到别处）。</summary>
    private static string SafePath(string folder, string key)
    {
        var path = Path.GetFullPath(Path.Combine(folder, key.Replace('\\', '/').TrimStart('/')));
        if (!path.StartsWith(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("导航数据文件名不合法：" + key);
        return path;
    }

    private static NavigraphPackage? ReadPackage(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var files = new List<NavigraphFile>();
        if (e.TryGetProperty("files", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var f in list.EnumerateArray())
            {
                var key = Str(f, "key");
                var sha = Str(f, "hash").ToLowerInvariant();
                // 没有 SHA-256 的文件不下载（同检查更新）
                if (key.Length == 0 || sha.Length != 64 || !sha.All(Uri.IsHexDigit)) return null;
                if (!Uri.TryCreate(Str(f, "signed_url"), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) return null;
                files.Add(new NavigraphFile(key, sha, url));
            }
        if (files.Count == 0) return null;
        var revision = e.TryGetProperty("revision", out var r) ? r.ValueKind == JsonValueKind.Number ? r.GetRawText() : Str(e, "revision") : "";
        return new NavigraphPackage(Str(e, "cycle"), revision, Str(e, "description"), Str(e, "package_status"), files);
    }

    /// <summary>cycle_info.txt 的 “Valid (from/to): …-…” 行（同 Airspace2.ParseCycleInfoFile）。</summary>
    internal static (DateTime? From, DateTime? To) ParseValidity(string[] lines)
    {
        var line = lines.FirstOrDefault(s => s.StartsWith("Valid (") && s.Contains(':'));
        var parts = line?.Split(':', 2)[1].Split('-') ?? [];
        return parts.Length > 1
               && DateTime.TryParse(parts[0].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
               && DateTime.TryParse(parts[1].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var to)
            ? (from, to) : (null, null);
    }

    // ---------- 工具 ----------

    private static async Task<JsonDocument> PostAsync(string path, Dictionary<string, string> form, CancellationToken cancellation)
    {
        if (ClientSecret.Length == 0) form.Remove("client_secret");
        using var content = new FormUrlEncodedContent(form);
        using var response = await Http.PostAsync(new Uri(Identity, path), content, cancellation).ConfigureAwait(false);
        // 错误（authorization_pending 等）是 400 + JSON，一样解析
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.BadRequest) response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
    }

    /// <summary>OAuth 错误码（RFC 6749 的 error）；客户端无效等情况 Navigraph 只回 {"message": "invalid client"}，也当作错误。</summary>
    private static string? Error(JsonElement root) =>
        Str(root, "error") is { Length: > 0 } e ? e : Str(root, "message") is { Length: > 0 } m ? m : null;

    /// <summary>从 JWT 里读用户名（只用于显示，不做签名验证）。vatSys 取 preferred_username。</summary>
    private static string? UserName(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var json = JsonDocument.Parse(Convert.FromBase64String(payload));
            foreach (var claim in new[] { "preferred_username", "name", "sub" })
                if (Str(json.RootElement, claim) is { Length: > 0 } value) return value;
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { }
        return null;
    }

    internal static bool IsNetworkError(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or JsonException or IOException or NavigraphException or InvalidDataException;

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";

    private static int Int(JsonElement e, string name, int fallback) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : fallback;

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Setting(string env, string metadata) =>
        Environment.GetEnvironmentVariable(env) is { Length: > 0 } value ? value.Trim()
        : typeof(Navigraph).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == metadata)?.Value?.Trim() ?? "";

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"CanRadarClient/{Extensions.UpdateChecker.CurrentVersion}");
        return client;
    }
}

internal sealed class NavigraphException(string message) : Exception(message);
