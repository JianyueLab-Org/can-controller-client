using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

[assembly: InternalsVisibleTo("TrafficCheck")]
[assembly: InternalsVisibleTo("VoiceCheck")]
[assembly: InternalsVisibleTo("FsdCheck")]

namespace vatsys;

public static partial class Airspace2
{
    /// <summary>vatSys Airspace2.GetRunway：配置包机场里同名的跑道。</summary>
    public static SystemRunway GetRunway(string airport, string runway)
    {
        if (string.IsNullOrEmpty(airport) || string.IsNullOrEmpty(runway) || GetAirport(airport) is not { } a) return null;
        var r = a.Runways.FirstOrDefault(x => string.Equals(x.Name, runway, StringComparison.OrdinalIgnoreCase));
        return r == null ? null : new SystemRunway { Airport = a, Name = r.Name, Runway = r };
    }

    public static List<SystemRunway> GetRunways(string airport) =>
        string.IsNullOrEmpty(airport) || GetAirport(airport) is not { } a ? new()
            : a.Runways.Select(r => new SystemRunway { Airport = a, Name = r.Name, Runway = r }).ToList();
}

/// <summary>
/// 标牌数据的修改与共享，照 vatSys FDP2 / Network：
/// CFL → $CQ TA（高度块编码为 (下限 &lt;&lt; 32) + 上限，单个高度等于 RFL 时为 0），操作信息 → SC，全局操作信息 → GD，
/// 指配应答机 → BC，起降跑道写进航路首尾的 机场/跑道 后用 $AM 修改计划。新收到计划时发 WhoHas，持有者回答共享状态。
/// PRL、绕飞、SAR、目视进近标志在 vatSys 里也只在本席，不上网。
/// 只有本席跟踪或无人跟踪的航班可以修改（用户要求）；联机时服务器拒绝就恢复原值。
/// </summary>
public static partial class FDP2
{
    public partial class FDR
    {
        public string GlobalOpData { get; set; } = "";
        /// <summary>vatSys FDR.HavePermission：联机须是管制席（非观察员）；航班由本席跟踪或无人跟踪。</summary>
        public bool HavePermission => Traffic.HasPermission(this);
        /// <summary>无人跟踪时最后一次由本席修改，WhoHas 时由本席回答共享状态。</summary>
        internal bool EditedHere;
    }

    private static void Changed(FDR fdr)
    {
        Notify(fdr);
        Traffic.NotifyChanged();
    }

    private static bool Permit(FDR fdr)
    {
        if (fdr.HavePermission) return true;
        Errors.Add(new Exception(Network.IsObserver ? Network.ObserverMessage : "只有本席已接管或无人接管的航班才能修改标牌。"), fdr.Callsign);
        return false;
    }

    /// <summary>联机时把修改发给其他席位；服务器拒绝或网络中断时调用 revert 恢复（期间又被改过则不恢复）。</summary>
    private static void Share(FDR fdr, Func<Task> send, Action revert)
    {
        if (!Traffic.IsNetworkTraffic) return;
        fdr.EditedHere = true;
        _ = Run();
        async Task Run()
        {
            try { await send(); }
            catch (Exception ex)
            {
                MMI.HostInvoke(() =>
                {
                    revert();
                    Changed(fdr);
                    Errors.Add(new Exception("修改未同步到 FSD，已恢复原值：" + ex.Message), fdr.Callsign);
                });
            }
        }
    }

    private static void Share(FDR fdr, string kind, string value, Action revert) =>
        Share(fdr, () => CanFsd.SendLabelAsync(fdr.Callsign, new[] { (kind, value) }), revert);

    // ---------------------------------------------------------------- CFL

    private static int ParseLevelText(string s) => s == "VSA" ? 2 : s == "000" ? 1 : int.Parse(s, CultureInfo.InvariantCulture) * 100;

    /// <summary>vatSys SetCFL(string)：“350” 或高度块 “290B310”。</summary>
    public static void SetCFL(FDR fdr, string levelString, bool sendMessage = true)
    {
        var s = (levelString ?? "").Trim().ToUpperInvariant();
        if (Regex.IsMatch(s, "^(\\d{3}|VSA)$")) SetCFL(fdr, -1, ParseLevelText(s), false, sendMessage);
        else if (Regex.IsMatch(s, "^(\\d{3}|VSA)B(\\d{3}|VSA)$")) SetCFL(fdr, ParseLevelText(s[..3]), ParseLevelText(s[4..]), false, sendMessage);
        else throw new FormatException("CFL 格式无效：" + levelString);
    }

