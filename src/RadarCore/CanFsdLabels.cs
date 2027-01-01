using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace vatsys;

/// <summary>
/// 其他席位发来的共享标牌数据（vatSys Network：ClientQuery SetTempAltitude / SetScratchpad / SetGlobalData / SetBeaconCode，
/// 以及回答 WhoHas 时的 #PC CCP 共享状态）。Kind 为 TA、SC、GD 或 BC。
/// </summary>
public sealed record CanLabelUpdate(string Controller, string Aircraft, string Kind, string Value);

public static partial class CanFsd
{
    public static event Action<CanLabelUpdate> LabelReceived;
    /// <summary>其他席位询问谁持有该航班（vatSys ClientQueryType.WhoHas）：参数为询问者、航班。</summary>
    public static event Action<string, string> WhoHasReceived;
    /// <summary>
    /// 某席位声明它跟踪着该航班（回答 WhoHas 的 #PC…:CCP:IH）：参数为声明者、航班。
    /// can-fsd 不会把已有的跟踪告诉新上线的席位，归属只能从这里得知（vatSys IHaveTargetReceived 同样据此设跟踪席位）。
    /// </summary>
    public static event Action<string, string> IHaveReceived;

    private static readonly string[] LabelKinds = { "TA", "SC", "GD", "BC" };

    private static bool ValidLabelValue(string value) => value != null && value.Length <= 2048 && !HasControl(value);

    private static Session Connected()
    {
        lock (Sync)
        {
            if (state != CanFsdState.Connected || active is not { Stopping: false }) throw new InvalidOperationException("尚未连接 FSD。");
            return active;
        }
    }

    /// <summary>同 <see cref="Connected"/>，但观察员不能用：接管移交、标牌数据、改计划都从这里取会话，插件也绕不过。</summary>
    private static Session ConnectedController()
    {
        var session = Connected();
        if (session.Login.Facility == 0) throw new InvalidOperationException(ObserverMessage);
        return session;
    }

    private static void CheckLabel(string aircraft, IReadOnlyList<(string Kind, string Value)> items)
    {
        if (!ValidCallsign(aircraft)) throw new ArgumentException("航班呼号无效。");
        if (items.Any(i => !LabelKinds.Contains(i.Kind) || !ValidLabelValue(i.Value))) throw new ArgumentException("标牌数据无效。");
    }

    /// <summary>
    /// 向附近管制席广播标牌数据（vatSys SendCFL / SendScratchpad / SendGlobalOps / SendASSR 的 $CQ…:@94835），
    /// 等服务器确认；被拒绝时抛出 InvalidOperationException。
    /// </summary>
    public static Task SendLabelAsync(string aircraft, IReadOnlyList<(string Kind, string Value)> items) => SendLabelAsync(aircraft, items, null);

    private static async Task SendLabelAsync(string aircraft, IReadOnlyList<(string Kind, string Value)> items, object origin)
    {
        CheckLabel(aircraft, items);
        if (items.Count == 0) return;
        if (Forward("label", items.SelectMany(i => new[] { i.Kind, i.Value }).Prepend(aircraft).ToArray()) is { } forwarded)
        {
            await forwarded.ConfigureAwait(false);
            return;
        }
        var session = ConnectedController();
        string me = session.Login.Callsign;
        await session.ConfirmedCommandAsync(string.Join("\r\n", items.Select(i => $"$CQ{me}:@94835:{i.Kind}:{aircraft}:{i.Value}")), items.Count)
            .ConfigureAwait(false);
        foreach (var (kind, value) in items) ownLabel?.Invoke(origin, new CanLabelUpdate(me, aircraft, kind, value));
    }

    /// <summary>
    /// 回答 WhoHas（vatSys Network ClientQueryType.WhoHas 分支）：持有者先发 IH，再用 #PC CCP 直接发共享状态。不等确认。
    /// </summary>
    public static async Task ReplyWhoHasAsync(string controller, string aircraft, bool iHave, IReadOnlyList<(string Kind, string Value)> items)
    {
        if (!ValidCallsign(controller)) return;
        CheckLabel(aircraft, items);
        Session session;
        try { session = ConnectedController(); } catch (InvalidOperationException) { return; }
        string me = session.Login.Callsign;
        var lines = new List<string>();
        if (iHave) lines.Add($"#PC{me}:{controller}:CCP:IH:{aircraft}");
        lines.AddRange(items.Select(i => $"#PC{me}:{controller}:CCP:{i.Kind}:{aircraft}:{i.Value}"));
        if (lines.Count == 0) return;
        try { await session.SendAsync(string.Join("\r\n", lines), session.End.Token, lines.Count).ConfigureAwait(false); }
        catch (Exception ex) when (Session.IsTransportError(ex)) { }
    }

