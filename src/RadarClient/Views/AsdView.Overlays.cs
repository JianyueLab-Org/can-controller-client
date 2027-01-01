using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using vatsys;

namespace RadarClient.Views;

/// <summary>
/// 航路显示与可见中心（vatSys ASDControlDX.PaintRoutes / PaintVisRange / GraphicallySetVisibilityCenter）。
/// 航路：Route 键（默认小键盘 -）切换鼠标下或选中航迹的航路，HideRoutes（Shift+小键盘 -）全部隐藏，呼号菜单里也有“显示航路”。
/// 从飞机当前位置连到还没飞过的航路点（含航路首尾的离场、进场程序，见 RouteParser），每个点画小方块并标名称和预计时间（按地速）；
/// 有落地跑道时末段画该跑道的 ILS 进近（ApproachPath）；地面显示不画（同 vatSys）。
/// 可见中心：MMI.VisCenters 打开时画每个中心的点和可见范围圈；设置中心时圈跟随鼠标，左键放下，右键 / 中键 / Esc 取消。
/// </summary>
public partial class AsdView
{
    private int _visPickIndex = -1;
    private Action<Coordinate?>? _visPickDone;

    /// <summary>正在雷达上选可见中心的位置。</summary>
    public bool PickingVisCenter => _visPickIndex >= 0;

    /// <summary>开始在雷达上选第 index 个可见中心；done 收到选中的坐标，取消时为 null（vatSys GraphicallySetVisibilityCenter）。</summary>
    public void BeginPickVisCenter(int index, Action<Coordinate?> done)
    {
        if (IsGround) { done(null); return; }
        if (PickingVisCenter) EndPickVisCenter(null);
        _visPickIndex = index;
        _visPickDone = done;
        BeginInteractiveFunction();
        Focus();
        InvalidateVisual();
    }

    private void EndPickVisCenter(Coordinate? result)
    {
        var done = _visPickDone;
        _visPickIndex = -1;
        _visPickDone = null;
        EndInteractiveFunction();
        InvalidateVisual();
        done?.Invoke(result);
    }

    /// <summary>选可见中心时接管鼠标：左键确定，其他键取消。返回 true 表示已处理。</summary>
    private bool HandleVisPickPress(PointerPressedEventArgs e, Point p)
    {
        if (!PickingVisCenter) return false;
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        EndPickVisCenter(kind == PointerUpdateKind.LeftButtonPressed ? ConvertScreenToLL(p) : null);
        e.Handled = true;
        return true;
    }

    private void PaintVisCenters(DrawingContext ctx)
    {
        if (IsGround || (!MMI.VisCenters && !PickingVisCenter) || _range <= 0) return;
        var centers = VisibilityCenters.Current;
        // 未连线时用连接窗口里保存的范围和席位类型，圈照样画出来
        var (loginRange, facility) = CanFsd.Current is { } login ? (login.Range, login.Facility) : OfflineVisRange.Value;
        int range = VisibilityCenters.RadioRange(loginRange, facility);
        double radius = Bounds.Width / _range * range;
        var light = new SolidColorBrush(C(Colours.Identities.StaticTools));
        var dynamic = new SolidColorBrush(C(Colours.Identities.DynamicTools));
        for (int i = 0; i < centers.Count; i++)
        {
            if (i == _visPickIndex) continue;
            PaintVisCenter(ctx, ConvertLLToScreen(centers[i]), radius, light, (i + 1).ToString(CultureInfo.InvariantCulture));
        }
        if (PickingVisCenter)
        {
            var cursor = _cursor - new Point(Bounds.Width / 2, Bounds.Height / 2);
            PaintVisCenter(ctx, cursor, radius, dynamic, (_visPickIndex + 1).ToString(CultureInfo.InvariantCulture));
        }
    }

    private static readonly Lazy<(int Range, int Facility)> OfflineVisRange = new(() =>
    {
        var prefs = Windows.ConnectPreferences.Load();
        return (prefs.Range > 0 ? prefs.Range : 200, prefs.Facility);
    });

    private void PaintVisCenter(DrawingContext ctx, Point at, double radius, IBrush brush, string number)
    {
        ctx.DrawEllipse(brush, null, at, 5, 5);
        if (radius > 1) ctx.DrawEllipse(null, new Pen(brush), at, radius, radius);
        DrawText(ctx, number, at + new Point(7, -_mapFontHeight), brush);
    }

    // ---------------------------------------------------------------- 机场天气

    /// <summary>显示范围内机场的风和修压（只有主窗口打开，见 <see cref="RangeWeather"/>），默认在左上角。</summary>
    public bool ShowWeather { get; set; }

    // 画出来的范围（点击判断用）；拖动时鼠标相对文字左上角的偏移
    private Rect _weatherRect;
    private Vector? _weatherGrab;
    // 右键单击拿起（同比例尺）：跟随鼠标，再按右键放下、中键取消；_weatherStart 是拿起前的位置
    private bool _weatherPicked;
    private Point _weatherStart;
    // 每个机场一行的范围、鼠标所在的行（行尾显示 ×）、列表下面的 +
    private readonly List<(string Icao, Rect Row, Rect Delete)> _weatherRows = new();
    private string? _weatherHover;
    private Rect _weatherAdd;

