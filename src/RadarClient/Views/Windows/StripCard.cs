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
    private void Resize()
    {
        Width = _layout.Size.Width + 2;
        Height = _layout.Size.Height + 2;
        InvalidateVisual();
    }
    private Colours.Identities StateColour => _track.State switch
    {
        MMI.HMIStates.Jurisdiction => Colours.Identities.Jurisdiction,
        MMI.HMIStates.HandoverIn or MMI.HMIStates.HandoverOut => Colours.Identities.Handover,
        MMI.HMIStates.PostJurisdiction => Colours.Identities.PostJurisdiction,
        MMI.HMIStates.Preactive => Colours.Identities.Preactive,
        _ => Colours.Identities.Announced
    };
    private static SolidColorBrush Brush(System.Drawing.Color c) => new(Color.FromArgb(c.A, c.R, c.G, c.B));
    private IBrush Colour(XElement? palette, string key, Colours.Identities fallback)
    {
        var name = (string?)palette?.Attribute(key);
        if (name != null && Colours.CustomColourExists(name)) return Brush(Colours.GetCustomColour(name));
        if (!Enum.TryParse(name, out Colours.Identities id) || id == Colours.Identities.Default) id = fallback;
        return Brush(Colours.GetColour(id == Colours.Identities.State ? StateColour : id));
    }
    private IBrush PluginColour(Colours.Identities id, CustomColour? rgb, IBrush fallback) => id switch
    {
        Colours.Identities.Default => fallback,
        Colours.Identities.Custom => rgb == null ? fallback : new SolidColorBrush(Color.FromArgb(rgb.A, rgb.R, rgb.G, rgb.B)),
        _ => Brush(Colours.GetColour(id == Colours.Identities.State ? StateColour : id))
    };
    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        if (_track.GetFDR() is not { } fdr) return;
        ctx.FillRectangle(Brush(Colours.GetColour(Colours.Identities.StripBackground)), new Rect(Bounds.Size));
        foreach (var section in _layout.Sections)
        {
            ctx.FillRectangle(Colour(section.Colours, "BackColour", Colours.Identities.StripBackground), section.Bounds);
            DrawBorder(ctx, section.Bounds, section.Border, Colour(section.Colours, "BorderColour", Colours.Identities.StripText));
        }
        string[] points = fdr.Route.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _custom.Clear();
        foreach (var cell in _layout.Cells)
        {
            var item = cell.Item;
            var type = (string?)item.Attribute("Type") ?? "";
            if (type == "") continue;
            var fg = Colour(cell.Colours, "Colour", type is "DesignationArea" or "Callsign" or "CFL" ? StateColour : Colours.Identities.StripText);
            var border = Colour(cell.Colours, "BorderColour", Colours.Identities.StripText);
            Enum.TryParse(((string?)item.Attribute("Border"))?.Replace(' ', ','), out BorderFlags flags);
            string? value = Value(type, fdr, points, item);
            if (value == null && Plugins.GetCustomStripItem(type, _track, fdr, _track.GetRadarTrack()) is { } custom)
            {
                _custom[cell] = custom;
                value = custom.Text;
                fg = PluginColour(custom.ForeColourIdentity, custom.CustomForeColour, fg);
                if (custom.BackColourIdentity != Colours.Identities.Default)
                    ctx.FillRectangle(PluginColour(custom.BackColourIdentity, custom.CustomBackColour, Brushes.Transparent), cell.Bounds);
                flags = custom.Border;
                border = PluginColour(custom.BorderColourIdentity, custom.CustomBorderColour, border);
            }
            value ??= type switch { "LABEL_ITEM_CFL_METRIC" => Metric(Math.Max(fdr.CFLLower, fdr.CFLUpper)),
                "LABEL_ITEM_RFL_METRIC" => Metric(fdr.RFL), _ => "" };
            DrawBorder(ctx, cell.Bounds, flags, border);
            if (value.Length == 0) continue;
            int max = StripLayoutTemplate.Number(item, "MaxLength", 0);
            if (max > 0 && value.Length > max) value = value[..(max - 1)] + (type == "Point" ? "+" : "*");
            var text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font,
                (string?)item.Attribute("FontSize") is "Large" or "XtraLarge" ? 13 : 11, fg);
            ctx.DrawText(text, new Point(cell.Bounds.X + 1, cell.Bounds.Y + (cell.Bounds.Height - text.Height) / 2));
        }
        if (MMI.SelectedTrack == _track)
            ctx.DrawRectangle(null, new Pen(Brush(Colours.GetColour(Colours.Identities.HighlightedText)), 2), new Rect(_layout.Size));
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
    private string? Value(string type, FDP2.FDR f, string[] route, XElement item) => type switch
    {
        "Callsign" => f.Callsign, "AircraftType" => f.AircraftType, "Departure" => f.DepAirport, "Destination" => f.DesAirport,
        "FlightRules" => f.FlightRules == "I" ? "" : f.FlightRules, "TAS" => f.TAS > 0 ? $"N{f.TAS:0000}" : "",
        "AssignedSSR" => f.AssignedSSRCode >= 0 ? Convert.ToString(f.AssignedSSRCode, 8).PadLeft(4, '0') : "",
        "CFL" => f.CFLString, "RFL" => f.RFL >= 0 ? (f.RFL / 100).ToString("000") : "",
        "ETD" => Time(f.ETD), "ETA" => f.ETD != default && f.EET > TimeSpan.Zero ? Time(f.ETD + f.EET) : "",
        "LabelData" => f.LabelOpData, "OtherInfo" => f.Remarks,
        "PRL" => f.PRL >= 0 ? (f.PRL / 100).ToString("000") : "",
        "WakeTurbCategory" => f.AircraftWake,
        "Runway" => (f.ArrivalRunway ?? f.DepartureRunway)?.Name ?? "",
        "Point" => route.ElementAtOrDefault(StripLayoutTemplate.Number(item, "PointIndex", 0)) ?? "",
        "FDRState" => StripBoard.Groups.FirstOrDefault(g => g.State == _track.State).Title ?? "",
        "ControllingSector" => _track.TrackingController,
        "DesignationArea" => _layout.Arrow switch { "Right" => "→", "Left" => "←", "Up" => "↑", "Down" => "↓",
            "Direction" when _track.GetRadarTrack() is { } r => r.Heading < 180 ? "→" : "←", _ => "" },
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
        var cell = _layout.Cells.FirstOrDefault(c => c.Bounds.Contains(pos.Position));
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
        switch (spot)
        {
            case MMI.ClickspotTypes.Strip_Delete: StripBoard.Hide(_track); break;
            case MMI.ClickspotTypes.Strip_Cock:
                _cocked = !_cocked; Margin = new Thickness(_cocked ? 18 : 0, 0, 0, 0); break;
            case MMI.ClickspotTypes.Strip_Extend:
                _extended = !_extended; _layout = StripLayoutTemplate.Get(_extended); Resize(); break;
            case MMI.ClickspotTypes.Strip_Select: MMI.SelectOrDeselectTrack(_track); break;
            default:
                // 与 vatSys StripPanelDX 相同：呼号 → 航空器菜单，CFL / PRL / 跑道 / SAR… → 对应菜单。
                if (spot == MMI.ClickspotTypes.Null || !TagMenus.Run(this, this.PointToScreen(pos.Position), _track, spot, false, fromAsd: false))
                    MMI.SelectOrDeselectTrack(_track);
                break;
        }
        e.Handled = true;
    }
}