    /// <summary>vatSys SendWhoHas：收到新航班的飞行计划后询问谁持有它，持有者回答 IH 与共享状态。子进程不问，主进程会问并转来回答。</summary>
    public static async Task SendWhoHasAsync(string aircraft)
    {
        if (!ValidCallsign(aircraft)) return;
        Session session;
        try { session = Connected(); } catch (InvalidOperationException) { return; }
        try { await session.SendAsync($"$CQ{session.Login.Callsign}:@94835:WH:{aircraft}", session.End.Token).ConfigureAwait(false); }
        catch (Exception ex) when (Session.IsTransportError(ex)) { }
    }

    /// <summary>
    /// vatSys SendFlightPlanChange：以 $AM 发给 SERVER 修改航路（跑道写在航路首尾的 机场/跑道）。
    /// 计划其余字段保持服务器发来的原样。can-fsd 只允许跟踪该航班的席位或无人跟踪时修改。
    /// </summary>
    public static Task AmendRouteAsync(string aircraft, string route) => AmendRouteAsync(aircraft, route, null);

    private static Task AmendRouteAsync(string aircraft, string route, object origin)
    {
        if (!ValidCallsign(aircraft)) throw new ArgumentException("航班呼号无效。");
        if (route == null || route.IndexOf(':') >= 0 || HasControl(route)) throw new ArgumentException("航路含无效字符。");
        if (Forward("route", aircraft, route) is { } forwarded) return forwarded;
        var session = ConnectedController();
        if (!session.PlanBodies.TryGetValue(aircraft, out var body)) throw new InvalidOperationException("尚未收到该航班的飞行计划。");
        var amended = body.ToArray();
        amended[^1] = route;
        return session.ConfirmedCommandAsync($"$AM{session.Login.Callsign}:SERVER:{aircraft}:{string.Join(":", amended)}", 1,
            () => { session.PlanBodies[aircraft] = amended; ownPlan?.Invoke(origin, session.PlanOf(aircraft)); });
    }

    /// <summary>
    /// vatSys SendFlightPlanChange / SendNewFlightPlan：完整计划以 $AM 发 SERVER，等服务器确认。
    /// 字段顺序同 FSD：飞行规则、机型设备、真空速、起飞机场、预计起飞、实际起飞、巡航高度、目的地、航程时、航程分、
    /// 油量时、油量分、备降、备注、航路。油量没有给出（null）时沿用服务器发来的原值。
    /// </summary>
    public static Task AmendPlanAsync(string aircraft, string[] fields) => AmendPlanAsync(aircraft, fields, null);

    private static Task AmendPlanAsync(string aircraft, string[] fields, object origin)
    {
        if (!ValidCallsign(aircraft)) throw new ArgumentException("航班呼号无效。");
        if (fields == null || fields.Length != 15) throw new ArgumentException("飞行计划字段数目不对。");
        if (Forward("plan", fields.Prepend(aircraft).ToArray()) is { } forwarded) return forwarded;
        var session = ConnectedController();
        session.PlanBodies.TryGetValue(aircraft, out var old);
        var body = fields.Select((v, i) => v ?? (old != null ? old[i] : "")).ToArray();
        foreach (var v in body)
            if (v.IndexOf(':') >= 0 || HasControl(v)) throw new ArgumentException("飞行计划字段不能含半角冒号或控制字符。");
        return session.ConfirmedCommandAsync($"$AM{session.Login.Callsign}:SERVER:{aircraft}:{string.Join(":", body)}", 1,
            () => { session.PlanBodies[aircraft] = body; ownPlan?.Invoke(origin, session.PlanOf(aircraft)); });
    }

    /// <summary>vatSys SendFPRequest：向服务器查询某航班的飞行计划；没有计划时服务器回 $ER 8。</summary>
    /// <summary>收到服务器的 METAR（$ARserver:我:METAR:报文）：机场、报文。</summary>
    public static event Action<string, string> MetarReceived;

    /// <summary>不必显示的 $ER（整行）：自动请求 METAR 时机场没有天气。</summary>
    internal static Func<string, bool> IgnoreError;

