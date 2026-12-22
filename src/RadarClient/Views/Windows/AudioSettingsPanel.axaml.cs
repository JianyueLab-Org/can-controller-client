using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using RadarClient.Voice;

namespace RadarClient.Views.Windows;

/// <summary>
/// 音频设置的内容（照 can-audio-client 的设置 → 音频）：设备、音量、降噪、麦克风校准。音频设置窗口和常规设置共用。
/// 保存到 voice.json，已连接时立即应用。设备表由语音引擎列出（只含 MME 设备，名字最长 31 个字符）。
/// </summary>
public partial class AudioSettingsPanel : UserControl
{
    private const string Default = "系统默认";
    private readonly VoiceSettings _settings = VoiceEngine.Instance.Settings.Clone();
    private AudioDevices? _devices;
    private bool _calibrating;

    public AudioSettingsPanel()
    {
        InitializeComponent();
        DenoiseBox.IsChecked = _settings.Denoise;
        MicSlider.Value = _settings.InputVolumeDb;
        OutputSlider.Value = _settings.OutputVolumeDb;
        LineSlider.Value = _settings.LineVolume;
        MicSlider.ValueChanged += (_, _) => UpdateLabels();
        OutputSlider.ValueChanged += (_, _) => UpdateLabels();
        LineSlider.ValueChanged += (_, _) => UpdateLabels();
        UpdateLabels();
        CalibrateButton.Click += async (_, _) => await CalibrateAsync();
        VoiceEngine.Instance.Calibration += OnCalibration;
        DetachedFromVisualTree += (_, _) =>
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

    /// <summary>保存。只改本面板的项，其余（语音服务器等）取当前设置；extra 供常规设置一起改。</summary>
    public async Task SaveAsync(Action<VoiceSettings>? extra = null)
    {
        var settings = VoiceEngine.Instance.Settings.Clone();
        settings.Baselines = _settings.Baselines;
        settings.Denoise = DenoiseBox.IsChecked == true;
        if (InputBox.ItemsSource != null) // 设备表还没列出来时不改设备
        {
            settings.InputDevice = Selected(InputBox);
            settings.HeadsetDevice = Selected(HeadsetBox);
            settings.SpeakerDevice = Selected(SpeakerBox);
        }
        settings.InputVolumeDb = Math.Round(MicSlider.Value);
        settings.OutputVolumeDb = Math.Round(OutputSlider.Value);
        settings.LineVolume = (int)Math.Round(LineSlider.Value);
        extra?.Invoke(settings);
        await VoiceEngine.Instance.SaveSettingsAsync(settings);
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