    public static void SetCFL(FDR fdr, int lowerLevel, int upperLevel, bool visual, bool sendMessage = true)
    {
        if (fdr == null) return;
        if (upperLevel < lowerLevel) (lowerLevel, upperLevel) = (upperLevel, lowerLevel);
        if (sendMessage && !Permit(fdr)) return;
        var old = (fdr.CFLLower, fdr.CFLUpper, fdr.CFLVisual);
        var now = (lowerLevel, upperLevel, visual);
        (fdr.CFLLower, fdr.CFLUpper, fdr.CFLVisual) = now;
        Changed(fdr);
        if (sendMessage && (old.CFLLower, old.CFLUpper) != (lowerLevel, upperLevel))
            Share(fdr, "TA", TempAltitude(fdr), () =>
            {
                if ((fdr.CFLLower, fdr.CFLUpper, fdr.CFLVisual) == now) (fdr.CFLLower, fdr.CFLUpper, fdr.CFLVisual) = old;
            });
    }

    /// <summary>vatSys Network.SendCFL 的编码。</summary>
    internal static string TempAltitude(FDR fdr) => (fdr.CFLLower != -1
        ? ((long)fdr.CFLLower << 32) + fdr.CFLUpper
        : fdr.CFLUpper != fdr.RFL ? fdr.CFLUpper : 0).ToString(CultureInfo.InvariantCulture);

