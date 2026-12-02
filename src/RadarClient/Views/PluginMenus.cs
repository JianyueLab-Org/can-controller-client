#if WINDOWS
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using vatsys;
using vatsys.Plugin;
using WinForms = System.Windows.Forms;
using Category = vatsys.Plugin.CustomToolStripMenuItemCategory;
using WindowType = vatsys.Plugin.CustomToolStripMenuItemWindowType;

namespace RadarClient.Views;

/// <summary>一个窗口持有自己的菜单投影。插件可能在窗口创建前、打开期间或从后台线程添加或删除菜单项。</summary>
internal sealed class PluginMenus
{
    private readonly Menu menu;
    private readonly WindowType type;
    private readonly Dictionary<Category, MenuItem> categories;
    private readonly Dictionary<string, MenuItem> custom = new(StringComparer.Ordinal);
    private readonly Dictionary<CustomToolStripMenuItem, (MenuItem Parent, Projection Item)> added = [];
    private bool closed;

    public static void AttachMain(MainWindow w) => _ = new PluginMenus(w, w.MainMenu, WindowType.Main, new()
    {
        [Category.Settings] = w.SettingsMenu, [Category.Windows] = w.WindowsMenu, [Category.Maps] = w.MapsMenu,
        [Category.Tools] = w.ToolsMenu, [Category.Messages] = w.MessagesMenu, [Category.Info] = w.InfoMenu
    });

    public static void AttachRadar(Window w) => _ = new PluginMenus(w, w.FindControl<Menu>("RadarMenu")!,
        w is Windows.ASMGCSWindow ? WindowType.ASMGCS : WindowType.ASD, new()
        {
            [Category.Maps] = w.FindControl<MenuItem>("RadarMapsMenu")!,
            [Category.Tools] = w.FindControl<MenuItem>("RadarToolsMenu")!
        });

    private PluginMenus(Window window, Menu menu, WindowType type, Dictionary<Category, MenuItem> categories)
    {
        this.menu = menu;
        this.type = type;
        this.categories = categories;
        MMI.HostPluginMenuItemsChanged += OnItemsChanged;
        window.Closed += OnClosed;
        Refresh();
    }

    private void OnItemsChanged(CustomToolStripMenuItem item, bool removed)
    {
        if (item.Window == type) Dispatcher.UIThread.Post(Refresh);
    }

    private void Refresh()
    {
        if (closed) return;
        var requested = MMI.SnapshotPluginMenuItems().Where(i => i.Window == type).ToArray();
        foreach (var old in added.Keys.Except(requested).ToArray()) Remove(old);
        foreach (var item in requested)
        {
            if (item.Item == null || added.ContainsKey(item)) continue;
            if (!categories.TryGetValue(item.Category, out var parent))
            {
                if (item.Category != Category.Custom || string.IsNullOrEmpty(item.CustomCategoryName)) continue;
                if (!custom.TryGetValue(item.CustomCategoryName, out parent))
                {
                    custom[item.CustomCategoryName] = parent = new MenuItem { Header = MenuText(item.CustomCategoryName) };
                    menu.Items.Add(parent);
                }
            }
            var view = new Projection(item.Item);
            if (item.Category == Category.Maps) parent.Items.Insert(0, view.Control);
            else parent.Items.Add(view.Control);
            added[item] = (parent, view);
        }
    }

    private void Remove(CustomToolStripMenuItem item)
    {
        if (!added.Remove(item, out var entry)) return;
        entry.Parent.Items.Remove(entry.Item.Control);
        entry.Item.Dispose();
        if (item.Category == Category.Custom && entry.Parent.Items.Count == 0)
        {
            menu.Items.Remove(entry.Parent);
            custom.Remove(item.CustomCategoryName);
        }
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        closed = true;
        MMI.HostPluginMenuItemsChanged -= OnItemsChanged;
        if (sender is Window window) window.Closed -= OnClosed;
        foreach (var item in added.Keys.ToArray()) Remove(item);
    }

