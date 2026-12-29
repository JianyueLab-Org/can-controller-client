using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views;

/// <summary>
/// 雷达显示工具（vatSys ASDControlDX 的 PaintSRP / PaintLATCs / PaintTOPs / PaintTextAreas / PaintLatLonPoints /
/// PaintCompassRose / PaintATCList / PaintTerrainHeights / ShowFoundItem / StartGraphicReroute）。地面显示只有文本区和经纬度点。
/// - 短期航路探测：沿计划航路画出前方若干分钟或海里，每 5 分钟（或 20 海里）一个标记；
/// - 冲突区域 / 最接近点：对选中的航迹按键或用菜单，再点另一架；中键点文字删除，每 5 秒重算；
/// - 文本区：左键改、右键拿起再按一下放下、中键删；经纬度点：右键复制、中键删；都固定在经纬度上；
/// - 管制员列表：左键私聊，右键或中键拿起移动（同比例尺）；
/// - 改航：先点起点（飞机或前方航路点），再依次点要经过的点，点到后面的航路点时接回并同步 FSD；右键、中键或 Esc 取消。
/// </summary>
public partial class AsdView
{
    /// <summary>画在主窗口里（第二雷达、地面窗口为 false）。</summary>
    private bool IsMain => TopLevel.GetTopLevel(this) is MainWindow;

    /// <summary>可点的叠加层文字，坐标原点在控件左上角。每次绘制重建。</summary>
    private readonly List<(Rect Box, Action? Left, Action? Middle, Action? Right)> _spots = [];

    private void AddSpot(Rect local, Action? left = null, Action? middle = null, Action? right = null) =>
        _spots.Add((local.Translate(new Vector(Bounds.Width / 2, Bounds.Height / 2)), left, middle, right));

    /// <summary>点叠加层文字；右键在松开时才算单击（按下后拖动是平移）。</summary>
    private bool RunSpot(Point p, MouseButton button)
    {
        foreach (var spot in _spots.AsEnumerable().Reverse())
        {
            if (!spot.Box.Contains(p)) continue;
            var action = button switch { MouseButton.Left => spot.Left, MouseButton.Middle => spot.Middle, MouseButton.Right => spot.Right, _ => null };
            if (action == null) continue;
            action();
            InvalidateVisual();
            return true;
        }
        return false;
    }

    private static Track? SelectedOf(bool ground) => ground ? MMI.SelectedGroundTrack : MMI.SelectedTrack;

    /// <summary>工具正在跟随鼠标。</summary>
    private bool ToolInteractive => _movingText != null || _movingAtcList || _reroute != null;

    /// <summary>Esc：取消正在进行的操作。</summary>
    private bool CancelTool()
    {
        if (!ToolInteractive && _pairFirst == null) return false;
        if (_movingText is { New: true } text) _textAreas.Remove(text);
        _movingText = null;
        _movingAtcList = false;
        _reroute = null;
        if (_pairFirst != null) { _pairFirst = null; Status(""); }
        EndInteractiveFunction();
        InvalidateVisual();
        return true;
    }

    /// <summary>工具接管的鼠标按下，在绑定的鼠标键和标牌之前。</summary>
    private bool HandleToolPress(PointerPressedEventArgs e, Point p)
    {
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (_movingText is { } text)
        {
            if (kind is PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.RightButtonPressed)
            {
                (text.At, text.New) = (ConvertScreenToLL(p), false);
                _movingText = null;
                EndInteractiveFunction();
            }
            else CancelTool();
        }
        else if (_movingAtcList)
        {
            if (kind is PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.RightButtonPressed)
            {
                _atcListAt = AtcListPosition();
                if (IsMain)
                {
                    (ClientSettings.Current.Display.AtcListX, ClientSettings.Current.Display.AtcListY) = (_atcListAt.X, _atcListAt.Y);
                    ClientSettings.Current.Save();
                }
            }
            _movingAtcList = false;
            EndInteractiveFunction();
        }
        else if (_reroute != null)
        {
            if (kind == PointerUpdateKind.LeftButtonPressed) RerouteClick(p);
            else CancelTool();
        }
        else if (!(kind == PointerUpdateKind.LeftButtonPressed && RunSpot(p, MouseButton.Left)) &&
                 !(kind == PointerUpdateKind.MiddleButtonPressed && RunSpot(p, MouseButton.Middle))) return false;
        InvalidateVisual();
        e.Handled = true;
        return true;
    }

