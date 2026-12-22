using System.Collections.Generic;
using System;

namespace vatsys;

public partial class Track
{
    public static int LABEL_DIRECTION_DEFAULT { get; set; } = 1;
    public static int LABEL_LENGTH_DEFAULT { get; set; } = 1;
    public int ASDLabelDirection = LABEL_DIRECTION_DEFAULT;
    public int ASDLabelLeaderLength = LABEL_LENGTH_DEFAULT;
    public int ASMGCSLabelDirection = LABEL_DIRECTION_DEFAULT;
    public int ASMGCSLabelLeaderLength = LABEL_LENGTH_DEFAULT;
    public bool HasASDLabel, HasASMGCSLabel, IQL, ManualExtend, CPDLCMessageToggle, CPrompt, NewCFL;
    public Dictionary<string,bool> LabelLineToggles = new();

    /// <summary>在雷达上显示航路（vatSys GraphicRTE，Route 键 / 呼号菜单）及航路点标注。</summary>
    public bool GraphicRTE, GraphicRTELabelsVisible;

    /// <summary>后管辖（移交出被接受后）持续到这个时间，同 vatSys PostJurisdictionTimeout（20 秒）。</summary>
    public DateTime PostJurisdictionUntil { get; internal set; } = DateTime.MinValue;

    /// <summary>本席已确认（点击过）这架的移交闪烁，不再闪。进入新的移交 / 后管辖时复位。</summary>
    public bool FlashAcknowledged { get; set; }

    /// <summary>标牌当前是否应闪烁：移交入，或未确认的后管辖（vatSys：后管辖且非 IQL）。</summary>
    public bool HandoffFlashing => !FlashAcknowledged &&
        (State == MMI.HMIStates.HandoverIn || (State == MMI.HMIStates.PostJurisdiction && !IQL && MMI.FlashPostJurisdiction));
}

public static partial class MMI
{
    public static bool ExtendedLabels { get; set; }
    public static bool SharedLabels { get; set; }
    public static bool SSRAll { get; set; }
    public static bool QuicklookAll { get; set; }

    /// <summary>移交被接受后（后管辖）标牌闪烁；关掉后只变色不闪（工具 → 移交后闪烁）。</summary>
    public static bool FlashPostJurisdiction { get; set; } = true;
}

public static partial class FDP2
{
    public partial class FDR
    {
        public int PRL { get; set; } = -1;
        public string NextFixName { get; internal set; } = "";
        public string NextPlusOneFixName { get; internal set; } = "";
        public string AircraftWake { get; set; } = "";
        public int OTDLeft { get; set; }
        public int OTDRight { get; set; }
        public DateTime SarTime { get; set; } = DateTime.MaxValue;
        public Airspace2.SystemRunway ArrivalRunway { get; set; }
        public Airspace2.SystemRunway DepartureRunway { get; set; }
    }
    public static void LabelDataChanged(FDR fdr) { Notify(fdr); Traffic.NotifyChanged(); }
}

public static partial class Airspace2
{
    public partial class SystemRunway
    {
        public Airport Airport;
        public string Name = "";
        public Airport.Runway Runway;
    }
}
