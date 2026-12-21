using Avalonia.Controls;

namespace RadarClient.Views.Windows;

/// <summary>
/// Landline：高级语音面板（地空频率 + 内话），面板是 <see cref="LandlineView"/>。
/// 与语音开关（简易面板，只有频率）互相替代，同时只开一个，选哪个记在客户端设置里（MainWindow.OpenWindow）。
/// 原来的 VSCS 窗口（用户要求改名、不再用 vatSys 样式）。
/// </summary>
public partial class LandlineWindow : Window, IHostWindow
{
    public LandlineWindow()
    {
        InitializeComponent();
        SizeToContent = SizeToContent.Manual;
    }

    public void Load(MainWindow owner)
    {
        Panel.DevicesRequested += (_, _) => owner.OpenWindowByName("AudioSettingsWindow");
    }
}