    // ---------------------------------------------------------------- 查找

    /// <summary>Find 键：主窗口设为打开查找框，参数是按键所在的雷达。</summary>
    public static Action<AsdView>? FindRequested { get; set; }

    private (string Name, Coordinate At, DateTime Until)? _found;

    /// <summary>
    /// vatSys ShowFoundItem：依次找在线管制员、雷达航迹、航路点或机场，以它为中心并标记 10 秒。找不到返回 false。
    /// </summary>
    public bool Find(string name)
    {
        name = (name ?? "").Trim().ToUpperInvariant();
        if (name.Length == 0) return false;
        var at = Network.GetOnlineATCs.FirstOrDefault(a => a.Callsign == name)?.Position
            ?? Traffic.Tracks.FirstOrDefault(t => t.Callsign == name || t.GetQuickTag()?.Callsign == name)?.GetRadarTrack()?.LatLong
            ?? Airspace2.GetIntersection(name, _screenCentre)?.LatLong
            ?? Airspace2.GetAirport(name)?.LatLong;
        if (at == null) return false;
        SetDisplayCenter(at);
        Status("OFC");
        _found = (name, at, DateTime.UtcNow.AddSeconds(10));
        DispatcherTimer.RunOnce(InvalidateVisual, TimeSpan.FromSeconds(10.2));
        return true;
    }

    private void PaintFound(DrawingContext ctx)
    {
        if (_found is not { } found) return;
        if (DateTime.UtcNow > found.Until) { _found = null; return; }
        var brush = new SolidColorBrush(C(Colours.Identities.DynamicTools));
        var at = ConvertLLToScreen(found.At);
        ctx.DrawGeometry(null, new Pen(brush, 2), new EllipseGeometry(new Rect(at.X - 14, at.Y - 14, 28, 28)));
        ctx.DrawGeometry(null, new Pen(brush), Poly(Triangle, at));
        DrawText(ctx, found.Name, at + new Point(16, -_mapFontHeight - 4), brush);
    }

    // ---------------------------------------------------------------- 短期航路探测

    private void PaintProbes(DrawingContext ctx)
    {
        foreach (var track in Traffic.Tracks)
        {
            if (!track.ShowsSRP || track.GetRadarTrack() is not { Cancelled: false } radar || TrackPath.From(track) is not { } path) continue;
            var (type, value) = track.SRPType == MMI.SRPTypes.Global ? (MMI.SRPType, MMI.SRPValue) : (track.SRPType, track.SRPValue);
            bool time = type == MMI.SRPTypes.Time;
            double perUnit = time ? path.GroundSpeed / 60 : 1, length = Math.Min(value * perUnit, path.Length);
            var brush = new SolidColorBrush(C(StateColour(track, track.GetFDR())));
            var line = path.Until(length).Select(ConvertLLToScreen).ToList();
            for (int i = 1; i < line.Count; i++) ctx.DrawLine(new Pen(brush), line[i - 1], line[i]);
            for (double mark = time ? 5 : 20; mark * perUnit <= length + 0.01; mark += time ? 5 : 20)
                DrawTrackSymbol(ctx, time ? "SRPTimeMarker" : "SRPDistanceMarker", path.At(mark * perUnit), brush, radar.ActualAircraft?.TransponderCode ?? -1, radar.Heading);
        }
    }

    // ---------------------------------------------------------------- 冲突区域、最接近点

    public enum PairTools { ConflictArea, ClosestApproach }

    private sealed class PairTool
    {
        public required PairTools Kind;
        public required Track First, Second;
        public int Value;
        public DateTime At;
        public ConflictArea? Area;
        public ClosestApproach? Closest;

        public bool Update()
        {
            var now = DateTime.UtcNow;
            if (now - At < TimeSpan.FromSeconds(5)) return true;
            if (!Traffic.Tracks.Contains(First) || !Traffic.Tracks.Contains(Second) ||
                TrackPath.From(First) is not { } a || TrackPath.From(Second) is not { } b) return false;
            if (Kind == PairTools.ConflictArea) Area = new ConflictArea(a, b, Value, now);
            else Closest = new ClosestApproach(a, b, now);
            At = now;
            return true;
        }
    }

