using Avalonia.Controls;
using Avalonia.Interactivity;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 第二 ASD（vatSys ASDWindow）与地面（vatSys ASMGCSWindow）窗口自己的“席位”“地图”菜单：
/// 席位菜单只列对应类型的席位（ASD / ASMGCS），按分组；地图菜单只列对应类别（ASD / Ground）的地图，按文件夹。
/// 选席位后标题为 “ASD: 名称” / “Ground: 名称”，地图勾选同步该席位的默认地图。
/// </summary>
internal static class RadarWindowMenus
{
    public static void Build(Window window, AsdView asd, bool ground, LogicalPositions.Position? initial)
    {
        var positions = window.FindControl<MenuItem>("RadarPositionsMenu")!;
        var maps = window.FindControl<MenuItem>("RadarMapsMenu")!;
        var title = window.FindControl<TitleBar>("RadarTitle")!;
        var type = ground ? LogicalPositions.PositionTypes.ASMGCS : LogicalPositions.PositionTypes.ASD;
        var category = ground ? DisplayMaps.MapCategories.Ground : DisplayMaps.MapCategories.ASD;
        // “工具”只放插件的菜单项，没有插件时不显示
        var tools = window.FindControl<MenuItem>("RadarToolsMenu")!;
        void SyncTools() => tools.IsVisible = tools.Items.Count > 0;
        tools.Items.CollectionChanged += (_, _) => SyncTools();
        SyncTools();
        string Text(string s) => s.Replace("_", "__");

        var airportBox = window.FindControl<GroundAirportBox>("AirportBox"); // 只有地面窗口有

        void Select(LogicalPositions.Position p)
        {
            asd.LoadPosition(p);
            window.Title = title.Title = (ground ? "Ground: " : "ASD: ") + p.Name;
            foreach (var item in All(positions)) if (item.Tag is LogicalPositions.Position tagged) item.IsChecked = tagged == p;
            airportBox?.ShowPosition(p);
            SyncMaps();
        }
        MenuItem PositionItem(LogicalPositions.Position p)
        {
            var item = new MenuItem { Header = Text(p.Name), Tag = p, ToggleType = MenuItemToggleType.Radio };
            item.Click += (_, _) => Select(p);
            return item;
        }
        var list = LogicalPositions.Positions.Where(p => p.Type == type).ToList();
        airportBox?.Attach(list, Select, () => asd.Focus());
        foreach (var group in list.Select(p => p.Group).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct().Order())
        {
            var groupItem = new MenuItem { Header = Text(group) };
            foreach (var p in list.Where(p => p.Group == group).OrderBy(p => p.Name)) groupItem.Items.Add(PositionItem(p));
            positions.Items.Add(groupItem);
        }
        foreach (var p in list.Where(p => string.IsNullOrEmpty(p.Group)).OrderBy(p => p.Name)) positions.Items.Add(PositionItem(p));
        positions.IsEnabled = positions.Items.Count > 0;

        var all = DisplayMaps.Maps.Where(m => m.Category == category).ToList();
        foreach (var folder in all.Select(m => m.Folder).Distinct().Order(StringComparer.Ordinal))
        {
            var target = maps.Items;
            if (!string.IsNullOrEmpty(folder))
            {
                var folderItem = new MenuItem { Header = Text(folder) };
                maps.Items.Add(folderItem);
                target = folderItem.Items;
            }
            foreach (var map in all.Where(m => m.Folder == folder).OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                var item = new MenuItem { Header = Text(map.Name), ToggleType = MenuItemToggleType.CheckBox, StaysOpenOnClick = true, Tag = map };
                item.Click += (_, _) => { asd.SetMapVisible(map, !asd.IsMapVisible(map)); item.IsChecked = asd.IsMapVisible(map); };
                target.Add(item);
            }
        }
        void SyncMaps()
        {
            foreach (var item in All(maps)) if (item.Tag is DisplayMaps.Map map) item.IsChecked = asd.IsMapVisible(map);
        }
        maps.SubmenuOpened += (_, _) => SyncMaps();

        if (initial != null && initial.Type == type) Select(initial);
        else if (list.OrderBy(p => p.Name).FirstOrDefault() is { } first) Select(first);
        else asd.LoadPosition(initial);
    }

    private static IEnumerable<MenuItem> All(MenuItem root) =>
        root.Items.OfType<MenuItem>().SelectMany(i => All(i).Prepend(i));
}
