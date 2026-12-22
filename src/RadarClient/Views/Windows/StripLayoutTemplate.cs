using System.Xml;
using System.Xml.Linq;
using Avalonia;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 将 vatSys 的嵌套分栏、跨行和定宽字段计算成可重复使用的进程单几何（StripPanelDX.LayoutStripLayout…）。
/// 尺寸是原版 100% 的像素：Terminus 粗体 16 px 字宽 8、行高 14，大字 18 px 字宽 10、行高 16；行内边距 4,2,4,2。
/// 显示时按用户设置的大小整体缩放（StripCard）。
/// </summary>
internal sealed class StripLayoutTemplate
{
    /// <summary>Colours：字段自己的或从分栏继承的颜色（vatSys 里 State / Default 都按进程单文字色）。</summary>
    internal sealed record Cell(XElement Item, Rect Bounds, XElement? Colours);
    internal sealed record Section(Rect Bounds, BorderFlags Border, XElement? Colours);
    internal List<Cell> Cells { get; } = [];
    internal List<Section> Sections { get; } = [];
    internal Size Size { get; }
    internal string Arrow { get; }
    internal const double CharWidth = 8, CharHeight = 14, LargeCharWidth = 10, LargeCharHeight = 16, PadX = 4, PadY = 2;
    internal static bool IsLarge(XElement item) => (string?)item.Attribute("FontSize") is "Large" or "XtraLarge";

    private static (string Path, StripLayoutTemplate Normal, StripLayoutTemplate Extended)? _cache;

    internal static StripLayoutTemplate Get(bool extended)
    {
        if (_cache?.Path != vatsys.Profile.DatasetPath)
        {
            var path = Path.Combine(vatsys.Profile.DatasetPath, "Strips.xml");
            if (!File.Exists(path)) path = Path.Combine(Helpers.GetCommonDataFolder(), "DefaultStrips.xml");
            XElement root;
            try
            {
                root = XDocument.Load(path).Root!.Elements("StripLayout").First(e => (string?)e.Attribute("Name") == "Default");
                if (root.Element("StripLayoutSections")?.Element("StripLayoutSection") == null)
                    throw new InvalidDataException("缺少默认进程单分栏。");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidOperationException or InvalidDataException)
            {
                Errors.Add(new Exception("无法读取默认进程单布局。", ex), "Strips");
                root = XElement.Parse("""
                    <StripLayout><StripLayoutSections><StripLayoutSection Border="All"><StripLayoutLines><StripLayoutLine><StripItems>
                    <StripItem Type="Callsign" MinLength="10"/><StripItem Type="AircraftType" MinLength="6"/>
                    <StripItem Type="Departure" MinLength="6"/><StripItem Type="Destination" MinLength="6"/>
                    <StripItem Type="CFL" MinLength="5"/><StripItem Type="AssignedSSR" MinLength="5"/>
                    </StripItems></StripLayoutLine></StripLayoutLines></StripLayoutSection></StripLayoutSections></StripLayout>
                    """);
            }
            _cache = (vatsys.Profile.DatasetPath, new(root, false), new(root, true));
        }
        return extended ? _cache.Value.Extended : _cache.Value.Normal;
    }

    private StripLayoutTemplate(XElement root, bool extended)
    {
        Arrow = (string?)root.Attribute("ArrowType") ?? "";
        Size = Layout(root.Element("StripLayoutSections")!.Element("StripLayoutSection")!, new Point(), root.Element("Colours"), extended);
    }
    internal static int Number(XElement element, string attr, int fallback) =>
        int.TryParse((string?)element.Attribute(attr), out var n) ? Math.Clamp(n, 0, 255) : fallback;

    private Size Layout(XElement section, Point origin, XElement? inherited, bool extended)
    {
        if (!extended && (string?)section.Attribute("DisplayState") == "Extended") return default;
        var colours = section.Element("Colours") ?? inherited;
        bool vertical = (string?)section.Attribute("FlowDirection") == "Vertical";
        double width = 0, height = 0;
        int index = Sections.Count;
        foreach (var child in section.Element("StripLayoutSubsections")?.Elements("StripLayoutSection") ?? [])
        {
            var size = Layout(child, new Point(origin.X + (vertical ? 0 : width), origin.Y + (vertical ? height : 0)), colours, extended);
            width = vertical ? Math.Max(width, size.Width) : width + size.Width;
            height = vertical ? height + size.Height : Math.Max(height, size.Height);
        }
        foreach (var line in section.Element("StripLayoutLines")?.Elements("StripLayoutLine") ?? [])
        {
            int span = Math.Max(1, Number(line, "LineSpan", 1));
            double x = PadX, h = span * (CharHeight + 2 * PadY);
            foreach (var item in line.Element("StripItems")?.Elements() ?? [])
            {
                var w = Math.Max(1, Number(item, "MinLength", 1)) * (IsLarge(item) ? LargeCharWidth : CharWidth);
                w += w % CharWidth;
                // 字段没有自己的 Colours 时继承所在分栏的（vatSys StripLayout.GetStripItems）
                Cells.Add(new(item, new Rect(origin.X + x, origin.Y + height + PadY, w, h - 2 * PadY), item.Element("Colours") ?? colours));
                x += w;
            }
            height += h;
            width = Math.Max(x + PadX, width);
        }
        var bounds = new Rect(origin.X, origin.Y, width, height);
        Enum.TryParse(((string?)section.Attribute("Border"))?.Replace(' ', ','), out BorderFlags border);
        Sections.Insert(index, new(bounds, border, colours));
        return bounds.Size;
    }
}
