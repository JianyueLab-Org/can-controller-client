using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace vatsys;

public static partial class Traffic
{
    private static readonly Dictionary<string, (string Owner, string Peer, string Offerer)> coordination = new(StringComparer.OrdinalIgnoreCase);
    private static string LocalController => CanFsd.Current?.Callsign ?? position?.Sectors.FirstOrDefault()?.Callsign ?? "SIM_LOCAL";
    public static bool IsLocalController(string callsign) => IsLocal(callsign);
    private static bool IsLocal(string callsign) => callsign.Length != 0 && string.Equals(callsign, LocalController, StringComparison.OrdinalIgnoreCase);
    public static bool IsNetworkTraffic => online;

    /// <summary>有移交给本席（进入移交入）。界面用来播放提示音。</summary>
    public static event Action<Track> HandoffRequested;

    /// <summary>本席移交出的航班被对方接受。</summary>
    public static event Action<Track> HandoffAccepted;

    /// <summary>后管辖到期的航班按当前协调重新定状态（vatSys PostJurisdictionTimeout_Elapsed）。</summary>
    internal static void ExpirePostJurisdiction(DateTime now)
    {
        foreach (var t in snapshot)
            if (t.State == MMI.HMIStates.PostJurisdiction && now >= t.PostJurisdictionUntil)
            {
                t.PostJurisdictionUntil = DateTime.MinValue;
                Restate(t);
            }
    }
    private static void ListenForHandoffs()
    {
        CanFsd.TrackChanged += change => MMI.HostInvoke(() =>
        {
            if (!online) return;
            coordination.TryGetValue(change.Aircraft, out var old);
            switch (change.Action)
            {
                case CanTrackAction.Assume:
                case CanTrackAction.Accept: RecordCoordination(change.Aircraft, change.Controller, ""); break;
                case CanTrackAction.Offer: RecordCoordination(change.Aircraft, old.Owner ?? "", change.Peer, change.Controller); break;
                case CanTrackAction.Cancel:
                case CanTrackAction.Refuse: RecordCoordination(change.Aircraft, old.Owner ?? "", ""); break;
                case CanTrackAction.Release: RecordCoordination(change.Aircraft, "", ""); break;
            }
        });
        CanFsd.TracksSnapshot += entries => MMI.HostInvoke(() =>
        {
            if (!online) return;
            foreach (var item in entries)
            {
                coordination.TryGetValue(item.Aircraft, out var prior);
                string peer = item.Peer ?? "";
                string offerer = peer != "" && peer == prior.Peer && !string.IsNullOrEmpty(prior.Offerer) ? prior.Offerer : item.Owner ?? "";
                RecordCoordination(item.Aircraft, item.Owner ?? "", peer, peer == "" ? "" : offerer);
            }
        });
    }
    /// <summary>当前的跟踪与移交，写成依次发生的变化（新加入的本机进程用）。</summary>
    internal static List<CanTrackChange> CoordinationChanges()
    {
        var list = new List<CanTrackChange>();
        foreach (var (aircraft, c) in coordination)
        {
            if (c.Owner != "") list.Add(new(CanTrackAction.Assume, aircraft, c.Owner, ""));
            if (c.Peer != "") list.Add(new(CanTrackAction.Offer, aircraft, c.Offerer, c.Peer));
        }
        return list;
    }