    private readonly List<PairTool> _pairs = [];
    private Track? _pairFirst;
    private PairTools _pairKind;
    private static int _conflictDistance;

    /// <summary>开始选两架航迹：选中的是第一架，接着点第二架；没有选中时先点第一架。nm = 0 用上次的距离。</summary>
    public void BeginPair(PairTools kind, int nm = 0)
    {
        if (IsGround) return;
        CancelTool();
        if (nm > 0) _conflictDistance = nm;
        else if (_conflictDistance == 0) _conflictDistance = ConflictArea.LoadValues()[0];
        if (MMI.SelectedTrack is not { } first)
        {
            Errors.Add(new Exception("请先选中一架航迹，再点另一架。"), PairName(kind));
            return;
        }
        (_pairKind, _pairFirst) = (kind, first);
        Status(PairName(kind));
        BeginInteractiveFunction();
        Focus();
    }

    private static string PairName(PairTools kind) => kind == PairTools.ConflictArea ? "LATC" : "TOP";

    /// <summary>正在选第二架时接管航迹的选中。</summary>
    private bool PickPair(Track second)
    {
        if (_pairFirst is not { } first) return false;
        if (second == first) return true;
        _pairFirst = null;
        Status("");
        EndInteractiveFunction();
        var pair = new PairTool { Kind = _pairKind, First = first, Second = second, Value = _conflictDistance };
        if (!pair.Update()) Errors.Add(new Exception($"{first.Callsign} 和 {second.Callsign} 都要有计划航路和雷达航迹。"), PairName(_pairKind));
        else if (pair.Area is { Segments.Count: 0 }) Errors.Add(new Exception($"{first.Callsign} 和 {second.Callsign} 的航路之间没有 {pair.Value} 海里以内的部分。"), "LATC");
        else _pairs.Add(pair);
        InvalidateVisual();
        return true;
    }

    public void ClearPairs() { CancelTool(); _pairs.Clear(); InvalidateVisual(); }

    private void PaintPairs(DrawingContext ctx)
    {
        _pairs.RemoveAll(p => !p.Update());
        var brush = new SolidColorBrush(C(Colours.Identities.Warning));
        foreach (var pair in _pairs)
        {
            void Remove() => _pairs.Remove(pair);
            if (pair.Area is { } area)
                foreach (var segment in area.Segments)
                {
                    var line = segment.Points.Select(ConvertLLToScreen).ToList();
                    for (int i = 1; i < line.Count; i++) ctx.DrawLine(new Pen(brush, 3), line[i - 1], line[i]);
                    foreach (var (at, time) in new[] { (line[0], segment.Start), (line[^1], segment.End) })
                        PaintSpotText(ctx, $"{segment.Callsign} {time.ToString("HH:mm", CultureInfo.InvariantCulture)}", at + new Point(6, 4), brush, middle: Remove);
                }
            if (pair.Closest is { } closest)
            {
                var a = ConvertLLToScreen(closest.Position1);
                var b = ConvertLLToScreen(closest.Position2);
                ctx.DrawLine(new Pen(brush), a, b);
                ctx.DrawEllipse(brush, null, a, 3, 3);
                ctx.DrawEllipse(brush, null, b, 3, 3);
                string[] lines = [closest.Time.ToString("HH:mm", CultureInfo.InvariantCulture), closest.DistanceNm.ToString("0.0", CultureInfo.InvariantCulture) + "NM", closest.Callsign1, closest.Callsign2];
                var box = new Rect(b.X + 8, b.Y + 8, lines.Max(l => l.Length) * _mapFontWidth + 6, lines.Length * (_mapFontHeight + 2) + 4);
                ctx.DrawRectangle(new Pen(brush), box);
                for (int i = 0; i < lines.Length; i++) DrawText(ctx, lines[i], new Point(box.X + 3, box.Y + 2 + i * (_mapFontHeight + 2)), brush);
                AddSpot(box, middle: Remove);
            }
        }
    }

