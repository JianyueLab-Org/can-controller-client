using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace vatsys;

/// <summary>
/// 航路点 / 导航台 / 机场 / 航路数据，移植自 vatSys Airspace2（不含 SID/STAR/进近的解析）。
/// 数据来源与 vatSys 相同：NavData（Navigraph 格式 txt）+ 配置包 Airspace.xml，Airspace.xml 优先。
/// </summary>
public static partial class Airspace2
{
    public partial class Airway
    {
        public string Name;
        public List<Intersection> Intersections = new();
    }

    [Serializable]
    public partial class Intersection
    {
        public enum Types { Fix, Navaid, Airport, Unknown }
        public enum NavaidTypes { None, VOR, NDB, TAC }

        public string Name = "";
        public string FullName = "";
        public Types Type = Types.Unknown;
        public NavaidTypes NavaidType;
        public Coordinate LatLong = new();

        public Intersection() { }

        public Intersection(string name, Coordinate latLong)
        {
            Name = name;
            LatLong = latLong;
        }

        public override bool Equals(object obj) =>
            obj is Intersection i ? Name == i.Name && LatLong.Equals(i.LatLong) : base.Equals(obj);

        public override int GetHashCode() => Name.GetHashCode();
    }

    public partial class Airport
    {
        public partial class Runway
        {
            public string Name = "";
            public Coordinate LatLong = new();

            public Runway() { }

            public Runway(string name, Coordinate latLong)
            {
                Name = name;
                LatLong = latLong;
            }
        }

        public string ICAOName = "";
        public string FullName = "";
        public int Elevation = -1;
        public Coordinate LatLong = new();
        public List<Runway> Runways = new();
    }

    private static readonly Dictionary<string, Airway> navigraphAirways = new();
    private static readonly Dictionary<string, List<Intersection>> navigraphIntersections = new();
    internal static readonly Dictionary<string, Airport> Airports = new();
    /// <summary>配置包 Airspace.xml 的 SystemRunways 列出的机场。</summary>
    internal static readonly SortedSet<string> SystemAirports = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Airway> Airways = new();
    private static readonly Dictionary<string, List<Intersection>> Intersections = new();

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Cycle { get; private set; } = "";
    public static string Version { get; private set; } = "";
    public static string Description => Cycle + "r" + Version;
    public static DateTime ValidFrom { get; private set; } = DateTime.MinValue;
    public static DateTime ValidTo { get; private set; } = DateTime.MinValue;
    internal static bool Loaded;

    private static string[] ReadDataLines(string path) =>
        File.Exists(path) ? File.ReadAllLines(path).Where(s => s.Length > 0 && s[0] != ';').ToArray() : Array.Empty<string>();

    internal static void LoadNavData()
    {
        var folder = Helpers.GetNavDataFolder();
        var cycleFile = Path.Combine(folder, "cycle_info.txt");
        if (File.Exists(cycleFile))
            ParseCycleInfoFile(File.ReadAllLines(cycleFile));
        else
            Errors.Add(new Exception("找不到 NavData（Navigraph 数据）：" + folder), "Airspace");

        foreach (var line in ReadDataLines(Path.Combine(folder, "ints.txt")))
            if (CreateIntersectionFromData(line, Intersection.Types.Fix) is { } i)
                AddTo(navigraphIntersections, i);

        foreach (var line in ReadDataLines(Path.Combine(folder, "apts.txt")))
        {
            if (CreateAirportFromData(line) is not { } apt) continue;
            Airports[apt.ICAOName] = apt;
            // 机场覆盖同名航路点
            navigraphIntersections[apt.ICAOName] = new List<Intersection>
            {
                new() { Name = apt.ICAOName, FullName = apt.FullName, LatLong = apt.LatLong, Type = Intersection.Types.Airport },
            };
        }

        foreach (var line in ReadDataLines(Path.Combine(folder, "navs.txt")))
            if (CreateIntersectionFromData(line, Intersection.Types.Navaid) is { } i)
                AddTo(navigraphIntersections, i);

        foreach (var line in ReadDataLines(Path.Combine(folder, "awys.txt")))
            ParseAirwayData(line);

        LoadAirspaceXml(Path.Combine(Profile.DatasetPath, "Airspace.xml"));
        Loaded = true;
    }

