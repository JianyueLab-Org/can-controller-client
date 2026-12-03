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

internal sealed class StripCard : Control
{
    private readonly Track _track;
    private readonly Dictionary<StripLayoutTemplate.Cell, CustomStripItem> _custom = [];
    private StripLayoutTemplate _layout = StripLayoutTemplate.Get(false);
    private bool _extended;
    private bool _cocked;
    private static readonly Typeface Font = new("Consolas, DejaVu Sans Mono, monospace");
    public StripCard(Track track)
    {
        _track = track;
        HorizontalAlignment = HorizontalAlignment.Left;
        Resize();
    }
    /// <summary>应答机与指配编码不符时在呼号上方加一行提示的高度。</summary>
    private const double BannerHeight = 13;
    private double _banner;

    private void Resize()
    {
        _banner = SquawkWarning(_track.GetFDR()) == null ? 0 : BannerHeight;
        Width = _layout.Size.Width + 2;
        Height = _layout.Size.Height + 2 + _banner;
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

    /// <summary>vatSys StripPanelDX.SelectBrush：按航迹状态（插件可改航迹颜色）。</summary>
    private IBrush StateBrush()
    {
        if (Plugins.GetCustomTrackColour(true, _track) is { } c) return new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B));
        return Brush(Colours.GetColour(_track.State switch
        {
            MMI.HMIStates.Preactive => Colours.Identities.Preactive,
            MMI.HMIStates.Announced => Colours.Identities.Announced,
            MMI.HMIStates.HandoverIn or MMI.HMIStates.HandoverOut => Colours.Identities.Handover,
            MMI.HMIStates.Jurisdiction => Colours.Identities.Jurisdiction,
            MMI.HMIStates.PostJurisdiction => Colours.Identities.PostJurisdiction,
            MMI.HMIStates.GhostJurisdiction => Colours.Identities.GhostJurisdiction,
            _ => Colours.Identities.NonJurisdiction
        }));
    }
    private static SolidColorBrush Brush(System.Drawing.Color c) => new(Color.FromArgb(c.A, c.R, c.G, c.B));

    /// <summary>vatSys 的颜色属性：State / Default / 缺省用 fallback，其余为颜色标识或自定义颜色名。</summary>
    private static IBrush Colour(XElement? colours, string key, Colours.Identities fallback)
    {
        var name = (string?)colours?.Attribute(key);
        if (string.IsNullOrEmpty(name) || name is "State" or "Default") return Brush(Colours.GetColour(fallback));
        if (Colours.CustomColourExists(name)) return Brush(Colours.GetCustomColour(name));
        return Enum.TryParse(name, out Colours.Identities id) && id is not (Colours.Identities.Custom) ? Brush(Colours.GetColour(id)) : Brush(Colours.GetColour(fallback));
    }

    private IBrush PluginColour(Colours.Identities id, CustomColour? rgb, IBrush fallback, IBrush state) => id switch
    {
        Colours.Identities.Default => fallback,
        Colours.Identities.State => state,
        Colours.Identities.Custom => rgb == null ? fallback : new SolidColorBrush(Color.FromArgb(rgb.A, rgb.R, rgb.G, rgb.B)),
        _ => Brush(Colours.GetColour(id))
    };

    private static bool Same(IBrush a, IBrush b) => a is ISolidColorBrush x && b is ISolidColorBrush y && x.Color == y.Color;

    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        if (_track.GetFDR() is not { } fdr) return;
        var warning = SquawkWarning(fdr);
        if ((warning == null) != (_banner == 0)) Avalonia.Threading.Dispatcher.UIThread.Post(Resize);
        var state = StateBrush();
        var cellsOrigin = new Point(1, 1 + _banner);
        var shift = ctx.PushTransform(Matrix.CreateTranslation(cellsOrigin.X, cellsOrigin.Y));
        // 分栏：背景、边框都按分栏颜色（vatSys PaintStripLayoutSection：边框用前景色）
        IBrush stripFg = Brush(Colours.GetColour(Colours.Identities.StripText));
        foreach (var section in _layout.Sections)
        {
            var fg = Colour(section.Colours, "Colour", Colours.Identities.StripText);
            ctx.FillRectangle(Colour(section.Colours, "BackColour", Colours.Identities.StripBackground), section.Bounds);
            DrawBorder(ctx, section.Bounds, section.Border, fg, 1);
            if (section == _layout.Sections[0]) stripFg = fg;
        }
        string[] points = fdr.Route.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _custom.Clear();
        foreach (var cell in _layout.Cells)
        {
            var item = cell.Item;
            var type = (string?)item.Attribute("Type") ?? "";
            if (type == "") continue;
            var sectionFg = Colour(cell.SectionColours, "Colour", Colours.Identities.StripText);
            var sectionBg = Colour(cell.SectionColours, "BackColour", Colours.Identities.StripBackground);
            IBrush fg, bg, border;
            if (cell.ItemColours != null)
            {
                fg = Colour(cell.ItemColours, "Colour", Colours.Identities.StripText);
                bg = Colour(cell.ItemColours, "BackColour", Colours.Identities.StripBackground);
                border = Colour(cell.ItemColours, "BorderColour", Colours.Identities.StripText);
            }
            else
            {
                fg = type is "DesignationArea" or "Callsign" or "CFL" ? state : sectionFg;
                bg = sectionBg;
                border = sectionFg;
            }
            Enum.TryParse(((string?)item.Attribute("Border"))?.Replace(' ', ','), out BorderFlags flags);
            if (type == "DesignationArea")
            {
                if (!Same(bg, sectionBg)) ctx.FillRectangle(bg, cell.Bounds);
                DrawArrow(ctx, cell.Bounds, fg);
                DrawBorder(ctx, cell.Bounds, flags, border, 1);
                continue;
            }
            string? value = Value(type, fdr, points, item);
            if (value == null && Plugins.GetCustomStripItem(type, _track, fdr, _track.GetRadarTrack()) is { } custom)
            {
                _custom[cell] = custom;
                value = custom.Text;
                fg = PluginColour(custom.ForeColourIdentity, custom.CustomForeColour, fg, state);
                bg = PluginColour(custom.BackColourIdentity, custom.CustomBackColour, bg, state);
                border = PluginColour(custom.BorderColourIdentity, custom.CustomBorderColour, border, state);
                flags = custom.Border;
            }
            value ??= type switch { "LABEL_ITEM_CFL_METRIC" => Metric(Math.Max(fdr.CFLLower, fdr.CFLUpper)),
                "LABEL_ITEM_RFL_METRIC" => Metric(fdr.RFL), _ => "" };
            int max = StripLayoutTemplate.Number(item, "MaxLength", 0);
            if (max > 0 && value.Length > max) value = value[..(max - 1)] + (type == "Point" ? "+" : "*");
            FormattedText? text = value.Length == 0 ? null : new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font,
                (string?)item.Attribute("FontSize") is "Large" or "XtraLarge" ? 13 : 11, fg);
            // vatSys：有文字时底色和边框只围住文字
            var area = text == null ? cell.Bounds
                : new Rect(cell.Bounds.X, cell.Bounds.Y, Math.Max(text.Width + 2, 1), cell.Bounds.Height);
            if (!Same(bg, sectionBg)) ctx.FillRectangle(bg, area);
            DrawBorder(ctx, area, flags, border, 1);
            if (text != null) ctx.DrawText(text, new Point(cell.Bounds.X + 1, cell.Bounds.Y + (cell.Bounds.Height - text.Height) / 2));
        }
        // 外框 2 像素：选中时为状态色（vatSys PaintStrip）
        ctx.DrawRectangle(null, new Pen(MMI.SelectedTrack == _track ? state : stripFg, 2), new Rect(_layout.Size));
        shift.Dispose();
        if (warning != null)
        {
            var callsign = _layout.Cells.FirstOrDefault(c => (string?)c.Item.Attribute("Type") == "Callsign");
            var warn = Brush(Colours.GetColour(Colours.Identities.Warning));
            var text = new FormattedText(warning, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 10,
                Brush(Colours.GetColour(Colours.Identities.StripBackground)));
            var x = 1 + (callsign?.Bounds.X ?? 0);
            ctx.FillRectangle(warn, new Rect(x, 0, text.Width + 6, _banner));
            ctx.DrawText(text, new Point(x + 3, (_banner - text.Height) / 2));
        }
    }

    private void DrawArrow(DrawingContext ctx, Rect r, IBrush brush)
    {
        string dir = _layout.Arrow == "Direction" && _track.GetRadarTrack() is { } radar ? (radar.Heading < 180 ? "Right" : "Left") : _layout.Arrow;
        var c = r.Center;
        double w = Math.Min(r.Width, r.Height) * 0.35;
        Point[] pts = dir switch
        {
            "Right" => [new(c.X - w, c.Y - w), new(c.X + w, c.Y), new(c.X - w, c.Y + w)],
            "Left" => [new(c.X + w, c.Y - w), new(c.X - w, c.Y), new(c.X + w, c.Y + w)],
            "Up" => [new(c.X - w, c.Y + w), new(c.X, c.Y - w), new(c.X + w, c.Y + w)],
            "Down" => [new(c.X - w, c.Y - w), new(c.X, c.Y + w), new(c.X + w, c.Y - w)],
            _ => []
        };
        if (pts.Length == 0) return;
        var geo = new PolylineGeometry(pts, true);
        // 选中时实心（vatSys：选中航迹的箭头填充）
        if (MMI.SelectedTrack == _track) ctx.DrawGeometry(brush, null, geo);
        else ctx.DrawGeometry(null, new Pen(brush, 1), geo);
    }

    private static void DrawBorder(DrawingContext ctx, Rect r, BorderFlags flags, IBrush brush, double width)
    {
        if (flags == BorderFlags.None) return;
        var pen = new Pen(brush, width);
        if (flags == BorderFlags.All) { ctx.DrawRectangle(null, pen, r); return; }
        if (flags.HasFlag(BorderFlags.Top)) ctx.DrawLine(pen, r.TopLeft, r.TopRight);
        if (flags.HasFlag(BorderFlags.Bottom)) ctx.DrawLine(pen, r.BottomLeft, r.BottomRight);
        if (flags.HasFlag(BorderFlags.Left)) ctx.DrawLine(pen, r.TopLeft, r.BottomLeft);
        if (flags.HasFlag(BorderFlags.Right)) ctx.DrawLine(pen, r.TopRight, r.BottomRight);
    }
    private static string Metric(int feet) => feet < 0 ? "" : Math.Round(feet * .3048 / 10).ToString("000") + "0";
    private static string Time(DateTime value) => value == default || value == DateTime.MaxValue ? "" : value.ToString("HHmm");
    private string? Value(string type, FDP2.FDR f, string[] route, XElement item) => type switch
    {
        "Callsign" => f.Callsign, "AircraftType" => f.AircraftType, "Departure" => f.DepAirport, "Destination" => f.DesAirport,
        "FlightRules" => f.FlightRules == "I" ? "" : f.FlightRules, "TAS" => f.TAS > 0 ? $"N{f.TAS:0000}" : "",
        "AssignedSSR" => f.AssignedSSRCode >= 0 ? Convert.ToString(f.AssignedSSRCode, 8).PadLeft(4, '0') : "",
        "CFL" => f.CFLLower != -1 ? "BLK" : f.CFLString, "RFL" => f.RFL >= 0 ? (f.RFL / 100).ToString("000") : "",
        "ETD" => f.ATD != DateTime.MaxValue ? Time(f.ATD) : Time(f.ETD), "ETA" => f.ETD != default && f.EET > TimeSpan.Zero ? Time(f.ETD + f.EET) : "",
        "LabelData" => f.LabelOpData, "OtherInfo" => f.Remarks,
        "GlobalOpsInfo" => f.GlobalOpData, "LocalOpsInfo" => f.LocalOpData, "ATD" => Time(f.ATD),
        "PRL" => f.PRL >= 0 ? (f.PRL / 100).ToString("000") : "",
        "WakeTurbCategory" => f.AircraftWake,
        "Runway" => f.RunwayString, "SIDSTAR" => f.SIDSTARString,
        "Point" => route.ElementAtOrDefault(StripLayoutTemplate.Number(item, "PointIndex", 0)) ?? "",
        "FDRState" => StripBoard.Groups.FirstOrDefault(g => g.State == _track.State).Title ?? "",
        "ControllingSector" => f.ControllingSector?.Name ?? _track.TrackingController,
        _ => null
    };

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pos = e.GetCurrentPoint(this);
        var button = pos.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.MiddleButtonPressed => CustomLabelItemMouseButton.Middle,
            PointerUpdateKind.RightButtonPressed => CustomLabelItemMouseButton.Right,
            _ => CustomLabelItemMouseButton.Left
        };
        var local = pos.Position - new Point(1, 1 + _banner);
        var cell = _layout.Cells.FirstOrDefault(c => c.Bounds.Contains(local));
        Enum.TryParse((string?)cell?.Item.Attribute(button + "Click"), out MMI.ClickspotTypes spot);
        if (cell != null && _custom.TryGetValue(cell, out var custom) && custom.OnMouseClick != null)
        {
            // vatSys 的 CustomStripItem 回调签名也接收 CustomLabelItem。
            var label = new CustomLabelItem { Type = custom.Type, Text = custom.Text, Border = custom.Border,
                ForeColourIdentity = custom.ForeColourIdentity, CustomForeColour = custom.CustomForeColour,
                BackColourIdentity = custom.BackColourIdentity, CustomBackColour = custom.CustomBackColour,
                BorderColourIdentity = custom.BorderColourIdentity, CustomBorderColour = custom.CustomBorderColour };
            LabelClick.Set(this, this.PointToScreen(pos.Position));
            var args = new CustomLabelItemMouseClickEventArgs(button, spot, label, _track);
            try { custom.OnMouseClick(args); } catch (Exception ex) { Errors.Add(ex, "进程单插件"); }
            if (args.Handled) { e.Handled = true; return; }
        }
        var fdr0 = _track.GetFDR();
        var screen = this.PointToScreen(pos.Position);
        Rect? field = cell == null ? null : cell.Bounds.Translate(new Vector(1, 1 + _banner));
        switch (spot)
        {
            case MMI.ClickspotTypes.Strip_Controller:
                // vatSys：左键移交窗口，右键显示管制扇区名称与呼号
                if (button == CustomLabelItemMouseButton.Left) TagMenus.OpenHandoff(this, _track);
                else TagMenus.ShowInfo(this, fdr0?.ControllingSector?.Name ?? "", fdr0?.ControllingSector?.Callsign ?? _track.TrackingController);
                break;
            case MMI.ClickspotTypes.Strip_SIDSTAR_Expand:
                TagMenus.ShowInfo(this, null, fdr0?.SIDSTARString ?? ""); break;
            case MMI.ClickspotTypes.Strip_CFL_Expand:
                TagMenus.ShowInfo(this, null, fdr0?.CFLString ?? ""); break;
            case MMI.ClickspotTypes.Strip_Point_Expand:
            {
                var name = fdr0?.Route.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .ElementAtOrDefault(cell == null ? -1 : StripLayoutTemplate.Number(cell.Item, "PointIndex", 0));
                if (name != null && Airspace2.GetIntersection(name.Split('/')[0]) is { } point)
                    TagMenus.ShowInfo(this, point.Name, Conversions.ConvertToReadableLatLongDDDMMSS(point.LatLong));
                break;
            }
            case MMI.ClickspotTypes.Label_NewCFL_Toggle:
                _track.NewCFL = !_track.NewCFL; InvalidateVisual(); break;
            case MMI.ClickspotTypes.Strip_Delete:
                // vatSys：确认后隐藏（设置 → 进程单 → 恢复隐藏）
                if (TopLevel.GetTopLevel(this) is Window owner)
                    _ = ConfirmHide(owner, fdr0?.Callsign ?? _track.Callsign);
                break;
            case MMI.ClickspotTypes.Strip_Cock:
                _cocked = !_cocked; Margin = new Thickness(_cocked ? 18 : 0, 0, 0, 0); break;
            case MMI.ClickspotTypes.Strip_Extend:
                _extended = !_extended; _layout = StripLayoutTemplate.Get(_extended); Resize(); break;
            case MMI.ClickspotTypes.Strip_Select: MMI.SelectOrDeselectTrack(_track); break;
            default:
                // 与 vatSys StripPanelDX 相同：呼号 → 航空器菜单，CFL / PRL / 跑道 / SAR… → 对应菜单。
                if (spot == MMI.ClickspotTypes.Null || !TagMenus.Run(this, screen, _track, spot, false, field, fromAsd: false))
                    MMI.SelectOrDeselectTrack(_track);
                break;
        }
        e.Handled = true;
    }

    private async Task ConfirmHide(Window owner, string callsign)
    {
        if (await GenericConfirmationWindow.Show(owner, "确认", $"隐藏 {callsign} 的进程单？")) StripBoard.Hide(_track);
    }
}