    /// <summary>vatSys 收到 TA：大于 100000 为高度块，0 为恢复到 RFL，其余为单个高度；目视标志保持本席的。</summary>
    internal static void ReceiveTempAltitude(FDR fdr, string value)
    {
        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n)) return;
        if (n > 100000) SetCFL(fdr, (int)(n >> 32), (int)(n & 0xFFFFFFFF), fdr.CFLVisual, sendMessage: false);
        else if (n == 0) SetCFL(fdr, -1, fdr.RFL, fdr.CFLVisual, sendMessage: false);
        else SetCFL(fdr, -1, (int)n, fdr.CFLVisual, sendMessage: false);
    }

    // ---------------------------------------------------------------- 操作信息 / 全局操作信息 / 应答机

    /// <summary>vatSys SetLabelData：标牌操作信息，发 SC。</summary>
    public static void SetLabelData(FDR fdr, string data)
    {
        if (fdr == null || !Permit(fdr)) return;
        data ??= "";
        var old = fdr.LabelOpData;
        if (old == data) return;
        fdr.LabelOpData = data;
        Changed(fdr);
        Share(fdr, "SC", data, () => { if (fdr.LabelOpData == data) fdr.LabelOpData = old; });
    }

    /// <summary>vatSys SetGlobalOps：全局操作信息，发 GD。</summary>
    public static void SetGlobalOps(FDR fdr, string data)
    {
        if (fdr == null || !Permit(fdr)) return;
        data ??= "";
        var old = fdr.GlobalOpData;
        if (old == data) return;
        fdr.GlobalOpData = data;
        Changed(fdr);
        Share(fdr, "GD", data, () => { if (fdr.GlobalOpData == data) fdr.GlobalOpData = old; });
    }

    /// <summary>
    /// vatSys SetASSR：指配应答机编码（八进制显示），发 BC。不给编码（-1）时按 SSRAssignment.xml 自动分配；
    /// 指定的编码须为离散码且未被其他计划占用。
    /// </summary>
    public static void SetASSR(FDR fdr, int requestedCode = -1)
    {
        if (fdr == null || !Permit(fdr)) return;
        int code = requestedCode;
        if (code == -1) code = SquawkAssignment.AssignCode(fdr);
        else if (!SquawkAssignment.IsCodeDiscrete(code)) throw new ArgumentException("不是离散编码。");
        else if (code != fdr.AssignedSSRCode && !SquawkAssignment.IsCodeAvailable(code)) throw new ArgumentException("该编码已分配给其他航班。");
        var old = fdr.AssignedSSRCode;
        if (old == code) return;
        fdr.AssignedSSRCode = code;
        Changed(fdr);
        Share(fdr, "BC", Convert.ToString(Math.Max(code, 0), 8), () => { if (fdr.AssignedSSRCode == code) fdr.AssignedSSRCode = old; });
    }

    /// <summary>vatSys ProcessBeaconCode：八进制编码，0 表示未指配。</summary>
    internal static void ReceiveBeaconCode(FDR fdr, string value)
    {
        try
        {
            int code = Convert.ToInt32(value.Trim(), 8);
            fdr.AssignedSSRCode = code is > 0 and <= 4095 ? code : -1;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException) { }
    }

    // ---------------------------------------------------------------- 跑道与 SID / STAR（航路首尾的 名称/跑道）
    //
    // 与 vatSys 相同（也是 Navigraph / SimBrief 的写法）：航路开头 “SID/跑道” 或 “起飞机场/跑道”，
    // 末尾 “STAR/跑道” 或 “目的地/跑道”。程序名取 NavData sids.txt / stars.txt 的简称（如 BOTP7X）。

    private static readonly Regex RunwayToken = new("^\\w+\\/\\d{2}[A-Z]?$");

    private static List<string> RouteTokens(string route) =>
        (route ?? "").ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(s => s != "DCT").ToList();

    /// <summary>航班是否已起飞（vatSys 用 ATD；本程序在没有 ATD 时看关联航迹是否离地）。决定跑道 / 程序显示进场还是离场。</summary>
    public static bool IsDeparted(FDR fdr) => fdr != null && (fdr.ATD != DateTime.MaxValue || fdr.CoupledTrack is { OnGround: false });

    private static Airspace2.SIDSTAR Procedure(string airport, string name, bool arrival)
    {
        var list = arrival ? CanClearance.GetStars(airport) : CanClearance.GetSids(airport);
        var p = list.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        return p == null ? null : new Airspace2.SIDSTAR { Name = p.Name, Airport = Airspace2.GetAirport(airport) };
    }

    /// <summary>vatSys 解析航路时取首尾的 SID/STAR 名称或机场 + “/跑道”。也认旧写法 “机场/跑道 SID”。</summary>
    internal static void ParseRunways(FDR fdr)
    {
        var tokens = RouteTokens(fdr.Route);
        Airspace2.SystemRunway dep = null, arr = null;
        Airspace2.SIDSTAR sid = null, star = null;
        if (tokens.Count > 0 && RunwayToken.IsMatch(tokens[0]))
        {
            var parts = tokens[0].Split('/');
            dep = Airspace2.GetRunway(fdr.DepAirport, parts[1]);
            if (parts[0] != fdr.DepAirport) sid = Procedure(fdr.DepAirport, parts[0], arrival: false);
            else if (tokens.Count > 1) sid = Procedure(fdr.DepAirport, tokens[1], arrival: false);
        }
        if (tokens.Count > (dep == null ? 0 : 1) && RunwayToken.IsMatch(tokens[^1]))
        {
            var parts = tokens[^1].Split('/');
            arr = Airspace2.GetRunway(fdr.DesAirport, parts[1]);
            if (parts[0] != fdr.DesAirport) star = Procedure(fdr.DesAirport, parts[0], arrival: true);
        }
        if (fdr.DepartureRunway?.Name != dep?.Name) fdr.DepartureRunway = dep;
        if (fdr.ArrivalRunway?.Name != arr?.Name) fdr.ArrivalRunway = arr;
        if (fdr.SID?.Name != sid?.Name) fdr.SID = sid;
        if (fdr.STAR?.Name != star?.Name) fdr.STAR = star;
    }

    /// <summary>
    /// vatSys ModifyRoute：改航路并重新解析（这里只解析跑道）。须有权限；联机时以 $AM 同步 FSD，被拒绝恢复原航路。
    /// </summary>
    public static void ModifyRoute(FDR fdr, string route)
    {
        if (fdr == null || !Permit(fdr)) return;
        route = (route ?? "").Trim().ToUpperInvariant();
        string oldRoute = fdr.Route;
        if (oldRoute == route) return;
        SetRouteLocal(fdr, route);
        Share(fdr, () => CanFsd.AmendRouteAsync(fdr.Callsign, route), () =>
        {
            if (fdr.Route == route) SetRouteLocal(fdr, oldRoute);
        });
    }

    private static void SetRouteLocal(FDR fdr, string route)
    {
        fdr.Route = route ?? "";
        ParseRunways(fdr);
        Changed(fdr);
    }

    /// <summary>
    /// vatSys SetArrivalRunway：末尾改为 “STAR/跑道”（原 STAR 适用新跑道就保留，否则选进场点在航路里的 STAR），
    /// 没有可用 STAR 时为 “目的地/跑道”；null 去掉。
    /// </summary>
    public static void SetArrivalRunway(FDR fdr, Airspace2.SystemRunway runway) =>
        SetRouteEnd(fdr, arrival: true, runway?.Name, KeepOrPick(fdr, arrival: true, runway?.Name, fdr?.STAR?.Name));

    /// <summary>vatSys SetDepartureRunway：开头改为 “SID/跑道”（同上选 SID），没有可用 SID 时为 “起飞机场/跑道”。</summary>
    public static void SetDepartureRunway(FDR fdr, Airspace2.SystemRunway runway) =>
        SetRouteEnd(fdr, arrival: false, runway?.Name, KeepOrPick(fdr, arrival: false, runway?.Name, fdr?.SID?.Name));

    /// <summary>vatSys SetSID：须已有离场跑道；null = 不用 SID（起飞机场/跑道）。</summary>
    public static void SetSID(FDR fdr, Airspace2.SIDSTAR sid)
    {
        if (fdr?.DepartureRunway == null) return;
        SetRouteEnd(fdr, arrival: false, fdr.DepartureRunway.Name, sid?.Name);
    }

    /// <summary>vatSys SetSTAR：须已有进场跑道；null = 不用 STAR（目的地/跑道）。</summary>
    public static void SetSTAR(FDR fdr, Airspace2.SIDSTAR star)
    {
        if (fdr?.ArrivalRunway == null) return;
        SetRouteEnd(fdr, arrival: true, fdr.ArrivalRunway.Name, star?.Name);
    }

    /// <summary>跑道可用的 SID / STAR 名称（菜单用）。</summary>
    public static List<string> ProceduresFor(FDR fdr, bool arrival, string runway)
    {
        if (fdr == null || string.IsNullOrEmpty(runway)) return new List<string>();
        var list = arrival ? CanClearance.GetStars(fdr.DesAirport) : CanClearance.GetSids(fdr.DepAirport);
        return list.Where(p => p.Runways.Contains(runway, StringComparer.OrdinalIgnoreCase)).Select(p => p.Name).ToList();
    }

    private static string KeepOrPick(FDR fdr, bool arrival, string runway, string current)
    {
        if (fdr == null || runway == null) return null;
        var list = (arrival ? CanClearance.GetStars(fdr.DesAirport) : CanClearance.GetSids(fdr.DepAirport))
            .Where(p => p.Runways.Contains(runway, StringComparer.OrdinalIgnoreCase)).ToList();
        if (current != null && list.Any(p => p.Name == current)) return current;
        var tokens = RouteTokens(fdr.Route).Select(t => t.Split('/')[0]).ToHashSet();
        return list.FirstOrDefault(p => p.ExitFix.Length > 0 && tokens.Contains(p.ExitFix))?.Name;
    }

    /// <summary>改航路开头 / 末尾的 名称/跑道（程序名为空用机场代码；跑道为空去掉），同步 FSD，被拒绝恢复。</summary>
    private static void SetRouteEnd(FDR fdr, bool arrival, string runway, string procedure)
    {
        if (fdr == null || !Permit(fdr)) return;
        var tokens = RouteTokens(fdr.Route);
        string airport = arrival ? fdr.DesAirport : fdr.DepAirport;
        if (arrival)
        {
            if (tokens.Count > 0 && RunwayToken.IsMatch(tokens[^1])) tokens.RemoveAt(tokens.Count - 1);
        }
        else
        {
            if (tokens.Count > 0 && RunwayToken.IsMatch(tokens[0]))
            {
                bool legacy = tokens[0].StartsWith(airport + "/", StringComparison.Ordinal);
                tokens.RemoveAt(0);
                // 旧写法 “机场/跑道 SID”：顺带去掉后面的 SID
                if (legacy && tokens.Count > 0 && Procedure(airport, tokens[0], arrival: false) != null) tokens.RemoveAt(0);
            }
            else if (tokens.Count > 0 && Procedure(airport, tokens[0], arrival: false) != null) tokens.RemoveAt(0);
        }
        if (!string.IsNullOrEmpty(runway))
        {
            var token = (string.IsNullOrEmpty(procedure) ? airport : procedure.ToUpperInvariant()) + "/" + runway;
            if (arrival) tokens.Add(token); else tokens.Insert(0, token);
        }
        string oldRoute = fdr.Route, route = string.Join(" ", tokens);
        if (route == oldRoute) return;
        SetRouteLocal(fdr, route);
        Share(fdr, () => CanFsd.AmendRouteAsync(fdr.Callsign, route), () =>
        {
            if (fdr.Route == route) SetRouteLocal(fdr, oldRoute);
        });
    }
}

