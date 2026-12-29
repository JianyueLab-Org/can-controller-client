using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using vatsys;

namespace RadarClient.Views;

/// <summary>
/// 航路显示与可见中心（vatSys ASDControlDX.PaintRoutes / PaintVisRange / GraphicallySetVisibilityCenter）。
/// 航路：Route 键（默认小键盘 -）切换鼠标下或选中航迹的航路，HideRoutes（Shift+小键盘 -）全部隐藏，呼号菜单里也有“显示航路”。
/// 从飞机当前位置连到还没飞过的航路点，每个点画小方块并标名称和预计时间（按地速）；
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
            var points = RouteParser.Points(fdr);
            if (points.Count == 0) continue;
            int start = RouteParser.NextPoint(points, here);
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

/// <summary>
/// 把飞行计划航路字符串解析成航路点坐标（vatSys FDR.ParsedRoute 的简化版，FDP2 未移植）：
/// 起飞机场 → 航路点 / 航路（按前后点截取航路上的点）→ 目的机场。DCT、速度高度组、无法识别的程序名跳过；
/// “点/速度高度”取斜线前的点；同名点取离上一个点最近的。结果按计划缓存，航路字符串变化时重算。
/// </summary>
internal static class RouteParser
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FDP2.FDR, Cache> Caches = new();

    private sealed class Cache
    {
        public string Key = "";
        public List<(string Name, Coordinate Location)> Points = new();
    }

    public static List<(string Name, Coordinate Location)> Points(FDP2.FDR fdr)
    {
        var key = $"{fdr.DepAirport}|{fdr.Route}|{fdr.DesAirport}";
        var cache = Caches.GetValue(fdr, _ => new Cache());
        if (cache.Key != key)
        {
            cache.Points = Parse(fdr);
            cache.Key = key;
        }
        return cache.Points;
    }

    private static List<(string, Coordinate)> Parse(FDP2.FDR fdr)
    {
        var result = new List<(string Name, Coordinate Location)>();
        void Add(string name, Coordinate c)
        {
            if (result.Count > 0 && result[^1].Name == name) return;
            result.Add((name, c));
        }
        if (Airspace2.GetAirport(fdr.DepAirport) is { } dep) Add(dep.ICAOName, dep.LatLong);

        var tokens = (fdr.Route ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Split('/')[0].ToUpperInvariant()).Where(t => t.Length > 0).ToList();
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token == "DCT" || IsSpeedLevel(token)) continue;
            var near = result.Count > 0 ? result[^1].Location : null;
            if (result.Count > 0 && Airspace2.GetAirway(token) is { } airway && i + 1 < tokens.Count)
            {
                var from = airway.Intersections.FindIndex(p => p.Name == result[^1].Name);
                var exit = tokens[i + 1].Split('/')[0];
                var to = airway.Intersections.FindIndex(p => p.Name == exit);
                if (from >= 0 && to >= 0)
                {
                    int step = to > from ? 1 : -1;
                    for (int k = from + step; k != to; k += step)
                        Add(airway.Intersections[k].Name, airway.Intersections[k].LatLong);
                    continue;
                }
            }
            if (Airspace2.GetIntersection(token, near) is { } fix) Add(fix.Name, fix.LatLong);
            else if (TryCoordinate(token, out var c)) Add(token, c);
        }

        if (Airspace2.GetAirport(fdr.DesAirport) is { } des) Add(des.ICAOName, des.LatLong);
        return result;
    }

    /// <summary>速度高度组，如 N0450F330、K0830S1010、M082F350。</summary>
    private static bool IsSpeedLevel(string t) =>
        t.Length >= 6 && t[0] is 'N' or 'K' or 'M' && char.IsAsciiDigit(t[1]) && t.Skip(1).Any(c => c is 'F' or 'S' or 'A' or 'M');

    /// <summary>ICAO 经纬度点：4530N12000E 或 45N120E。</summary>
    private static bool TryCoordinate(string t, out Coordinate c)
    {
        c = null!;
        var m = System.Text.RegularExpressions.Regex.Match(t, @"^(\d{2})(\d{2})?([NS])(\d{3})(\d{2})?([EW])$");
        if (!m.Success) return false;
        double lat = int.Parse(m.Groups[1].Value) + (m.Groups[2].Success ? int.Parse(m.Groups[2].Value) / 60.0 : 0);
        double lon = int.Parse(m.Groups[4].Value) + (m.Groups[5].Success ? int.Parse(m.Groups[5].Value) / 60.0 : 0);
        c = new Coordinate(m.Groups[3].Value == "S" ? -lat : lat, m.Groups[6].Value == "W" ? -lon : lon);
        return true;
    }

    /// <summary>下一个还没飞过的点：取最近的点，若飞机已在它和下一点之间（离下一点比它更近），从下一点开始。</summary>
    public static int NextPoint(List<(string Name, Coordinate Location)> points, Coordinate here)
    {
        int nearest = 0;
        double best = double.MaxValue;
        for (int i = 0; i < points.Count; i++)
        {
            double d = Conversions.CalculateDistance(here, points[i].Location);
            if (d < best) { best = d; nearest = i; }
        }
        if (nearest + 1 < points.Count &&
            Conversions.CalculateDistance(here, points[nearest + 1].Location) < Conversions.CalculateDistance(points[nearest].Location, points[nearest + 1].Location))
            return nearest + 1;
        return nearest;
    }
}
