using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;

namespace vatsys;

/// <summary>
/// 限制区（vatSys RestrictedAreas）：读配置包 RestrictedAreas.xml，生效中和 15 分钟内生效的区域画到雷达上。
/// 限制区窗口里的修改只在本次运行有效，同 vatSys。DAIW 告警没有移植，DAIWEnabled 只保存。
/// </summary>
public partial class RestrictedAreas
{
    public enum AreaTypes { Danger, Restricted }

    public static RestrictedAreas Instance = new();
    public List<RestrictedArea> Areas = new();

    public partial class RestrictedArea
    {
        public string Name = "";
        public AreaTypes Type;
        public int AltitudeFloor, AltitudeCeiling;
        public bool DAIWEnabled;
        public DisplayMaps.Map.Patterns LinePattern;
        public DisplayMaps.Map.InfillTypes InfillType = DisplayMaps.Map.InfillTypes.None;
        public DisplayMaps.Map.Patterns InfillPattern;
        public Boundary Area = new();
        public List<Activation> Activations = new();

        public RestrictedArea() { }
        public RestrictedArea(string name, AreaTypes type, int floor, int ceiling) => (Name, Type, AltitudeFloor, AltitudeCeiling) = (name, type, floor, ceiling);

        public bool IsActive() => IsActive(DateTime.UtcNow);
        public bool IsPreActive() => IsActive(DateTime.UtcNow.AddMinutes(15));
        public bool IsActive(DateTime utc) => Activations.Any(a => a.Covers(utc));

        public partial class Activation
        {
            public bool H24;
            public string RawStart { get; set; } = "";
            public string RawEnd { get; set; } = "";

            public Activation() { }
            public Activation(string start, string end) => (RawStart, RawEnd) = (start, end);

            public static bool TryParse(string hhmm, out TimeSpan time)
            {
                bool ok = DateTime.TryParseExact((hhmm ?? "").Trim(), "HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t);
                time = t.TimeOfDay;
                return ok;
            }

            /// <summary>UTC 时刻在时段内；结束早于开始表示跨零点。</summary>
            public bool Covers(DateTime utc)
            {
                if (H24) return true;
                if (!TryParse(RawStart, out var start) || !TryParse(RawEnd, out var end)) return false;
                var now = utc.TimeOfDay;
                return start <= end ? now >= start && now < end : now >= start || now < end;
            }
        }

        public partial class Boundary { public List<Coordinate> List = new(); }
    }

    internal static void Load()
    {
        var file = Path.Combine(Profile.DatasetPath, "RestrictedAreas.xml");
        if (File.Exists(file))
        {
            try { Instance.Areas = Read(file); }
            catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException) { Errors.Add(new Exception(ex.Message), "RestrictedAreas.xml"); }
        }
        DisplayMaps.UpdateDynamicRMaps();
    }

    public static List<RestrictedArea> Read(string file)
    {
        var doc = new XmlDocument();
        doc.Load(file);
        var result = new List<RestrictedArea>();
        foreach (XmlElement e in doc.GetElementsByTagName("RestrictedArea"))
        {
            var name = e.GetAttribute("Name");
            try
            {
                T Enum<T>(string attribute, T fallback) where T : struct => e.HasAttribute(attribute) ? System.Enum.Parse<T>(e.GetAttribute(attribute), true) : fallback;
                int Int(string attribute) => int.TryParse(e.GetAttribute(attribute), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
                var area = new RestrictedArea(name, Enum("Type", AreaTypes.Danger), Int("AltitudeFloor"), Int("AltitudeCeiling"))
                {
                    DAIWEnabled = Bool(e, "DAIWEnabled"),
                    LinePattern = Enum("LinePattern", default(DisplayMaps.Map.Patterns)),
                    InfillType = Enum("InfillType", DisplayMaps.Map.InfillTypes.None),
                    InfillPattern = Enum("InfillPattern", default(DisplayMaps.Map.Patterns)),
                };
                foreach (var point in (e["Area"]?.InnerText ?? "").Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    area.Area.List.Add(new Coordinate(point));
                if (area.Area.List.Count < 3) throw new FormatException("区域至少要有三个点。");
                foreach (XmlElement a in e.GetElementsByTagName("Activation"))
                    area.Activations.Add(new(a.GetAttribute("Start"), a.GetAttribute("End")) { H24 = Bool(a, "H24") });
                result.Add(area);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
            {
                Errors.Add(new Exception($"限制区 {name} 无效：{ex.Message}"), "RestrictedAreas.xml");
            }
        }
        return result;
    }

    private static bool Bool(XmlElement e, string name) => e.GetAttribute(name).Trim().ToLowerInvariant() is "true" or "1";

    private static int lastMinute = -1;

    /// <summary>每分钟按生效时段重建动态地图。主窗口定时调用，返回是否重建。</summary>
    public static bool Tick(DateTime utc)
    {
        if (utc.Minute == lastMinute) return false;
        lastMinute = utc.Minute;
        if (Instance.Areas.Count == 0) return false;
        DisplayMaps.UpdateDynamicRMaps();
        return true;
    }
}
