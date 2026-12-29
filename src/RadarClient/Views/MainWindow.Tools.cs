using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RadarClient.Views.Windows;
using vatsys;

namespace RadarClient.Views;

/// <summary>工具菜单里雷达显示工具的各项（绘制和操作在 AsdView.Tools.cs），以及查找、配置包网页、请求休息。</summary>
public partial class MainWindow
{
    internal static readonly int[] ProbeMinutes = [5, 10, 15, 20, 25, 30], ProbeMiles = [10, 20, 30, 50, 100];

    /// <summary>构造时调用：套用保存的显示设置，建工具子菜单。</summary>
    private void InitializeTools()
    {
        ClientSettings.Current.Display.Apply();
        AsdView.FindRequested = OpenFind;
        ProbeMenu.SubmenuOpened += (_, _) => FillProbeMenu();
        ConflictMenu.SubmenuOpened += (_, _) => FillConflictMenu();
        // 子菜单要先有一项才能展开
        FillProbeMenu();
        FillConflictMenu();
    }

    private void OnToolsProfileLoaded()
    {
        FillConflictMenu();
        FillWebMenu();
        if (MMI.TerrainHeights) _ = Terrain.LoadAsync();
    }

    /// <summary>工具菜单打开时同步勾选和按键。</summary>
    private void SyncToolChecks()
    {
        FindMenu.InputGesture = Gesture("Find");
        ClosestMenu.InputGesture = Gesture("TOP");
        TextAreaMenu.InputGesture = Gesture("TextArea");
        LatLongMenu.InputGesture = Gesture("AddLatLong");
        ClearLatLongMenu.InputGesture = Gesture("DeleteAllLatLong");
        TerrainMenu.IsChecked = MMI.TerrainHeights;
        CompassMenu.IsChecked = MMI.CompassRose;
        AtcListMenu.IsChecked = MMI.ATCList;
        FilterMenu.IsChecked = MMI.FiltersActive;
        RestrictedMenu.IsEnabled = RestrictedAreas.Instance.Areas.Count > 0;
    }

