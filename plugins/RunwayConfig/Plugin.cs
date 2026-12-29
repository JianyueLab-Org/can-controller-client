using Avalonia.Controls;
using RadarClient.Extensions;
using RadarClient.Views;

namespace RunwayConfig;

/// <summary>跑道配置：窗口 → 跑道配置（<see cref="RunwayWindow"/>）。规则在 <see cref="Core"/>。</summary>
public sealed class Plugin : ICanPlugin
{
    private MenuItem? menu, item;

    public void Initialize(MainWindow mainWindow, string pluginDirectory)
    {
        menu = mainWindow.FindControl<MenuItem>("WindowsMenu");
        if (menu == null) return;
        item = new MenuItem { Header = "跑道配置" };
        item.Click += (_, _) => RunwayWindow.ShowWindow(mainWindow);
        int after = menu.Items.OfType<object>().ToList().FindIndex(i => i is MenuItem { Tag: "ClearanceWindow" });
        menu.Items.Insert(after < 0 ? menu.Items.Count : after + 1, item);
    }

    public void Dispose()
    {
        menu?.Items.Remove(item);
        RunwayWindow.CloseCurrent();
    }
}
