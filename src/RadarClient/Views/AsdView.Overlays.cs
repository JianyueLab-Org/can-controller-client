using System.Globalization;
using Avalonia;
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

    private bool HitWeather(Point p) => ShowWeather && _weatherRect.Contains(p);

    private void BeginWeatherMove(Point down)
    {
        _weatherGrab = down - _weatherRect.Position;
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
        EndInteractiveFunction();
        ClientSettings.Current.Save();
        InvalidateVisual();
    }

    /// <summary>移到画面以内；比画面大时靠左上。</summary>
    private Rect FitInside(Rect r) => new(
        Math.Max(0, Math.Min(r.X, Bounds.Width - r.Width)), Math.Max(0, Math.Min(r.Y, Bounds.Height - r.Height)), r.Width, r.Height);

    private void PaintWeather(DrawingContext ctx)
    {
        _weatherRect = default;
        var lines = RangeWeather.Lines;
        if (!ShowWeather || lines.Count == 0) return;
        var s = ClientSettings.Current;
        double scale = s.EffectiveWeatherFontSize / MapFontSize;
        var brush = new SolidColorBrush(C(_weatherGrab != null ? Colours.Identities.DynamicTools : Colours.Identities.StaticTools));
        double height = _mapFontHeight + 4;
        // 一列放不下就换列；风的长度不一，列宽按最长的一行
        int rows = Math.Max(5, (int)(Bounds.Height * 0.6 / (height * scale)));
        int longest = lines.Max(l => l.Length), columns = (lines.Count + rows - 1) / rows;
        double width = (longest + 2) * _mapFontWidth;
        var size = new Size((columns * width - 2 * _mapFontWidth) * scale, Math.Min(rows, lines.Count) * height * scale);
        // 窗口变小时只在显示上收进画面，保存的位置不变
        _weatherRect = FitInside(new Rect(new Point(s.WeatherX, s.WeatherY), size));
        using (ctx.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(_weatherRect.X, _weatherRect.Y)))
            for (int i = 0; i < lines.Count; i++)
                DrawText(ctx, lines[i], new Point(i / rows * width, i % rows * height), brush);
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
