using System.Text.Json;

namespace RadarClient.Views.Windows;

// 仅记住表单的非密码字段。密码只在本次运行的内存里（CanAccount.Password）。
// RememberPassword 是以前版本留下的标记：为 true 表示系统凭据库里还有旧密码，删掉后改成 false。
internal sealed record ConnectPreferences(string Host = "", string Callsign = "", string RealName = "",
    string Cid = "", int Rating = 1, int Facility = 0, int Range = 200, string ControllerInfo = "",
    string? Profile = null, string? Position = null, int Port = 6809, bool RememberPassword = false)
{
    private static string FilePath => Path.Combine(vatsys.Helpers.GetClientDataFolder(), "connection.json");

    /// <summary>常规设置里改了姓名或服务器（打开着的连接窗口要跟着变）。</summary>
    internal static event Action? Changed;
    internal static void NotifyChanged() => Changed?.Invoke();

    /// <summary>清除以前版本“记住密码”存进系统凭据库的密码；失败时保留标记，下次启动再试。</summary>
    internal static void ForgetOldPassword()
    {
        if (!Load().RememberPassword) return;
        try
        {
            CredentialStore.DeleteOldPassword();
            (Load() with { RememberPassword = false }).TrySave();
        }
        catch (IOException) { }
    }

    internal static ConnectPreferences Load()
    {
        try { return JsonSerializer.Deserialize<ConnectPreferences>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    internal bool TrySave()
    {
        string directory = Path.GetDirectoryName(FilePath)!;
        string temp = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            Directory.CreateDirectory(directory);
            Account.PrivateFiles.Write(temp, JsonSerializer.Serialize(this)); // 含 CID、姓名：只给当前用户读写
            File.Move(temp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
