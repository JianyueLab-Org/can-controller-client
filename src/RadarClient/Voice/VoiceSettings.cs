using System.Text.Json;
using RadarClient.Account;
using vatsys;

namespace RadarClient.Voice;

/// <summary>
/// 语音设置（客户端数据目录 voice.json）。密码不在这里：连语音用的是本次 FSD 登录的 CID 和密码（只在内存里）。
/// 音量：麦克风、地空用 dB（0 = 原样，照 can-audio-client），内话 0–100。
/// </summary>
public sealed class VoiceSettings
{
    /// <summary>上线 FSD 时自动连接语音服务器。</summary>
    public bool AutoConnect { get; set; } = true;

    /// <summary>语音服务器；为空时用服务器目录的第一个（取不到时 audio.ceruleanavi.net:64738）。</summary>
    public string ServerHost { get; set; } = "";
    public int ServerPort { get; set; } = 64738;

    /// <summary>auto / ipv4 / ipv6，同 can-audio-client。</summary>
    public string IpFamily { get; set; } = "auto";

    /// <summary>设备名；null 或空为系统默认。</summary>
    public string? InputDevice { get; set; }
    public string? HeadsetDevice { get; set; }
    public string? SpeakerDevice { get; set; }

    public double InputVolumeDb { get; set; }
    public double OutputVolumeDb { get; set; }
    public int LineVolume { get; set; } = 100;
    public bool Denoise { get; set; } = true;

    /// <summary>麦克风校准的基准（dB），按“设备名|降噪”存，同 can-audio-client。</summary>
    public Dictionary<string, double> Baselines { get; set; } = new();

    public double? BaselineFor(string? device, bool denoise) =>
        Baselines.TryGetValue($"{device ?? ""}|{denoise}", out var db) ? db : null;

    public static string FilePath => Path.Combine(Helpers.GetClientDataFolder(), "voice.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static VoiceSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<VoiceSettings>(File.ReadAllText(FilePath)) is { } settings)
                return settings;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Errors.Add(new Exception("无法读取语音设置：" + ex.Message), "语音");
        }
        return new VoiceSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            PrivateFiles.Write(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Errors.Add(new Exception("无法保存语音设置：" + ex.Message), "语音");
        }
    }

    public VoiceSettings Clone() => JsonSerializer.Deserialize<VoiceSettings>(JsonSerializer.Serialize(this))!;

    /// <summary>dB → 引擎的百分比（0–200）。</summary>
    public static double Percent(double db) => Math.Clamp(100 * Math.Pow(10, db / 20), 0, 200);
}
