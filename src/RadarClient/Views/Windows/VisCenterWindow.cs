using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 手动可见中心，照 vatSys VisCenterWindow：最多 4 个中心，第 1 个是主中心。
/// 每行“设置 / 添加”后到雷达上点一下放置（右键或 Esc 取消，期间窗口隐藏，同 vatSys），“删除”去掉该中心（主中心不能删）。
/// 打开窗口即切到手动模式，并显示可见范围圈；“设置 → 可见中心 → 自动”恢复跟随显示中心。
/// </summary>
public sealed class VisCenterWindow : Window, IHostWindow
{
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly TextBlock _note = new() { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private MainWindow? _host;
    private bool _picking;

    public VisCenterWindow()
    {
        Classes.Add("vatsys");
        Title = "可见中心";
        Width = 330;
        SizeToContent = SizeToContent.Height;
        var bar = new TitleBar { Title = Title };
        DockPanel.SetDock(bar, Dock.Top);
        Content = new DockPanel { Children = { bar, new StackPanel { Margin = new Thickness(12, 10, 12, 12), Children = { _rows, _note } } } };
        VisibilityCenters.Changed += OnChanged;
        Closed += (_, _) =>
        {
            VisibilityCenters.Changed -= OnChanged;
            if (!_picking) MMI.VisCenters = false;
            MMI.RequestRedraw();
        };
    }

    public void Load(MainWindow owner)
    {
        _host = owner;
        if (VisibilityCenters.Current.Count == 0) VisibilityCenters.UpdateAuto(MMI.MainASDCentre);
        VisibilityCenters.SetAuto(false);
        MMI.VisCenters = true;
        MMI.RequestRedraw();
        Rebuild();
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Rebuild);

    private void Rebuild()
    {
        _rows.Children.Clear();
        var centers = VisibilityCenters.Current;
        for (int i = 0; i < VisibilityCenters.Max; i++)
        {
            bool exists = i < centers.Count;
            bool addable = i == centers.Count;
            var label = new TextBlock { Text = i == 0 ? "主中心" : $"中心 {i + 1}", Width = 52, VerticalAlignment = VerticalAlignment.Center };
            var coord = new TextBlock
            {
                Text = exists ? Conversions.ConvertToReadableLatLongDDDMMSS(centers[i]) : "—",
                FontFamily = CrcToolWindow.Mono, VerticalAlignment = VerticalAlignment.Center,
                Foreground = exists ? CrcToolWindow.Text : CrcToolWindow.Dim,
            };
            int index = i;
            var set = new Button { Content = exists ? "设置" : "添加", MinWidth = 52, IsEnabled = exists || addable };
            set.Click += (_, _) => Pick(index);
            var remove = new Button { Content = "删除", MinWidth = 52, IsEnabled = exists && centers.Count > 1, Margin = new Thickness(4, 0, 0, 0) };
            remove.Click += (_, _) => VisibilityCenters.Remove(index);
            var row = new DockPanel();
            DockPanel.SetDock(label, Dock.Left);
            DockPanel.SetDock(remove, Dock.Right);
            DockPanel.SetDock(set, Dock.Right);
            row.Children.Add(label);
            row.Children.Add(remove);
            row.Children.Add(set);
            row.Children.Add(coord);
            _rows.Children.Add(row);
        }
        _note.Text = (VisibilityCenters.Auto ? "自动模式：中心跟随显示中心。" : "手动模式。")
            + (CanFsd.State == CanFsdState.Connected && !CanFsd.SupportsSecondaryCenters && centers.Count > 1
                ? "服务器不支持次要可见中心，只发送主中心。" : "");
    }

    /// <summary>到雷达上放置第 index 个中心（vatSys AddCenter：窗口先隐藏，放好或取消后再打开）。</summary>
    private void Pick(int index)
    {
        if (_host is null) return;
        _picking = true;
        Hide();
        _host.Asd.BeginPickVisCenter(index, position =>
        {
            _picking = false;
            if (position != null) VisibilityCenters.Set(index, position);
            Show(_host);
            Rebuild();
        });
    }
}