    private static string MenuText(string? s) => (s ?? "").Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").Replace("_", "__");

    private sealed class Projection : IDisposable
    {
        private static readonly MethodInfo? OnDropDownShow = typeof(WinForms.ToolStripDropDownItem)
            .GetMethod("OnDropDownShow", BindingFlags.Instance | BindingFlags.NonPublic);
        // WinForms 10 使用 s_dropDownShowEvent 保存 DropDownOpening 的处理程序。
        private static readonly object? OpeningKey = typeof(WinForms.ToolStripDropDownItem)
            .GetField("s_dropDownShowEvent", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        private static readonly PropertyInfo? Events = typeof(System.ComponentModel.Component)
            .GetProperty("Events", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly WinForms.ToolStripItem source;
        private readonly MenuItem? menuItem;
        private readonly List<Projection> children = [];
        private bool disposed;
        public Control Control { get; }

        public Projection(WinForms.ToolStripItem source)
        {
            this.source = source;
            if (source is WinForms.ToolStripSeparator) Control = new Separator();
            else Control = menuItem = new MenuItem();
            Sync();
            source.TextChanged += Changed;
            source.EnabledChanged += Changed;
            source.AvailableChanged += Changed;
            if (menuItem == null) return;
            if (source is WinForms.ToolStripMenuItem item)
            {
                item.CheckedChanged += Changed;
                bool dynamic = OpeningKey != null && Events?.GetValue(item) is System.ComponentModel.EventHandlerList handlers &&
                    handlers[OpeningKey] != null;
                if (item.HasDropDownItems || dynamic)
                {
                    RebuildChildren(item);
                    menuItem.SubmenuOpened += Opened;
                    return;
                }
            }
            menuItem.Click += Clicked;
        }

        private void Changed(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Sync);

        private void Sync()
        {
            if (disposed) return;
            Control.IsVisible = source.Available;
            Control.IsEnabled = source.Enabled;
            if (menuItem == null) return;
            menuItem.Header = MenuText(source.Text);
            if (source is WinForms.ToolStripMenuItem item)
            {
                menuItem.ToggleType = item.CheckOnClick || item.Checked ? MenuItemToggleType.CheckBox : MenuItemToggleType.None;
                menuItem.IsChecked = item.Checked;
            }
        }

        private void Clicked(object? sender, RoutedEventArgs e)
        {
            if (e.Source != menuItem || disposed) return;
            try { source.PerformClick(); }
            catch (Exception ex) { Errors.Add(new Exception($"插件菜单 {source.Text} 出错：{ex.Message}", ex), "Plugins"); }
            Sync();
        }

        private void Opened(object? sender, RoutedEventArgs e)
        {
            if (e.Source != menuItem || disposed || source is not WinForms.ToolStripMenuItem item) return;
            try { OnDropDownShow?.Invoke(item, [EventArgs.Empty]); }
            catch (Exception ex) { Errors.Add(ex.GetBaseException(), "Plugins"); }
            RebuildChildren(item);
        }

        private void RebuildChildren(WinForms.ToolStripMenuItem item)
        {
            ClearChildren();
            foreach (WinForms.ToolStripItem child in item.DropDownItems)
            {
                var projection = new Projection(child);
                children.Add(projection);
                menuItem!.Items.Add(projection.Control);
            }
            if (children.Count == 0) menuItem!.Items.Add(new MenuItem { Header = "（空）", IsEnabled = false });
        }

        private void ClearChildren()
        {
            foreach (var child in children) child.Dispose();
            children.Clear();
            menuItem?.Items.Clear();
        }

        public void Dispose()
        {
            disposed = true;
            source.TextChanged -= Changed;
            source.EnabledChanged -= Changed;
            source.AvailableChanged -= Changed;
            if (source is WinForms.ToolStripMenuItem item) item.CheckedChanged -= Changed;
            if (menuItem != null)
            {
                menuItem.SubmenuOpened -= Opened;
                menuItem.Click -= Clicked;
            }
            ClearChildren();
        }
    }
}
#endif
