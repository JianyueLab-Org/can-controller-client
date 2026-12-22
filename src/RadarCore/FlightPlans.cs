using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace vatsys;

/// <summary>vatSys FDRParseException：Cause 为原因，OffendingElement 为出错的输入。</summary>
public partial class FDRParseException : Exception
{
    public string Cause { get; }
    public string OffendingElement { get; }

    public FDRParseException(string cause, string offendingElement)
        : base(offendingElement is { Length: > 0 } ? $"'{offendingElement}'：{cause}" : cause)
    {
        Cause = cause;
        OffendingElement = offendingElement ?? "";
    }
}

/// <summary>飞行计划窗口提交的计划（已校验）。</summary>
public sealed record FlightPlanInput(string Rules, string Departure, string Destination, string Route, string Remarks,
    int Count, string Type, string Wake, string Equip, string Surv, int TAS, int RFL, DateTime? ETD, TimeSpan? EET, string Alternate);

public static partial class FDP2
{
    public partial class FDR
    {
        public DateTime ATD { get; set; } = DateTime.MaxValue;
        public int AircraftCount { get; set; } = 1;
        public string AircraftEquip { get; set; } = "";
        public string AircraftSurvEquip { get; set; } = "";
        public bool IsICAOFormat { get; set; }
        /// <summary>vatSys 进程单本地操作信息（只在本席，不发网络）。</summary>
        public string LocalOpData { get; set; } = "";
    }

    /// <summary>vatSys StripPanelDX local_tfOnReturn：改本地操作信息。</summary>
    public static void SetLocalOps(FDR fdr, string data)
    {
        if (fdr == null) return;
        fdr.LocalOpData = (data ?? "").Trim().ToUpperInvariant();
        Changed(fdr);
    }

    private static readonly Regex IcaoEquipment = new("^(\\d{1,2}\\/)?(\\w{2,4})\\/(L|M|H|J|\\?)-(\\w+)\\/(\\w+)$");

    /// <summary>vatSys Network.ProcessFlightPlan 拆 FSD 机型设备字段：ICAO（[数量/]机型/尾流-设备/监视设备）或 FAA 写法。</summary>
    public static (int Count, string Type, string Wake, string Equip, string Surv, bool Icao) ParseEquipment(string text)
    {
        text = (text ?? "").Trim().ToUpperInvariant();
        var a = text.Split('/');
        if (IcaoEquipment.IsMatch(text) && a.Length >= 3)
        {
            var wakeEquip = a[^2].Split('-');
            int count = a.Length == 4 && int.TryParse(a[0], out var n) ? n : 1;
            return (count, a[^3], wakeEquip[0], wakeEquip[1], a[^1], true);
        }
        return a.Length switch
        {
            2 when a[0].Length > a[1].Length => (1, a[0], "", a[1], "", false),
            2 => (1, a[1], "", "", "", false),
            3 => (1, a[1], "", a[2], "", false),
            _ => (1, a[0], "", "", "", false)
        };
    }

    /// <summary>vatSys SendFlightPlanChange 的机型设备字段。</summary>
    public static string EquipmentString(int count, string type, string wake, string equip, string surv, bool icao)
    {
        var text = type;
        if (icao) text = (count > 1 ? count + "/" : "") + type + "/" + wake + "-" + equip + "/" + surv;
        else if (equip != "") text += "/" + equip;
        return text;
    }

    /// <summary>四位 HHmm（UTC，当天）；空串返回 null。</summary>
    public static DateTime? ParseTime(string hhmm)
    {
        hhmm = (hhmm ?? "").Trim();
        if (hhmm.Length == 0) return null;
        if (!Regex.IsMatch(hhmm, "^\\d{4}$") || int.Parse(hhmm[..2]) > 23 || int.Parse(hhmm[2..]) > 59) return DateTime.MinValue;
        var now = DateTime.UtcNow;
        return new DateTime(now.Year, now.Month, now.Day, int.Parse(hhmm[..2]), int.Parse(hhmm[2..]), 0, DateTimeKind.Utc);
    }