    private static void RecordCoordination(string callsign, string owner, string peer, string offerer = "")
    {
        if (coordination.TryGetValue(callsign, out var previous) && previous == (owner, peer, offerer)) return;
        if (owner == "" && peer == "" && !coordination.Remove(callsign)) return;
        if (owner != "" || peer != "") coordination[callsign] = (owner, peer, offerer);
        if (flights.TryGetValue(callsign, out var track)) ApplyCoordination(track, owner, peer, offerer);
    }
    private static void ApplyCoordination(Track t, string owner, string peer, string offerer = "")
    {
        var previous = t.State;
        t.TrackingController = owner;
        t.HandoffTarget = peer;
        t.HandoffFrom = peer == "" ? "" : offerer.Length > 0 ? offerer : owner;
        t.SimulatedAcceptance = DateTime.MaxValue;
        if (IsLocal(peer)) t.State = MMI.HMIStates.HandoverIn;
        else if (IsLocal(owner)) t.State = peer == "" ? MMI.HMIStates.Jurisdiction : MMI.HMIStates.HandoverOut;
        else if (previous is MMI.HMIStates.HandoverOut or MMI.HMIStates.Jurisdiction ||
                 (previous == MMI.HMIStates.PostJurisdiction && DateTime.UtcNow < t.PostJurisdictionUntil))
            t.State = MMI.HMIStates.PostJurisdiction;
        else if (owner != "" || t.GetFDR() == null) t.State = MMI.HMIStates.NonJurisdiction;
        else t.State = t.GetRadarTrack() == null ? MMI.HMIStates.Preactive : MMI.HMIStates.Announced;
        ApplyInhibit(t);
        if (t.State != previous)
        {
            // vatSys MMI.SetTrackState：后管辖 20 秒后自动转为非管辖（Tick 里检查）。新的移交 / 后管辖重新闪烁。
            if (t.State == MMI.HMIStates.PostJurisdiction) t.PostJurisdictionUntil = DateTime.UtcNow.AddSeconds(20);
            if (t.State is MMI.HMIStates.PostJurisdiction or MMI.HMIStates.HandoverIn) t.FlashAcknowledged = false;
            if (t.State == MMI.HMIStates.HandoverIn) HandoffRequested?.Invoke(t);
            else if (previous == MMI.HMIStates.HandoverOut && t.State == MMI.HMIStates.PostJurisdiction) HandoffAccepted?.Invoke(t);
        }
        if (t.GetFDR() is { } fdr)
        {
            UpdateFlightCoordination(t, fdr);
            FDP2.Notify(fdr);
        }
        NotifyChanged();
    }

    /// <summary>
    /// 抑制的航班（vatSys STATE_INHIBITED）在本席显示为非管辖；一旦本席接管或有移交给本席，自动解除抑制。
    /// </summary>
    private static void ApplyInhibit(Track t)
    {
        if (t.GetFDR() is not { Inhibited: true } fdr) return;
        if (t.State is MMI.HMIStates.Jurisdiction or MMI.HMIStates.HandoverIn or MMI.HMIStates.HandoverOut)
        {
            fdr.Inhibited = false;
            MMI.RaiseInhibitedChanged();
        }
        else t.State = MMI.HMIStates.NonJurisdiction;
    }

    /// <summary>按当前协调重新计算航迹状态（抑制 / 解除抑制后用）。</summary>
    internal static void Restate(Track t) => ApplyCoordination(t, t.TrackingController, t.HandoffTarget, t.HandoffFrom);

    private static void UpdateFlightCoordination(Track t, FDP2.FDR fdr)
    {
        fdr.State = fdr.Inhibited ? FDP2.FDR.FDRStates.STATE_INHIBITED : FlightState(t.State);
        fdr.ControllerTracking = t.TrackingController == "" ? null :
            Network.GetOnlineATCs.FirstOrDefault(a => a.Callsign == t.TrackingController) ??
            new NetworkATC { Callsign = t.TrackingController, ValidATC = true, IsRealATC = true };
        fdr.ControllingSector = t.TrackingController == "" ? null :
            SectorsVolumes.Sectors.FirstOrDefault(s => s.Callsign == t.TrackingController);
        fdr.HandoffSector = t.HandoffTarget == "" ? null : SectorsVolumes.Sectors.FirstOrDefault(s => s.Callsign == t.HandoffTarget);
    }

