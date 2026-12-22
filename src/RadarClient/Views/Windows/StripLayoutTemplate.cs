using System.Xml;
using System.Xml.Linq;
using Avalonia;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 将 vatSys 的嵌套分栏、跨行和定宽字段计算成可重复使用的进程单几何（StripPanelDX.LayoutStripLayout…）。
/// 尺寸是原版 100% 的像素：Terminus 粗体 16 px 字宽 8、行高 14，大字 18 px 字宽 10、行高 16；行内边距 4,2,4,2。
/// 显示时按用户设置的大小整体缩放（StripCard）。
/// 给定的宽度比布局宽时伸展：先放进原本只在展开时显示的分栏（后面的航路点），剩下的宽度给备注、操作信息等文字栏，字号不变。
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

    /// <summary>能显示更长文字的字段：伸展时加宽，MaxLength 随之放宽。</summary>
    internal static bool IsFreeText(string? type) => type is "OtherInfo" or "GlobalOpsInfo" or "LocalOpsInfo" or "LabelData";

    private static (string Path, XElement Root)? _cache;
    private static readonly Dictionary<(bool, int), StripLayoutTemplate> Sized = [];

    /// <summary>width 是希望的布局宽度（100% 像素），小于布局本身的宽度时用原宽；0 = 原宽。</summary>
    internal static StripLayoutTemplate Get(bool extended, double width = 0)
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
            _cache = (vatsys.Profile.DatasetPath, root);
            Sized.Clear();
        }
        var key = (extended, (int)Math.Max(0, width));
        if (Sized.TryGetValue(key, out var layout)) return layout;
        if (Sized.Count > 64) Sized.Clear(); // 拖动窗口时每个宽度一份
        return Sized[key] = new(_cache.Value.Root, extended, key.Item2);
    }

    private readonly HashSet<XElement> _shown;

    private StripLayoutTemplate(XElement root, bool extended, double width)
    {
        Arrow = (string?)root.Attribute("ArrowType") ?? "";
        var top = root.Element("StripLayoutSections")!.Element("StripLayoutSection")!;
        var optional = top.DescendantsAndSelf("StripLayoutSection").Where(IsExtended).ToList();
        _shown = [.. optional];
        // 从后往前去掉放不下的
        if (!extended)
            for (int i = optional.Count - 1; i >= 0 && (width <= 0 || Measure(top).Width > width); i--) _shown.Remove(optional[i]);
        var size = Measure(top);
        Size = Layout(top, new Point(), Math.Max(size.Width, Math.Floor(width)), root.Element("Colours"));
    }
    private static bool IsExtended(XElement section) => (string?)section.Attribute("DisplayState") == "Extended";
    internal static int Number(XElement element, string attr, int fallback) =>
        int.TryParse((string?)element.Attribute(attr), out var n) ? Math.Clamp(n, 0, 255) : fallback;

    private static bool IsVertical(XElement section) => (string?)section.Attribute("FlowDirection") == "Vertical";
    private IEnumerable<XElement> Children(XElement section) =>
        section.Element("StripLayoutSubsections")?.Elements("StripLayoutSection").Where(s => !IsExtended(s) || _shown.Contains(s)) ?? [];
    private static IEnumerable<XElement> Lines(XElement section) => section.Element("StripLayoutLines")?.Elements("StripLayoutLine") ?? [];
    private static IEnumerable<XElement> Items(XElement line) => line.Element("StripItems")?.Elements() ?? [];
    private static double LineHeight(XElement line) => Math.Max(1, Number(line, "LineSpan", 1)) * (CharHeight + 2 * PadY);
    private static double ItemWidth(XElement item)
    {
        var w = Math.Max(1, Number(item, "MinLength", 1)) * (IsLarge(item) ? LargeCharWidth : CharWidth);
        return w + w % CharWidth;
    }

    /// <summary>不伸展时的大小。</summary>
    private Size Measure(XElement section)
    {
        bool vertical = IsVertical(section);
        double width = 0, height = 0;
        foreach (var size in Children(section).Select(Measure))
        {
            width = vertical ? Math.Max(width, size.Width) : width + size.Width;
            height = vertical ? height + size.Height : Math.Max(height, size.Height);
        }
        foreach (var line in Lines(section))
        {
            height += LineHeight(line);
            width = Math.Max(Items(line).Sum(ItemWidth) + 2 * PadX, width);
        }
        return new Size(width, height);
    }

    private Size Layout(XElement section, Point origin, double width, XElement? inherited)
    {
        var colours = section.Element("Colours") ?? inherited;
        bool vertical = IsVertical(section);
        double x = 0, height = 0;
        int index = Sections.Count;
        var children = Children(section).Select(c => (Section: c, Width: Measure(c).Width)).ToList();
        // 横排时多出的宽度平分给含文字栏的分栏，没有就给最后一个；竖排的每一栏都占满
        double extra = vertical || children.Count == 0 ? 0 : Math.Max(0, width - children.Sum(c => c.Width));
        var growing = children.Where(c => c.Section.Descendants("StripItem").Any(i => IsFreeText((string?)i.Attribute("Type")))).ToList();
        if (growing.Count == 0) growing = children.TakeLast(1).ToList();
        int left = growing.Count;
        foreach (var child in children)
        {
            double w = vertical ? width : child.Width;
            if (!vertical && growing.Contains(child))
            {
                double share = Math.Floor(extra / left--);
                w += share;
                extra -= share;
            }
            var size = Layout(child.Section, new Point(origin.X + (vertical ? 0 : x), origin.Y + (vertical ? height : 0)), w, colours);
            x += size.Width;
            height = vertical ? height + size.Height : Math.Max(height, size.Height);
        }
        foreach (var line in Lines(section))
        {
            double at = PadX, h = LineHeight(line);
            var items = Items(line).ToList();
            var stretch = items.FirstOrDefault(i => IsFreeText((string?)i.Attribute("Type")));
            double spare = Math.Max(0, width - 2 * PadX - items.Sum(ItemWidth));
            foreach (var item in items)
            {
                var w = ItemWidth(item) + (item == stretch ? spare : 0);
                // 字段没有自己的 Colours 时继承所在分栏的（vatSys StripLayout.GetStripItems）
                Cells.Add(new(item, new Rect(origin.X + at, origin.Y + height + PadY, w, h - 2 * PadY), item.Element("Colours") ?? colours));
                at += w;
            }
            height += h;
        }
        var bounds = new Rect(origin.X, origin.Y, width, height);
        Enum.TryParse(((string?)section.Attribute("Border"))?.Replace(' ', ','), out BorderFlags border);
        Sections.Insert(index, new(bounds, border, colours));
        return bounds.Size;
    }
}
