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
/// 播放提示音。开关同 CRC 的“常规设置”：移交提示音、管制员聊天提示音，另加总开关（设置 → 常规）。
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

/// <summary>客户端自己的设置（设置 → 常规、进程单等），存 client-settings.json。</summary>
public sealed class ClientSettings
{
    /// <summary>界面语言：zh 中文，en English（见 <see cref="Lang"/>）。</summary>
    public string Language { get; set; } = "zh";

    public bool SoundsEnabled { get; set; } = true;
    public bool HandoffSounds { get; set; } = true;
    public bool AtcChatSound { get; set; } = true;
    public bool FlashPostJurisdiction { get; set; } = true;

    /// <summary>雷达左上角的比例尺（主窗口和第二 ASD）。</summary>
    public bool ShowScaleMarker { get; set; } = true;

    /// <summary>连线时在雷达上显示范围内机场的风和修正海压；字号和位置（雷达画面像素，右键拖动）。</summary>
    public bool ShowRangeWeather { get; set; } = true;
    public const int DefaultWeatherFontSize = 18, DefaultWeatherPosition = 8;
    public int WeatherFontSize { get; set; } = DefaultWeatherFontSize;
    public double WeatherX { get; set; } = DefaultWeatherPosition;
    public double WeatherY { get; set; } = DefaultWeatherPosition;
    /// <summary>用户自己加的机场（不限范围）和删掉的机场。</summary>
    public List<string> WeatherAdded { get; set; } = new();
    public List<string> WeatherHidden { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore]
    public int EffectiveWeatherFontSize => Math.Clamp(WeatherFontSize, 8, 48);

    /// <summary>确认提示（CRC General Settings）：断开连接、关闭程序、在线时关闭程序。</summary>
    public bool ConfirmDisconnect { get; set; } = true;
    public bool ConfirmExit { get; set; }
    public bool ConfirmExitWhileConnected { get; set; } = true;

    /// <summary>消息窗口：Tab 键关闭窗口；航空器选择键（Avalonia Key 名）。两者都是 Tab 时主页上先当选择键（同 CRC）。</summary>
    public bool TabKeyClosesMessages { get; set; }
    public string AircraftSelectKey { get; set; } = "Tab";

    public int ControllerListFontSize { get; set; } = 12;
    public int MessagesFontSize { get; set; } = 12;

    /// <summary>常规设置保存后触发，打开着的窗口和菜单据此刷新。</summary>
    public static event Action? Applied;
    public static void NotifyApplied() => Applied?.Invoke();

    /// <summary>语音面板：false = 语音开关（简易，只有频率、不接内话），true = Landline（高级，频率 + 内话）。两者互相替代。</summary>
    public bool AdvancedVoicePanel { get; set; }

    /// <summary>进程单大小（1 = 原版大小）、间距（像素）、是否随窗口宽度缩放。</summary>
    public double StripScale { get; set; } = 1;
    public double StripSpacing { get; set; } = 4;
    public bool StripFitWidth { get; set; }

    /// <summary>各进程单窗口上次的位置（屏幕像素）和大小，键同 OpenWindow 的窗口名。</summary>
    public Dictionary<string, WindowPlacement> StripWindows { get; set; } = new();
    public sealed record WindowPlacement(int X, int Y, double Width, double Height);

    /// <summary>雷达显示和窗口位置。</summary>
    public DisplayState Display { get; set; } = new();

    /// <summary>地面窗口机场输入框的历史，最新在前（GroundAirportBox，最多 15 个）。</summary>
    public List<string> GroundAirports { get; set; } = new();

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
