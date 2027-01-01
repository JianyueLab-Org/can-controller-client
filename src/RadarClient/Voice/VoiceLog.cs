using RadarClient.Account;
using vatsys;

namespace RadarClient.Voice;

/// <summary>
/// 语音日志：客户端数据目录里的 voice.log（每次启动重写，超过 1 MB 截断重来），引擎的 stderr 也写在这里。
/// 写入前经 <see cref="Privacy.Sanitize"/> 脱敏（CID、密码等），Linux / macOS 上只给本人读写。
/// </summary>
internal static class VoiceLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Sync = new();
    private static bool _started;

    public static string FilePath => Path.Combine(Helpers.GetClientDataFolder(), $"voice{PrivateFiles.LogSuffix}.log");

    public static void Info(string text) => Write("INFO ", "client", text);

    public static void Error(string text, Exception? ex = null) => Write("ERROR", "client", ex is null ? text : $"{text}：{ex.Message}");

    public static void Engine(string line) => Write("     ", "engine", line);

    private static void Write(string level, string source, string text)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                if (!_started || File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes)
                {
                    PrivateFiles.Write(FilePath, "");
                    _started = true;
                }
                File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss} {level} {source,-6} {Privacy.Sanitize(text)}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
