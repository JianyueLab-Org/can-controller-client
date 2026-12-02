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
}

public static partial class MMI
{
    public static bool ExtendedLabels { get; set; }
    public static bool SharedLabels { get; set; }
    public static bool SSRAll { get; set; }
    public static bool QuicklookAll { get; set; }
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
    public static void SetArrivalRunway(FDR fdr, Airspace2.SystemRunway runway)
    {
        fdr.ArrivalRunway = runway;
        LabelDataChanged(fdr);
    }
    public static void SetDepartureRunway(FDR fdr, Airspace2.SystemRunway runway)
    {
        fdr.DepartureRunway = runway;
        LabelDataChanged(fdr);
    }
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