    private bool HitWeather(Point p) => ShowWeather && _weatherRect.Contains(p);

    private void BeginWeatherMove(Point down)
    {
        _weatherGrab = down - _weatherRect.Position;
        _weatherStart = new Point(ClientSettings.Current.WeatherX, ClientSettings.Current.WeatherY);
        BeginInteractiveFunction();
    }

    private void MoveWeather(Point at)
    {
        var s = ClientSettings.Current;
        at = FitInside(new Rect(at, _weatherRect.Size)).Position;
        (s.WeatherX, s.WeatherY) = (at.X, at.Y);
        InvalidateVisual();
    }

    private void EndWeatherMove()
    {
        _weatherGrab = null;
        _weatherPicked = false;
        EndInteractiveFunction();
        ClientSettings.Current.Save();
        InvalidateVisual();
    }

    /// <summary>取天气并重画，主窗口每秒调用；增删机场后也调用。</summary>
    public void UpdateWeather()
    {
        var s = ClientSettings.Current;
        if (RangeWeather.Tick(ShowWeather, DateTime.UtcNow, s.WeatherAdded, s.WeatherHidden)) InvalidateVisual();
    }

    /// <summary>天气上的点击：放下 / 取消移动，左键点 × 删除该机场、点 + 添加机场。</summary>
    private bool HandleWeatherPress(PointerPressedEventArgs e, Point p)
    {
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (_weatherPicked)
        {
            if (kind == PointerUpdateKind.MiddleButtonPressed)
                (ClientSettings.Current.WeatherX, ClientSettings.Current.WeatherY) = (_weatherStart.X, _weatherStart.Y);
            if (kind is PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.RightButtonPressed) EndWeatherMove();
            return e.Handled = true;
        }
        if (kind != PointerUpdateKind.LeftButtonPressed || !HitWeather(p)) return false;
        if (_weatherAdd.Contains(p))
        {
            OpenWeatherInput(e);
            return e.Handled = true;
        }
        if (_weatherRows.FirstOrDefault(r => r.Delete.Contains(p)).Icao is not { } icao) return false;
        var s = ClientSettings.Current;
        s.WeatherAdded.Remove(icao);
        if (!s.WeatherHidden.Contains(icao)) s.WeatherHidden.Add(icao);
        s.Save();
        UpdateWeather();
        return e.Handled = true;
    }

    /// <summary>+：输入 ICAO 后回车添加，Esc 或点别处取消。删掉过的机场也这样加回来。</summary>
    private void OpenWeatherInput(PointerPressedEventArgs e)
    {
        var box = new TextBox { Width = 90, MaxLength = 4, PlaceholderText = "ICAO" };
        var flyout = new Flyout { Content = box };
        flyout.Opened += (_, _) => box.Focus();
        box.KeyDown += (_, k) =>
        {
            if (k.Key == Key.Escape) { flyout.Hide(); k.Handled = true; return; }
            if (k.Key != Key.Enter) return;
            k.Handled = true;
            var icao = (box.Text ?? "").Trim().ToUpperInvariant();
            if (icao.Length != 4 || !icao.All(char.IsAsciiLetterOrDigit)) { box.SelectAll(); return; }
            var s = ClientSettings.Current;
            s.WeatherHidden.Remove(icao);
            if (!s.WeatherAdded.Contains(icao)) s.WeatherAdded.Add(icao);
            s.Save();
            RangeWeather.Want(icao);
            UpdateWeather();
            flyout.Hide();
        };
        flyout.ShowAt(this, showAtPointer: true);
    }

    private void HoverWeather(Point p)
    {
        var hover = ShowWeather ? _weatherRows.FirstOrDefault(r => r.Row.Contains(p)).Icao : null;
        if (hover == _weatherHover) return;
        _weatherHover = hover;
        InvalidateVisual();
    }

    /// <summary>移到画面以内；比画面大时靠左上。</summary>
    private Rect FitInside(Rect r) => new(
        Math.Max(0, Math.Min(r.X, Bounds.Width - r.Width)), Math.Max(0, Math.Min(r.Y, Bounds.Height - r.Height)), r.Width, r.Height);

