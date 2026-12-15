using System.Text.Json;

namespace RadarClient.Views.Windows;

// 仅记住表单的非密码字段。勾选“记住密码”时密码另存系统凭据库（CredentialStore），不进这个文件。
internal sealed record ConnectPreferences(string Host = "", string Callsign = "", string RealName = "",
    string Cid = "", int Rating = 1, int Facility = 0, int Range = 200, string ControllerInfo = "",
    string? Profile = null, string? Position = null, int Port = 6809, bool RememberPassword = false)
{
    private static string FilePath => Path.Combine(vatsys.Helpers.GetClientDataFolder(), "connection.json");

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