    private void PaintSpotText(DrawingContext ctx, string text, Point at, IBrush brush, Action? left = null, Action? middle = null, Action? right = null)
    {
        DrawText(ctx, text, at, brush);
        AddSpot(new Rect(at.X, at.Y, Math.Max(1, text.Length) * _mapFontWidth, _mapFontHeight + 4), left, middle, right);
    }

    // ---------------------------------------------------------------- 文本区、经纬度点

    private sealed class TextArea { public string Text = ""; public Coordinate At = Coordinate.Zero; public bool New; }

    private const int TextAreaLength = 20;
    private readonly List<TextArea> _textAreas = [];
    private readonly List<Coordinate> _latLongPoints = [];
    private TextArea? _movingText;

    /// <summary>在鼠标处（从菜单打开时在画面中心）输入新的文本区。</summary>
    public void AddTextArea(bool atCentre = false)
    {
        var at = atCentre ? new Point(Bounds.Width / 2, Bounds.Height / 2) : _cursor;
        var location = ConvertScreenToLL(at);
        TagMenus.EditText(this, new Rect(at, new Size(TextAreaLength * _mapFontWidth, _mapFontHeight)), "", TextAreaLength, text =>
        {
            if (text.Length > 0) _textAreas.Add(new() { Text = text, At = location });
            InvalidateVisual();
        });
    }

    private void EditTextArea(TextArea area)
    {
        var at = ProjectLocation(area.At);
        TagMenus.EditText(this, new Rect(at, new Size(TextAreaLength * _mapFontWidth, _mapFontHeight)), area.Text, TextAreaLength, text =>
        {
            if (text.Length > 0) area.Text = text; else _textAreas.Remove(area);
            InvalidateVisual();
        });
    }

    public void AddLatLongPoint(bool atCentre = false)
    {
        _latLongPoints.Add(atCentre ? _screenCentre : ConvertScreenToLL(_cursor));
        InvalidateVisual();
    }

    public void ClearLatLongPoints() { _latLongPoints.Clear(); InvalidateVisual(); }

