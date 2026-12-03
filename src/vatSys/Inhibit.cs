using System;
using System.Collections.Generic;
using System.Linq;

namespace vatsys;

public static partial class FDP2
{
    public partial class FDR
    {
        /// <summary>vatSys STATE_INHIBITED：本席抑制的航班（只在本席，不发网络）。</summary>
        public bool Inhibited { get; internal set; }
    }
}

public static partial class MMI
{
    /// <summary>抑制列表变化（工具 → 抑制列表）。</summary>
    public static event Action InhibitedChanged;

    public static List<FDP2.FDR> InhibitedFlights =>
        Traffic.Tracks.Select(t => t.GetFDR()).Where(f => f is { Inhibited: true }).OrderBy(f => f.Callsign, StringComparer.Ordinal).ToList();

    /// <summary>
    /// vatSys MMI.Inhibit：只能抑制已通报及之后的航班；移交出撤回、本席管辖的释放（EuroScope 的撤回 / 释放动作），
    /// 清掉 CFL，航迹转为非管辖，进程单移出。只在本席。
    /// </summary>
    public static void Inhibit(FDP2.FDR fdr)
    {
        if (fdr == null || fdr.Inhibited || FindTrack(fdr) is not { } t) return;
        if (t.State is HMIStates.None or HMIStates.Preactive)
        {
            Errors.Add(new Exception($"不能抑制 {fdr.Callsign}：航班尚未通报。"), "抑制");
            return;
        }
        _ = Run();
        async System.Threading.Tasks.Task Run()
        {
            try
            {
                if (t.State == HMIStates.HandoverOut && Traffic.CanCoordinate(t, CanTrackAction.Cancel))
                    await Traffic.CoordinateAsync(t, CanTrackAction.Cancel);
                if (Traffic.CanCoordinate(t, CanTrackAction.Release) && t.State is HMIStates.Jurisdiction or HMIStates.HandoverOut)
                    await Traffic.CoordinateAsync(t, CanTrackAction.Release);
            }
            catch (Exception ex) { HostInvoke(() => Errors.Add(ex, "抑制")); return; }
            HostInvoke(() =>
            {
                if (fdr.HavePermission && (fdr.CFLUpper != -1 || fdr.CFLLower != -1)) FDP2.SetCFL(fdr, -1, -1, false);
                fdr.Inhibited = true;
                Traffic.Restate(t);
                InhibitedChanged?.Invoke();
            });
        }
    }

    /// <summary>vatSys MMI.UnInhibit：恢复，状态按当前协调重新计算。</summary>
    public static void UnInhibit(FDP2.FDR fdr)
    {
        if (fdr is not { Inhibited: true }) return;
        fdr.Inhibited = false;
        if (FindTrack(fdr) is { } t) Traffic.Restate(t);
        InhibitedChanged?.Invoke();
    }

    internal static void RaiseInhibitedChanged() => InhibitedChanged?.Invoke();
}
