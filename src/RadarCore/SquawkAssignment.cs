using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace vatsys;

/// <summary>
/// vatSys SquawkAssignment：读配置包 SSRAssignment.xml 的编码组（Bin），按规则（扇区、呼号、起降机场、飞行规则、备注，正则）
/// 随机挑一个未被占用的离散编码。Excluded 的组永远不分配。
/// </summary>
public static partial class SquawkAssignment
{
    public sealed class AssignementRule
    {
        public readonly bool Excluded;
        public readonly string Sector = "", Callsign = "", Departure = "", Destination = "", FlightRules = "", Remarks = "";
        public readonly int[] Codes;

        public AssignementRule(int[] codes) => Codes = codes;

        public AssignementRule(bool excluded, string flightRules, string sector, string callsign, string departure, string destination,
            string remarks, int[] codes)
        {
            Excluded = excluded;
            FlightRules = flightRules;
            Sector = sector;
            Callsign = callsign;
            Departure = departure;
            Destination = destination;
            Remarks = remarks;
            Codes = codes;
        }
    }

    private static readonly List<AssignementRule> Rules = new();
    private static readonly Random randomSeed = new();
    private static bool loaded;

    public static bool Loaded => loaded;

    internal static void LoadCodes() => LoadCodes(Path.Combine(Profile.DatasetPath, "SSRAssignment.xml"));

    internal static void LoadCodes(string path)
    {
        Rules.Clear();
        var doc = new XmlDocument();
        try { doc.Load(path); }
        catch (Exception ex) { Errors.Add(new Exception(ex.Message) { Source = "SSRAssignment.xml" }); }
        foreach (XmlElement bin in doc.GetElementsByTagName("Bin"))
        {
            var codes = bin.GetElementsByTagName("Codes");
            if (codes.Count == 0) continue;
            var list = new List<int>();
            try
            {
                foreach (XmlElement c in codes)
                {
                    if (c.HasAttribute("Start") && c.HasAttribute("End"))
                        for (int j = Convert.ToInt32(c.GetAttribute("Start"), 8), end = Convert.ToInt32(c.GetAttribute("End"), 8); j <= end; j++)
                            if (IsCodeDiscrete(j)) list.Add(j);
                    if (c.InnerText != "")
                        list.AddRange(c.InnerText.Split(',').Select(t => Convert.ToInt32(t.Trim(), 8)));
                }
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
            {
                Errors.Add(new Exception("无效的应答机编码：" + ex.Message) { Source = "SSRAssignment.xml" });
                continue;
            }
            if (bin.GetElementsByTagName("Rule") is { Count: > 0 } rules)
            {
                var r = (XmlElement)rules[0];
                string A(string name) => r.HasAttribute(name) ? r.GetAttribute(name).Trim() : "";
                bool excluded = bool.TryParse(A("Excluded"), out var e) && e;
                Rules.Add(new AssignementRule(excluded, A("FlightRule"), A("Sector"), A("Callsign"), A("Departure"), A("Destination"), A("Remarks"), list.ToArray()));
            }
            else Rules.Add(new AssignementRule(list.ToArray()));
        }
        loaded = true;
    }

    public static int AssignCode() => AssignCode(null);

    public static int AssignCode(FDP2.FDR fdr)
    {
        if (fdr != null)
        {
            foreach (var rule in Rules)
            {
                if (rule.Excluded || rule.Codes.Length == 0 || !Matches(rule, fdr)) continue;
                var list = rule.Codes.ToList();
                while (list.Count > 0)
                {
                    int i = randomSeed.Next(list.Count);
                    if (IsCodeAvailable(list[i])) return list[i];
                    list.RemoveAt(i);
                }
            }
        }
        int code = randomSeed.Next(4096);
        for (int n = 0; n < 4096 && !(IsCodeDiscrete(code) && IsCodeAvailable(code)); n++) code = randomSeed.Next(4096);
        return code;
    }

    private static bool Matches(AssignementRule r, FDP2.FDR fdr)
    {
        static bool M(string pattern, string value)
        {
            if (pattern == "") return true;
            try { return Regex.IsMatch(value ?? "", pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100)); }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException) { return false; }
        }
        var sector = fdr.ControllingSector;
        bool sectorOk = r.Sector == "" || sector != null && (sector.Name == r.Sector || sector.SubSectors.Exists(s => s.Name == r.Sector));
        return sectorOk && M(r.Callsign, fdr.Callsign) && M(r.Departure, fdr.DepAirport) && M(r.Destination, fdr.DesAirport) &&
               M(r.FlightRules, fdr.FlightRules) && M(r.Remarks, fdr.Remarks);
    }

    public static bool IsCodeAvailable(int code) =>
        IsCodeDiscrete(code) && !Rules.Exists(r => r.Excluded && r.Codes.Contains(code)) &&
        !FDP2.GetFDRs.Any(f => f.AssignedSSRCode == code) && !RDP.QuickTags.Any(q => q.AssignedSSRCode == code);

    public static bool IsCodeDiscrete(int code) => code is >= 0 and <= 4095 && IsCodeDiscrete(Convert.ToString(code, 8));

    /// <summary>vatSys：0、末两位 00 或首两位 00 的编码不是离散码。</summary>
    public static bool IsCodeDiscrete(string code) =>
        !(code == "0" || code.Length > 1 && (code[^2..] == "00" || code[..2] == "00"));
}
