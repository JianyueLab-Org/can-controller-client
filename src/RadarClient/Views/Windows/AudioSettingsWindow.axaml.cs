using Avalonia.Controls;

namespace RadarClient.Views.Windows;

/// <summary>音频设置：设备、音量、降噪、麦克风校准（<see cref="AudioSettingsPanel"/>，与常规设置共用）。</summary>
public partial class AudioSettingsWindow : Window
{
    public AudioSettingsWindow()
    {
        InitializeComponent();
        SaveButton.Click += async (_, _) => { await Audio.SaveAsync(); Close(); };
        CancelButton.Click += (_, _) => Close();
    }
}
