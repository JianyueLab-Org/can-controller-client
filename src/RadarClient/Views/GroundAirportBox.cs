using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views;

/// <summary>
/// 地面窗口菜单栏左端的机场输入框和 ▼ 最近机场（用户要求，做法同用户自己的 vatSys 插件 better-ground-window）：
/// 输入四字码回车跳到该机场的地面席位，Esc 清空并回到画面；成功跳转的机场记入历史（最新在前，最多 15 个，
/// 存 client-settings.json）。代码不对或配置包没有该机场的地面席位时变红并提示。
/// </summary>
public sealed class GroundAirportBox : StackPanel
{
    private const int MaxHistory = 15;

    private readonly TextBox _box = new() { Classes = { "range" }, MaxLength = 4, PlaceholderText = "ICAO", Margin = new Thickness(6, 0, 0, 0) };
    private readonly Button _history = new() { Content = "▾", Classes = { "ghost" }, MinWidth = 0, Width = 20, Height = 20, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(2, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _message = new();
    private readonly Popup _popup;
    private readonly DispatcherTimer _errorTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private IReadOnlyList<LogicalPositions.Position> _positions = [];
    private Action<LogicalPositions.Position> _select = _ => { };
    private Action _focusRadar = () => { };
    private string _current = "";

    public GroundAirportBox()
    {
        Orientation = Orientation.Horizontal;
        ToolTip.SetTip(_box, "输入机场四字码，回车跳到该机场的地面席位");
        ToolTip.SetTip(_history, "最近的机场");
        InputMethod.SetIsInputMethodEnabled(_box, false);
        var frame = new Border { Child = _message, Padding = new Thickness(8, 4), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3) };
        frame[!Border.BackgroundProperty] = this.GetResourceObservable("Brush.Bg.Panel").ToBinding();
        frame[!Border.BorderBrushProperty] = this.GetResourceObservable("Brush.Danger").ToBinding();
        _popup = new Popup { PlacementTarget = _box, Placement = PlacementMode.BottomEdgeAlignedLeft, VerticalOffset = 4, Child = frame };
        Children.AddRange([_box, _history, _popup]);

        _box.TextChanged += (_, _) =>
        {
            var clean = Clean(_box.Text);
            if (clean != _box.Text) { _box.Text = clean; _box.CaretIndex = clean.Length; }
            if (_popup.IsOpen) ClearError();
        };
        _box.GotFocus += (_, _) => Dispatcher.UIThread.Post(_box.SelectAll);
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Open(_box.Text); }
            else if (e.Key == Key.Escape) { e.Handled = true; _box.Text = ""; ClearError(); _focusRadar(); }
        };
        _history.Click += (_, _) => HistoryMenu().ShowAt(_history);
        _errorTimer.Tick += (_, _) => ClearError();
        DetachedFromVisualTree += (_, _) => ClearError();
    }

    /// <param name="select">选席位（与席位菜单同一个动作，标题、地图勾选一起更新）。</param>
    internal void Attach(IReadOnlyList<LogicalPositions.Position> positions, Action<LogicalPositions.Position> select, Action focusRadar) =>
        (_positions, _select, _focusRadar) = (positions, select, focusRadar);

    /// <summary>当前席位变了（输入框、席位菜单或插件）：显示它的机场。</summary>
    internal void ShowPosition(LogicalPositions.Position position)
    {
        _current = position.ASMGCSAirport?.ICAOName ?? (position.Name.Length >= 4 ? position.Name[..4] : "");
        _box.Text = _current;
    }

    internal static string Clean(string? text) =>
        new((text ?? "").ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).Take(4).ToArray());

    /// <summary>机场的地面席位；有多个时先取与四字码同名的，再取以它开头的，最后按名称。</summary>
    internal static LogicalPositions.Position? Find(IEnumerable<LogicalPositions.Position> positions, string icao) => positions
        .Where(p => string.Equals(p.ASMGCSAirport?.ICAOName ?? p.Name, icao, StringComparison.OrdinalIgnoreCase))
        .OrderBy(p => string.Equals(p.Name, icao, StringComparison.OrdinalIgnoreCase) ? 0 : p.Name.StartsWith(icao, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
        .ThenBy(p => p.Name, StringComparer.Ordinal).FirstOrDefault();

    private void Open(string? text)
    {
        var icao = Clean(text);
        if (icao.Length != 4) { ShowError("请输入机场四字码"); return; }
        if (Find(_positions, icao) is not { } position) { ShowError($"当前配置包没有 {icao} 的地面席位"); return; }
        ClearError();
        _select(position);
        var history = ClientSettings.Current.GroundAirports;
        history.Remove(icao);
        history.Insert(0, icao);
        if (history.Count > MaxHistory) history.RemoveRange(MaxHistory, history.Count - MaxHistory);
        ClientSettings.Current.Save();
        _focusRadar();
    }

    /// <summary>每次打开时重建，几个地面显示共用同一份历史。其他配置包的机场留着但不能点。</summary>
    internal MenuFlyout HistoryMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var history = ClientSettings.Current.GroundAirports;
        foreach (var icao in history)
        {
            var item = new MenuItem { Header = icao, ToggleType = MenuItemToggleType.Radio, IsChecked = icao == _current, IsEnabled = Find(_positions, icao) != null };
            item.Click += (_, _) => Open(icao);
            menu.Items.Add(item);
        }
        if (history.Count == 0) { menu.Items.Add(new MenuItem { Header = "没有最近的机场", IsEnabled = false }); return menu; }
        var clear = new MenuItem { Header = "清除历史" };
        clear.Click += (_, _) => { ClientSettings.Current.GroundAirports.Clear(); ClientSettings.Current.Save(); };
        menu.Items.Add(new Separator());
        menu.Items.Add(clear);
        return menu;
    }

    private void ShowError(string message)
    {
        _message.Text = message;
        _box[!TemplatedControl.BorderBrushProperty] = this.GetResourceObservable("Brush.Danger").ToBinding();
        _popup.IsOpen = true;
        _box.Focus();
        _box.SelectAll();
        _errorTimer.Stop();
        _errorTimer.Start();
    }

    private void ClearError()
    {
        _errorTimer.Stop();
        _popup.IsOpen = false;
        _box.ClearValue(TemplatedControl.BorderBrushProperty);
    }
}