    private static void ParseCycleInfoFile(string[] lines)
    {
        static string Value(string[] lines, string prefix) =>
            lines.FirstOrDefault(s => s.StartsWith(prefix) && s.Contains(':'))?.Split(':', 2)[1].Trim() ?? "";
        Cycle = Value(lines, "AIRAC cycle");
        Version = Value(lines, "Version");
        var valid = Value(lines, "Valid (").Split('-');
        if (valid.Length > 1
            && DateTime.TryParse(valid[0].Trim(), Inv, DateTimeStyles.None, out var from)
            && DateTime.TryParse(valid[1].Trim(), Inv, DateTimeStyles.None, out var to))
        {
            ValidFrom = from;
            ValidTo = to;
            if (DateTime.Now.Date > to.Date)
                Errors.Add(new Exception($"AIRAC 周期 {Cycle} 已于 {to:yyyy-MM-dd} 过期"), "NavData");
        }
    }

    private static void AddTo(Dictionary<string, List<Intersection>> dict, Intersection i)
    {
        if (dict.TryGetValue(i.Name, out var list)) list.Add(i);
        else dict.Add(i.Name, new List<Intersection> { i });
    }

    private static void LoadAirspaceXml(string path)
    {
        var doc = new XmlDocument();
        try { doc.Load(path); }
        catch (Exception ex) { Errors.Add(new Exception(ex.Message), "Airspace.xml"); return; }

        if (doc.GetElementsByTagName("Airspace") is not { Count: > 0 } roots) return;
        var root = (XmlElement)roots[0];

        if (root.GetElementsByTagName("Intersections") is { Count: > 0 } ints)
        {
            foreach (XmlElement p in ((XmlElement)ints[0]).GetElementsByTagName("Point"))
            {
                if (!p.HasAttribute("Name")) continue;
                try
                {
                    var i = new Intersection(p.GetAttribute("Name").Trim().ToUpperInvariant(), new Coordinate(p.InnerText.Trim()));
                    if (p.GetAttribute("Type") == "Navaid")
                        i.NavaidType = Enum.Parse<Intersection.NavaidTypes>(p.GetAttribute("NavaidType"));
                    if (i.Name.Length == 0) continue;
                    if (p.HasAttribute("FullName")) i.FullName = p.GetAttribute("FullName");
                    AddTo(Intersections, i);
                }
                catch (Exception ex) { Errors.Add(new Exception($"航路点 {p.GetAttribute("Name")}：{ex.Message}"), "Airspace.xml"); }
            }
        }

        if (root.GetElementsByTagName("SystemRunways") is { Count: > 0 } system)
            foreach (XmlElement e in ((XmlElement)system[0]).GetElementsByTagName("Airport"))
                if (e.GetAttribute("Name").Trim().ToUpperInvariant() is { Length: 4 } name) SystemAirports.Add(name);

        if (root.GetElementsByTagName("Airports") is { Count: > 0 } apts)
        {
            foreach (XmlElement e in ((XmlElement)apts[0]).GetElementsByTagName("Airport"))
            {
                if (!e.HasAttribute("ICAO") || !e.HasAttribute("Position")) continue;
                Airport apt;
                try
                {
                    apt = new Airport
                    {
                        ICAOName = e.GetAttribute("ICAO").Trim().ToUpperInvariant(),
                        LatLong = new Coordinate(e.GetAttribute("Position").Trim().ToUpperInvariant()),
                        FullName = e.GetAttribute("FullName").Trim(),
                    };
                    if (!string.IsNullOrEmpty(e.GetAttribute("Elevation"))) apt.Elevation = int.Parse(e.GetAttribute("Elevation").Trim(), Inv);
                    foreach (XmlElement r in e.GetElementsByTagName("Runway"))
                        if (r.HasAttribute("Name") && r.HasAttribute("Position"))
                            apt.Runways.Add(new Airport.Runway(r.GetAttribute("Name").Trim().ToUpperInvariant(),
                                new Coordinate(r.GetAttribute("Position").Trim().ToUpperInvariant())));
                }
                catch (Exception ex) { Errors.Add(new Exception($"机场 {e.GetAttribute("ICAO")}：{ex.Message}"), "Airspace.xml"); continue; }

                if (Airports.TryGetValue(apt.ICAOName, out var existing))
                {
                    existing.LatLong = apt.LatLong;
                    if (apt.Elevation != -1) existing.Elevation = apt.Elevation;
                    if (apt.FullName.Length > 0) existing.FullName = apt.FullName;
                    if (apt.Runways.Count > 0) existing.Runways = apt.Runways;
                }
                else Airports.Add(apt.ICAOName, apt);

                if (GetIntersection(apt.ICAOName) is { } i)
                {
                    i.LatLong = apt.LatLong;
                    i.FullName = apt.FullName;
                }
                else Intersections.Add(apt.ICAOName, new List<Intersection>
                {
                    new(apt.ICAOName, apt.LatLong) { FullName = apt.FullName, Type = Intersection.Types.Airport },
                });
            }
        }

        if (root.GetElementsByTagName("Airways") is { Count: > 0 } awys)
        {
            foreach (XmlElement e in ((XmlElement)awys[0]).GetElementsByTagName("Airway"))
            {
                var awy = new Airway { Name = e.GetAttribute("Name").Trim().ToUpperInvariant() };
                if (ParseIntersections(e.InnerText) is not { } list) continue;
                awy.Intersections = list;
                // 配置包里的航路只是 Navigraph 航路的一段时，用 Navigraph 数据把两头补全
                if (navigraphAirways.TryGetValue(awy.Name, out var nav) && list.Count > 1 && nav.Intersections.Count > list.Count
                    && (list[0].Name != nav.Intersections[0].Name || list[^1].Name != nav.Intersections[^1].Name)
                    && (list[0].Name != nav.Intersections[^1].Name || list[^1].Name != nav.Intersections[0].Name))
                    JoinAirways(list, nav.Intersections);
                Airways.TryAdd(awy.Name, awy);
            }
        }
    }