    private void PaintNotes(DrawingContext ctx)
    {
        var warning = new SolidColorBrush(C(Colours.Identities.Warning));
        var dynamic = new SolidColorBrush(C(Colours.Identities.DynamicTools));
        var light = new SolidColorBrush(C(Colours.Identities.StaticTools));
        foreach (var area in _textAreas)
        {
            if (area == _movingText)
            {
                var at = _cursor - new Point(Bounds.Width / 2, Bounds.Height / 2);
                DrawText(ctx, area.Text, at, dynamic);
                ctx.DrawRectangle(new Pen(dynamic), new Rect(at.X - 2, at.Y - 2, area.Text.Length * _mapFontWidth + 4, _mapFontHeight + 6));
            }
            else PaintSpotText(ctx, area.Text, ConvertLLToScreen(area.At), warning, left: () => EditTextArea(area), middle: () => _textAreas.Remove(area),
                right: () => { _movingText = area; BeginInteractiveFunction(); });
        }
        var pen = new Pen(light);
        foreach (var point in _latLongPoints)
        {
            var at = ConvertLLToScreen(point);
            foreach (var arm in new[] { new Point(7, 0), new Point(5, 5), new Point(0, 7), new Point(5, -5) }) ctx.DrawLine(pen, at - arm, at + arm);
            var text = Conversions.ConvertToReadableLatLongDDDMMSS(point);
            PaintSpotText(ctx, text, at + new Point(8, -_mapFontHeight - 2), light, middle: () => _latLongPoints.Remove(point),
                right: () => { _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text); });
        }
    }

    // ---------------------------------------------------------------- 罗盘、地形、管制员列表（屏幕坐标）

    /// <summary>沿画面边缘每 10° 一条刻度，磁航向（与拉线相同）。</summary>
    private void PaintCompassRose(DrawingContext ctx)
    {
        var brush = new SolidColorBrush(C(Colours.Identities.StaticTools));
        var pen = new Pen(brush);
        double w = Bounds.Width / 2, h = Bounds.Height / 2;
        double turn = Conversions.RadiansToDegrees(_rotation) - (_position?.MagneticVariation ?? 0);
        for (int bearing = 10; bearing <= 360; bearing += 10)
        {
            double angle = (bearing + turn) * Math.PI / 180, x = Math.Sin(angle), y = -Math.Cos(angle);
            double edge = Math.Min(Math.Abs(x) < 1e-9 ? double.MaxValue : w / Math.Abs(x), Math.Abs(y) < 1e-9 ? double.MaxValue : h / Math.Abs(y));
            var direction = new Vector(x, y);
            var centre = new Point(w, h);
            ctx.DrawLine(pen, centre + direction * edge, centre + direction * (edge - 25));
            string text = bearing.ToString("000", CultureInfo.InvariantCulture) + "°";
            var at = centre + direction * (edge - 45);
            DrawText(ctx, text, new Point(at.X - text.Length * _mapFontWidth / 2, at.Y - _mapFontHeight / 2), brush);
        }
    }

    /// <summary>每 50 像素标地形高度（百英尺），鼠标旁也标；海面（0）不标。</summary>
    private void PaintTerrain(DrawingContext ctx)
    {
        if (!Terrain.HasData) return;
        var light = new SolidColorBrush(C(Colours.Identities.StaticTools));
        for (int x = 0; x < Bounds.Width; x += 50)
            for (int y = 0; y < Bounds.Height; y += 50)
                if (Terrain.GetHeight(ConvertScreenToLL(new Point(x, y))) is var height && height != Terrain.NoData && height != 0)
                    DrawText(ctx, (height / 100).ToString("00", CultureInfo.InvariantCulture), new Point(x - _mapFontWidth, y - _mapFontHeight / 2), light);
        var here = Terrain.GetHeight(ConvertScreenToLL(_cursor));
        DrawText(ctx, here is Terrain.NoData or 0 ? "--" : (here / 100).ToString("00", CultureInfo.InvariantCulture),
            _cursor + new Point(_mapFontWidth + 8, -_mapFontHeight), new SolidColorBrush(C(Colours.Identities.DynamicTools)));
    }

    private Point _atcListAt = new(8, 300);
    private Size _atcListSize;
    private bool _movingAtcList;

    private Point AtcListPosition() => FitInside(new Rect(_movingAtcList ? _cursor : _atcListAt, _atcListSize)).Position;

    private void PaintAtcList(DrawingContext ctx)
    {
        var rows = Network.GetOnlineATCs.Where(a => !MMI.ATCListFilterNonATC || a.IsRealATC).OrderBy(a => a.Callsign, StringComparer.Ordinal).Select(atc =>
        {
            var name = SectorsVolumes.Sectors.FirstOrDefault(s => s.Callsign == atc.Callsign)?.Name ?? atc.Callsign;
            var frequencies = string.Join(" ", atc.Frequencies.Where(f => f is > 0 and < 99998).Distinct().Select(f => (100 + f / 1000m).ToString("0.000", CultureInfo.InvariantCulture)).DefaultIfEmpty("199.998"));
            return (atc.Callsign, Name: atc.RequestingBreak ? $"**{name}**" : name, Frequencies: frequencies);
        }).ToList();
        if (rows.Count == 0) return;
        int nameWidth = rows.Max(r => r.Name.Length) + 1;
        double height = _mapFontHeight + 4;
        _atcListSize = new Size((nameWidth + rows.Max(r => r.Frequencies.Length)) * _mapFontWidth, rows.Count * height);
        var at = AtcListPosition();
        var brush = new SolidColorBrush(C(_movingAtcList ? Colours.Identities.DynamicTools : Colours.Identities.StaticTools));
        void Move() { _movingAtcList = true; BeginInteractiveFunction(); }
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            DrawText(ctx, row.Name.PadRight(nameWidth) + row.Frequencies, at + new Point(0, i * height), brush);
            _spots.Add((new Rect(at.X, at.Y + i * height, _atcListSize.Width, height), () => MMI.OpenPMWindow(row.Callsign), Move, Move));
        }
        if (_movingAtcList) ctx.DrawRectangle(new Pen(brush), new Rect(at, _atcListSize).Inflate(3));
    }

    // ---------------------------------------------------------------- 改航

    private sealed class RerouteState
    {
        public required Track Track;
        public required List<(string Name, Coordinate Location, bool CanStart)> Fixes;
        public bool Started;
        /// <summary>起点在 Fixes 里的位置，-1 = 飞机当前位置。</summary>
        public int Start = -1;
        public readonly List<(string Name, Coordinate Location)> Via = [];
    }

    private RerouteState? _reroute;

    /// <summary>Reroute 键 / 呼号菜单：在雷达上给这架改航。</summary>
    public void BeginReroute(Track track)
    {
        if (IsGround) return;
        CancelTool();
        if (track.GetFDR() is not { } fdr || track.GetRadarTrack() is not { OnGround: false, LatLong: { } here } radar) return;
        if (!fdr.HavePermission) { Errors.Add(new Exception("只有本席跟踪或无人跟踪的航班可以改航。"), fdr.Callsign); return; }
        var fixes = RouteParser.RerouteFixes(fdr, here, radar.Heading);
        if (fixes.Count == 0) { Errors.Add(new Exception("前方没有可以接回的航路点。"), fdr.Callsign); return; }
        track.GraphicRTE = track.GraphicRTELabelsVisible = true;
        _reroute = new() { Track = track, Fixes = fixes };
        BeginInteractiveFunction();
        Focus();
        InvalidateVisual();
    }

    private void RerouteClick(Point p)
    {
        var state = _reroute!;
        double Pixels(Coordinate c) => Point.Distance(ProjectLocation(c), p);
        // 点到的航路点：起点之后、最近的一个
        int hit = -1;
        for (int i = state.Start + 1; i < state.Fixes.Count; i++)
            if (Pixels(state.Fixes[i].Location) <= 10 && (hit < 0 || Pixels(state.Fixes[i].Location) < Pixels(state.Fixes[hit].Location))) hit = i;
        if (!state.Started)
        {
            if (state.Track.GetRadarTrack()?.LatLong is { } here && Pixels(here) <= 15) state.Started = true;
            else if (hit >= 0 && state.Fixes[hit].CanStart) (state.Started, state.Start) = (true, hit);
            return;
        }
        if (hit < 0)
        {
            var location = ConvertScreenToLL(p);
            double tolerance = 8 * _range / Bounds.Width;
            var fix = Airspace2.FindIntersection(location, tolerance);
            state.Via.Add(fix != null ? (fix.Name, fix.LatLong) : ("", location));
            return;
        }
        _reroute = null;
        EndInteractiveFunction();
        if (state.Track.GetFDR() is not { } fdr || state.Track.GetRadarTrack() is not { LatLong: { } now } radar) return;
        var route = RouteParser.Reroute(fdr, now, radar.Heading, state.Start < 0 ? null : state.Fixes[state.Start].Name, state.Via, state.Fixes[hit].Name);
        if (route == null) Errors.Add(new Exception("航班已飞过所选的航路点，改航没有生效。"), fdr.Callsign);
        else FDP2.ModifyRoute(fdr, route);
    }

    private void PaintReroute(DrawingContext ctx)
    {
        if (_reroute is not { } state) return;
        if (!Traffic.Tracks.Contains(state.Track) || state.Track.GetRadarTrack()?.LatLong is not { } here) { _reroute = null; EndInteractiveFunction(); return; }
        var brush = new SolidColorBrush(C(Colours.Identities.DynamicTools));
        var pen = new Pen(brush, 1.5);
        if (!state.Started)
        {
            // 标出可以作为起点的位置
            foreach (var at in state.Fixes.Where(f => f.CanStart).Select(f => f.Location).Prepend(here)) ctx.DrawEllipse(null, pen, ConvertLLToScreen(at), 9, 9);
            return;
        }
        var last = ConvertLLToScreen(state.Start < 0 ? here : state.Fixes[state.Start].Location);
        foreach (var (name, location) in state.Via)
        {
            var at = ConvertLLToScreen(location);
            ctx.DrawLine(pen, last, at);
            ctx.DrawRectangle(pen, new Rect(at.X - 4, at.Y - 4, 8, 8));
            if (name.Length > 0) DrawText(ctx, name, at + new Point(7, 4), brush);
            last = at;
        }
        ctx.DrawLine(pen, last, _cursor - new Point(Bounds.Width / 2, Bounds.Height / 2));
        foreach (var fix in state.Fixes.Skip(state.Start + 1)) ctx.DrawEllipse(null, pen, ConvertLLToScreen(fix.Location), 9, 9);
    }
}
