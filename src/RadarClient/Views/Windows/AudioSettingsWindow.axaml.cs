using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using RadarClient.Voice;

namespace RadarClient.Views.Windows;

/// <summary>
/// 音频设置（照 can-audio-client 的设置 → 音频 / 用户）：语音服务器、设备、音量、降噪、麦克风校准。
/// 保存到 voice.json，已连接时立即应用。设备表由语音引擎列出（只含 MME 设备，名字最长 31 个字符）。
/// </summary>
public partial class AudioSettingsWindow : Window
{
    private const string Default = "系统默认";
    private static readonly string[] IpFamilies = ["auto", "ipv4", "ipv6"];
    private readonly VoiceSettings _settings = VoiceEngine.Instance.Settings.Clone();
    private AudioDevices? _devices;
    private bool _calibrating;

    public AudioSettingsWindow()
    {
        InitializeComponent();
        IpFamilyBox.ItemsSource = new[] { "自动", "IPv4", "IPv6" };
        IpFamilyBox.SelectedIndex = Math.Max(0, Array.IndexOf(IpFamilies, _settings.IpFamily));
        AutoConnectBox.IsChecked = _settings.AutoConnect;
        DenoiseBox.IsChecked = _settings.Denoise;
        MicSlider.Value = _settings.InputVolumeDb;
        OutputSlider.Value = _settings.OutputVolumeDb;
        LineSlider.Value = _settings.LineVolume;
        MicSlider.ValueChanged += (_, _) => UpdateLabels();
        OutputSlider.ValueChanged += (_, _) => UpdateLabels();
        LineSlider.ValueChanged += (_, _) => UpdateLabels();
        UpdateLabels();
        SaveButton.Click += async (_, _) => await SaveAsync();
        CancelButton.Click += (_, _) => Close();
        CalibrateButton.Click += async (_, _) => await CalibrateAsync();
        VoiceEngine.Instance.Calibration += OnCalibration;
        Closed += (_, _) =>
        {
            VoiceEngine.Instance.Calibration -= OnCalibration;
            if (_calibrating) _ = VoiceEngine.Instance.CancelCalibrationAsync();
        };
        _ = LoadAsync();
    }

    private void UpdateLabels()
    {
        MicLabel.Text = $"{MicSlider.Value:+0;-0;0} dB";
        OutputLabel.Text = $"{OutputSlider.Value:+0;-0;0} dB";
        LineLabel.Text = $"{LineSlider.Value:0}%";
    }

    private async Task LoadAsync()
    {
        var servers = await VoiceDirectory.FetchServersAsync();
        var items = servers.ToList();
        if (_settings.ServerHost.Length > 0 && !items.Any(s => s.Host == _settings.ServerHost && s.Port == _settings.ServerPort))
            items.Add(new VoiceServer(_settings.ServerHost, _settings.ServerHost, _settings.ServerPort));
        ServerBox.ItemsSource = items;
        ServerBox.SelectedItem = items.FirstOrDefault(s => s.Host == _settings.ServerHost && s.Port == _settings.ServerPort) ?? items[0];

        if (!VoiceEngine.Available)
        {
            StatusLabel.Text = "找不到语音引擎（程序目录 Voice/can-voice），只能保存设置。";
            FillDevices(new AudioDevices());
            return;
        }
        try
        {
            _devices = await VoiceEngine.Instance.DevicesAsync();
            FillDevices(_devices);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or FileNotFoundException or ObjectDisposedException
                                       or System.ComponentModel.Win32Exception)
        {
            StatusLabel.Text = "无法列出音频设备：" + ex.Message;
            FillDevices(new AudioDevices());
        }
    }

    private void FillDevices(AudioDevices devices)
    {
        static void Fill(ComboBox box, List<string> names, string? saved, string? matched)
        {
            var items = new List<string> { Default };
            items.AddRange(names);
            if (!string.IsNullOrEmpty(saved) && matched is null) items.Add(saved); // 保存过、现在找不到的设备也列出来
            box.ItemsSource = items;
            box.SelectedItem = matched ?? (string.IsNullOrEmpty(saved) ? Default : saved);
        }
        Fill(InputBox, devices.InputNames, _settings.InputDevice, devices.InputName(_settings.InputDevice));
        Fill(HeadsetBox, devices.OutputNames, _settings.HeadsetDevice, devices.OutputName(_settings.HeadsetDevice));
        Fill(SpeakerBox, devices.OutputNames, _settings.SpeakerDevice, devices.OutputName(_settings.SpeakerDevice));
    }

