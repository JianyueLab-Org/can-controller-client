using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using RadarClient.Views;
using vatsys;

namespace RadarClient.Extensions;

public sealed partial class CanPluginApi
{
    private sealed record Layer(string Target, Shape[] Items);
    private sealed record Anchor(Coordinate? Location, Point Screen)
    {
        public Point Project(AsdView view) => Location == null ? Screen : view.ProjectLocation(Location);
    }
    private sealed record Shape(string Type, Anchor Start, Anchor? End, double Width, double Height,
        IBrush? Fill, Pen Stroke, FormattedText? Text, string? Action);

    private void AttachRadars(Window window)
    {
        foreach (var view in window.GetLogicalDescendants().OfType<AsdView>())
        {
            if (!radars.Add(view)) continue;
            view.DrawOverlay += Paint;
            view.AddHandler(InputElement.PointerPressedEvent, OnRadarPressed, RoutingStrategies.Tunnel);
            if (window != main) window.Closed += (_, _) => DetachRadar(view);
        }
    }
    private void DetachRadar(AsdView view)
    {
        if (!radars.Remove(view)) return;
        view.DrawOverlay -= Paint;
        view.RemoveHandler(InputElement.PointerPressedEvent, OnRadarPressed);
    }
    private static Anchor ReadAnchor(JsonElement a, string suffix)
    {
        if (a.TryGetProperty("lat" + suffix, out _) || a.TryGetProperty("lon" + suffix, out _))
        {
            if (!a.TryGetProperty("lat" + suffix, out _) || !a.TryGetProperty("lon" + suffix, out _))
                throw new ArgumentException("雷达图元需要成对的经纬度。");
            return new Anchor(new Coordinate(N(a, "lat" + suffix, 0, -90, 90), N(a, "lon" + suffix, 0, -180, 180)), default);
        }
        return new Anchor(null, new Point(N(a, "x" + suffix, 0, -100000, 100000), N(a, "y" + suffix, 0, -100000, 100000)));
    }
    private void SetLayer(Extension ext, JsonElement args)
    {
        string layer = S(args, "id");
        var items = args.GetProperty("items");
        if (items.GetArrayLength() > 4096) throw new ArgumentException("单个图层最多支持 4096 个图元。");
        var shapes = new List<Shape>(items.GetArrayLength());
        foreach (var a in items.EnumerateArray())
        {
            string type = S(a, "type");
            if (type is not ("line" or "circle" or "rect" or "text")) throw new ArgumentException("未知的雷达图元。");
            var brush = new SolidColorBrush(Color.Parse(S(a, "color", "#ffffff")));
            var fill = a.TryGetProperty("fill", out var color) ? new SolidColorBrush(Color.Parse(color.GetString()!)) : null;
            double radius = N(a, "radius", 6, 0.1, 10000);
            var text = type == "text" ? new FormattedText(S(a, "text"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                Typeface.Default, N(a, "size", 12, 1, 256), brush) : null;
            shapes.Add(new Shape(type, ReadAnchor(a, ""), type == "line" ? ReadAnchor(a, "2") : null,
                type == "circle" ? radius * 2 : N(a, "width", 20, 0, 10000), type == "circle" ? radius * 2 : N(a, "height", 20, 0, 10000),
                fill, new Pen(brush, N(a, "thickness", 1, 0.1, 100)), text, S(a, "action", "")));
        }
        ext.Layers[layer] = new Layer(S(args, "target", "all"), shapes.ToArray());
        main.RedrawAsd();
    }
    private bool Matches(AsdView view, Layer layer) => layer.Target switch
    {
        "all" => true,
        "air" => !view.IsGround,
        "ground" => view.IsGround,
        _ => layer.Target == Id(view)
    };
    private static Rect Bounds(Shape shape, Point at)
    {
        if (shape.Type == "circle") return new Rect(at.X - shape.Width / 2, at.Y - shape.Height / 2, shape.Width, shape.Height);
        if (shape.Text is { } label) return new Rect(at.X, at.Y, label.WidthIncludingTrailingWhitespace, label.Height);
        return new Rect(at.X, at.Y, shape.Width, shape.Height);
    }
    private static bool Finite(Point p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
    private void Paint(AsdView view, DrawingContext ctx)
    {
        using var clip = ctx.PushClip(new Rect(view.Bounds.Size));
        foreach (var ext in extensions.Values)
            foreach (var layer in ext.Layers.Values)
            {
                if (!Matches(view, layer)) continue;
                foreach (var shape in layer.Items)
                {
                    var at = shape.Start.Project(view);
                    if (!Finite(at)) continue;
                    switch (shape.Type)
                    {
                        case "line":
                            var end = shape.End!.Project(view);
                            if (Finite(end)) ctx.DrawLine(shape.Stroke, at, end);
                            break;
                        case "circle": ctx.DrawEllipse(shape.Fill, shape.Stroke, Bounds(shape, at)); break;
                        case "rect": ctx.DrawRectangle(shape.Fill, shape.Stroke, Bounds(shape, at)); break;
                        case "text": ctx.DrawText(shape.Text!, at); break;
                    }
                }
            }
    }
    private void OnRadarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not AsdView view) return;
        var p = e.GetPosition(view);
        foreach (var (plugin, ext) in extensions.Reverse())
            foreach (var (id, layer) in ext.Layers.Reverse())
            {
                if (!Matches(view, layer)) continue;
                foreach (var shape in layer.Items.Reverse())
                {
                    if (string.IsNullOrEmpty(shape.Action)) continue;
                    var start = shape.Start.Project(view);
                    if (!Finite(start)) continue;
                    bool hit;
                    if (shape.End is { } end)
                    {
                        var finish = end.Project(view);
                        var delta = finish - start;
                        var length = delta.X * delta.X + delta.Y * delta.Y;
                        var fraction = length == 0 ? 0 : Math.Clamp(((p.X - start.X) * delta.X + (p.Y - start.Y) * delta.Y) / length, 0, 1);
                        hit = Point.Distance(p, new Point(start.X + fraction * delta.X, start.Y + fraction * delta.Y)) <= Math.Max(4, shape.Stroke.Thickness / 2);
                    }
                    else hit = shape.Type == "circle" ? Point.Distance(p, start) <= shape.Width / 2 : Bounds(shape, start).Contains(p);
                    if (!hit) continue;
                    var ll = view.LocationAt(p);
                    PublishTo?.Invoke(plugin, "radar.click", new
                    {
                        id,
                        action = shape.Action,
                        view = Id(view),
                        x = p.X,
                        y = p.Y,
                        latitude = ll.Latitude,
                        longitude = ll.Longitude,
                        button = e.GetCurrentPoint(view).Properties.PointerUpdateKind.ToString()
                    });
                    e.Handled = true;
                    return;
                }
            }
    }
}
