using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using vatsys;
using vatsys.Plugin;

namespace RadarClient.Views.Windows;

/// <summary>
/// 一张进程单。字段和分栏来自配置包 Strips.xml（几何见 StripLayoutTemplate，整体按 Scale 缩放）；
/// 颜色、字体、圆角和细线用客户端主题（用户要求），配置包的颜色只按含义换成主题色，见 <see cref="StripTheme"/>。
/// 点击区域照 vatSys StripPanelDX：只有布局里写了点击动作的字段（以及插件字段、箭头）能点，区域是字段格子，文字更长时加宽到文字；
/// 指向时变亮、按下时用强调色，松开时才执行鼠标所在字段的动作，拖到空白处松开就是取消。空白处点击没有反应。
/// 呼号中键（Strip_Extend）在原位弹出展开的进程单，由窗口负责（ExtendRequested）。
/// </summary>
internal sealed class StripCard : Control
{
    /// <summary>斜放时右移的距离（vatSys Strip.CockedMarg）。</summary>
    private const double CockedOffset = 40;
    /// <summary>应答机与指配编码不符时在呼号上方加一行提示的高度。</summary>
    private const double BannerHeight = 14;

    private sealed record Hit(Rect Area, StripLayoutTemplate.Cell Cell, CustomStripItem? Custom,
        MMI.ClickspotTypes Left, MMI.ClickspotTypes Middle, MMI.ClickspotTypes Right);

    private readonly Track _track;
    private readonly StripCard? _source;
    private StripLayoutTemplate _layout;
    private readonly List<Hit> _hits = [];
    private Rect? _depressed, _hover;
    private double _banner, _scale = 1, _available;
    private static Typeface? _font, _bold;

    private static Typeface Font => _font ??= new Typeface(CrcToolWindow.Mono);
    private static Typeface Bold => _bold ??= new Typeface(CrcToolWindow.Mono, FontStyle.Normal, FontWeight.SemiBold);

    /// <summary>source 不为空时是从那张进程单弹出的展开版，菜单和窗口以原来那张定位。</summary>
    public StripCard(Track track, StripCard? source = null)
    {
        _track = track;
        _source = source;
        _layout = StripLayoutTemplate.Get(source != null);
        HorizontalAlignment = HorizontalAlignment.Left;
        Resize();
    }

    public Track Track => _track;
    public bool IsDepressed => _depressed != null;
    /// <summary>最近一次点击的屏幕位置（移交窗口在这里打开）。</summary>
    public PixelPoint PointerScreenPosition { get; private set; }
    /// <summary>呼号中键：展开；在展开的进程单上则是收起。</summary>
    public event Action<StripCard>? ExtendRequested;
    /// <summary>松开鼠标（按住期间窗口暂停重排）。</summary>
    public event Action? Released;

    public double Scale
    {
        get => _scale;
        set { if (_scale != value) { _scale = value; Resize(); } }
    }

    /// <summary>可用宽度（窗口像素）：比布局宽时伸展占满；0 = 布局原宽。</summary>
    public double AvailableWidth
    {
        get => _available;
        set { if (_available != value) { _available = value; Resize(); } }
    }

    /// <summary>提示行占的高度（展开的进程单与原来的对齐用）。</summary>
    private void Resize()
    {
        _banner = SquawkWarning(_track.GetFDR()) == null ? 0 : BannerHeight;
        double offset = _source == null && StripBoard.IsCocked(_track) ? CockedOffset * _scale : 0;
        _layout = StripLayoutTemplate.Get(_source != null, (_available - offset) / _scale - 2);
        Width = (_layout.Size.Width + 2) * _scale;
        Height = (_layout.Size.Height + 2 + _banner) * _scale;
        Margin = new Thickness(offset, 0, 0, 0);
        InvalidateVisual();
    }

