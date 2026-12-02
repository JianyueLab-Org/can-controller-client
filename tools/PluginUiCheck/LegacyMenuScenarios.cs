#if WINDOWS
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RadarClient.Views;
using vatsys;
using vatsys.Plugin;
using WinMenuItem = System.Windows.Forms.ToolStripMenuItem;
using Category = vatsys.Plugin.CustomToolStripMenuItemCategory;
using WindowType = vatsys.Plugin.CustomToolStripMenuItemWindowType;

internal static class LegacyMenuScenarios
{
    public static void Run(MainWindow main)
    {
        foreach (var kind in new[] { WindowType.ASD, WindowType.ASMGCS })
        {
            string windowName = kind == WindowType.ASD ? "ASDWindow" : "ASMGCSWindow";
            int opening = 0, clicks = 0;
            using var source = new WinMenuItem("动态") { CheckOnClick = true };
            source.DropDownOpening += (_, _) =>
            {
                source.DropDownItems.Clear();
                var child = new WinMenuItem("第" + ++opening + "次");
                child.Click += (_, _) => clicks++;
                source.DropDownItems.Add(child);
            };
            var root = new CustomToolStripMenuItem(kind, Category.Maps, source);
            using var extra = new WinMenuItem("插件工具");
            var category = new CustomToolStripMenuItem(kind, "测试分类", extra);
            MMI.AddCustomMenuItem(root);
            try
            {
                main.OpenWindowByName(windowName);
                Window window = main.OwnedWindows.Single(w => w.GetType().Name == windowName);
                var maps = window.FindControl<MenuItem>("RadarMapsMenu")!;
                var item = (MenuItem)maps.Items[0]!;
                item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
                var child = (MenuItem)item.Items[0]!;
                Expect(Equals(child.Header, "第1次"), "调用旧插件动态子菜单");
                child.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Expect(clicks == 1, "转发所选子项点击一次");
                item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
                Expect(Equals(((MenuItem)item.Items[0]!).Header, "第2次"), "重建动态子项");
                source.Text = "已更新";
                source.Checked = true;
                Dispatcher.UIThread.RunJobs();
                Expect(Equals(item.Header, "已更新") && item.IsChecked, "同步文字和勾选");
                MMI.AddCustomMenuItem(category);
                Dispatcher.UIThread.RunJobs();
                var menu = window.FindControl<Menu>("RadarMenu")!;
                Expect(menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "测试分类")), "运行时添加自定义分类");
                MMI.RemoveCustomMenuItem(category);
                Dispatcher.UIThread.RunJobs();
                Expect(!menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "测试分类")), "移除空分类");
                window.Close();
                source.Text = "重新打开";
                Dispatcher.UIThread.RunJobs();
                Expect(Equals(item.Header, "已更新"), "关闭后不再持有 WinForms 事件订阅");
                main.OpenWindowByName(windowName);
                window = main.OwnedWindows.Single(w => w.GetType().Name == windowName);
                maps = window.FindControl<MenuItem>("RadarMapsMenu")!;
                Expect(maps.Items.OfType<MenuItem>().Count(i => Equals(i.Header, "重新打开")) == 1, "重开后从当前插件菜单恢复一项");
                window.Close();
            }
            finally { MMI.RemoveCustomMenuItem(root); MMI.RemoveCustomMenuItem(category); }
        }
        Console.WriteLine("第二 ASD 与地面旧插件菜单的动态更新、点击、移除及关闭重开通过。");
    }

    private static void Expect(bool ok, string step)
    {
        if (!ok) throw new Exception(step);
    }
}
#endif
