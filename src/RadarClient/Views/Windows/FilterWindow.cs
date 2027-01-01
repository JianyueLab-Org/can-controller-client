using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 标牌过滤（vatSys FiltersMenuControl）：高度下限 / 上限（百英尺）和两组应答机编码段。
/// 只隐藏非管辖航迹的标牌，航迹符号照画；快速查看全部、单独快速查看、紧急应答机不受影响。重启后不保留。
/// </summary>
public sealed class FilterWindow : Window
{
    private readonly TextBox _lower = Field(3), _upper = Field(3), _start1 = Field(4), _end1 = Field(4), _start2 = Field(4), _end2 = Field(4);

    public FilterWindow()
    {
        Classes.Add("vatsys");
        Title = "标牌过滤";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        _lower.Text = MMI.LowerLevelFilter > 0 ? (MMI.LowerLevelFilter / 100).ToString("000", CultureInfo.InvariantCulture) : "";
        _upper.Text = MMI.UpperLevelFilter < 99900 ? (MMI.UpperLevelFilter / 100).ToString("000", CultureInfo.InvariantCulture) : "";
        (_start1.Text, _end1.Text) = Codes(MMI.SSRCodeFilter1);
        (_start2.Text, _end2.Text) = Codes(MMI.SSRCodeFilter2);
        var apply = new Button { Content = "应用", IsDefault = true, MinWidth = 70 };
        apply.Click += (_, _) => Apply();
        var clear = new Button { Content = "全部清除", MinWidth = 70, Margin = new Thickness(8, 0, 0, 0) };
        clear.Click += (_, _) =>
        {
            foreach (var box in new[] { _lower, _upper, _start1, _end1, _start2, _end2 }) box.Text = "";
            Apply();
        };
        Content = new DockPanel
        {
            Children =
            {
                new TitleBar { Title = Title, [DockPanel.DockProperty] = Dock.Top },
                new StackPanel
                {
                    Margin = new Thickness(12, 10), Spacing = 6,
                    Children =
                    {
                        Row("高度（百英尺）", _lower, _upper), Row("隐藏应答机 1", _start1, _end1), Row("隐藏应答机 2", _start2, _end2),
                        new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { apply, clear } }
                    }
                }
            }
        };
    }

    private static TextBox Field(int length) => new() { MaxLength = length, Width = 60, FontFamily = CrcToolWindow.Mono };

    private static Control Row(string title, TextBox from, TextBox to) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { new TextBlock { Text = title, Width = 110, VerticalAlignment = VerticalAlignment.Center }, from, new TextBlock { Text = "–", VerticalAlignment = VerticalAlignment.Center }, to }
    };

    private static (string, string) Codes(SSRCodeFilter? filter)
    {
        static string Octal(int code) => Convert.ToString(code, 8).PadLeft(4, '0');
        return filter == null ? ("", "") : (Octal(filter.StartCode), Octal(filter.EndCode));
    }

    /// <summary>空 = 不过滤；只填开始编码时只隐藏这一个编码（两位则是整段）。</summary>
    private static SSRCodeFilter? Filter(TextBox start, TextBox end)
    {
        string from = (start.Text ?? "").Trim(), to = (end.Text ?? "").Trim();
        if (from.Length == 0 && to.Length == 0) return null;
        if (to.Length == 0) to = from.Length == 2 ? from + "77" : from;
        return new SSRCodeFilter(from, to);
    }

    private static int Level(TextBox box, int none)
    {
        var text = (box.Text ?? "").Trim();
        return text.Length == 0 ? none : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var level) ? level * 100 : throw new ArgumentException("高度应为 1~3 位数字（百英尺）。");
    }

    private void Apply()
    {
        try
        {
            int lower = Level(_lower, 0), upper = Level(_upper, 99900);
            if (lower >= upper) throw new ArgumentException("高度下限应小于上限。");
            var (first, second) = (Filter(_start1, _end1), Filter(_start2, _end2));
            (MMI.LowerLevelFilter, MMI.UpperLevelFilter, MMI.SSRCodeFilter1, MMI.SSRCodeFilter2) = (lower, upper, first, second);
            MMI.RequestRedraw();
        }
        catch (ArgumentException ex) { Errors.Add(ex, "过滤"); }
    }
}