    public static bool CanCoordinate(Track t, CanTrackAction action)
    {
        if (Network.IsObserver) return false;
        if (t == null || t.ActionPending || !flights.TryGetValue(t.Callsign, out var current) || current != t) return false;
        return action switch
        {
            CanTrackAction.Assume => t.State is not (MMI.HMIStates.Jurisdiction or MMI.HMIStates.HandoverIn or MMI.HMIStates.HandoverOut)
                && (!online || (t.TrackingController == "" && t.HandoffTarget == "")),
            CanTrackAction.Accept or CanTrackAction.Refuse => t.State == MMI.HMIStates.HandoverIn && t.HandoffFrom != "",
            CanTrackAction.Cancel => t.State == MMI.HMIStates.HandoverOut,
            CanTrackAction.Offer => t.State == MMI.HMIStates.Jurisdiction,
            CanTrackAction.Release => t.State is MMI.HMIStates.Jurisdiction or MMI.HMIStates.HandoverOut,
            _ => false
        };
    }

    public static async Task CoordinateAsync(Track t, CanTrackAction action, string target = "")
    {
        if (Network.IsObserver) throw new InvalidOperationException(Network.ObserverMessage);
        if (!CanCoordinate(t, action)) throw new InvalidOperationException("该航班状态已变化，请重新选择操作。");
        var peer = action switch
        {
            CanTrackAction.Accept or CanTrackAction.Refuse => t.HandoffFrom,
            CanTrackAction.Cancel => t.HandoffTarget,
            _ => (target ?? "").Trim().ToUpperInvariant()
        };
        if (action == CanTrackAction.Offer && (peer.Length is < 2 or > 12 || IsLocal(peer) ||
            peer.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-'))))
            throw new ArgumentException("请输入其他席位的有效呼号。");
        if (action == CanTrackAction.Offer && !Network.IsControllerOnline(peer))
            throw new InvalidOperationException($"{peer} 不在线，只能移交给在线的管制席位。");
        if (online)
        {
            t.ActionPending = true;
            NotifyChanged();
            try { await CanFsd.SendTrackAsync(action, t.Callsign, peer); }
            finally { t.ActionPending = false; NotifyChanged(); }
            return;
        }
        switch (action)
        {
            case CanTrackAction.Assume:
            case CanTrackAction.Accept:
            case CanTrackAction.Cancel: ApplyCoordination(t, LocalController, ""); break;
            case CanTrackAction.Refuse: ApplyCoordination(t, t.TrackingController, ""); break;
            case CanTrackAction.Release: ApplyCoordination(t, "", ""); break;
            case CanTrackAction.Offer:
                ApplyCoordination(t, LocalController, peer);
                t.SimulatedAcceptance = DateTime.UtcNow.AddSeconds(8);
                break;
        }
    }
}

public static partial class MMI
{
    public static void AcceptJurisdiction(FDP2.FDR fdr) => Dispatch(fdr, null, "");
    public static void HandoffJurisdiction(FDP2.FDR fdr, SectorsVolumes.Sector to) => Dispatch(fdr, CanTrackAction.Offer, to?.Callsign);
    public static void HandoffToNone(FDP2.FDR fdr) => Dispatch(fdr, CanTrackAction.Release, "");
    public static void AcceptJurisdiction(Track track) { if (track?.GetFDR() is { } fdr) AcceptJurisdiction(fdr); }
    public static void HandoffJurisdiction(Track track, SectorsVolumes.Sector to) { if (track?.GetFDR() is { } fdr) HandoffJurisdiction(fdr, to); }

    /// <summary>vatSys MMI.AcceptJurisdiction：未跟踪时接管；移交给别人时撤回；别人移交给我时接受。</summary>
    private static CanTrackAction AcceptAction(Track t) => t.State switch
    {
        HMIStates.HandoverIn => CanTrackAction.Accept,
        HMIStates.HandoverOut => CanTrackAction.Cancel,
        _ => CanTrackAction.Assume
    };

    private static void Dispatch(FDP2.FDR fdr, CanTrackAction? action, string peer) => HostInvoke(async () =>
    {
        if (FindTrack(fdr) is not { } t) return;
        var chosen = action ?? AcceptAction(t);
        if (!Traffic.CanCoordinate(t, chosen)) return; // 与 vatSys 一样，不适用的状态下按键 / 菜单不起作用。
        try { await Traffic.CoordinateAsync(t, chosen, peer); }
        catch (Exception ex) { Errors.Add(ex, "接管和移交"); }
    });
}
