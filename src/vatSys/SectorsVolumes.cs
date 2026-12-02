using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace vatsys;

/// <summary>
/// 扇区与空域体，移植自 vatSys SectorsVolumes：
/// Volumes.xml 里先读 Boundary（边界线段），再把 Volume 引用的多段边界首尾相接成闭合多边形；
/// Sectors.xml 里的 Sector 由若干 Volume 组成，ResponsibleSectors 指定其下属扇区（合并扇区）。
/// </summary>
public static partial class SectorsVolumes
{
    public partial class Sector : IEquatable<Sector>
    {
        public const string DummySectorName = "* Dummy *";

        public string Name = "";
        public string FullName = "";
        public string Callsign = "";
        public uint Frequency;
        /// <summary>是否出现在移交窗口（默认：有空域体或有下属扇区）。</summary>
        public bool HandoffEligible;
        /// <summary>是否出现在扇区配置窗口（默认同上）。</summary>
        public bool CSECEligible;
        public List<Volume> Volumes = new();
        public List<Sector> SubSectors = new();

        public bool IsDummy => FullName == DummySectorName;

        /// <summary>level = -1 时不判断高度。高度区间为 (LowerLevel, UpperLevel]。</summary>
        public bool IsInSector(Coordinate point, int level) =>
            Volumes.Any(v => (level == -1 || (level <= v.UpperLevel && level > v.LowerLevel)) && Conversions.IsLatlonInPoly(point, v.Boundary));

        public bool Equals(Sector other) => other is not null && Callsign == other.Callsign;
        public override bool Equals(object obj) => Equals(obj as Sector);
        public override int GetHashCode() => Callsign.GetHashCode();
        public override string ToString() => Name;
    }

    public partial class Volume
    {
        public string Name = "";
        public int LowerLevel;
        public int UpperLevel = 99999;
        public List<Coordinate> Boundary = new();
    }

    public partial class Boundary
    {
        public string Name = "";
        public List<Coordinate> LLPoints = new();
    }

    public static List<Volume> Volumes = new();
    public static List<Boundary> Boundaries = new();
    public static List<Sector> Sectors = new();

    /// <summary>每个扇区 → 它包含的扇区（有下属扇区时：自身（若有空域体）+ 下属扇区；否则为空）。</summary>
    public static Dictionary<Sector, IList<Sector>> SectorGroupings = new();

    public static bool Loaded;

    internal static void LoadSectorsAndVolumes()
    {
        LoadVolumes(Path.Combine(Profile.DatasetPath, "Volumes.xml"));
        LoadSectors(Path.Combine(Profile.DatasetPath, "Sectors.xml"));
        LoadSectorGroupings();
        Loaded = true;
    }

    private static void LoadSectorGroupings()
    {
        foreach (var sector in Sectors)
        {
            var list = new List<Sector>();
            if (sector.SubSectors.Count > 0)
            {
                if (sector.Volumes.Count > 0) list.Add(sector);
                list.AddRange(sector.SubSectors);
            }
            SectorGroupings.TryAdd(sector, list);
        }
    }

    private static void LoadVolumes(string path)
    {
        var doc = new XmlDocument();
        try { doc.Load(path); }
        catch (Exception ex) { Errors.Add(new Exception(ex.Message), "Volumes.xml"); return; }

        foreach (XmlElement e in doc.GetElementsByTagName("Boundary"))
        {
            var boundary = new Boundary { Name = e.GetAttribute("Name") };
            try
            {
                foreach (var part in e.InnerText.Split('/'))
                {
                    var c = new Coordinate(part.Trim());
                    // 正好在极点时投影会出问题，vatSys 挪开一点
                    if (c.Latitude == 90.0) c.Latitude = 89.999;
                    else if (c.Latitude == -90.0) c.Latitude = -89.999;
                    boundary.LLPoints.Add(c);
                }
            }
            catch (Exception ex) { Errors.Add(new Exception($"边界 {boundary.Name}：{ex.Message}"), "Volumes.xml"); }
            Boundaries.Add(boundary);
        }

        foreach (XmlElement e in doc.GetElementsByTagName("Volume"))
        {
            var volume = new Volume { Name = e.GetAttribute("Name") };
            try
            {
                volume.LowerLevel = int.Parse(e.GetAttribute("LowerLimit"));
                volume.UpperLevel = int.Parse(e.GetAttribute("UpperLimit"));
            }
            catch (Exception ex) { Errors.Add(new Exception($"空域体 {volume.Name}：{ex.Message}"), "Volumes.xml"); continue; }

            var list = new List<Boundary>();
            foreach (XmlElement be in e.GetElementsByTagName("Boundaries"))
                foreach (var name in be.InnerText.Split(','))
                    if (Boundaries.FirstOrDefault(b => b.Name == name.Trim()) is { } b)
                        list.Add(b);
            list.RemoveAll(b => b.LLPoints.Count == 0);

            if (list.Count > 0)
            {
                // 前两段边界：按端点最近的组合调整方向，使第一段的尾接第二段的头
                if (list.Count > 1)
                {
                    var head0 = list[0].LLPoints[0];
                    var tail0 = list[0].LLPoints[^1];
                    var head1 = list[1].LLPoints[0];
                    var tail1 = list[1].LLPoints[^1];
                    double[] d =
                    [
                        Conversions.CalculateDistance(tail0, head1),
                        Conversions.CalculateDistance(tail0, tail1),
                        Conversions.CalculateDistance(head0, head1),
                        Conversions.CalculateDistance(head0, tail1),
                    ];
                    var min = d.Min();
                    if (min == d[1]) list[1].LLPoints.Reverse();
                    else if (min == d[2]) list[0].LLPoints.Reverse();
                    else if (min == d[3])
                    {
                        list[0].LLPoints.Reverse();
                        list[1].LLPoints.Reverse();
                    }
                }
                volume.Boundary.AddRange(list[0].LLPoints);
            }
            for (var i = 1; i < list.Count; i++)
            {
                var prevTail = list[i - 1].LLPoints[^1];
                if (Conversions.CalculateDistance(list[i].LLPoints[^1], prevTail) < Conversions.CalculateDistance(list[i].LLPoints[0], prevTail))
                    list[i].LLPoints.Reverse();
                volume.Boundary.AddRange(list[i].LLPoints);
            }
            // 去掉连续重复点
            for (var i = 1; i < volume.Boundary.Count; i++)
            {
                if (Conversions.CalculateDistance(volume.Boundary[i - 1], volume.Boundary[i]) < 1E-06)
                {
                    volume.Boundary.RemoveAt(i);
                    i--;
                }
            }
            if (!string.IsNullOrEmpty(volume.Name) && volume.Boundary.Count != 0)
            {
                if (!volume.Boundary[^1].Equals(volume.Boundary[0]))
                    volume.Boundary.Add(volume.Boundary[0]);
                Volumes.Add(volume);
            }
        }
    }

