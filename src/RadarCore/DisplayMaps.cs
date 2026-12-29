using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace vatsys;

/// <summary>
/// 雷达地图，移植自 vatSys DisplayMaps：读取配置包 Maps 目录下所有 XML（子目录名即地图文件夹），
/// 解析 Line / Infill / Label / Symbol / Runway，点可以是 ISO 坐标、航路点名、"航路点 + 方位 + 距离" 或 "点.航路.点"。
/// </summary>
public static partial class DisplayMaps
{
    public enum MapCategories { ASD, Ground }

    public enum MapTypes
    {
        System, System2, Flex, Filled, Local_Private, Global_Private, Supervisor, TDA, REST_NTZ_DAIW,
        Ground_RWY, Ground_TWY, Ground_APR, Ground_BLD, Ground_BAK, Ground_INF,
    }

    public partial class Map
    {
        public enum Patterns { Solid, Broken, Hash, Dashed, Dotted, None }
        public enum InfillTypes { Normal, Background, None }

        public class BasePolygon
        {
            public readonly Guid Id = Guid.NewGuid();
            public string Name = "";
            public Patterns Pattern;
            public List<Coordinate> Points = new();
        }

        public partial class Infill : BasePolygon { public InfillTypes Type; }
        public partial class Line : BasePolygon { public float Width = 1f; }

        public partial class Label
        {
            public enum Directions { N, NE, E, SE, S, SW, W, NW }
            public enum Alignments { Left, Center, Right }
            public enum VerticalAlignments { Top, Middle, Bottom }

            public readonly Guid Id = Guid.NewGuid();
            public string Name = "";
            public Coordinate Location = Coordinate.Zero;
            public Directions Direction = Directions.NE;
            public Alignments Alignment;
            public VerticalAlignments VerticalAlignment = VerticalAlignments.Bottom;
            public BorderFlags Border;
            public bool Leader = true;
        }

        public partial class Symbol
        {
            public enum Types
            {
                SolidTriangleWithBorder, HollowTriangleWithBorder, SolidTriangle, HollowTriangle, SolidSquare, HollowSquare,
                HollowStar, SolidStar, MalteseCross, Circle, Reticle, DotFillCircle, DashedCircle, Hexagon,
            }

            public readonly Guid Id = Guid.NewGuid();
            public string Name = "";
            public Coordinate Location = Coordinate.Zero;
            public Types Type = Types.SolidSquare;
            public Label Label;
        }

        public partial class Runway
        {
            public Coordinate Threshold1 = Coordinate.Zero;
            public Coordinate Threshold2 = Coordinate.Zero;
            public double ExtendedCentrelineTrack1 = -1.0;
            public double ExtendedCentrelineTrack2 = -1.0;
            public int ExtendedCentrelineLength1;
            public int ExtendedCentrelineLength2;
            public int TickInterval1;
            public int TickInterval2;
            public string Name = "";
        }

        private static uint _idCounter;

        public string Name = "";
        public string Folder = "";
        public readonly uint Id = _idCounter++;
        public MapCategories Category;
        public MapTypes Type;
        public Patterns Pattern;
        public int Priority;
        public Coordinate Center = Coordinate.Zero;
        public string CustomColourName = "";
        public List<Infill> Infills = new();
        public List<Line> Lines = new();
        public List<Symbol> Symbols = new();
        public List<Label> Labels = new();
        public List<Runway> Runways = new();
    }

    /// <summary>按 Priority 从大到小排序（先画优先级数值大的，数值小的盖在上面）。</summary>
    public static List<Map> Maps { get; private set; } = new();

    /// <summary>管辖扇区的动态填充（MMI.SetControlledSectors 时重建）。</summary>
    public static Map DynamicInfill { get; set; } = new();
    public static Map DynamicRestrictedAreas { get; set; } = new();
    public static Map DynamicRestrictedAreaInfills { get; set; } = new();
    public static bool Loaded { get; private set; }