    private static string? Selected(ComboBox box) => box.SelectedItem as string is { } name && name != Default ? name : null;

    private async Task SaveAsync()
    {
        var old = VoiceEngine.Instance.Settings;
        var oldServer = (old.ServerHost, old.ServerPort, old.IpFamily);
        _settings.AutoConnect = AutoConnectBox.IsChecked == true;
        _settings.Denoise = DenoiseBox.IsChecked == true;
        _settings.IpFamily = IpFamilies[Math.Max(0, IpFamilyBox.SelectedIndex)];
        _settings.InputDevice = Selected(InputBox);
        _settings.HeadsetDevice = Selected(HeadsetBox);
        _settings.SpeakerDevice = Selected(SpeakerBox);
        _settings.InputVolumeDb = Math.Round(MicSlider.Value);
        _settings.OutputVolumeDb = Math.Round(OutputSlider.Value);
        _settings.LineVolume = (int)Math.Round(LineSlider.Value);
        if (ServerBox.SelectedItem is VoiceServer server)
        {
            _settings.ServerHost = server.Host;
            _settings.ServerPort = server.Port;
        }
        await VoiceEngine.Instance.SaveSettingsAsync(_settings);
        if (VoiceEngine.Instance.IsConnected && oldServer != (_settings.ServerHost, _settings.ServerPort, _settings.IpFamily))
            StatusLabel.Text = "语音服务器已更改，断开再连接语音后生效。";
        else Close();
    }

    // ---------- 麦克风校准（引擎的 calibrate：静音 1 秒测底噪 + 朗读 8 秒） ----------

    private async Task CalibrateAsync()
    {
        if (_devices is null) return;
        if (_calibrating)
        {
            await VoiceEngine.Instance.CancelCalibrationAsync();
            return;
        }
        _calibrating = true;
        CalibrateButton.Content = "取消";
        CalibrateProgress.IsVisible = true;
        CalibrateProgress.Value = 0;
        CalibrateLabel.Text = "请保持安静…";
        try { await VoiceEngine.Instance.CalibrateAsync(Selected(InputBox), DenoiseBox.IsChecked == true, _devices); }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
            EndCalibration("校准失败：" + ex.Message);
        }
    }

    private void OnCalibration(JsonElement e) => Dispatcher.UIThread.Post(() =>
    {
        var stage = e.TryGetProperty("stage", out var s) ? s.GetString() : "";
        switch (stage)
        {
            case "quiet" or "read":
                CalibrateLabel.Text = stage == "quiet" ? "请保持安静…" : "请用平时的音量朗读：“CAN 雷达管制，雷达识别，下降到 3000 米”";
                if (e.TryGetProperty("progress", out var p) && p.ValueKind == JsonValueKind.Number) CalibrateProgress.Value = p.GetDouble();
                break;
            case "done":
                if (e.TryGetProperty("gain_db", out var g) && g.ValueKind == JsonValueKind.Number)
                {
                    var denoise = e.TryGetProperty("denoise", out var d) && d.ValueKind == JsonValueKind.True;
                    _settings.Baselines[$"{_devices?.InputName(Selected(InputBox)) ?? ""}|{denoise}"] = Math.Round(g.GetDouble(), 1);
                    EndCalibration($"校准完成：基准 {g.GetDouble().ToString("+0.0;-0.0", CultureInfo.InvariantCulture)} dB，保存后生效。");
                }
                else
                {
                    var reason = e.TryGetProperty("reason", out var r) ? r.GetString() : "";
                    EndCalibration(reason switch
                    {
                        "clipping" => "声音太大（削波），请把麦克风拿远一点再试。",
                        "too_short" => "朗读时间太短，请再试一次。",
                        "too_noisy" => "环境噪音太大，请换个安静的地方或打开降噪。",
                        _ => "校准没有成功。"
                    });
                }
                break;
            case "error":
                EndCalibration("校准失败：" + (e.TryGetProperty("message", out var m) ? m.GetString() : ""));
                break;
            case "cancelled":
                EndCalibration("已取消校准。");
                break;
        }
    });

    private void EndCalibration(string text)
    {
        _calibrating = false;
        CalibrateButton.Content = "校准麦克风";
        CalibrateProgress.IsVisible = false;
        CalibrateLabel.Text = text;
    }
}
