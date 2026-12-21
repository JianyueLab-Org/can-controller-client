using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace RadarClient;

/// <summary>提示音（文件名同 CRC 的 Sounds 目录，放在程序目录 wav\，见 tools/import-crc-sounds.ps1）。</summary>
public enum ClientSound
{
    RadioMessage, AtcChat, PrivateMessage, Broadcast, HandoffRequest, HandoffAccepted, Error, SpecialCode, Failure,
    /// <summary>内话来电（Intercom.wav；没有这个文件时用 HandoffRequest.wav）。</summary>
    Intercom
}

/// <summary>
/// 播放提示音。开关同 CRC 的“常规设置”：移交提示音、管制员聊天提示音，另加总开关（设置 → 声音）。
/// Windows 用 winmm PlaySound 异步播放（新声音打断旧声音，同 CRC 一次一个）；其他系统尝试 paplay / aplay / afplay。
/// 文件不存在时不出声，也不报错。
/// </summary>
public static class Sounds
{
    private static DateTime _last = DateTime.MinValue;
    private static ClientSound _lastSound;

    public static void Play(ClientSound sound)
    {
        var s = ClientSettings.Current;
        if (!s.SoundsEnabled) return;
        if (sound is ClientSound.HandoffRequest or ClientSound.HandoffAccepted && !s.HandoffSounds) return;
        if (sound == ClientSound.AtcChat && !s.AtcChatSound) return;
        // 同一时刻成批到达（如上线时的历史消息、快照里的多个移交）只响一次
        var now = DateTime.UtcNow;
        if (sound == _lastSound && (now - _last).TotalMilliseconds < 400) return;
        _last = now;
        _lastSound = sound;
        var file = Path.Combine(vatsys.Helpers.GetAudioFolder(), sound + ".wav");
        if (!File.Exists(file) && sound == ClientSound.Intercom)
            file = Path.Combine(vatsys.Helpers.GetAudioFolder(), nameof(ClientSound.HandoffRequest) + ".wav");
        if (!File.Exists(file)) return;
        try
        {
            if (OperatingSystem.IsWindows()) PlaySound(file, IntPtr.Zero, SND_ASYNC | SND_FILENAME | SND_NODEFAULT);
            else PlayExternal(file);
        }
        catch (Exception)
        {
            // 没有声卡或播放器时静默
        }
    }

    private static void PlayExternal(string file)
    {
        foreach (var player in OperatingSystem.IsMacOS() ? new[] { "afplay" } : new[] { "paplay", "aplay" })
        {
            try
            {
                var psi = new ProcessStartInfo(player) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
                psi.ArgumentList.Add(file);
                Process.Start(psi)?.Dispose();
                return;
            }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }

    private const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_FILENAME = 0x00020000;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern bool PlaySound(string pszSound, IntPtr hmod, uint fdwSound);
}

/// <summary>客户端自己的设置（声音、移交后闪烁），存 client-settings.json。</summary>
public sealed class ClientSettings
{
    public bool SoundsEnabled { get; set; } = true;
    public bool HandoffSounds { get; set; } = true;
    public bool AtcChatSound { get; set; } = true;
    public bool FlashPostJurisdiction { get; set; } = true;

    /// <summary>语音面板：false = 语音开关（简易，只有频率、不接内话），true = Landline（高级，频率 + 内话）。两者互相替代。</summary>
    public bool AdvancedVoicePanel { get; set; }

    private static string FilePath => Path.Combine(vatsys.Helpers.GetClientDataFolder(), "client-settings.json");
    private static ClientSettings? _current;

    public static ClientSettings Current => _current ??= Load();

    private static ClientSettings Load()
    {
        try { return JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vatsys.Errors.Add(new Exception("未能保存客户端设置：" + ex.Message), "设置");
        }
    }
}