    /// <summary>
    /// 动态填充：把管辖扇区的所有空域体画成填充（vatSys UpdateDynamicInfill）。
    /// 空域体按上限从高到低、下限从低到高排序；没有覆盖全部高度范围的空域体用 Broken 图案。
    /// </summary>
    internal static Map CreateDynamicInfill(IEnumerable<SectorsVolumes.Sector> controlled)
    {
        var map = new Map { Type = MapTypes.Filled, Category = MapCategories.ASD, Name = "Dynamic Infill" };
        var volumes = controlled.SelectMany(s => s.Volumes).ToList();
        if (volumes.Count == 0) return map;
        var lowest = volumes.Min(v => v.LowerLevel);
        var highest = volumes.Max(v => v.UpperLevel);
        foreach (var v in volumes.OrderByDescending(v => v.UpperLevel).ThenBy(v => v.LowerLevel))
        {
            var infill = new Map.Infill
            {
                Pattern = v.LowerLevel > lowest || v.UpperLevel < highest ? Map.Patterns.Broken : Map.Patterns.Solid,
            };
            foreach (var c in v.Boundary)
            {
                if (infill.Points.Count > 0) infill.Points.AddRange(Conversions.CreateGreatCircleSegments(infill.Points[^1], c));
                infill.Points.Add(c);
            }
            if (infill.Points.Count > 2) map.Infills.Add(infill);
        }
        return map;
    }

    private static readonly Regex AirwaySegment = new(@"^\w+(\s\w+)?[.]\w+[.]\w+(\s\w+)?$", RegexOptions.Compiled);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void UpdateDynamicInfill() => DynamicInfill = CreateDynamicInfill(MMI.SectorsControlled);

    /// <summary>限制区动态图：生效中和 15 分钟内生效的限制区（vatSys UpdateDynamicRMaps）。</summary>
    public static void UpdateDynamicRMaps()
    {
        var lines = new Map { Category = MapCategories.ASD, Type = MapTypes.REST_NTZ_DAIW, Name = "Dynamic RMAPS" };
        var infills = new Map { Category = MapCategories.ASD, Type = MapTypes.Filled, Name = "Dynamic RMAPS Infill" };
        foreach (var area in RestrictedAreas.Instance.Areas.Where(a => a.LinePattern != Map.Patterns.None && (a.IsActive() || a.IsPreActive())))
        {
            var line = new Map.Line { Pattern = area.LinePattern, Name = area.Name };
            foreach (var point in area.Area.List.Append(area.Area.List[0]))
            {
                if (line.Points.Count > 0) line.Points.AddRange(Conversions.CreateGreatCircleSegments(line.Points[^1], point));
                line.Points.Add(point);
            }
            lines.Lines.Add(line);
            if (area.InfillType != Map.InfillTypes.None)
                infills.Infills.Add(new Map.Infill { Name = area.Name, Type = area.InfillType, Pattern = area.InfillPattern, Points = line.Points });
        }
        DynamicRestrictedAreas = lines;
        DynamicRestrictedAreaInfills = infills;
        MMI.RequestRedraw(redrawBackground: true);
    }

