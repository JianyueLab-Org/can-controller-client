using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace vatsys;

/// <summary>席位，移植自 vatSys LogicalPositions（读取显示、扇区、管制员信息、CFL 等字段；进程单窗口布局尚未接入）。</summary>
public static partial class LogicalPositions
{
    public enum PositionTypes { ASD, ASMGCS }

    public partial class Position
    {
        public string Name;
        public string Group;
        public Airspace2.Airport ASMGCSAirport;
        public int DefaultRange;
        public float Rotation;
        public float MagneticVariation;
        public Coordinate DefaultCenter;
        public PositionTypes Type;
        public string ATISEditorAirport = "";
        public int CFLQuickLevel = -1;
        public ControllerInfoDefinition[] ControllerInfo;
        public Coordinate[] ManualVisCenters;
        public int TransitionAltitude = -1;
        public int VisibilityRange = -1;
        public bool DynamicInfill = true;
        public List<SectorsVolumes.Sector> Sectors = new();
        public List<DisplayMaps.Map> Maps = new();
        public List<string> ATISAirports = new();
        public List<string> ArrivalListAirports = new();
        public List<int> CFLOptions = new();

        public override string ToString() => Name;
    }

    public partial class ControllerInfoDefinition
    {
        public string Callsign { get; }
        public IList<string> Lines { get; }

        public ControllerInfoDefinition(string callsign, string[] lines)
        {
            Callsign = callsign;
            Lines = lines;
        }
    }

    public static bool Loaded { get; private set; }

    public static List<Position> Positions { get; } = new();

    internal static void Load()
    {
        var doc = new XmlDocument();
        try { doc.Load(Path.Combine(Profile.DatasetPath, "Positions.xml")); }
        catch (Exception ex) { Errors.Add(new Exception(ex.Message), "Positions.xml"); return; }

        var inv = CultureInfo.InvariantCulture;
        foreach (XmlElement e in doc.GetElementsByTagName("Position"))
        {
            if (!e.HasAttribute("Name")) continue;
            try
            {
                var p = new Position
                {
                    Name = e.GetAttribute("Name"),
                    Group = e.ParentNode?.Name == "Group" ? ((XmlElement)e.ParentNode).GetAttribute("Name") : "",
                    Type = Enum.Parse<PositionTypes>(e.GetAttribute("Type")),
                };
                if (p.Type == PositionTypes.ASMGCS)
                {
                    if (!e.HasAttribute("ASMGCSAirport")) continue;
                    p.ASMGCSAirport = Airspace2.GetAirport(e.GetAttribute("ASMGCSAirport"));
                    if (p.ASMGCSAirport == null) continue;
                }
                p.DefaultRange = int.Parse(e.GetAttribute("DefaultRange"), inv);
                p.DefaultCenter = new Coordinate(e.GetAttribute("DefaultCenter"));
                if (e.HasAttribute("Rotation")) p.Rotation = float.Parse(e.GetAttribute("Rotation"), inv);
                if (e.HasAttribute("MagneticVariation")) p.MagneticVariation = float.Parse(e.GetAttribute("MagneticVariation"), inv);
                if (e.HasAttribute("DynamicInfill")) p.DynamicInfill = bool.Parse(e.GetAttribute("DynamicInfill"));
                if (e.HasAttribute("VisibilityRange")) p.VisibilityRange = int.Parse(e.GetAttribute("VisibilityRange"), inv);
                if (e.HasAttribute("TransitionAltitude")) p.TransitionAltitude = int.Parse(e.GetAttribute("TransitionAltitude"), inv);

                foreach (XmlElement se in e.GetElementsByTagName("Sectors"))
                    foreach (XmlElement sec in se.GetElementsByTagName("Sector"))
                        if (SectorsVolumes.Sectors.SingleOrDefault(x => x.Name == sec.GetAttribute("Name")) is { } sector)
                            p.Sectors.Add(sector);

                foreach (XmlElement me in e.GetElementsByTagName("Maps"))
                {
                    foreach (XmlElement m in me.GetElementsByTagName("Map"))
                    {
                        var name = m.GetAttribute("Name");
                        var folder = "";
                        if (Regex.IsMatch(name, @"\\|\/"))
                        {
                            var parts = Regex.Split(name, @"\\|\/");
                            if (parts.Length != 2) throw new ArgumentException("无效的 文件夹/地图 名称", name);
                            folder = parts[0];
                            name = parts[1];
                        }
                        if (DisplayMaps.Maps.FirstOrDefault(x => x.Folder == folder && x.Name == name) is { } map)
                            p.Maps.Add(map);
                    }
                }

                foreach (XmlElement ae in e.GetElementsByTagName("ATIS"))
                {
                    foreach (XmlElement ed in ae.GetElementsByTagName("Editor"))
                        p.ATISEditorAirport = ed.GetAttribute("Airport");
                    foreach (XmlElement w in ae.GetElementsByTagName("Window"))
                        p.ATISAirports.Add(w.GetAttribute("Airport"));
                }
                foreach (XmlElement al in e.GetElementsByTagName("ArrivalLists"))
                    foreach (XmlElement a in al.GetElementsByTagName("Airport"))
                        p.ArrivalListAirports.Add(a.GetAttribute("Name"));

                var infos = new List<ControllerInfoDefinition>();
                foreach (XmlElement ci in e.GetElementsByTagName("ControllerInfo"))
                    infos.Add(new ControllerInfoDefinition(ci.GetAttribute("Callsign"),
                        ci.GetElementsByTagName("Line").Cast<XmlElement>().Select(l => l.InnerText).ToArray()));
                p.ControllerInfo = infos.ToArray();

                var vis = e.GetElementsByTagName("ManualVisibility").Cast<XmlElement>()
                    .SelectMany(v => v.GetElementsByTagName("Point").Cast<XmlElement>())
                    .Select(pt => new Coordinate(pt.InnerText.Trim())).ToArray();
                if (vis.Length > 0) p.ManualVisCenters = vis;

                foreach (XmlElement cfl in e.GetElementsByTagName("CFL"))
                {
                    if (cfl.HasAttribute("QuickLevel")) p.CFLQuickLevel = int.Parse(cfl.GetAttribute("QuickLevel"), inv);
                    foreach (XmlElement levels in cfl.GetElementsByTagName("AdditionalLevels"))
                        foreach (var value in levels.InnerText.Split(','))
                            if (int.TryParse(value.Trim(), out var feet)) p.CFLOptions.Add(feet);
                    foreach (XmlElement lv in cfl.GetElementsByTagName("Level"))
                        if (int.TryParse(lv.InnerText, out var level)) p.CFLOptions.Add(level);
                }

                Positions.Add(p);
            }
            catch (Exception ex) { Errors.Add(new Exception($"席位 {e.GetAttribute("Name")}：{ex.Message}"), "Positions.xml"); }
        }
        Loaded = true;
    }
}