    private static List<Intersection> ParseIntersections(string inner)
    {
        var text = inner.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (text.Length == 0) return null;
        var list = new List<Intersection>();
        Coordinate qualify = null;
        foreach (var raw in text.Split('/'))
        {
            var name = FilterNavaidName(raw.Trim().ToUpperInvariant(), out var type);
            if (GetIntersection(name, qualify, type) is not { } i) return null;
            list.Add(i);
            qualify = i.LatLong;
        }
        return list.Count > 0 ? list : null;
    }

    private static bool JoinAirways(List<Intersection> awy, List<Intersection> navi)
    {
        var first = navi.FindIndex(i => i.Name == awy[0].Name && Conversions.CalculateDistance(i.LatLong, awy[0].LatLong) < 0.1);
        if (first == -1) return false;
        var last = navi.FindIndex(i => i.Name == awy[^1].Name && Conversions.CalculateDistance(i.LatLong, awy[^1].LatLong) < 0.1);
        if (first == 0 || first == navi.Count - 1)
        {
            awy.Reverse();
            return JoinAirways(awy, navi);
        }
        var second = navi.FindIndex(i => i.Name == awy[1].Name && Conversions.CalculateDistance(i.LatLong, awy[1].LatLong) < 0.1);
        if (second == -1) return false;
        if (second < first)
        {
            navi.Reverse();
            return JoinAirways(awy, navi);
        }
        awy.InsertRange(0, navi.GetRange(0, first));
        if (last != -1 && last < navi.Count - 1)
        {
            last++;
            awy.AddRange(navi.GetRange(last, navi.Count - last));
        }
        return true;
    }

    public static string FilterNavaidName(string name) => FilterNavaidName(name, out _);

    /// <summary>"ABC VOR" / "ABC NDB123456" → "ABC" 并给出导航台类型。</summary>
    public static string FilterNavaidName(string name, out Intersection.NavaidTypes type)
    {
        foreach (var t in new[] { Intersection.NavaidTypes.VOR, Intersection.NavaidTypes.NDB, Intersection.NavaidTypes.TAC })
        {
            if (Regex.IsMatch(name, $@"^\w{{1,5}}\s{t}(\d{{6}})?$"))
            {
                type = t;
                return Regex.Replace(name, $@"\s{t}(\d{{6}})?$", "$1");
            }
        }
        type = Intersection.NavaidTypes.None;
        return name;
    }

