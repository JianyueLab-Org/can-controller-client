using Avalonia;
using Avalonia.Controls;

namespace RadarClient.Views;

/// <summary>
/// 最近一次标牌 / 进程单项点击的控件和屏幕位置。vatSys 的自定义项点击回调里没有位置，
/// CAN 插件用它定位弹出窗口（与内置菜单一样出现在鼠标处）。
/// </summary>
public static class LabelClick
{
    public static Control? Source { get; private set; }
    public static PixelPoint Screen { get; private set; }

    internal static void Set(Control source, PixelPoint screen)
    {
        Source = source;
        Screen = screen;
    }
}
