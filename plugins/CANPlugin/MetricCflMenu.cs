using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadarClient.Views;
using vatsys;
using Track = vatsys.Track;

namespace CANPlugin;

/// <summary>
/// S / FT 双制式许可高度菜单，样式与客户端的标牌菜单相同（标题栏、25 像素等宽粗体列表、按钮）。
/// 顶部按钮切换公制（S，中国高度层表）与英制（FT，vatSys 高度列表 + 席位 CFL 选项）；
/// 单击一项即设许可高度，VSA 目视、NONE 清除，VISUAL 按下为目视条件。中键、Esc 关闭。
/// 高度按英尺保存（与 vatSys 一致），公制项取高度层表里对应的英尺值。上次用的制式会记住。
/// </summary>
internal static class MetricCflMenu
{
    private const int ItemHeight = 25;
    private static bool metric = true;
    private static Window? current;

    public static void CloseCurrent() => current?.Close();

    public static void Open(Control anchor, PixelPoint at, FDP2.FDR fdr, Track? track, bool markNew)
    {
        if (TopLevel.GetTopLevel(anchor) is not Window owner) return;
        current?.Close();

        var unit = new Button { Width = 100, Height = 28, Classes = { "wbutton" } };
        var list = new ListBox { Width = 100, Height = 239, Margin = new Thickness(1), Classes = { "wlist" } };
        var visual = new ToggleButton { Content = "VISUAL", Width = 100, Height = 28, Classes = { "wbutton" }, IsChecked = fdr.CFLVisual };
        var bar = new TitleBar { Title = fdr.Callsign.ToUpperInvariant() };
        DockPanel.SetDock(bar, Dock.Top);
        var window = new Window
        {
            Title = fdr.Callsign,
            Content = new DockPanel { Children = { bar, new StackPanel { Children = { unit, list, visual } } } },
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = at
        };
        window.Classes.Add("vatsys");
        current = window;
        window.Closed += (_, _) => { if (current == window) current = null; };

        var values = new List<int>();
        bool loading = false;
        int anchorIndex = 0;

        void Fill()
        {
            loading = true;
            unit.Content = metric ? "S  公制" : "FT 英制";
            list.Items.Clear();
            values.Clear();
            void Add(string text, int feet)
            {
                list.Items.Add(new ListBoxItem
                {
                    Content = text, Height = ItemHeight, MinHeight = 0, Padding = new Thickness(0),
                    HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                    FontFamily = MonoFont, FontWeight = FontWeight.Bold, FontSize = 15
                });
                values.Add(feet);
            }
            if (metric)
                foreach (var (m, f) in MetricLevels.Table.Reverse()) Add(MetricLevels.IcaoText(m), f);
            else
                foreach (var level in FeetLevels()) Add(level.ToString("D3", CultureInfo.InvariantCulture), level == 0 ? 1 : level * 100);
            Add("VSA", 2);
            Add("NONE", -1);

            int cfl = Math.Max(fdr.CFLLower, fdr.CFLUpper);
            int index = cfl >= 0 ? values.IndexOf(cfl) : -1;
            list.SelectedIndex = index;
            // 没有正好对应的项时，停在最接近当前许可高度（或 18000 英尺）的一项
            int target = cfl > 2 ? cfl : 18000;
            anchorIndex = index >= 0 ? index : Enumerable.Range(0, values.Count).Where(i => values[i] > 2)
                .OrderBy(i => Math.Abs(values[i] - target)).FirstOrDefault();
            loading = false;
            ScrollToAnchor();
        }

        void ScrollToAnchor() => Dispatcher.UIThread.Post(() =>
        {
            if (list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } viewer)
                viewer.Offset = new Vector(0, Math.Max(0, anchorIndex - 4) * ItemHeight);
        }, DispatcherPriority.Loaded);

        unit.Click += (_, _) => { metric = !metric; Fill(); };
        list.SelectionChanged += (_, _) =>
        {
            if (loading || list.SelectedIndex < 0) return;
            FDP2.SetCFL(fdr, -1, values[list.SelectedIndex], visual.IsChecked == true);
            if (markNew && track != null) track.NewCFL = true;
            MMI.RequestRedraw();
            window.Close();
        };

        // 与客户端标牌菜单相同：中键、Esc 关闭；打开后限制在屏幕工作区内
        window.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(window).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed)
            { window.Close(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) { window.Close(); e.Handled = true; } };
        window.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            ScrollToAnchor();
            if (window.Screens.ScreenFromPoint(at) is not { } screen) return;
            var area = screen.WorkingArea;
            var size = PixelSize.FromSize(window.Bounds.Size, window.RenderScaling);
            int x = Math.Clamp(at.X, area.X, Math.Max(area.X, area.Right - size.Width));
            int y = Math.Clamp(at.Y, area.Y, Math.Max(area.Y, area.Bottom - size.Height));
            if (x != at.X || y != at.Y) window.Position = new PixelPoint(x, y);
        });

        Fill();
        _ = window.ShowDialog(owner);
    }

    /// <summary>vatSys CFL 列表：590–410 每 20，410–180 每 10，180–000 每 5；加上席位配置的 CFL 选项。</summary>
    private static IEnumerable<int> FeetLevels()
    {
        var levels = new List<int>();
        for (int l = 590; l > 410; l -= 20) levels.Add(l);
        for (int l = 410; l > 180; l -= 10) levels.Add(l);
        for (int l = 180; l >= 0; l -= 5) levels.Add(l);
        if (MMI.PrimePosition is { } prime) levels.AddRange(prime.CFLOptions.Select(o => o / 100));
        return levels.Distinct().OrderDescending();
    }

    private static FontFamily MonoFont =>
        Application.Current?.TryFindResource("Font.Mono", out var f) == true && f is FontFamily mono ? mono : FontFamily.Default;
}