    private static void LoadSectors(string path)
    {
        var doc = new XmlDocument();
        try { doc.Load(path); }
        catch (Exception ex) { Errors.Add(new Exception(ex.Message), "Sectors.xml"); return; }

        var elements = doc.GetElementsByTagName("Sector").Cast<XmlElement>().ToList();

        // 第一遍：扇区本身与空域体
        foreach (var e in elements)
        {
            Sector sector;
            try { sector = ReadSector(e); }
            catch (Exception ex) { Errors.Add(new Exception($"扇区 {e.GetAttribute("Name")}：{ex.Message}"), "Sectors.xml"); continue; }

            if (e["Volumes"] is { } vols)
                foreach (var name in vols.InnerText.Split(','))
                    if (Volumes.SingleOrDefault(v => v.Name == name.Trim()) is { } v)
                        sector.Volumes.Add(v);

            var hasResponsible = e["ResponsibleSectors"] is { InnerText.Length: > 0 };
            sector.HandoffEligible = sector.Volumes.Count > 0 || hasResponsible;
            if (e.HasAttribute("DisplayInHandoffWindow"))
                sector.HandoffEligible = bool.Parse(e.GetAttribute("DisplayInHandoffWindow"));
            sector.CSECEligible = sector.Volumes.Count > 0 || hasResponsible;
            if (e.HasAttribute("DisplayInSectorsWindow"))
                sector.CSECEligible = bool.Parse(e.GetAttribute("DisplayInSectorsWindow"));

            if (sector.Name != "") Sectors.Add(sector);
        }

        // 第二遍：下属扇区（ResponsibleSectors），没有空域体的合并扇区在这里才加入
        foreach (var e in elements)
        {
            if (e["ResponsibleSectors"] is not { } responsible) continue;
            var sector = Sectors.SingleOrDefault(s => s.Name == e.GetAttribute("Name"));
            if (sector is null)
            {
                try { sector = ReadSector(e); }
                catch (Exception ex) { Errors.Add(new Exception($"扇区 {e.GetAttribute("Name")}：{ex.Message}"), "Sectors.xml"); continue; }
            }
            foreach (var name in responsible.InnerText.Split(','))
                if (Sectors.SingleOrDefault(s => s.Name == name.Trim()) is { } sub)
                    sector.SubSectors.Add(sub);
            if (sector.Name != "" && !Sectors.Contains(sector) && sector.SubSectors.Count != 0)
                Sectors.Add(sector);
        }
    }

    private static Sector ReadSector(XmlElement e) => new()
    {
        Name = e.GetAttribute("Name"),
        FullName = e.HasAttribute("FullName") ? e.GetAttribute("FullName") : "",
        Callsign = e.GetAttribute("Callsign"),
        Frequency = Conversions.FrequencyToUInt(e.GetAttribute("Frequency")),
    };

    public static Sector FindSector(Volume volume) => Sectors.FirstOrDefault(s => s.Volumes.Contains(volume));

    internal static Sector CreateDummySector(string callsign)
    {
        var existing = Sectors.Find(s => s.Callsign == callsign);
        return new Sector { Name = existing?.Name ?? callsign, Callsign = callsign, FullName = Sector.DummySectorName };
    }
}
