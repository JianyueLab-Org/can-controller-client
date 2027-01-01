using System.Net;
using System.Text.RegularExpressions;

namespace RadarClient.Account;

/// <summary>
/// 照 can-pilot 的 Privacy：账号信息（CID、密码、姓名、呼号）登记后，写进日志的文字一律替换成 [redacted]；
/// 同时抹掉用户目录、邮箱，IPv4 只留前三段、IPv6 整个替换。错误日志（error_log.txt）写入前都经过这里。
/// </summary>
public static class Privacy
{
    private static readonly object Sync = new();
    private static readonly HashSet<string> Secrets = new(StringComparer.Ordinal);

    public static void Protect(params string?[] values)
    {
        lock (Sync)
            foreach (var value in values)
                // 太短的纯数字（如 CID“1”）替换掉会把日志里的数字全抹了，不登记
                if (!string.IsNullOrWhiteSpace(value) && !(value.Length < 3 && value.All(char.IsAsciiDigit))) Secrets.Add(value);
    }

    public static string Sanitize(string text)
    {
        lock (Sync)
            foreach (var value in Secrets.OrderByDescending(v => v.Length))
                text = text.Replace(value, "[redacted]", StringComparison.OrdinalIgnoreCase);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home)) text = text.Replace(home, "[home]", StringComparison.OrdinalIgnoreCase);
        text = Regex.Replace(text, @"[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}", "[email]");
        text = Regex.Replace(text, @"(?<![\w:])(?:\d{1,3}\.){3}\d{1,3}(?![\w:])", match =>
            IPAddress.TryParse(match.Value, out _) ? string.Join('.', match.Value.Split('.')[..3]) + ".xxx" : match.Value);
        text = Regex.Replace(text, @"(?<![\w:])(?:[0-9a-fA-F]{0,4}:){2,}[0-9a-fA-F:]{0,39}(?!\w)", match =>
            IPAddress.TryParse(match.Value, out var address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                ? "[IPv6]" : match.Value);
        return text;
    }
}

/// <summary>含个人数据的文件（连接设置、错误日志）在 Linux / macOS 上只给当前用户读写；Windows 靠用户目录本身的权限。</summary>
public static class PrivateFiles
{
    public static void Restrict(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>
    /// 本进程的日志文件名：第一个进程用原名，同时开着的其他进程依次加 -2、-3…（原名文件在第一个进程运行期间一直被占用）。
    /// </summary>
    public static string LogSuffix { get; private set; } = "";

    /// <summary>新建日志（覆盖上次的）并一直打开，运行中可以查看。</summary>
    public static StreamWriter OpenLog(string folder, string name)
    {
        for (int n = 1; ; n++)
        {
            LogSuffix = n == 1 ? "" : "-" + n;
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.Read | FileShare.Delete };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var path = Path.Combine(folder, $"{name}{LogSuffix}.txt");
            try
            {
                var writer = new StreamWriter(new FileStream(path, options)) { AutoFlush = true };
                Restrict(path);
                return writer;
            }
            catch (IOException) when (n < 20) { }
        }
    }

    public static void Write(string path, string text)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(path, options))
        using (var writer = new StreamWriter(stream)) writer.Write(text);
        Restrict(path);
    }
}