    internal static void LoadMaps()
    {
        var mapsDir = Path.Combine(Profile.DatasetPath, "Maps");
        if (!Directory.Exists(mapsDir))
        {
            Errors.Add(new Exception("找不到地图目录：" + mapsDir), "Maps");
            return;
        }

        foreach (var file in Directory.GetFiles(mapsDir, "*.xml", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            var folder = Path.GetFileName(Path.GetDirectoryName(file)) ?? "";
            if (folder == "Maps") folder = "";

            var doc = new XmlDocument();
            try { doc.Load(file); }
            catch (Exception ex) { Errors.Add(new Exception(ex.Message), file); continue; }

            foreach (XmlElement e in doc.GetElementsByTagName("Map"))
            {
                try
                {
                    if (LoadMap(e, folder, file) is { } map)
                        Maps.Add(map);
                }
                catch (Exception ex) { Errors.Add(new Exception($"地图 {e.GetAttribute("Name")}：{ex.Message}"), file); }
            }
        }
        Maps.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        Loaded = true;
    }

    private static Map LoadMap(XmlElement e, string folder, string file)
    {
        if (!e.HasAttribute("Type") || !e.HasAttribute("Name")) return null;

        var map = new Map { Folder = folder };
        map.CustomColourName = e.GetAttribute("CustomColourName");
        if (map.CustomColourName != "" && !Colours.CustomColourExists(map.CustomColourName))
            map.CustomColourName = "";
        map.Type = Enum.Parse<MapTypes>(e.GetAttribute("Type"));
        map.Category = map.Type >= MapTypes.Ground_RWY ? MapCategories.Ground : MapCategories.ASD;
        map.Name = e.GetAttribute("Name");
        if (Regex.IsMatch(map.Name, @"\\|\/"))
            throw new ArgumentException("地图名不能包含 \\ 或 /", map.Name);
        map.Priority = e.HasAttribute("Priority") ? int.Parse(e.GetAttribute("Priority"), Inv) : 99;
        if (e.HasAttribute("Center")) map.Center = new Coordinate(e.GetAttribute("Center"));
        if (e.HasAttribute("Pattern")) map.Pattern = Enum.Parse<Map.Patterns>(e.GetAttribute("Pattern"));

        // ---------- Line ----------
        foreach (XmlElement le in e.GetElementsByTagName("Line"))
        {
            var line = new Map.Line
            {
                Name = le.GetAttribute("Name"),
                Pattern = le.HasAttribute("Pattern") ? Enum.Parse<Map.Patterns>(le.GetAttribute("Pattern")) : map.Pattern,
            };
            if (le.HasAttribute("Width")) line.Width = float.Parse(le.GetAttribute("Width"), Inv);

            var text = le.InnerText.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (le.InnerText != "")
            {
                var parts = text.Split('/');
                if (parts.Length > 1)
                {
                    foreach (var part in parts)
                    {
                        var t = part.Trim();
                        if (t.Length == 0) continue;
                        if (AirwaySegment.IsMatch(t))
                        {
                            AddAirwaySegment(line.Points, t, file);
                            continue;
                        }
                        if (ParsePoint(part, map.Center) is not { } c)
                        {
                            Errors.Add(new Exception($"无法解析点 {t}"), file);
                            continue;
                        }
                        if (line.Points.Count > 0)
                        {
                            if (t.Length <= 5 && Conversions.CalculateDistance(line.Points[^1], c) > 500.0)
                                Errors.Add(new Exception($"线段过长 {t}"), file);
                            line.Points.AddRange(Conversions.CreateGreatCircleSegments(line.Points[^1], c));
                        }
                        line.Points.Add(c);
                    }
                }
                else if (AirwaySegment.IsMatch(text))
                {
                    AddAirwaySegment(line.Points, text, file);
                }
            }
            if (line.Points.Count > 1) map.Lines.Add(line);
        }

        // ---------- Infill ----------
        foreach (XmlElement ie in e.GetElementsByTagName("Infill"))
        {
            var infill = new Map.Infill
            {
                Name = ie.GetAttribute("Name"),
                Pattern = ie.HasAttribute("Pattern") ? Enum.Parse<Map.Patterns>(ie.GetAttribute("Pattern")) : Map.Patterns.Solid,
                Type = ie.HasAttribute("Type") ? Enum.Parse<Map.InfillTypes>(ie.GetAttribute("Type")) : Map.InfillTypes.Normal,
            };
            var parts = ie.InnerText.Split('/');
            if (ie.InnerText != "" && parts.Length > 2)
            {
                foreach (var part in parts)
                {
                    if (ParsePoint(part, map.Center) is not { } c) continue;
                    if (infill.Points.Count > 0)
                        infill.Points.AddRange(Conversions.CreateGreatCircleSegments(infill.Points[^1], c));
                    infill.Points.Add(c);
                }
            }
            if (infill.Points.Count > 2) map.Infills.Add(infill);
        }

        // ---------- Label ----------
        foreach (XmlElement le in e.GetElementsByTagName("Label"))
        {
            var (dir, align, valign, border, leader) = ReadLabelStyle(le);
            foreach (XmlElement pe in le.GetElementsByTagName("Point"))
            {
                if (ParsePoint(pe.InnerText, map.Center) is not { } c) continue;
                var label = new Map.Label
                {
                    Direction = dir, Leader = leader, Alignment = align, VerticalAlignment = valign, Border = border,
                    Name = pe.HasAttribute("Name") ? pe.GetAttribute("Name") : Airspace2.FilterNavaidName(pe.InnerText.Trim().ToUpperInvariant()),
                    Location = c,
                };
                if (label.Name == "") label.Name = Conversions.ConvertToFlightplanLatLong(c);
                map.Labels.Add(label);
            }
        }

        // ---------- Symbol ----------
        foreach (XmlElement se in e.GetElementsByTagName("Symbol"))
        {
            var type = se.HasAttribute("Type") ? Enum.Parse<Map.Symbol.Types>(se.GetAttribute("Type")) : Map.Symbol.Types.SolidSquare;
            var hasLabel = se.GetAttribute("Label") == "true";
            var (dir, align, valign, border, leader) = ReadLabelStyle(se);
            foreach (XmlElement pe in se.GetElementsByTagName("Point"))
            {
                if (ParsePoint(pe.InnerText, map.Center) is not { } c) continue;
                var symbol = new Map.Symbol
                {
                    Type = type,
                    Name = pe.HasAttribute("Name") ? pe.GetAttribute("Name") : Airspace2.FilterNavaidName(pe.InnerText.Trim().ToUpperInvariant()),
                    Location = c,
                };
                if (hasLabel)
                    symbol.Label = new Map.Label
                    {
                        Direction = dir, Alignment = align, VerticalAlignment = valign, Name = symbol.Name, Leader = leader, Border = border,
                    };
                if (symbol.Name == "") symbol.Name = Conversions.ConvertToFlightplanLatLong(c);
                map.Symbols.Add(symbol);
            }
        }

        // ---------- Runway ----------
        foreach (XmlElement re in e.GetElementsByTagName("Runway"))
        {
            var th = re.GetElementsByTagName("Threshold");
            if (th.Count != 2) continue;
            var t1 = (XmlElement)th[0]!;
            var t2 = (XmlElement)th[1]!;
            if (!t1.HasAttribute("Position") || !t2.HasAttribute("Position")) continue;
            if (ParsePoint(t1.GetAttribute("Position"), map.Center) is not { } p1
                || ParsePoint(t2.GetAttribute("Position"), map.Center) is not { } p2) continue;

            var rwy = new Map.Runway { Name = re.GetAttribute("Name"), Threshold1 = p1, Threshold2 = p2 };
            rwy.ExtendedCentrelineTrack1 = t1.HasAttribute("ExtendedCentrelineTrack")
                ? double.Parse(t1.GetAttribute("ExtendedCentrelineTrack"), Inv)
                : Math.Round(Conversions.CalculateTrack(p2, p1));
            rwy.ExtendedCentrelineTrack2 = t2.HasAttribute("ExtendedCentrelineTrack")
                ? double.Parse(t2.GetAttribute("ExtendedCentrelineTrack"), Inv)
                : Math.Round(Conversions.CalculateTrack(p1, p2));
            if (t1.HasAttribute("ExtendedCentrelineLength")) rwy.ExtendedCentrelineLength1 = int.Parse(t1.GetAttribute("ExtendedCentrelineLength"), Inv);
            if (t1.HasAttribute("ExtendedCentrelineTickInterval")) rwy.TickInterval1 = int.Parse(t1.GetAttribute("ExtendedCentrelineTickInterval"), Inv);
            if (t2.HasAttribute("ExtendedCentrelineLength")) rwy.ExtendedCentrelineLength2 = int.Parse(t2.GetAttribute("ExtendedCentrelineLength"), Inv);
            if (t2.HasAttribute("ExtendedCentrelineTickInterval")) rwy.TickInterval2 = int.Parse(t2.GetAttribute("ExtendedCentrelineTickInterval"), Inv);
            map.Runways.Add(rwy);
        }

        map.Infills = map.Infills.OrderBy(f => f.Type).ToList();
        return map;
    }

    /// <summary>标注方位决定默认对齐：西侧右对齐，南侧顶对齐；显式属性再覆盖。</summary>
    private static (Map.Label.Directions, Map.Label.Alignments, Map.Label.VerticalAlignments, BorderFlags, bool) ReadLabelStyle(XmlElement e)
    {
        var dir = Map.Label.Directions.NE;
        var align = Map.Label.Alignments.Left;
        var valign = Map.Label.VerticalAlignments.Bottom;
        var border = BorderFlags.None;
        if (e.GetAttribute("LabelOrientation") != "")
        {
            dir = Enum.Parse<Map.Label.Directions>(e.GetAttribute("LabelOrientation"));
            if (dir > Map.Label.Directions.S) align = Map.Label.Alignments.Right;
            if (dir > Map.Label.Directions.E && dir < Map.Label.Directions.W) valign = Map.Label.VerticalAlignments.Top;
        }
        var leader = !e.GetAttribute("HasLeader").Equals("false", StringComparison.OrdinalIgnoreCase);
        if (e.GetAttribute("Alignment") != "") align = Enum.Parse<Map.Label.Alignments>(e.GetAttribute("Alignment"));
        if (e.GetAttribute("VerticalAlignment") != "") valign = Enum.Parse<Map.Label.VerticalAlignments>(e.GetAttribute("VerticalAlignment"));
        if (!string.IsNullOrEmpty(e.GetAttribute("Border"))) border = Enum.Parse<BorderFlags>(e.GetAttribute("Border"));
        return (dir, align, valign, border, leader);
    }

    /// <summary>"起点.航路.终点"：沿航路取两点之间（含两端）的所有航路点。</summary>
    private static void AddAirwaySegment(List<Coordinate> points, string text, string file)
    {
        var s = text.Split('.');
        if (Airspace2.GetAirway(s[1].ToUpperInvariant()) is not { } awy) return;
        var a = awy.Intersections.FindIndex(i => i.Name == Airspace2.FilterNavaidName(s[0].ToUpperInvariant()));
        var b = awy.Intersections.FindIndex(i => i.Name == Airspace2.FilterNavaidName(s[2].ToUpperInvariant()));
        if (a < 0 || b < 0)
        {
            Errors.Add(new Exception($"无效航路段 {text}"), file);
            return;
        }
        if (b < a) (a, b) = (b, a);
        for (var n = a; n <= b && n < awy.Intersections.Count; n++)
        {
            var ll = awy.Intersections[n].LatLong;
            if (points.Count > 0) points.AddRange(Conversions.CreateGreatCircleSegments(points[^1], ll));
            points.Add(ll);
        }
    }

    /// <summary>
    /// 解析一个点：ISO 坐标、航路点名（可带 VOR/NDB/TAC 后缀）、或 "航路点 + 3 位方位 + 3 位距离"（如 PIKAS090020）。
    /// vatSys 解析失败时返回 (0,0) 并照样连线，这里改为返回 null 并跳过该点。
    /// </summary>
    private static Coordinate ParsePoint(string text, Coordinate center)
    {
        var t = text.ToUpperInvariant().Trim();
        if (Regex.IsMatch(t, @"^(\+|\-)\d+.\d+(\+|\-)\d+.\d+$"))
            return new Coordinate(t);

        t = Airspace2.FilterNavaidName(t, out var type);
        if (Airspace2.GetIntersection(t, center, type) is { } i)
            return i.LatLong;

        if (Regex.IsMatch(t, @"^\w{2,5}([0-2][0-9]|[3][0-5])[0-9]\d{3}$"))
        {
            var name = Regex.Split(t, @"\d")[0];
            if (Airspace2.GetIntersection(name, center, type) is { } baseFix)
            {
                var brg = t.Substring(name.Length, 3);
                var dist = t.Substring(name.Length + 3, 3);
                return Conversions.CalculateLLFromBearingRange(baseFix.LatLong, double.Parse(dist, Inv), double.Parse(brg, Inv));
            }
        }
        return null;
    }
}
