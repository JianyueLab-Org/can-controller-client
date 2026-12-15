using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using vatsys;

namespace RadarClient.Views;

/// <summary>
/// 拉线（vatSys BRL 方位距离线，ASDControlDX.PaintBRL / AddBRL）：
/// 按 BRL 键（默认退格）从鼠标处起线，鼠标在航迹上时起点挂在航迹上随它移动；终点跟随鼠标，左键放下（放在航迹上则挂在航迹上），
/// 右键或 Esc 删除正在拉的线。也可用 工具 → 拉线：有选中航迹时从它起线，否则先左键点起点。
/// 线末端的信息框：距离（海里，≥100 取整，地面显示 1.6 海里内用米）、磁航向（括号里是反向）、一端挂航迹且有地速时的到达时间（分:秒）。
/// 左键点信息框重新拉终点，中键点信息框删除这条线；工具 → 清除拉线 全部删除。
/// </summary>
public partial class AsdView
{
    private sealed class Brl
    {
        public Coordinate Origin = Coordinate.Empty, End = Coordinate.Empty;
        public Track? OriginAnchor, EndAnchor;

        public void Update()
        {
            if (OriginAnchor?.GetLocation() is { } o && o != Coordinate.Empty) Origin = o;
            if (EndAnchor?.GetLocation() is { } e && e != Coordinate.Empty) End = e;
        }

        public double Distance => Conversions.CalculateDistance(Origin, End);
        public double Bearing => Conversions.CalculateTrack(Origin, End);

        /// <summary>只有一端挂在有地速的航迹上时给出时间（vatSys BRL.Update）。</summary>
        public TimeSpan? Time
        {
            get
            {
                var anchored = OriginAnchor != null && EndAnchor == null ? OriginAnchor
                    : OriginAnchor == null && EndAnchor != null ? EndAnchor : null;
                return anchored?.GetGroundspeed() is > 0 and var gs ? TimeSpan.FromHours(Distance / gs) : null;
            }
        }
    }

    private const double BrlNearMetresNm = 1.619330453563715; // vatSys BRL_2999METRES_IN_NM
    private readonly List<Brl> _brls = [];
    private readonly List<(Rect Box, Brl Line)> _brlBoxes = [];
    private Brl? _activeBrl;
    private bool _brlAwaitOrigin;

    private bool BrlInteractive => _activeBrl != null || _brlAwaitOrigin;

    /// <summary>工具 → 拉线：有选中航迹时从它起线（同 vatSys 菜单），否则等左键点起点。</summary>
    public void BeginBrlFromMenu()
    {
        CancelBrlInteraction();
        if ((IsGround ? MMI.SelectedGroundTrack : MMI.SelectedTrack) is { } track && track.GetLocation() != Coordinate.Empty)
            StartBrl(track.GetLocation(), track);
        else
        {
            _brlAwaitOrigin = true;
            BeginInteractiveFunction();
        }
        Focus();
        InvalidateVisual();
    }

    /// <summary>工具 → 清除拉线。</summary>
    public void ClearBrls()
    {
        CancelBrlInteraction();
        _brls.Clear();
        InvalidateVisual();
    }

    /// <summary>BRL 键：在鼠标处起线（鼠标在航迹上则挂在航迹上）。</summary>
    private void BrlKey()
    {
        if (BrlInteractive || _scaleMoving || PickingVisCenter) return;
        var track = TrackUnderCursor();
        StartBrl(track?.GetLocation() is { } l && l != Coordinate.Empty ? l : ConvertScreenToLL(_cursor), track);
    }

    private void StartBrl(Coordinate origin, Track? anchor)
    {
        var brl = new Brl { Origin = origin, End = origin, OriginAnchor = anchor };
        _brls.Add(brl);
        _activeBrl = brl;
        BeginInteractiveFunction();
        InvalidateVisual();
    }

    private void CancelBrlInteraction()
    {
        if (_activeBrl != null && _activeBrl.Distance < 0.01) _brls.Remove(_activeBrl);
        _activeBrl = null;
        _brlAwaitOrigin = false;
        EndInteractiveFunction();
    }

    private Track? TrackUnderCursor() => TrackAt(_cursor);

    private Track? TrackAt(Point p)
    {
        var local = p - new Point(Bounds.Width / 2, Bounds.Height / 2);
        foreach (var hit in _hits.AsEnumerable().Reverse())
            if (hit.Field == null && hit.Custom == null && hit.Bounds.Contains(local)) return hit.Track;
        return null;
    }

