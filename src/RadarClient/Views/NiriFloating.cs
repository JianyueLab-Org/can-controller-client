using Avalonia.Controls;
using Avalonia.Threading;

namespace RadarClient.Views;

/// <summary>
/// niri（滚动平铺式 Wayland 合成器）下让可缩放的主窗口打开时就是浮动窗口。
/// niri 只在窗口初次打开时判断一次是否浮动：有父窗口（对话框）或高度固定（min 高 = max 高）的窗口浮动，
/// 其余平铺；之后再改大小不会重新平铺。程序经 xwayland-satellite 运行，它把 X11 的 WM_NORMAL_HINTS 转成
/// xdg_toplevel 的最小 / 最大尺寸，所以先以不可缩放（固定大小）打开，窗口拿到焦点后再恢复可缩放。
/// 子窗口有父窗口、固定大小的窗口本来就浮动，不需要处理。也可以改用 contrib/niri 里的窗口规则。
/// </summary>
internal static class NiriFloating
{
    private static readonly bool IsNiri =
        OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NIRI_SOCKET"));

    public static void Apply(Window window)
    {
        if (!IsNiri || !window.CanResize)
            return;

        window.CanResize = false;

        var restored = false;
        void Restore()
        {
            if (restored)
                return;
            restored = true;
            window.Activated -= OnActivated;
            window.CanResize = true;
        }

        // 拿到焦点说明 niri 已经映射了窗口（浮动与否已定）；没拿到焦点（如 open-focused false）时几秒后也恢复
        void OnActivated(object? sender, EventArgs e) => Restore();
        window.Activated += OnActivated;
        window.Opened += (_, _) => DispatcherTimer.RunOnce(Restore, TimeSpan.FromSeconds(3));
    }
}