    /// <summary>向服务器请求 METAR（$AX我:SERVER:METAR:机场）。</summary>
    public static async Task RequestMetarAsync(string icao)
    {
        icao = (icao ?? "").Trim().ToUpperInvariant();
        if (icao.Length != 4 || !icao.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("机场代码无效。");
        if (Forward("metar", icao) is { } forwarded) { await forwarded.ConfigureAwait(false); return; }
        var session = Connected();
        await session.SendAsync($"$AX{session.Login.Callsign}:SERVER:METAR:{icao}", session.End.Token).ConfigureAwait(false);
    }

    internal static void ReceiveMetar(string report)
    {
        report = (report ?? "").Trim();
        var parts = report.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var icao = parts.FirstOrDefault(t => t.Length == 4 && t.All(char.IsAsciiLetter) && t != "METAR" && t != "SPECI" && t == t.ToUpperInvariant());
        if (icao != null) MetarReceived?.Invoke(icao, report);
    }

    public static async Task RequestFlightPlanAsync(string aircraft)
    {
        if (!ValidCallsign(aircraft)) throw new ArgumentException("航班呼号无效。");
        if (Forward("fp", aircraft) is { } forwarded) { await forwarded.ConfigureAwait(false); return; }
        var session = Connected();
        await session.SendAsync($"$CQ{session.Login.Callsign}:SERVER:FP:{aircraft}", session.End.Token).ConfigureAwait(false);
    }

    private sealed partial class Session
    {
        /// <summary>每个航班最近一次 $FP / $AM 的计划正文（飞行规则 … 航路，15 个字段），修改航路时其余字段原样发回。</summary>
        public readonly ConcurrentDictionary<string, string[]> PlanBodies = new(StringComparer.Ordinal);

        private void RememberPlan(string line, bool amended)
        {
            int n = amended ? 1 : 0;
            var f = line[3..].Split(':', 17 + n);
            if (f.Length < 17 + n) return;
            string callsign = amended ? f[2] : f[0];
            if (ValidCallsign(callsign)) PlanBodies[callsign] = f[(2 + n)..];
        }

        public async Task ConfirmedCommandAsync(string packets, int count, Action success = null)
        {
            try
            {
                await commands.WaitAsync(End.Token).ConfigureAwait(false);
                try
                {
                    if (Stopping) throw new InvalidOperationException("正在断开 FSD。");
                    await ConfirmedStepAsync(packets, count, success).ConfigureAwait(false);
                }
                finally { commands.Release(); }
            }
            catch (Exception ex) when (IsTransportError(ex)) { throw new InvalidOperationException("网络已中断，修改未同步。", ex); }
            catch (TimeoutException ex) { throw new InvalidOperationException("服务器未确认修改。", ex); }
        }

        /// <summary>
        /// $CQ发送者:@94835|本席:TA|SC|GD|BC:航班:值、$CQ发送者:@94835:WH:航班，
        /// 以及 #PC发送者:本席|@94835:CCP:TA|SC|GD|BC:航班:值 和 #PC…:CCP:IH:航班。
        /// </summary>
        private bool HandleLabelPacket(string line)
        {
            string from, to, kind, aircraft, value;
            if (line.StartsWith("$CQ", StringComparison.Ordinal))
            {
                var f = line[3..].Split(':', 5);
                if (f.Length < 4 || !(LabelKinds.Contains(f[2]) || f[2] == "WH")) return false;
                (from, to, kind, aircraft, value) = (f[0], f[1], f[2], f[3], f.Length > 4 ? f[4] : "");
            }
            else if (line.StartsWith("#PC", StringComparison.Ordinal))
            {
                var f = line[3..].Split(':', 6);
                if (f.Length < 5 || f[2] != "CCP" || !(LabelKinds.Contains(f[3]) || f[3] == "IH")) return false;
                (from, to, kind, aircraft, value) = (f[0], f[1], f[3], f[4], f.Length > 5 ? f[5] : "");
            }
            else return false;
            if (!(to.StartsWith('@') || to == Login.Callsign)) return false;
            if (!ValidCallsign(from) || from == Login.Callsign || !ValidCallsign(aircraft) || !ValidLabelValue(value)) return true;
            if (kind == "WH") WhoHasReceived?.Invoke(from, aircraft);
            else if (kind == "IH") IHaveReceived?.Invoke(from, aircraft);
            else LabelReceived?.Invoke(new CanLabelUpdate(from, aircraft, kind, value));
            return true;
        }
    }
}