    private void PaintWeather(DrawingContext ctx)
    {
        _weatherRect = _weatherAdd = default;
        _weatherRows.Clear();
        var lines = RangeWeather.Lines;
        if (!ShowWeather || !Network.IsConnected) return;
        var s = ClientSettings.Current;
        double scale = s.EffectiveWeatherFontSize / MapFontSize;
        var brush = new SolidColorBrush(C(_weatherGrab != null ? Colours.Identities.DynamicTools : Colours.Identities.StaticTools));
        double height = _mapFontHeight + 4;
        // 一列放不下就换列；风的长度不一，列宽按最长的一行
        int rows = Math.Max(5, (int)(Bounds.Height * 0.6 / (height * scale)));
        // 每行末尾留两格给 ×，最下面一行是 +
        int longest = lines.Select(l => l.Length).DefaultIfEmpty(0).Max(), columns = (lines.Count + rows - 1) / rows;
        double width = (longest + 3) * _mapFontWidth;
        var size = new Size(Math.Max(columns * width, 2 * _mapFontWidth) * scale, (Math.Min(rows, lines.Count) + 1) * height * scale);
        // 窗口变小时只在显示上收进画面，保存的位置不变
        _weatherRect = FitInside(new Rect(new Point(s.WeatherX, s.WeatherY), size));
        using (ctx.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(_weatherRect.X, _weatherRect.Y)))
        {
            Rect OnScreen(double x, double y, double w) => new(_weatherRect.X + x * scale, _weatherRect.Y + y * scale, w * scale, height * scale);
            for (int i = 0; i < lines.Count; i++)
            {
                double x = i / rows * width, y = i % rows * height, delete = x + (longest + 0.5) * _mapFontWidth;
                var icao = lines[i].Split(' ')[0];
                _weatherRows.Add((icao, OnScreen(x, y, width), OnScreen(delete, y, 2 * _mapFontWidth)));
                DrawText(ctx, lines[i], new Point(x, y), brush);
                if (icao == _weatherHover && _weatherGrab == null) DrawText(ctx, "×", new Point(delete + _mapFontWidth / 2, y), brush);
            }
            double bottom = Math.Min(rows, lines.Count) * height;
            _weatherAdd = OnScreen(0, bottom, 2 * _mapFontWidth);
            DrawText(ctx, "+", new Point(0, bottom), brush);
        }
        if (_weatherGrab != null) ctx.DrawRectangle(new Pen(brush), _weatherRect.Inflate(3));
    }

    // ---------------------------------------------------------------- 航路

    /// <summary>切换航迹的航路显示（Route 键 / 呼号菜单）。</summary>
    public void ToggleRoute(Track track)
    {
        track.GraphicRTE = !track.GraphicRTE;
        track.GraphicRTELabelsVisible = track.GraphicRTE;
        InvalidateVisual();
    }

    /// <summary>HideRoutes 键：隐藏全部航路。</summary>
    public void HideAllRoutes()
    {
        foreach (var t in Traffic.Tracks) t.GraphicRTE = false;
        InvalidateVisual();
    }

    /// <summary>Route 键作用的航迹：鼠标下的航迹优先，否则是选中的航迹。</summary>
    private Track? RouteKeyTarget()
    {
        var cursor = _cursor - new Point(Bounds.Width / 2, Bounds.Height / 2);
        foreach (var hit in _hits.AsEnumerable().Reverse())
            if (hit.Bounds.Contains(cursor)) return hit.Track;
        return IsGround ? MMI.SelectedGroundTrack : MMI.SelectedTrack;
    }

    private void PaintRoutes(DrawingContext ctx)
    {
        if (IsGround) return;
        var brush = new SolidColorBrush(C(Colours.Identities.Route));
        var pen = new Pen(brush);
        foreach (var track in Traffic.Tracks)
        {
            if (!track.GraphicRTE || track.GetFDR() is not { } fdr || track.GetRadarTrack() is not { LatLong: { } here } radar) continue;
            var points = RouteParser.Points(fdr, procedures: true);
            if (points.Count == 0) continue;
            int start = RouteParser.NextOnRoute(points, here, radar.Heading, radar.OnGround);
            var prev = ConvertLLToScreen(here);
            double distance = 0;
            var last = here;
            var path = new List<Coordinate> { here };
            string PassingTime(double nm) => radar.GroundSpeed > 30
                ? DateTime.UtcNow.AddHours(nm / radar.GroundSpeed).ToString("HH:mm", CultureInfo.InvariantCulture)
                : "--:--";
            foreach (var (name, location) in ApproachPath.Extend(fdr, radar, points, start))
            {
                var at = ConvertLLToScreen(location);
                ctx.DrawLine(pen, prev, at);
                ctx.FillRectangle(brush, new Rect(at.X - 3, at.Y - 3, 6, 6));
                distance += Conversions.CalculateDistance(last, location);
                last = location;
                path.Add(location);
                if (track.GraphicRTELabelsVisible) DrawText(ctx, $"{name} {PassingTime(distance)}", at + new Point(6, -_mapFontHeight / 2), brush);
                prev = at;
            }
            // 爬升顶点 TC、下降到位 BOD、下降顶点 TD，带预计过点时间
            foreach (var marker in RouteProfile.Markers(fdr, radar, path))
            {
                var at = ConvertLLToScreen(marker.Position);
                ctx.DrawEllipse(null, new Pen(brush, 1.5), at, 5, 5);
                if (track.GraphicRTELabelsVisible) DrawText(ctx, $"{RouteProfile.Text(marker)} {PassingTime(marker.DistanceNm)}", at + new Point(8, -_mapFontHeight - 2), brush);
            }
        }
    }

    private void DrawText(DrawingContext ctx, string text, Point at, IBrush brush)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mapTypeface, MapFontSize, brush);
        ctx.DrawText(ft, at);
    }
}