    /// <summary>机组应答机与指配编码不同时返回提示文字（应答机应为 xxxx）。</summary>
    private string? SquawkWarning(FDP2.FDR? fdr)
    {
        if (fdr is not { AssignedSSRCode: > 0 } || _track.GetRadarTrack() is not { } r || r.ActualAircraft.TransponderCode < 0) return null;
        if (r.ActualAircraft.TransponderCode == fdr.AssignedSSRCode) return null;
        string Code(int c) => Convert.ToString(c, 8).PadLeft(4, '0');
        return $"应答机应为 {Code(fdr.AssignedSSRCode)}（现 {Code(r.ActualAircraft.TransponderCode)}）";
    }

    /// <summary>状态色：航迹状态对应的主题色；插件给航迹指定了颜色时用插件的。</summary>
    private IBrush StateBrush() =>
        Plugins.GetCustomTrackColour(true, _track) is { } c ? new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B)) : StripTheme.State(_track.State);

    /// <summary>布局里写的颜色标识换成主题色；State / Default、自定义颜色名和没有对应含义的用 fallback。</summary>
    private static IBrush? Colour(XElement? colours, string key, IBrush? fallback) =>
        Enum.TryParse((string?)colours?.Attribute(key), out Colours.Identities id) ? StripTheme.Identity(id) ?? fallback : fallback;

    private static IBrush? PluginColour(Colours.Identities id, CustomColour? rgb, IBrush? fallback, IBrush state) => id switch
    {
        Colours.Identities.State => state,
        Colours.Identities.Custom when rgb != null => new SolidColorBrush(Color.FromArgb(rgb.A, rgb.R, rgb.G, rgb.B)),
        _ => StripTheme.Identity(id) ?? fallback
    };

    /// <summary>进程单上的航路点：最近飞过的一个点起（vatSys 从最后飞过的点开始列），带预计时间。</summary>
    private List<(string Name, Coordinate? Location, DateTime? Eto)> RoutePoints(FDP2.FDR fdr)
    {
        var points = RouteParser.Points(fdr);
        // 导航数据里一个点都没有时按航路文字列出
        if (points.Count == 0)
            return fdr.Route.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('/')[0]).Where(p => p != "DCT")
                .Select(p => (p, (Coordinate?)null, (DateTime?)null)).ToList();
        var result = new List<(string, Coordinate?, DateTime?)>();
        if (_track.GetRadarTrack() is { OnGround: false, LatLong: { } here } radar)
        {
            int next = RouteParser.NextPoint(points, here);
            if (next > 0) result.Add((points[next - 1].Name, points[next - 1].Location, null)); // 已飞过，没有记录实际时间
            double distance = 0;
            for (int i = next; i < points.Count; i++)
            {
                distance += Conversions.CalculateDistance(here, points[i].Location);
                here = points[i].Location;
                result.Add((points[i].Name, here, radar.GroundSpeed > 30 ? DateTime.UtcNow.AddHours(distance / radar.GroundSpeed) : null));
            }
            return result;
        }
        // 未起飞：从预计起飞时间按计划真空速推算
        double flown = 0;
        for (int i = 0; i < points.Count; i++)
        {
            if (i > 0) flown += Conversions.CalculateDistance(points[i - 1].Location, points[i].Location);
            var off = fdr.ATD != DateTime.MaxValue ? fdr.ATD : fdr.ETD;
            result.Add((points[i].Name, points[i].Location, off != default && fdr.TAS > 30 ? off.AddHours(flown / fdr.TAS) : null));
        }
        return result;
    }

    private static double Advance(char c, double width) => c >= 0x2E80 ? width * 2 : width; // 中文占两格

    /// <summary>逐字按定宽画（vatSys DrawCharacters）。</summary>
    private static void DrawCharacters(DrawingContext ctx, string text, Point at, bool large, bool bold, IBrush brush)
    {
        double width = large ? StripLayoutTemplate.LargeCharWidth : StripLayoutTemplate.CharWidth;
        double height = large ? StripLayoutTemplate.LargeCharHeight : StripLayoutTemplate.CharHeight;
        double x = at.X;
        foreach (char c in text)
        {
            double advance = Advance(c, width);
            if (c != ' ')
            {
                var glyph = new FormattedText(c.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? Bold : Font, large ? 16 : 13, brush);
                ctx.DrawText(glyph, new Point(x + (advance - glyph.Width) / 2, at.Y + (height - glyph.Height) / 2));
            }
            x += advance;
        }
    }

    private static MMI.ClickspotTypes Spot(XElement item, string button, MMI.ClickspotTypes fallback = MMI.ClickspotTypes.Null) =>
        Enum.TryParse((string?)item.Attribute(button + "Click"), out MMI.ClickspotTypes spot) && spot != MMI.ClickspotTypes.Null ? spot : fallback;

    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        _hits.Clear();
        // 没有画到的地方也要能收到鼠标事件（滚轮、松开）
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_track.GetFDR() is not { } fdr) return;
        var warning = SquawkWarning(fdr);
        if ((warning == null) != (_banner == 0)) Avalonia.Threading.Dispatcher.UIThread.Post(Resize);
        using var scale = ctx.PushTransform(Matrix.CreateTranslation(1, 1 + _banner) * Matrix.CreateScale(_scale, _scale));
        var state = StateBrush();
        bool selected = MMI.SelectedTrack == _track;
        // 卡片：圆角、1 像素细线；分栏之间只画分隔线（线落在半像素上才清晰）
        var card = new RoundedRect(new Rect(0.5, 0.5, _layout.Size.Width, _layout.Size.Height), StripTheme.Radius);
        ctx.DrawRectangle(StripTheme.Back, null, card);
        if (selected) ctx.DrawRectangle(StripTheme.Selected, null, card);
        using (ctx.PushClip(card))
        {
            foreach (var section in _layout.Sections)
            {
                var bounds = section.Bounds.Translate(new Vector(0.5, 0.5));
                if (Colour(section.Colours, "BackColour", null) is { } back) ctx.FillRectangle(back, section.Bounds);
                DrawBorder(ctx, bounds, section.Border, StripTheme.Line);
            }
            ctx.FillRectangle(state, new Rect(0, 0, 3, _layout.Size.Height + 1)); // 左侧状态色条
        }
        var route = RoutePoints(fdr);
        foreach (var cell in _layout.Cells)
        {
            var item = cell.Item;
            var type = (string?)item.Attribute("Type") ?? "";
            IBrush fg = Colour(cell.Colours, "Colour", type is "DesignationArea" or "Callsign" or "CFL" ? state
                : StripTheme.IsSecondary(type) ? StripTheme.Muted : StripTheme.Text)!;
            IBrush? bg = Colour(cell.Colours, "BackColour", null);
            IBrush border = Colour(cell.Colours, "BorderColour", StripTheme.FieldLine)!;
            Enum.TryParse(((string?)item.Attribute("Border"))?.Replace(' ', ','), out BorderFlags flags);
            if (type == "DesignationArea")
            {
                _hits.Add(new(cell.Bounds, cell, null, MMI.ClickspotTypes.Strip_Select, MMI.ClickspotTypes.Strip_Delete, MMI.ClickspotTypes.Strip_Cock));
                DrawArrow(ctx, cell.Bounds, fg, fdr);
                continue;
            }
            if (type == "") // StripSeparatorItem
            {
                if (bg != null) ctx.FillRectangle(bg, cell.Bounds);
                DrawBorder(ctx, cell.Bounds, flags, border);
                continue;
            }
            string? value = Value(type, fdr, route, item);
            CustomStripItem? custom = null;
            var plugin = MMI.ClickspotTypes.Null;
            // 自带的无线电呼号表优先，表里没有的再问插件
            if (type == "STRIPCALLSIGN_TELEPHONY" && Telephony.For(fdr.Callsign) is { Length: > 0 } telephony) value = telephony;
            if (value == null && (custom = Plugins.GetCustomStripItem(type, _track, fdr, _track.GetRadarTrack())) != null)
            {
                value = custom.Text;
                fg = PluginColour(custom.ForeColourIdentity, custom.CustomForeColour, fg, state)!;
                bg = PluginColour(custom.BackColourIdentity, custom.CustomBackColour, bg, state);
                border = PluginColour(custom.BorderColourIdentity, custom.CustomBorderColour, border, state)!;
                flags = custom.Border;
                plugin = MMI.ClickspotTypes.Label_Custom_Item;
            }
            value ??= type switch { "LABEL_ITEM_CFL_METRIC" => Metric(Math.Max(fdr.CFLLower, fdr.CFLUpper)),
                "LABEL_ITEM_RFL_METRIC" => Metric(fdr.RFL), _ => "" };
            bool large = StripLayoutTemplate.IsLarge(item);
            int max = StripLayoutTemplate.Number(item, "MaxLength", 0);
            // 文字栏伸展后多显示一些
            if (max > 0 && StripLayoutTemplate.IsFreeText(type))
                max = Math.Max(max, (int)(cell.Bounds.Width / (large ? StripLayoutTemplate.LargeCharWidth : StripLayoutTemplate.CharWidth)));
            if (max > 0 && value.Length > max) value = value[..(max - 1)] + (type == "Point" ? "+" : "*");
            // 有文字时底色和边框只围住文字；点击区域是整格，文字更长时加宽（vatSys PaintStripItem）
            Rect box = cell.Bounds, area = cell.Bounds;
            if (value.Length > 0)
            {
                box = new Rect(cell.Bounds.TopLeft, new Size(value.Sum(c => Advance(c, large ? StripLayoutTemplate.LargeCharWidth : StripLayoutTemplate.CharWidth)),
                    large ? StripLayoutTemplate.LargeCharHeight : StripLayoutTemplate.CharHeight));
                area = area.WithWidth(Math.Max(area.Width, box.Width));
            }
            if (bg != null) ctx.DrawRectangle(bg, null, box, 2, 2);
            // 指向和按下的是整个可点区域
            if (_depressed == area) ctx.DrawRectangle(StripTheme.Pressed, null, area.Inflate(new Thickness(2, 1)), 3, 3);
            else if (_hover == area) ctx.DrawRectangle(StripTheme.Hover, null, area.Inflate(new Thickness(2, 1)), 3, 3);
            DrawCharacters(ctx, value, cell.Bounds.TopLeft, large, large || type is "Callsign" or "CFL", fg);
            DrawBorder(ctx, box, flags, border);
            var hit = new Hit(area, cell, custom, Spot(item, "Left", plugin), Spot(item, "Middle", plugin), Spot(item, "Right", plugin));
            if (hit.Left != MMI.ClickspotTypes.Null || hit.Middle != MMI.ClickspotTypes.Null || hit.Right != MMI.ClickspotTypes.Null) _hits.Add(hit);
        }
        ctx.DrawRectangle(null, new Pen(selected ? StripTheme.SelectedLine : StripTheme.CardLine), card);
        if (warning != null)
        {
            var text = new FormattedText(Lang.T(warning), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 11, StripTheme.OnWarning);
            double x = _layout.Cells.FirstOrDefault(c => (string?)c.Item.Attribute("Type") == "Callsign")?.Bounds.X ?? 0;
            ctx.DrawRectangle(StripTheme.Warning, null, new Rect(x, -_banner - 1, text.Width + 8, _banner), 3, 3);
            ctx.DrawText(text, new Point(x + 4, -_banner - 1 + (_banner - text.Height) / 2));
        }
    }

    /// <summary>飞行方向箭头；还没有位置或未激活时为菱形；选中时实心（vatSys PaintDirectionIndicator）。</summary>
    private void DrawArrow(DrawingContext ctx, Rect r, IBrush brush, FDP2.FDR fdr)
    {
        var c = r.Center;
        double? track = _track.GetRadarTrack() is { } radar && fdr.State >= FDP2.FDR.FDRStates.STATE_COORDINATED ? radar.Heading : null;
        const double w = 9;
        Point[] pts = track switch
        {
            null => [new(c.X, c.Y - w), new(c.X + w, c.Y), new(c.X, c.Y + w), new(c.X - w, c.Y)],
            > 45 and < 125 => [new(c.X - w, c.Y - w), new(c.X + w, c.Y), new(c.X - w, c.Y + w)],
            >= 125 and <= 225 => [new(c.X - w, c.Y - w), new(c.X, c.Y + w), new(c.X + w, c.Y - w)],
            > 225 and < 315 => [new(c.X + w, c.Y - w), new(c.X - w, c.Y), new(c.X + w, c.Y + w)],
            _ => [new(c.X - w, c.Y + w), new(c.X, c.Y - w), new(c.X + w, c.Y + w)]
        };
        var geo = new PolylineGeometry(pts, true);
        if (MMI.SelectedTrack == _track) ctx.DrawGeometry(brush, null, geo);
        else ctx.DrawGeometry(null, new Pen(brush, 1.5, lineJoin: PenLineJoin.Round), geo);
    }

    private static void DrawBorder(DrawingContext ctx, Rect r, BorderFlags flags, IBrush brush)
    {
        if (flags == BorderFlags.None) return;
        var pen = new Pen(brush);
        if (flags == BorderFlags.All) { ctx.DrawRectangle(null, pen, r); return; }
        if (flags.HasFlag(BorderFlags.Top)) ctx.DrawLine(pen, r.TopLeft, r.TopRight);
        if (flags.HasFlag(BorderFlags.Bottom)) ctx.DrawLine(pen, r.BottomLeft, r.BottomRight);
        if (flags.HasFlag(BorderFlags.Left)) ctx.DrawLine(pen, r.TopLeft, r.BottomLeft);
        if (flags.HasFlag(BorderFlags.Right)) ctx.DrawLine(pen, r.TopRight, r.BottomRight);
    }
    private static string Metric(int feet) => feet < 0 ? "" : Math.Round(feet * .3048 / 10).ToString("000") + "0";
    private static string Time(DateTime value) => value == default || value == DateTime.MaxValue ? "" : value.ToString("HHmm");
    private string? Value(string type, FDP2.FDR f, List<(string Name, Coordinate? Location, DateTime? Eto)> route, XElement item) => type switch
    {
        "Callsign" => f.Callsign, "AircraftType" => f.AircraftType, "Departure" => f.DepAirport, "Destination" => f.DesAirport,
        "FlightRules" => f.FlightRules == "I" ? "" : f.FlightRules, "TAS" => f.TAS > 0 ? $"N{f.TAS:0000}" : "",
        "CPDLCStatus" => f.ReceiveOnly ? "-" : f.TextOnly ? "+" : "",
        "AssignedSSR" => f.AssignedSSRCode >= 0 ? Convert.ToString(f.AssignedSSRCode, 8).PadLeft(4, '0') : "",
        "CFL" => f.CFLLower != -1 ? "BLK" : f.CFLString, "RFL" => f.RFL >= 0 ? (f.RFL / 100).ToString("000") : "",
        "ETD" => f.ATD != DateTime.MaxValue ? Time(f.ATD) : Time(f.ETD),
        "ETA" => route.Count > 0 && route[^1].Eto is { } eta ? Time(eta) : f.ETD != default && f.EET > TimeSpan.Zero ? Time(f.ETD + f.EET) : "",
        "LabelData" => f.LabelOpData, "OtherInfo" => f.Remarks,
        "GlobalOpsInfo" => f.GlobalOpData, "LocalOpsInfo" => f.LocalOpData, "ATD" => Time(f.ATD),
        "PRL" => f.PRL >= 0 ? (f.PRL / 100).ToString("000") : "",
        "WakeTurbCategory" => f.AircraftWake,
        "Runway" => f.RunwayString, "SIDSTAR" => f.SIDSTARString,
        "Point" => PointOf(item, route)?.Name ?? "",
        "ETOP" => PointOf(item, route)?.Eto is { } eto ? Time(eto) : "",
        "PDCStatus" => f.ATD != DateTime.MaxValue ? "" : f.PDCAcknowledged ? "✓" : f.PDCSent ? "→" : "",
        "FDRState" => f.State switch
        {
            FDP2.FDR.FDRStates.STATE_CONTROLLED => "CONT", FDP2.FDR.FDRStates.STATE_COORDINATED => "COOR",
            FDP2.FDR.FDRStates.STATE_HANDOVER_FIRST or FDP2.FDR.FDRStates.STATE_HANDOVER => "HND",
            FDP2.FDR.FDRStates.STATE_SUSPENDED => "SUSP", FDP2.FDR.FDRStates.STATE_UNCONTROLLED => "UCTL",
            FDP2.FDR.FDRStates.STATE_PREACTIVE => "PREA", _ => ""
        },
        "ControllingSector" => f.ControllingSector?.Name ?? _track.TrackingController,
        _ => null
    };

    private static (string Name, Coordinate? Location, DateTime? Eto)? PointOf(XElement item, List<(string Name, Coordinate? Location, DateTime? Eto)> route)
    {
        int index = StripLayoutTemplate.Number(item, "PointIndex", 0);
        return index < route.Count ? route[index] : null;
    }

    // ---------------------------------------------------------------- 鼠标

    private Hit? HitAt(Point p)
    {
        var local = new Point(p.X / _scale - 1, p.Y / _scale - 1 - _banner);
        return _hits.FirstOrDefault(h => h.Area.Contains(local));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Depress(e.GetPosition(this));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetCurrentPoint(this).Properties;
        if (p.IsLeftButtonPressed || p.IsMiddleButtonPressed || p.IsRightButtonPressed) Depress(e.GetPosition(this));
        else SetHover(HitAt(e.GetPosition(this))?.Area);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(null);
    }

    private void SetHover(Rect? area)
    {
        if (_hover == area) return;
        _hover = area;
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Undepress();
    }

    private void Depress(Point p)
    {
        if (HitAt(p)?.Area is not { } area || area == _depressed) return;
        _depressed = area;
        InvalidateVisual();
    }

    private void Undepress()
    {
        if (_depressed == null) return;
        _depressed = null;
        InvalidateVisual();
        Released?.Invoke();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var at = e.GetPosition(this);
        var hit = HitAt(at);
        Undepress();
        if (hit == null) return;
        CustomLabelItemMouseButton button;
        MMI.ClickspotTypes spot;
        switch (e.InitialPressMouseButton)
        {
            case MouseButton.Left: (button, spot) = (CustomLabelItemMouseButton.Left, hit.Left); break;
            case MouseButton.Middle: (button, spot) = (CustomLabelItemMouseButton.Middle, hit.Middle); break;
            case MouseButton.Right: (button, spot) = (CustomLabelItemMouseButton.Right, hit.Right); break;
            default: return;
        }
        e.Handled = true;
        var screen = this.PointToScreen(at);
        var anchor = _source ?? this;
        anchor.PointerScreenPosition = PointerScreenPosition = screen;
        if (hit.Custom is { OnMouseClick: { } click } custom)
        {
            // vatSys 的 CustomStripItem 回调签名也接收 CustomLabelItem。
            var label = new CustomLabelItem { Type = custom.Type, Text = custom.Text, Border = custom.Border,
                ForeColourIdentity = custom.ForeColourIdentity, CustomForeColour = custom.CustomForeColour,
                BackColourIdentity = custom.BackColourIdentity, CustomBackColour = custom.CustomBackColour,
                BorderColourIdentity = custom.BorderColourIdentity, CustomBorderColour = custom.CustomBorderColour };
            LabelClick.Set(anchor, screen);
            var args = new CustomLabelItemMouseClickEventArgs(button, spot, label, _track);
            try { click(args); } catch (Exception ex) { Errors.Add(ex, "进程单插件"); }
            if (args.Handled) return;
        }
        // 字段在 anchor 里的位置（就地输入框用）
        var area = hit.Area.Translate(new Vector(1, 1 + _banner));
        var field = new Rect(anchor.PointToClient(this.PointToScreen(area.TopLeft * _scale)), area.Size * _scale);
        Act(anchor, spot, button, hit.Cell, screen, field);
    }

    private void Act(StripCard anchor, MMI.ClickspotTypes spot, CustomLabelItemMouseButton button, StripLayoutTemplate.Cell cell, PixelPoint screen, Rect field)
    {
        var fdr = _track.GetFDR();
        switch (spot)
        {
            case MMI.ClickspotTypes.Null: break;
            case MMI.ClickspotTypes.Strip_Select: MMI.SelectOrDeselectTrack(_track); break;
            case MMI.ClickspotTypes.Strip_Extend: ExtendRequested?.Invoke(this); break;
            case MMI.ClickspotTypes.Strip_Cock:
                StripBoard.ToggleCocked(_track);
                anchor.Resize();
                break;
            case MMI.ClickspotTypes.Strip_Delete:
                // vatSys：确认后隐藏（窗口 → 进程单 → 恢复隐藏的进程单）；在展开的进程单上先收起
                if (_source != null) ExtendRequested?.Invoke(this);
                if (TopLevel.GetTopLevel(anchor) is Window owner) _ = ConfirmHide(owner, fdr?.Callsign ?? _track.Callsign);
                break;
            case MMI.ClickspotTypes.Strip_Controller:
                // vatSys：左键移交窗口，右键显示管制扇区名称与呼号
                if (button == CustomLabelItemMouseButton.Left) TagMenus.OpenHandoff(anchor, _track);
                else if (button == CustomLabelItemMouseButton.Right)
                    TagMenus.ShowInfo(anchor, fdr?.ControllingSector?.Name ?? "", fdr?.ControllingSector?.Callsign ?? _track.TrackingController);
                break;
            case MMI.ClickspotTypes.Strip_SIDSTAR_Expand: TagMenus.ShowInfo(anchor, null, fdr?.SIDSTARString ?? ""); break;
            case MMI.ClickspotTypes.Strip_CFL_Expand: TagMenus.ShowInfo(anchor, null, fdr?.CFLString ?? ""); break;
            case MMI.ClickspotTypes.Strip_Point_Expand:
                if (fdr != null && PointOf(cell.Item, RoutePoints(fdr)) is { Location: { } location } point)
                    TagMenus.ShowInfo(anchor, point.Name, Conversions.ConvertToReadableLatLongDDDMMSS(location));
                break;
            case MMI.ClickspotTypes.Label_NewCFL_Toggle: _track.NewCFL = !_track.NewCFL; MMI.RequestRedraw(); break;
            case MMI.ClickspotTypes.Strip_PDC_Acknowledge:
                if (fdr != null) { fdr.PDCAcknowledged = !fdr.PDCAcknowledged; InvalidateVisual(); }
                break;
            case MMI.ClickspotTypes.Strip_PDC_Editor: if (fdr != null) TagMenus.Host(anchor)?.OpenWindowByName("MessageEditorWindow"); break;
            default:
                // 呼号 → 航空器菜单，CFL / PRL / 跑道 / SAR / 指配编码 / 操作信息… → 对应菜单
                TagMenus.Run(anchor, screen, _track, spot, false, field, fromAsd: false);
                break;
        }
    }

    private async Task ConfirmHide(Window owner, string callsign)
    {
        if (await GenericConfirmationWindow.Show(owner, "确认", $"隐藏 {callsign} 的进程单？")) StripBoard.Hide(_track);
    }
}