    private static void ParseAirwayData(string data)
    {
        var s = data.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (s.Length < 5) return;
        Airway awy;
        if (s[1] == "0001")
        {
            awy = new Airway { Name = s[0] };
            navigraphAirways[awy.Name] = awy;
        }
        else if (!navigraphAirways.TryGetValue(s[0], out awy)) return;
        awy.Intersections.Add(new Intersection(s[2].Trim(), new Coordinate(double.Parse(s[3], Inv), double.Parse(s[4], Inv))));
    }

    private static Airport CreateAirportFromData(string data)
    {
        var s = data.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (s.Length < 5 || s[2].Contains('.')) return null;
        var apt = new Airport
        {
            ICAOName = s[0],
            FullName = s[1],
            Elevation = int.Parse(s[2], Inv),
            LatLong = new Coordinate(float.Parse(s[3], Inv), float.Parse(s[4], Inv)),
        };
        for (var n = 5; n < s.Length; n++)
        {
            var r = s[n].Split('_');
            if (r.Length == 6)
                apt.Runways.Add(new Airport.Runway(r[0], new Coordinate(float.Parse(r[2], Inv), float.Parse(r[3], Inv))));
        }
        return apt;
    }

    private static Intersection CreateIntersectionFromData(string data, Intersection.Types type)
    {
        var s = data.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (s.Length < 4) return null;
        var i = new Intersection
        {
            Name = s[0],
            FullName = s[1].Replace('_', ' ').Trim(),
            LatLong = new Coordinate(float.Parse(s[2], Inv), float.Parse(s[3], Inv)),
            Type = type,
        };
        if (type == Intersection.Types.Navaid && s.Length > 4)
        {
            i.FullName += " " + s[4];
            i.NavaidType = Enum.TryParse<Intersection.NavaidTypes>(s[4], out var nt) ? nt : Intersection.NavaidTypes.None;
        }
        return i;
    }

    public static Airport GetAirport(string icaoname) => Airports.TryGetValue(icaoname, out var a) ? a : null;

    public static Intersection FindIntersection(Coordinate location, double distTol) =>
        Intersections.Values.Concat(navigraphIntersections.Values).SelectMany(l => l)
            .FirstOrDefault(i => Conversions.CalculateDistance(i.LatLong, location) < distTol);

    public static Airport FindClosestAirport(Coordinate pos) =>
        Airports.Values.OrderBy(a => Conversions.CalculateDistance(a.LatLong, pos)).FirstOrDefault();

    internal static IEnumerable<Airport> ProfileAirports => Airports.Values;

    internal static IEnumerable<Intersection> ProfileFixes => Intersections.Values.SelectMany(points => points);

    public static Intersection GetIntersection(string name, Coordinate latlongQualify = null, Intersection.NavaidTypes navaidType = Intersection.NavaidTypes.None)
    {
        if (Intersections.TryGetValue(name, out var list))
        {
            IEnumerable<Intersection> l = list;
            if (navaidType != Intersection.NavaidTypes.None) l = l.Where(i => i.NavaidType == navaidType);
            return latlongQualify != null
                ? l.OrderBy(i => Conversions.CalculateDistance(latlongQualify, i.LatLong)).FirstOrDefault()
                : l.FirstOrDefault();
        }

        if (!navigraphIntersections.TryGetValue(name, out list)) return null;
        if (list.Count == 1) return list[0];
        if (navaidType != Intersection.NavaidTypes.None) list = list.Where(i => i.NavaidType == navaidType).ToList();
        if (list.Count == 1) return list[0];
        if (list.Count > 1)
            return latlongQualify != null ? list.OrderBy(i => Conversions.CalculateDistance(latlongQualify, i.LatLong)).First() : list[0];
        return null;
    }

    public static Airway GetAirway(string name) =>
        Airways.TryGetValue(name, out var a) || navigraphAirways.TryGetValue(name, out a) ? a : null;
}