    /// <summary>拉线相关的鼠标按下。返回 true 表示已处理。</summary>
    private bool HandleBrlPress(PointerPressedEventArgs e, Point p)
    {
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (_brlAwaitOrigin)
        {
            _brlAwaitOrigin = false;
            EndInteractiveFunction();
            if (kind == PointerUpdateKind.LeftButtonPressed)
            {
                var track = TrackAt(p);
                StartBrl(track?.GetLocation() is { } l && l != Coordinate.Empty ? l : ConvertScreenToLL(p), track);
            }
            InvalidateVisual();
            e.Handled = true;
            return true;
        }
        if (_activeBrl is { } active)
        {
            if (kind == PointerUpdateKind.LeftButtonPressed)
            {
                active.EndAnchor = TrackAt(p);
                active.End = active.EndAnchor?.GetLocation() is { } l && l != Coordinate.Empty ? l : ConvertScreenToLL(p);
            }
            else _brls.Remove(active); // 同 vatSys：拉线时右键删掉这条线
            _activeBrl = null;
            EndInteractiveFunction();
            InvalidateVisual();
            e.Handled = true;
            return true;
        }
        var local = p - new Point(Bounds.Width / 2, Bounds.Height / 2);
        foreach (var (box, line) in _brlBoxes.AsEnumerable().Reverse())
        {
            if (!box.Contains(local)) continue;
            if (kind == PointerUpdateKind.LeftButtonPressed)
            {
                line.EndAnchor = null;
                _activeBrl = line;
                BeginInteractiveFunction();
            }
            else if (kind == PointerUpdateKind.MiddleButtonPressed) _brls.Remove(line);
            else return false;
            InvalidateVisual();
            e.Handled = true;
            return true;
        }
        return false;
    }

    private void PaintBrls(DrawingContext ctx)
    {
        _brlBoxes.Clear();
        if (_brls.Count == 0) return;
        var light = new SolidColorBrush(C(Colours.Identities.StaticTools));
        var dynamic = new SolidColorBrush(C(Colours.Identities.DynamicTools));
        foreach (var brl in _brls.ToList())
        {
            if (brl == _activeBrl) brl.End = ConvertScreenToLL(_cursor);
            brl.Update();
            var brush = brl == _activeBrl ? dynamic : light;
            var a = ConvertLLToScreen(brl.Origin);
            var b = ConvertLLToScreen(brl.End);
            ctx.DrawLine(new Pen(brush), a, b);

            double bearing = brl.Bearing + (_position?.MagneticVariation ?? 0);
            bearing = (bearing % 360 + 360) % 360;
            double reverse = (bearing + 180) % 360;
            var lines = new List<string> { DistanceText(brl.Distance), $"{bearing:000}({reverse:000})" };
            if (brl.Time is { } time) lines.Add(time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"mm\:ss"));

            double width = 9 * _mapFontWidth + 4, height = lines.Count * (_mapFontHeight + 4) + 4;
            // 信息框放在终点、背向线的方向（vatSys 按航向分四个象限）
            var box = new Rect(b.X, b.Y, width, height);
            if (bearing is >= 90 and < 180) box = box.WithY(b.Y - height);
            else if (bearing is >= 180 and < 270) box = new Rect(b.X - width, b.Y - height, width, height);
            else if (bearing >= 270) box = box.WithX(b.X - width);
            var client = ClientRect;
            if (box.Right > client.Right) box = box.WithX(box.X - width);
            if (box.Left < client.Left) box = box.WithX(client.Left);
            if (box.Bottom > client.Bottom) box = box.WithY(box.Y - height);
            if (box.Top < client.Top) box = box.WithY(client.Top);
            using (ctx.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
                ctx.DrawRectangle(new Pen(brush), box);
            for (int i = 0; i < lines.Count; i++)
                DrawText(ctx, lines[i], new Point(box.X + 2, box.Y + 2 + i * (_mapFontHeight + 4)), brush);
            _brlBoxes.Add((box, brl));
        }
    }

    private string DistanceText(double nm)
    {
        var inv = CultureInfo.InvariantCulture;
        if (IsGround && nm <= BrlNearMetresNm) return Math.Round(nm * 1852).ToString("0", inv) + "m";
        return (nm >= 100 ? nm.ToString("0000", inv) : nm.ToString("F1", inv)) + "NM";
    }
}