public static partial class Traffic
{
    public static bool HasPermission(FDP2.FDR fdr)
    {
        if (fdr == null) return false;
        if (online && !(Network.ValidATC && Network.IsRealATC)) return false;
        var owner = MMI.FindTrack(fdr)?.TrackingController ?? "";
        return owner == "" || IsLocal(owner);
    }

    private static void ListenForLabels()
    {
        CanFsd.LabelReceived += u => MMI.HostInvoke(() => ReceiveLabel(u));
        CanFsd.WhoHasReceived += (from, aircraft) => MMI.HostInvoke(() => AnswerWhoHas(from, aircraft));
        CanFsd.IHaveReceived += (from, aircraft) => MMI.HostInvoke(() => ReceiveIHave(from, aircraft));
    }

    /// <summary>
    /// vatSys IHaveTargetReceived：上线后才收到计划的航班，本地不知道谁在跟踪（服务器不补发已有的跟踪），
    /// 由跟踪席位回答 IH 得知。只在本地归属未知时采用；服务器广播过的归属（IT / HT / DR）优先。
    /// 不采用会让他席已接管的航班在本席显示为无人跟踪，从而可以修改。
    /// </summary>
    internal static void ReceiveIHave(string from, string aircraft)
    {
        if (!online || !flights.TryGetValue(aircraft, out var t) || IsLocal(from)) return;
        if (t.TrackingController != "" || t.HandoffTarget != "" || t.ActionPending) return;
        RecordCoordination(aircraft, from.ToUpperInvariant(), "");
    }

