using System;
using System.Collections.Generic;
using System.Linq;

namespace vatsys;

/// <summary>
/// 快速标记（vatSys QuickTag）：给没有飞行计划的航迹临时标上呼号和应答机编码，标牌改用 Quicktag 类型。
/// 只在本席；收到该航班的计划、航迹消失或按抑制键后去掉。
/// </summary>
public partial class QuickTag
{
    public string Callsign = "";
    public int AssignedSSRCode = -1;
    public RDP.RadarTrack CoupledTrack;
    public int CFL { get; set; } = -1;
    public string LabelData { get; set; } = "";

    public QuickTag() { }

    /// <summary>ssr 为空（-1）、不是可用的离散编码或已被占用时自动分配。</summary>
    public QuickTag(RDP.RadarTrack track, string callsign, int ssr = -1)
    {
        CoupledTrack = track;
        Callsign = callsign;
        AssignedSSRCode = ssr >= 0 && SquawkAssignment.IsCodeDiscrete(ssr) && SquawkAssignment.IsCodeAvailable(ssr) ? ssr : SquawkAssignment.AssignCode();
    }
}

public static partial class RDP
{
    public static IList<QuickTag> QuickTags => Traffic.Tracks.Select(t => t.GetQuickTag()).Where(q => q != null).ToList();

    public partial class RadarTrack { public QuickTag QuickTag { get; set; } }

    public static QuickTag AddQuickTag(Track track, string callsign, int ssr = -1)
    {
        callsign = (callsign ?? "").Trim().ToUpperInvariant();
        if (callsign.Length is < 2 or > 10 || !callsign.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) throw new ArgumentException("呼号应为 2~10 位字母或数字。");
        if (track?.GetRadarTrack() is not { } radar || track.GetFDR() != null) throw new InvalidOperationException("只能标记没有飞行计划的雷达航迹。");
        radar.QuickTag = null; // 重新标记时原来的编码可以沿用
        radar.QuickTag = new QuickTag(radar, callsign, ssr);
        Traffic.NotifyChanged();
        return radar.QuickTag;
    }

    public static void RemoveQuickTag(QuickTag tag)
    {
        if (tag?.CoupledTrack is not { } radar || radar.QuickTag != tag) return;
        radar.QuickTag = null;
        Traffic.NotifyChanged();
    }
}

public partial class Track
{
    /// <summary>有飞行计划时没有快速标记。</summary>
    public QuickTag GetQuickTag() => FlightPlan == null ? Radar?.QuickTag : null;
}
