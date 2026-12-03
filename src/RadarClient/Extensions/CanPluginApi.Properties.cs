using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using RadarClient.Views.Windows;
using vatsys;

namespace RadarClient.Extensions;

public sealed partial class CanPluginApi
{
    private static void SetProperties(Extension ext, Control c, JsonElement properties)
    {
        foreach (var p in properties.EnumerateObject())
        {
            string key = p.Name;
            var v = p.Value;
            var own = ext.Controls.Contains(c);
            string Str() => v.GetString() ?? "";
            double Number(double low, double high)
            {
                double n = v.GetDouble();
                return double.IsFinite(n) && n >= low && n <= high ? n : throw new ArgumentException("无效数值：" + key);
            }
            void Set<T>(StyledProperty<T> prop, T value)
            {
                if (own) { c.SetValue(prop, value); return; }
                // 独立的可撤销属性层保留原有 Binding，同一属性可被多个插件覆盖。
                if (ext.Overrides.Remove((c, key), out var old)) old.Dispose();
                ext.Overrides[(c, key)] = c.SetValue(prop, value, BindingPriority.Animation)!;
            }
            switch (key)
            {
                case "visible": Set(Visual.IsVisibleProperty, v.GetBoolean()); break;
                case "enabled": Set(Avalonia.Input.InputElement.IsEnabledProperty, v.GetBoolean()); break;
                case "opacity": Set(Visual.OpacityProperty, Number(0, 1)); break;
                case "width": Set(Layoutable.WidthProperty, Number(0, 20000)); break;
                case "height": Set(Layoutable.HeightProperty, Number(0, 20000)); break;
                case "margin": Set(Layoutable.MarginProperty, Thickness.Parse(Str())); break;
                case "horizontalAlignment": Set(Layoutable.HorizontalAlignmentProperty, Enum.Parse<HorizontalAlignment>(Str(), true)); break;
                case "verticalAlignment": Set(Layoutable.VerticalAlignmentProperty, Enum.Parse<VerticalAlignment>(Str(), true)); break;
                case "row": Set(Grid.RowProperty, (int)Number(0, 1000)); break;
                case "column": Set(Grid.ColumnProperty, (int)Number(0, 1000)); break;
                case "left": Set(Canvas.LeftProperty, Number(-20000, 20000)); break;
                case "top": Set(Canvas.TopProperty, Number(-20000, 20000)); break;
                case "text" when c is TextBlock: Set(TextBlock.TextProperty, Str()); break;
                case "text" when c is TextBox && own: Set(TextBox.TextProperty, Str()); break;
                case "text" when c is Button { Content: null or string }: Set(ContentControl.ContentProperty, (object?)Str()); break;
                case "text" when c is MenuItem { Header: null or string }: Set(HeaderedSelectingItemsControl.HeaderProperty, (object?)Str()); break;
                case "fontSize" when c is TextBlock: Set(TextBlock.FontSizeProperty, Number(1, 256)); break;
                case "fontSize" when c is TemplatedControl: Set(TemplatedControl.FontSizeProperty, Number(1, 256)); break;
                case "foreground" when c is TextBlock: Set(TextBlock.ForegroundProperty, Brush.Parse(Str())); break;
                case "foreground" when c is TemplatedControl: Set(TemplatedControl.ForegroundProperty, Brush.Parse(Str())); break;
                case "background" when c is Border: Set(Border.BackgroundProperty, Brush.Parse(Str())); break;
                case "background" when c is Panel: Set(Panel.BackgroundProperty, Brush.Parse(Str())); break;
                case "background" when c is TemplatedControl: Set(TemplatedControl.BackgroundProperty, Brush.Parse(Str())); break;
                case "padding" when c is Border: Set(Border.PaddingProperty, Thickness.Parse(Str())); break;
                case "padding" when c is TemplatedControl: Set(TemplatedControl.PaddingProperty, Thickness.Parse(Str())); break;
                case "spacing" when c is StackPanel: Set(StackPanel.SpacingProperty, Number(0, 1000)); break;
                case "orientation" when c is StackPanel: Set(StackPanel.OrientationProperty, Enum.Parse<Orientation>(Str(), true)); break;
                case "rows" when c is Grid g && own: g.RowDefinitions = RowDefinitions.Parse(Str()); break;
                case "columns" when c is Grid g && own: g.ColumnDefinitions = ColumnDefinitions.Parse(Str()); break;
                case "value" when c is ToggleButton: Set(ToggleButton.IsCheckedProperty, (bool?)v.GetBoolean()); break;
                case "value" when c is RangeBase: Set(RangeBase.ValueProperty, Number(-1e8, 1e8)); break;
                case "items" when c is SelectingItemsControl items && own:
                    items.ItemsSource = v.EnumerateArray().Select(i => i.GetString() ?? "").ToArray(); break;
                case "value" when c is SelectingItemsControl items && own: items.SelectedIndex = (int)Number(-1, items.ItemCount - 1); break;
                default: throw new ArgumentException("控件不支持所请求的属性：" + key);
            }
        }
    }

    private static object DescribeTrack(vatsys.Track t)
    {
        var plan = t.GetFDR(); var radar = t.GetRadarTrack(); var location = t.GetLocation();
        return new
        {
            callsign = t.Callsign,
            state = t.State.ToString(),
            handoff = t.HandoffTarget,
            controller = t.TrackingController,
            latitude = location.Latitude,
            longitude = location.Longitude,
            altitude = radar?.CorrectedAltitude,
            heading = radar?.Heading,
            speed = radar?.GroundSpeed,
            ground = radar?.OnGround,
            aircraft = plan?.AircraftType,
            departure = plan?.DepAirport,
            destination = plan?.DesAirport,
            route = plan?.Route,
            rfl = plan?.RFL,
            cfl = plan?.CFLLower,
            selected = t == MMI.SelectedTrack
        };
    }
    private static Task FlightAction(JsonElement a)
    {
        var callsign = S(a, "callsign");
        var t = Traffic.Tracks.FirstOrDefault(t => string.Equals(t.Callsign, callsign, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("找不到该航班。");
        switch (S(a, "action"))
        {
            case "select": MMI.SelectOrDeselectTrack(t); break;
            case "assume": return Traffic.CoordinateAsync(t, CanTrackAction.Assume);
            case "accept": return Traffic.CoordinateAsync(t, t.State == MMI.HMIStates.HandoverIn ? CanTrackAction.Accept : CanTrackAction.Assume);
            case "refuse": return Traffic.CoordinateAsync(t, CanTrackAction.Refuse);
            case "cancel": return Traffic.CoordinateAsync(t, CanTrackAction.Cancel);
            case "transfer": return Traffic.CoordinateAsync(t, CanTrackAction.Offer, S(a, "target"));
            case "release": return Traffic.CoordinateAsync(t, CanTrackAction.Release);
            case "cfl":
                if (t.GetFDR() is not { } fdr) throw new ArgumentException("该航迹没有飞行计划。");
                if (!fdr.HavePermission) throw new InvalidOperationException("只有本席已接管或无人接管的航班才能修改标牌。");
                int feet = (int)N(a, "feet", -1, -1, 99900);
                FDP2.SetCFL(fdr, -1, feet, feet == 2);
                break;
            case "hideStrip": StripBoard.Hide(t); break;
            default: throw new ArgumentException("未知的航班操作。");
        }
        return Task.CompletedTask;
    }
}