    private void FillProbeMenu()
    {
        ProbeMenu.Items.Clear();
        void Add(string title, bool on, Action action, MenuItemToggleType type)
        {
            var item = new MenuItem { Header = title, ToggleType = type, GroupName = type == MenuItemToggleType.Radio ? "probe" : null, IsChecked = on };
            item.Click += (_, _) => { action(); DisplayState.Remember(); RedrawAsd(); };
            ProbeMenu.Items.Add(item);
        }
        Add("默认显示", MMI.SRPDefaultOn, () => MMI.SRPDefaultOn = !MMI.SRPDefaultOn, MenuItemToggleType.CheckBox);
        ProbeMenu.Items.Add(new Separator());
        foreach (int minutes in ProbeMinutes)
            Add($"{minutes} 分钟", MMI.SRPType == MMI.SRPTypes.Time && MMI.SRPValue == minutes, () => MMI.SetGlobalShortRouteProbe(MMI.SRPTypes.Time, minutes, MMI.SRPDefaultOn), MenuItemToggleType.Radio);
        ProbeMenu.Items.Add(new Separator());
        foreach (int nm in ProbeMiles)
            Add($"{nm} 海里", MMI.SRPType == MMI.SRPTypes.Distance && MMI.SRPValue == nm, () => MMI.SetGlobalShortRouteProbe(MMI.SRPTypes.Distance, nm, MMI.SRPDefaultOn), MenuItemToggleType.Radio);
        ProbeMenu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "全部航迹恢复默认" };
        reset.Click += (_, _) =>
        {
            foreach (var t in Traffic.Tracks) (t.SRPType, t.SRPValue, t.SRPVisible) = (MMI.SRPTypes.Global, 0, MMI.SRPVisibilities.Global);
            RedrawAsd();
        };
        ProbeMenu.Items.Add(reset);
    }

    private void FillConflictMenu()
    {
        ConflictMenu.Items.Clear();
        foreach (int nm in vatsys.Profile.Loaded ? ConflictArea.LoadValues() : ConflictArea.DefaultValues)
        {
            var item = new MenuItem { Header = $"{nm} 海里" };
            item.Click += (_, _) => Asd.BeginPair(AsdView.PairTools.ConflictArea, nm);
            ConflictMenu.Items.Add(item);
        }
    }

    private void OnClosest(object? sender, RoutedEventArgs e) => Asd.BeginPair(AsdView.PairTools.ClosestApproach);
    private void OnClearPairs(object? sender, RoutedEventArgs e) => Asd.ClearPairs();
    private void OnAddTextArea(object? sender, RoutedEventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Asd.AddTextArea(atCentre: true));
    private void OnAddLatLong(object? sender, RoutedEventArgs e) => Asd.AddLatLongPoint(atCentre: true);
    private void OnClearLatLong(object? sender, RoutedEventArgs e) => Asd.ClearLatLongPoints();

    private void OnToolToggle(object? sender, RoutedEventArgs e)
    {
        if (sender == CompassMenu) MMI.CompassRose = !MMI.CompassRose;
        if (sender == AtcListMenu) MMI.ATCList = !MMI.ATCList;
        if (sender == TerrainMenu)
        {
            MMI.TerrainHeights = !MMI.TerrainHeights;
            if (MMI.TerrainHeights) _ = Terrain.LoadAsync();
        }
        SyncToolChecks();
        DisplayState.Remember();
        RedrawAsd();
    }

    // ---------- 查找 ----------

    private void OnFind(object? sender, RoutedEventArgs e) => OpenFind(Asd);

    private void OpenFind(AsdView asd)
    {
        if (TopLevel.GetTopLevel(asd) is not Window owner) return;
        var box = new TextBox { Width = 160, MaxLength = 12, PlaceholderText = "呼号或航路点" };
        var dialog = new Window
        {
            Title = "查找", Classes = { "vatsys" }, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel
            {
                Children = { new TitleBar { Title = "查找", [DockPanel.DockProperty] = Dock.Top }, new Border { Padding = new Thickness(6), Child = box } }
            }
        };
        box.KeyDown += (_, k) =>
        {
            if (k.Key == Key.Escape) { k.Handled = true; dialog.Close(); }
            if (k.Key != Key.Enter) return;
            k.Handled = true;
            var name = (box.Text ?? "").Trim().ToUpperInvariant();
            dialog.Close();
            if (name.Length > 0 && !asd.Find(name)) Errors.Add(new Exception($"找不到 {name}。"), "查找");
            asd.Focus();
        };
        dialog.Opened += (_, _) => box.Focus();
        dialog.Show(owner);
    }

    // ---------- 配置包网页（MET.xml 的 Browsers） ----------

    private void FillWebMenu()
    {
        WebMenu.Items.Clear();
        foreach (var (name, uri) in WebPages())
        {
            var item = new MenuItem { Header = MenuText(name) };
            ToolTip.SetTip(item, uri.ToString());
            item.Click += async (_, _) =>
            {
                try { if (await Launcher.LaunchUriAsync(uri)) return; }
                catch (Exception) { }
                Errors.Add(new Exception("未能打开浏览器：" + uri), "网页");
            };
            WebMenu.Items.Add(item);
        }
        WebMenu.IsEnabled = WebMenu.Items.Count > 0;
    }

    /// <summary>只收 http / https 网址，用系统浏览器打开。</summary>
    internal static List<(string Name, Uri Uri)> WebPages()
    {
        var pages = new List<(string, Uri)>();
        var file = Path.Combine(vatsys.Profile.DatasetPath, "MET.xml");
        if (!File.Exists(file)) return pages;
        try
        {
            var doc = new XmlDocument();
            doc.Load(file);
            foreach (var e in doc.DocumentElement?["Browsers"]?.ChildNodes.OfType<XmlElement>() ?? [])
                if (Uri.TryCreate(e.GetAttribute("url"), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") pages.Add((e.Name, uri));
        }
        catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException) { Errors.Add(new Exception(ex.Message), "MET.xml"); }
        return pages;
    }

    // ---------- 请求休息 ----------

    private void OnMessagesOpened(object? sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, MessagesMenu)) return;
        BreakMenu.IsEnabled = Network.ValidATC && !Network.IsObserver;
        BreakMenu.IsChecked = Network.RequestingBreak;
    }

    private async void OnBreak(object? sender, RoutedEventArgs e)
    {
        try { await Network.SetBreakRequestAsync(!Network.RequestingBreak); }
        catch (Exception ex) { Errors.Add(new Exception("请求休息没有发出：" + ex.Message), "FSD"); }
    }
}
