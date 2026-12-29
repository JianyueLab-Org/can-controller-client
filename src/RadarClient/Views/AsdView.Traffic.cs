using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;
using vatsys.Plugin;
using Spot = vatsys.MMI.ClickspotTypes;
using Colour = vatsys.Colours.Identities;
using Item = vatsys.Labels.LabelContainer.LabelItem;
using Style = vatsys.Labels.LabelTypes;

namespace RadarClient.Views;

public partial class AsdView
{
    private sealed record TagHit(Track Track, Rect Bounds, Item? Field, CustomLabelItem? Custom);
    private readonly List<TagHit> _hits = [];
    private readonly DispatcherTimer _flashTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private int _flashCount;
    private bool _flash, _timeshare, _animated;
    private Track? _movingLabel;
    private (int Direction, int Length) _preview;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (IsMain)
        {
            var saved = ClientSettings.Current.Display;
            _scaleRect = new Rect(saved.ScaleX, saved.ScaleY, _scaleRect.Width, _scaleRect.Height);
            _atcListAt = new Point(saved.AtcListX, saved.AtcListY);
        }
        Traffic.Changed += TrafficChanged;
        _flashTimer.Tick += OnFlash;
        _flashTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Traffic.Changed -= TrafficChanged;
        _flashTimer.Stop();
        _flashTimer.Tick -= OnFlash;
        _movingLabel = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void TrafficChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(TrafficChanged); return; }
        if (_movingLabel != null && !Traffic.Tracks.Contains(_movingLabel)) CancelLabelMove();
        InvalidateVisual();
    }

    private void OnFlash(object? sender, EventArgs e)
    {
        _flash = !_flash;
        if (++_flashCount == 4) { _flashCount = 0; _timeshare = !_timeshare; }
        if (_animated || MMI.SharedLabels) InvalidateVisual();
    }

    private Colour StateColour(Track t, FDP2.FDR? fdr)
    {
        if (IsGround)
        {
            string? airport = DisplayPosition?.ASMGCSAirport?.ICAOName;
            if (fdr == null || string.IsNullOrEmpty(airport)) return Colour.GroundUnknown;
            return fdr.DepAirport == airport ? Colour.GroundDeparture :
                fdr.DesAirport == airport ? Colour.GroundArrival : Colour.GroundLocal;
        }
        return t.State switch
        {
            MMI.HMIStates.HandoverIn or MMI.HMIStates.HandoverOut => Colour.Handover,
            MMI.HMIStates.Jurisdiction => t.IQL ? Colour.JurisdictionIQL : Colour.Jurisdiction,
            _ when t.IQL => Colour.NonJurisdictionIQL,
            MMI.HMIStates.GhostJurisdiction => Colour.GhostJurisdiction,
            MMI.HMIStates.PostJurisdiction => Colour.PostJurisdiction,
            MMI.HMIStates.Announced => Colour.Announced,
            _ => Colour.NonJurisdiction
        };
    }

    /// <summary>
    /// CAN 插件钩子：客户端选好标牌类型后再交给插件改（如非管辖航迹用 Limited 缩略标牌）。
    /// 参数：显示、航迹、计划（可为空）、客户端选的类型；返回要用的类型。
    /// </summary>
    public static Func<AsdView, Track, FDP2.FDR?, Style, Style>? LabelTypeFilter { get; set; }

    private Style? LabelStyle(Track track, RDP.RadarTrack r, FDP2.FDR? fdr)
    {
        if (IsGround)
        {
            var identified = (r.RadarTypes & (RDP.RadarTypes.SSR_ModeC | RDP.RadarTypes.SSR_ModeS |
                RDP.RadarTypes.ADSB | RDP.RadarTypes.SMR_ADSB)) != 0;
            if (!identified && !(r.OnGround && fdr != null)) return null;
            if (fdr == null) return Style.GroundLimited;
            var airport = DisplayPosition?.ASMGCSAirport?.ICAOName;
            if (r.OnGround && fdr.DepAirport == airport) return Style.GroundDeparture;
            if (r.OnGround && fdr.DesAirport == airport) return Style.GroundArrival;
            return Style.GroundAir;
        }
        if (track.State == MMI.HMIStates.None || (r.RadarTypes == RDP.RadarTypes.PRI && fdr == null)) return null;
        if (r.OnGround && track.State == MMI.HMIStates.NonJurisdiction && !track.IQL && !MMI.QuicklookAll) return null;
        if (MMI.IsFiltered(track)) return null;
        if (fdr != null) return track.ManualExtend || (MMI.ExtendedLabels && track.State > MMI.HMIStates.PostJurisdiction)
            ? Style.Extended : Style.Normal;
        // 配置包没有 Quicktag 标牌时用缩略标牌，呼号照样显示快速标记的
        if (track.GetQuickTag() != null && Labels.LabelContainers.Any(l => l.type == Style.Quicktag)) return Style.Quicktag;
        return Style.Limited;
    }

    private (int Direction, int Length) Orientation(Track t) => IsGround
        ? (t.ASMGCSLabelDirection, t.ASMGCSLabelLeaderLength) : (t.ASDLabelDirection, t.ASDLabelLeaderLength);

    private static Point LeaderEnd(Point point, (int Direction, int Length) orientation)
    {
        double radians = orientation.Direction * Math.PI / 8;
        double length = orientation.Length * 35 + 5;
        return new Point((int)(point.X + length * Math.Cos(radians)), (int)(point.Y + length * Math.Sin(radians)));
    }

    private void PaintTracks(DrawingContext ctx)
    {
        _hits.Clear();
        _animated = false;
        // vatSys 在航迹符号之后画标牌，防止后续符号覆盖标牌字段。
        var labels = new List<(Track Track, Point Position, Labels.LabelContainer Layout, Color Color)>();
        // 后画的在上面：按状态排序（同 vatSys ASDControlDX），本席管辖始终在最上层；点击也按此顺序命中。
        foreach (var track in Traffic.Tracks.OrderBy(t => t.State == MMI.HMIStates.Jurisdiction ? int.MaxValue : (int)t.State))
        {
            var radar = track.GetRadarTrack();
            if (radar?.LatLong == null || (IsGround && radar.Cancelled)) continue;
            var location = radar.Coasting ? Conversions.CalculateLLFromBearingRange(radar.LatLong,
                radar.GroundSpeed * Math.Clamp((DateTime.UtcNow - radar.Timestamp).TotalHours, 0, 25.3 / 3600), radar.Heading) : radar.LatLong;
            var point = ConvertLLToScreen(location);
            if (!ClientRect.Contains(point)) continue;
            var fdr = track.GetFDR(IsGround);
            var custom = Plugins.GetCustomTrackColour(!IsGround, track);
            var colour = custom == null ? C(StateColour(track, fdr)) : Color.FromArgb(custom.A, custom.R, custom.G, custom.B);
            var brush = new SolidColorBrush(colour);
            DrawTarget(ctx, track, radar, fdr, location, brush);
            double radius = IsGround ? 6 : 11;
            _hits.Add(new(track, new Rect(point.X - radius, point.Y - radius, radius * 2, radius * 2), null, null));
            var style = radar.Cancelled ? null : LabelStyle(track, radar, fdr);
            if (style is { } chosen && LabelTypeFilter is { } filter) style = filter(this, track, fdr, chosen);
            var layout = Labels.LabelContainers.FirstOrDefault(l => l.type == style);
            if (IsGround) track.HasASMGCSLabel = layout != null;
            else track.HasASDLabel = layout != null;
            if (layout == null) continue;
            if (!IsGround && track.State == MMI.HMIStates.NonJurisdiction && !track.IQL && custom == null)
                colour = C(Colour.NonJurisdictionLabel);
            if (!IsGround && track.HandoffFlashing)
            {
                _animated = true;
                if (_flash) colour = Colors.Transparent;
            }
            labels.Add((track, point, layout, colour));
        }
        foreach (var (track, point, layout, colour) in labels) PaintLabel(ctx, track, point, layout, colour);
    }

    private static bool Visible(Labels.LabelContainer.LabelLine line, Track t, FDP2.FDR? fdr) =>
        line.Visibility == Labels.LabelLineModes.Default ||
        (line.Visibility == Labels.LabelLineModes.Toggle && t.LabelLineToggles.GetValueOrDefault(line.id)) ||
        line.Items.Any(i => i.type == Labels.LabelItemTypes.LABEL_ITEM_CPDLC_MESSAGE && t.CPDLCMessageToggle ||
            i.type == Labels.LabelItemTypes.LABEL_ITEM_CFL_LOWER && fdr is { CFLLower: >= 0 } ||
            i.type == Labels.LabelItemTypes.LABEL_ITEM_WXDEV_L && fdr?.OTDLeft > 0 ||
            i.type == Labels.LabelItemTypes.LABEL_ITEM_WXDEV_R && fdr?.OTDRight > 0);

    /// <summary>地面标牌和缩略标牌的布局里没有自由文本项，有内容时在最下面加一行。</summary>
    private static readonly Labels.LabelContainer.LabelLine FreeTextLine = new()
    {
        Items = { new() { type = Labels.LabelItemTypes.LABEL_ITEM_OPDATA, LeftClick = Spot.Label_OpData_Popup } }
    };

    private void PaintLabel(DrawingContext ctx, Track t, Point point, Labels.LabelContainer layout, Color colour)
    {
        var plan = t.GetFDR(IsGround);
        var lines = layout.LabelLines.Where(l => string.IsNullOrEmpty(l.SharedId) && Visible(l, t, plan)).ToList();
        if (lines.Count == 0) return;
        if (!string.IsNullOrEmpty(plan?.LabelOpData) &&
            !lines.Any(l => l.Items.Any(i => i.type == Labels.LabelItemTypes.LABEL_ITEM_OPDATA))) lines.Add(FreeTextLine);
        var dir = Orientation(t);
        var end = LeaderEnd(point, dir);
        int anchorRow = Math.Max(0, lines.FindIndex(l => l.Items.Any(i => i.LeaderLineAnchor)) + (int)layout.LabelAnchorPosition);
        bool west = dir.Direction is > 4 and < 12;
        double width = layout.MaxWidth * _labelFontWidth, height = lines.Count * _labelFontHeight;
        var box = new Rect(end.X - (west ? width : 0), end.Y - anchorRow * _labelFontHeight, width, height);
        ctx.DrawLine(new Pen(new SolidColorBrush(colour)), point, end);
        int row = 0;
        foreach (var baseLine in lines)
        {
            var line = MMI.SharedLabels && _timeshare && baseLine.id != ""
                ? layout.LabelLines.FirstOrDefault(l => l.SharedId == baseLine.id && Visible(l, t, plan)) ?? baseLine : baseLine;
            double offset = 0;
            foreach (var field in line.Items)
            {
                var (s, cells, plugin) = LabelValue(field, t, plan, t.GetRadarTrack());
                offset += field.LeftPadding * _labelFontWidth;
                double fieldWidth = cells * _labelFontWidth;
                double x = (west && (layout.Justified || line.Justified)) ? box.Right - offset - fieldWidth : box.X + offset;
                if (west) x = Math.Min(x, box.Right - fieldWidth);
                var rect = new Rect(x, box.Y + row * _labelFontHeight, fieldWidth, _labelFontHeight);
                offset += fieldWidth;
                if (cells <= 0) continue;
                Color Resolve(Colour id, CustomColour? custom, Color fallback) => colour.A == 0 ? Colors.Transparent :
                    id == Colour.Custom && custom != null ? Color.FromArgb(custom.A, custom.R, custom.G, custom.B) :
                    id is Colour.Default or Colour.State or Colour.Custom ? fallback : C(id);
                Color fore = Resolve(field.Colour, null, colour), back = Resolve(field.BackColour, null, Colors.Transparent);
                Color edge = Resolve(field.BorderColour, null, colour);
                var border = field.Border;
                if (plugin != null)
                {
                    fore = Resolve(plugin.ForeColourIdentity, plugin.CustomForeColour, fore);
                    back = Resolve(plugin.BackColourIdentity, plugin.CustomBackColour, back);
                    edge = Resolve(plugin.BorderColourIdentity, plugin.CustomBorderColour, edge);
                    border = plugin.Border;
                }
                if (t.NewCFL && (field.type == Labels.LabelItemTypes.LABEL_ITEM_CFL ||
                    field.unknownType == "LABEL_ITEM_CFL_METRIC" && plugin == null) && colour.A > 0) fore = C(Colour.CFLHighlight);
                bool alertOrMessage = field.type is Labels.LabelItemTypes.LABEL_ITEM_WARNING or Labels.LabelItemTypes.LABEL_ITEM_EMERG
                    or Labels.LabelItemTypes.LABEL_ITEM_CPDLC or Labels.LabelItemTypes.LABEL_ITEM_CPDLC_MESSAGE;
                if (back.A > 0 && (!alertOrMessage || s.Length != 0)) ctx.FillRectangle(new SolidColorBrush(back), rect);
                for (int i = 0; i < s.Length; i++)
                {
                    var text = MapText(s[i].ToString(), fore, _fontSizes.Label);
                    ctx.DrawText(text, new Point(x + i * _labelFontWidth, rect.Y + (_labelFontHeight - text.Height) / 2));
                }
                if (border != BorderFlags.None) DrawTextBorder(ctx, new Pen(new SolidColorBrush(edge)), rect.TopLeft, rect.Width, rect.Height, border);
                if (plugin != null || field.LeftClick != Spot.Null || field.MiddleClick != Spot.Null || field.RightClick != Spot.Null)
                    _hits.Add(new(t, rect, field, plugin));
            }
            row++;
        }
        if (_movingLabel == t)
        {
            var dest = LeaderEnd(point, _preview);
            var pen = new Pen(new SolidColorBrush(C(Colour.DynamicTools)));
            ctx.DrawLine(pen, point, dest);
            ctx.DrawRectangle(pen, new Rect(dest.X - (_preview.Direction is > 4 and < 12 ? width : 0), dest.Y - 2 * _labelFontHeight, width, height));
        }
    }
}

