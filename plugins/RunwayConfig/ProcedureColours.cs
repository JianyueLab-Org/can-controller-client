using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using RadarClient.Views.Windows;
using vatsys;

namespace RunwayConfig;

/// <summary>程序图（STAR、SID、进近）的颜色：没改过的用配置包 Colours.xml 的。所有机场通用，手动打开的图也一起变。</summary>
internal static class ProcedureColours
{
    private static readonly (string Kind, string[] Names)[] Kinds =
        [("STAR", ["ArrivalPath"]), ("SID", ["DeparturePath"]), ("APP", ["ApproachPath", "ApproachOther"])];

    private static readonly string[] Presets =
        ["#FFFFFF", "#4A4C4E", "#FFE066", "#FF9F43", "#FF6B6B", "#FF7AD9", "#B08CFF", "#5CA8FF", "#4DE1E1", "#5EDC7A"];

    /// <summary>按保存的设置改色；<paramref name="restore"/> 时全部恢复配置包颜色（插件卸载）。</summary>
    public static void Apply(bool restore = false)
    {
        foreach (var (kind, names) in Kinds)
        {
            System.Drawing.Color? colour = !restore && Color.TryParse(RunwayStore.Current.Colours.GetValueOrDefault(kind), out var c)
                ? System.Drawing.Color.FromArgb(c.R, c.G, c.B) : null;
            foreach (var name in names) Colours.OverrideCustomColour(name, colour);
        }
        ProcedureMaps.Current?.Redraw();
    }

    /// <summary>每类一行：预设色、十六进制输入（框底色条是现在的颜色）、恢复默认。</summary>
    public static Control Editor()
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(4) };
        foreach (var (kind, names) in Kinds)
        {
            var now = new Border { Width = 28, Height = 18, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
            var hex = new TextBox { Width = 90 };
            AutomationProperties.SetName(hex, kind + " 颜色");
            ToolTip.SetTip(hex, "十六进制颜色，如 #FFE066，回车确定");

            void Show()
            {
                var c = Colours.GetCustomColour(names[0]);
                now.Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
                hex.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
            void Set(string? value)
            {
                if (value == null) RunwayStore.Current.Colours.Remove(kind);
                else RunwayStore.Current.Colours[kind] = value;
                RunwayStore.Save();
                Apply();
                Show();
            }
            void Commit()
            {
                var old = Colours.GetCustomColour(names[0]);
                if (Color.TryParse(hex.Text?.Trim(), out var c) && (c.R, c.G, c.B) != (old.R, old.G, old.B)) Set($"#{c.R:X2}{c.G:X2}{c.B:X2}");
                else Show(); // 没改或写错：还原
            }
            hex.LostFocus += (_, _) => Commit();
            hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            row.Children.Add(new TextBlock { Text = kind, Width = 40, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(now);
            foreach (var preset in Presets)
            {
                var pick = new Button { Width = 20, Height = 20, MinWidth = 0, MinHeight = 0, Padding = default, Content = new Border { Width = 16, Height = 16, Background = Brush.Parse(preset) } };
                AutomationProperties.SetName(pick, $"{kind} {preset}");
                pick.Click += (_, _) => Set(preset);
                row.Children.Add(pick);
            }
            row.Children.Add(hex);
            var reset = new Button { Content = "默认" };
            AutomationProperties.SetName(reset, kind + " 恢复默认颜色");
            reset.Click += (_, _) => Set(null);
            row.Children.Add(reset);
            panel.Children.Add(row);
            Show();
        }
        return panel;
    }
}