    /// <summary>收到其他席位的共享标牌数据：航班由发送者跟踪或无人跟踪时才接受（用户要求）。</summary>
    internal static void ReceiveLabel(CanLabelUpdate u)
    {
        if (!online || !flights.TryGetValue(u.Aircraft, out var t) || t.FlightPlan is not { } fdr) return;
        var owner = t.TrackingController;
        if (owner != "" && !string.Equals(owner, u.Controller, StringComparison.OrdinalIgnoreCase)) return;
        switch (u.Kind)
        {
            case "TA": FDP2.ReceiveTempAltitude(fdr, u.Value); break;
            case "SC": fdr.LabelOpData = u.Value; break;
            case "GD": fdr.GlobalOpData = u.Value; break;
            case "BC": FDP2.ReceiveBeaconCode(fdr, u.Value); break;
            default: return;
        }
        fdr.EditedHere = IsLocal(u.Controller); // 本席在另一个进程里改的，仍由本席回答 WhoHas
        FDP2.Notify(fdr);
        NotifyChanged();
    }

    /// <summary>
    /// vatSys WhoHas 分支：本席跟踪的航班先答 IH，再发操作信息、应答机、CFL、全局操作信息。
    /// 无人跟踪的航班由最后修改它的席位回答（vatSys 用本席默认管辖扇区判断，本移植没有默认管辖）。
    /// </summary>
    private static void AnswerWhoHas(string from, string aircraft)
    {
        if (!online || !flights.TryGetValue(aircraft, out var t) || t.FlightPlan is not { } fdr) return;
        bool mine = IsLocal(t.TrackingController);
        if (!mine && !(t.TrackingController == "" && fdr.EditedHere)) return;
        _ = CanFsd.ReplyWhoHasAsync(from, aircraft, mine, LabelItems(fdr));
    }

    private static List<(string Kind, string Value)> LabelItems(FDP2.FDR fdr)
    {
        var items = new List<(string, string)> { ("SC", fdr.LabelOpData) };
        if (fdr.AssignedSSRCode != -1) items.Add(("BC", Convert.ToString(fdr.AssignedSSRCode, 8)));
        items.Add(("TA", FDP2.TempAltitude(fdr)));
        if (fdr.GlobalOpData != "") items.Add(("GD", fdr.GlobalOpData));
        return items;
    }

    /// <summary>所有航班当前的共享标牌数据（新加入的本机进程用）。</summary>
    internal static List<CanLabelUpdate> SharedLabels() => flights.Values.Where(t => t.FlightPlan != null)
        .SelectMany(t => LabelItems(t.FlightPlan).Select(i =>
            new CanLabelUpdate(t.TrackingController == "" ? LocalController : t.TrackingController, t.Callsign, i.Kind, i.Value))).ToList();
}