    private static string Need(string value, string pattern, string cause)
    {
        value = (value ?? "").Trim().ToUpperInvariant();
        if (!Regex.IsMatch(value, pattern)) throw new FDRParseException(cause, value);
        return value;
    }

    /// <summary>
    /// 校验飞行计划窗口各字段（vatSys TryModifyFDR / TryCreateFDR 的格式部分）。
    /// 巡航高度为三位飞行高度层（如 350），ETD / EET 为 HHmm，可空。
    /// </summary>
    public static FlightPlanInput ParseFlightPlan(string rules, string dep, string des, string route, string remarks,
        string count, string type, string wake, string equip, string surv, string tas, string rfl, string etd, string eet, string altn)
    {
        rules = Need(rules, "^[IVDS]$", "飞行规则只能是 I、V、D 或 S");
        dep = Need(dep, "^[A-Z0-9]{3,4}$", "起飞机场无效");
        des = Need(des, "^[A-Z0-9]{3,4}$", "目的地机场无效");
        altn = Need(altn, "^([A-Z0-9]{3,4})?$", "备降机场无效");
        type = Need(type, "^[A-Z0-9]{2,4}$", "机型无效");
        wake = Need(wake, "^[LMHJ]?$", "尾流等级只能是 L、M、H 或 J");
        equip = Need(equip, "^[A-Z0-9]*$", "设备代码无效");
        surv = Need(surv, "^[A-Z0-9]*$", "监视设备代码无效");
        int n = (count ?? "").Trim() is { Length: > 0 } c ? int.TryParse(c, out var cn) && cn is >= 1 and <= 99 ? cn
            : throw new FDRParseException("航空器数量无效", c) : 1;
        int speed = int.TryParse((tas ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var s) && s is >= 0 and <= 9999
            ? s : throw new FDRParseException("真空速无效", tas);
        var level = Need(rfl, "^\\d{3}$", "巡航高度须为三位高度层，如 350");
        var etdTime = ParseTime(etd);
        if (etdTime == DateTime.MinValue) throw new FDRParseException("预计起飞时间须为 HHmm", etd);
        var eetTime = ParseTime(eet);
        if (eetTime == DateTime.MinValue) throw new FDRParseException("预计航程时间须为 HHmm", eet);
        route = (route ?? "").Trim().ToUpperInvariant();
        remarks = (remarks ?? "").Trim();
        foreach (var (v, name) in new[] { (route, "航路"), (remarks, "备注") })
            if (v.IndexOf(':') >= 0 || v.Any(char.IsControl)) throw new FDRParseException(name + "不能含半角冒号", v);
        return new FlightPlanInput(rules, dep, des, route, remarks, n, type, wake, equip, surv, speed,
            int.Parse(level, CultureInfo.InvariantCulture) * 100, etdTime, eetTime?.TimeOfDay, altn);
    }

    /// <summary>
    /// 提交修改或新建的计划（vatSys ModifyFDR / CreateFDR + SendFlightPlanChange / SendNewFlightPlan）。
    /// 联机时先等服务器确认（can-fsd 只允许跟踪席位或无人跟踪时修改），再更新本地计划；离线直接更新本地。
    /// </summary>
    public static async Task SubmitFlightPlanAsync(string callsign, FlightPlanInput p)
    {
        callsign = (callsign ?? "").Trim().ToUpperInvariant();
        var fdr = GetFDRs.FirstOrDefault(f => string.Equals(f.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
        if (Network.IsObserver) throw new FDRParseException(Network.ObserverMessage, callsign);
        if (fdr != null && !fdr.HavePermission) throw new FDRParseException("本席没有修改该计划的权限（他席跟踪中）", callsign);
        bool icao = p.Wake != "" && (p.Equip != "" || p.Surv != "");
        string equipment = EquipmentString(p.Count, p.Type, p.Wake, p.Equip, p.Surv, icao);
        if (Traffic.IsNetworkTraffic)
        {
            var eet = p.EET ?? TimeSpan.Zero;
            await CanFsd.AmendPlanAsync(callsign, new[]
            {
                p.Rules, equipment, p.TAS.ToString(CultureInfo.InvariantCulture), p.Departure,
                p.ETD?.ToString("HHmm", CultureInfo.InvariantCulture) ?? "", null, p.RFL.ToString(CultureInfo.InvariantCulture),
                p.Destination, eet.Hours.ToString(CultureInfo.InvariantCulture), eet.Minutes.ToString(CultureInfo.InvariantCulture),
                null, null, p.Alternate, p.Remarks, p.Route
            });
        }
        MMI.HostInvoke(() => Traffic.UpdatePlan(callsign, equipment, p.Departure, p.Destination, p.Route, p.RFL, p.Rules, p.TAS,
            p.Remarks, p.Alternate, p.ETD, p.EET));
    }

    /// <summary>vatSys ModifyFDR（参数顺序相同）：校验后提交；失败记入错误。</summary>
    public static void ModifyFDR(FDR fdr, string callsign, string rules, string dep, string des, string route, string remarks,
        string count, string type, string wake, string equip, string surv, string tas, string rfl, string etd, string eet, string atd, string altn)
    {
        var p = ParseFlightPlan(rules, dep, des, route, remarks, count, type, wake, equip, surv, tas, rfl, etd, eet, altn);
        _ = Run();
        async Task Run()
        {
            try { await SubmitFlightPlanAsync(fdr?.Callsign ?? callsign, p); }
            catch (Exception ex) { MMI.HostInvoke(() => Errors.Add(ex, fdr?.Callsign ?? callsign)); }
        }
    }

    /// <summary>
    /// vatSys TryCreateFDR（参数顺序相同）：校验失败返回错误；通过则提交——联机以完整 $AM 发给服务器，确认后才建立本地计划。
    /// </summary>
    public static FDRParseException[] TryCreateFDR(string callsign, string rules, string dep, string des, string route, string remarks,
        string count, string type, string wake, string equip, string surv, string tas, string rfl, string etd, string eet,
        string atd = "", string altn = "")
    {
        if (string.IsNullOrWhiteSpace(callsign)) throw new FDRParseException("not a valid callsign", callsign ?? "");
        FlightPlanInput p;
        try { p = ParseFlightPlan(rules, dep, des, route, remarks, count, type, wake, equip, surv, tas, rfl, etd, eet, altn); }
        catch (FDRParseException ex) { return new[] { ex }; }
        var cs = callsign.Trim().ToUpperInvariant();
        _ = Run();
        async Task Run()
        {
            try { await SubmitFlightPlanAsync(cs, p); }
            catch (Exception ex) { MMI.HostInvoke(() => Errors.Add(ex, cs)); }
        }
        return Array.Empty<FDRParseException>();
    }

    /// <summary>vatSys FDR 的跑道 / 程序显示：起飞前为离场的，起飞后为进场的。</summary>
    public partial class FDR
    {
        public string RunwayString => (IsDeparted(this) ? ArrivalRunway : DepartureRunway)?.Name ?? "";
        public string SIDSTARString => (IsDeparted(this) ? STAR : SID)?.Name ?? "";
    }

    /// <summary>vatSys SetPRL：只在本席。</summary>
    public static void SetPRL(FDR fdr, string levelString)
    {
        var s = (levelString ?? "").Trim();
        SetPRL(fdr, s.Length == 0 ? -1 : int.Parse(Need(s, "^\\d{3}$", "PRL 须为三位高度层"), CultureInfo.InvariantCulture) * 100);
    }

    public static void SetPRL(FDR fdr, int level)
    {
        if (fdr == null || !Permit(fdr)) return;
        fdr.PRL = level;
        Changed(fdr);
    }
}
