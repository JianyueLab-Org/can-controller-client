using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace RadarClient.Views.Windows;

public partial class StripSetupWindow : Window
{
    private readonly List<(ComboBox Kind, TextBox Name)> _points = [];
    public StripSetupWindow()
    {
        InitializeComponent();
        SortBox.ItemsSource = new[] { "呼号", "时间", "许可高度" };
        ModeBox.ItemsSource = new[] { "状态", "信标 / 机场" };
        foreach (var group in StripBoard.Groups)
            States.Children.Add(new CheckBox { Content = group.Title, Margin = new Avalonia.Thickness(4), Tag = group.State });
        for (int i = 0; i < StripBoard.Filters.Length; i++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock { Text = $"分区 {i + 1}", VerticalAlignment = VerticalAlignment.Center });
            var kind = new ComboBox { Width = 108, ItemsSource = new[] { "航路点", "起飞机场", "目的机场" } };
            var name = new TextBox { Width = 120, MaxLength = 12, PlaceholderText = "识别码" };
            row.Children.Add(kind);
            row.Children.Add(name);
            Points.Children.Add(row);
            _points.Add((kind, name));
        }
        ModeBox.SelectionChanged += (_, _) => { Points.IsVisible = ModeBox.SelectedIndex == 1; States.IsVisible = !Points.IsVisible; };
        ReadSettings();
        // 大小和间距拖动时立即生效，关窗时保存
        ScaleSlider.ValueChanged += (_, _) => ApplySize();
        SpacingSlider.ValueChanged += (_, _) => ApplySize();
        FitBox.IsCheckedChanged += (_, _) => ApplySize();
        StripBoard.SizeChanged += ReadSize;
        StripBoard.SettingsChanged += ReadCallsigns; // 呼号表重读后也会触发
        Telephony.Refresh();
        ReadCallsigns();
        Closed += (_, _) => { StripBoard.SizeChanged -= ReadSize; StripBoard.SettingsChanged -= ReadCallsigns; ClientSettings.Current.Save(); };
    }

    private bool _reading;
    private void ApplySize()
    {
        if (!_reading) StripBoard.SetSize(ScaleSlider.Value / 100, SpacingSlider.Value, FitBox.IsChecked == true);
    }
    private void ReadSize()
    {
        _reading = true;
        ScaleSlider.Value = StripBoard.Scale * 100;
        SpacingSlider.Value = StripBoard.Spacing;
        FitBox.IsChecked = StripBoard.FitWidth;
        ScaleSlider.IsEnabled = !StripBoard.FitWidth;
        ScaleText.Text = StripBoard.FitWidth ? "自动" : $"{StripBoard.Scale * 100:0}%";
        SpacingText.Text = $"{StripBoard.Spacing:0}";
        _reading = false;
    }
    private void ReadSettings()
    {
        ReadSize();
        SortBox.SelectedIndex = (int)StripBoard.Sort;
        ModeBox.SelectedIndex = StripBoard.BeaconMode ? 1 : 0;
        foreach (var box in States.Children.OfType<CheckBox>())
            box.IsChecked = box.Tag is vatsys.MMI.HMIStates state && StripBoard.Visible.Contains(state);
        for (int i = 0; i < _points.Count; i++)
        {
            var filter = StripBoard.Filters[i];
            _points[i].Kind.SelectedIndex = (int)(filter?.Kind ?? StripBoard.PointKind.Beacon);
            _points[i].Name.Text = filter?.Name ?? "";
        }
    }
    private void ReadCallsigns() => CallsignText.Text = $"无线电呼号：{Telephony.Count} 家";
    private void OnEditCallsigns(object? sender, RoutedEventArgs e) => Shell(Telephony.EnsureCustomFile);
    private void OnOpenCallsignFolder(object? sender, RoutedEventArgs e) => Shell(() => Directory.CreateDirectory(Telephony.Folder).FullName);
    /// <summary>用系统默认程序打开文件或文件夹。</summary>
    private static void Shell(Func<string> path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path()) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { vatsys.Errors.Add(ex, "无线电呼号"); }
    }
    private void OnReset(object? sender, RoutedEventArgs e) { StripBoard.Reset(); ReadSettings(); }
    private void OnApply(object? sender, RoutedEventArgs e)
    {
        StripBoard.Sort = (StripBoard.SortOrder)SortBox.SelectedIndex;
        StripBoard.BeaconMode = ModeBox.SelectedIndex == 1;
        StripBoard.Visible.Clear();
        foreach (var box in States.Children.OfType<CheckBox>())
            if (box.IsChecked == true && box.Tag is vatsys.MMI.HMIStates state) StripBoard.Visible.Add(state);
        for (int i = 0; i < _points.Count; i++)
        {
            string name = _points[i].Name.Text?.Trim().ToUpperInvariant() ?? "";
            StripBoard.Filters[i] = name == "" ? null : new((StripBoard.PointKind)_points[i].Kind.SelectedIndex, name);
        }
        StripBoard.Notify();
        Close();
    }
}
