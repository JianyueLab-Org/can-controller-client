namespace RadarClient.Views.Windows;

/// <summary>打开时需要主窗口 / 已加载配置包的窗口（由 MainWindow.OpenWindow 调用）。</summary>
public interface IHostWindow
{
    void Load(MainWindow owner);
}
