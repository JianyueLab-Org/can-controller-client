using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace vatsys;

public static partial class MMI
{
    public enum HMIStates { None, NonJurisdiction, Preactive, PostJurisdiction, Announced, HandoverIn, HandoverOut, Jurisdiction, GhostJurisdiction }

    public static Track SelectedTrack { get; private set; }
    public static Track SelectedGroundTrack { get; private set; }
    public static event EventHandler SelectedTrackChanged;
    public static event EventHandler SelectedGroundTrackChanged;
    public static int HistoryDots { get; set; } = 4;
    public static int VelocityVectors { get; set; }

    public static Track FindTrack(object source) => source == null ? null : Traffic.Tracks.FirstOrDefault(t =>
        ReferenceEquals(t.GetRadarTrack(), source) || ReferenceEquals(t.GetFDR(), source) || ReferenceEquals(t.GetPilot(), source));

    public static void SelectOrDeselectTrack(Track track)
    {
        SelectedTrack = SelectedTrack == track ? null : track;
        SelectedTrackChanged?.Invoke(null, EventArgs.Empty);
        Traffic.NotifyChanged();
    }

    public static void SelectOrDeselectGroundTrack(Track track)
    {
        SelectedGroundTrack = SelectedGroundTrack == track ? null : track;
        SelectedGroundTrackChanged?.Invoke(null, EventArgs.Empty);
        Traffic.NotifyChanged();
    }
}

public partial class NetworkPilot
{
    public string Callsign = "";
    public string RealName = "";
    public string AircraftType = "";
    public int Heading;
    public int TransponderCode;
    public bool TransponderModeC;
}

public static partial class RDP
{
    [Flags]
    public enum RadarTypes { NONE = 0, PRI = 1, SSR_ModeC = 2, SSR_ModeS = 4, ADSB = 8, SMR = 16, SMR_ADSB = 32 }

    public static IList<RadarTrack> RadarTracks => Traffic.Tracks.Select(t => t.GetRadarTrack()).Where(r => r != null).ToList();

    public partial class RadarTrackHistory
    {
        public Coordinate LatLong { get; init; }
        public DateTime Timestamp { get; init; }
        public double Heading { get; init; }
        public double Groundspeed { get; init; }
    }

    public partial class RadarTrack
    {
        public NetworkPilot ActualAircraft { get; internal set; }
        public Coordinate LatLong { get; internal set; }
        public double Heading { get; internal set; }
        public int CorrectedAltitude { get; internal set; }
        public double GroundSpeed { get; internal set; }
        /// <summary>最近约 10 秒的升降率（英尺 / 分）。</summary>
        public double VerticalSpeed { get; internal set; }
        /// <summary>1 上升、-1 下降、0 平飞；有迟滞，高度小幅起伏时不变（VerticalFilter）。</summary>
        public int VerticalTrend { get; internal set; }
        internal VerticalFilter Vertical { get; } = new();
        public bool OnGround { get; internal set; }
        public DateTime Timestamp { get; internal set; }
        public bool Cancelled { get; internal set; }
        public bool Coasting { get; internal set; }
        public bool Identing { get; internal set; }
        public RadarTypes RadarTypes { get; internal set; }
        public FDP2.FDR CoupledFDR { get; internal set; }
        public FDP2.FDR ASMGCSCoupledFDR { get; set; }
        public ConcurrentQueue<RadarTrackHistory> PositionHistory { get; } = new();
    }
}

public static partial class FDP2
{
    public static List<FDR> GetFDRs => Traffic.Tracks.Select(t => t.GetFDR()).Where(f => f != null).ToList();
    public static event EventHandler<FDRsChangedEventArgs> FDRsChanged;

    public partial class FDRsChangedEventArgs : EventArgs
    {
        public FDR Change;
        public FDRsChangedEventArgs(FDR change) => Change = change;
    }

    internal static void Notify(FDR fdr)
    {
        fdr.OnPropertyChanged("");
        FDRsChanged?.Invoke(null, new FDRsChangedEventArgs(fdr));
        Plugin.Plugins.OnUpdateFDR(fdr);
    }

    public partial class FDR : INotifyPropertyChanged
    {
        public enum FDRStates { STATE_NULL, STATE_FINISHED, STATE_SUSPENDED, STATE_INACTIVE, STATE_PREACTIVE, STATE_COORDINATED, STATE_UNCONTROLLED, STATE_HANDOVER_FIRST, STATE_CONTROLLED, STATE_HANDOVER, STATE_INHIBITED }
        public event PropertyChangedEventHandler PropertyChanged;
        public void OnPropertyChanged(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        public string Callsign { get; set; } = "";
        public string AircraftType { get; set; } = "";
        public string DepAirport { get; set; } = "";
        public string DesAirport { get; set; } = "";
        public string AltAirport { get; set; } = "";
        public string Route { get; set; } = "";
        public string Remarks { get; set; } = "";
        public string FlightRules { get; set; } = "";
        public string LabelOpData { get; set; } = "";
        public int TAS { get; set; }
        public int RFL { get; set; } = -1;
        public int CFLLower { get; set; } = -1;
        public int CFLUpper { get; set; } = -1;
        public bool CFLVisual { get; set; }
        /// <summary>进程单 CPDLCStatus：只收（-）、文字（+）；PDCStatus：已发送（→）、已确认（✓）。目前由插件或进程单点击设置。</summary>
        public bool ReceiveOnly { get; set; }
        public bool TextOnly { get; set; }
        public bool PDCSent { get; set; }
        public bool PDCAcknowledged { get; set; }
        public int AssignedSSRCode { get; set; } = -1;
        public DateTime ETD { get; set; }
        public TimeSpan EET { get; set; }
        public RDP.RadarTrack CoupledTrack { get; internal set; }
        public FDRStates State { get; internal set; }
        public bool IsHandoff => State is FDRStates.STATE_HANDOVER_FIRST or FDRStates.STATE_HANDOVER;
        public bool IsTrackedByMe => State is FDRStates.STATE_CONTROLLED or FDRStates.STATE_HANDOVER;
        public bool IsTracked => ControllerTracking != null || IsTrackedByMe || IsHandoff;
        public NetworkATC ControllerTracking { get; internal set; }
        public SectorsVolumes.Sector ControllingSector { get; internal set; }
        public SectorsVolumes.Sector HandoffSector { get; internal set; }

        private static string Level(int feet) => feet switch
        {
            < 0 => "", 2 => "VSA", _ => (feet / 100).ToString("000", CultureInfo.InvariantCulture)
        };
        public string CFLString => CFLLower >= 0 && CFLUpper >= 0
            ? Level(CFLLower) + "B" + Level(CFLUpper) : Level(Math.Max(CFLLower, CFLUpper));
    }
}

public partial class Track
{
    public string Callsign { get; }
    public MMI.HMIStates State;
    public string HandoffTarget { get; internal set; } = "";
    public string TrackingController { get; internal set; } = "";
    public string HandoffFrom { get; internal set; } = "";
    public bool ActionPending { get; internal set; }
    internal DateTime SimulatedAcceptance = DateTime.MaxValue;
    internal FDP2.FDR FlightPlan;
    internal RDP.RadarTrack Radar;
    internal Track(string callsign) => Callsign = callsign;
    public Track() : this("") { }
    public object SourceData => (object)Radar ?? FlightPlan;
    public Coordinate GetLocation() => Radar?.LatLong ?? Coordinate.Empty;
    public RDP.RadarTrack GetRadarTrack() => Radar;
    public NetworkPilot GetPilot() => Radar?.ActualAircraft;
    public double GetGroundspeed() => Radar?.GroundSpeed ?? -1;
    public FDP2.FDR GetFDR(bool includeASMGCS = false) => FlightPlan ?? (includeASMGCS ? Radar?.ASMGCSCoupledFDR : null);
    public bool IsVisibleASD => Radar?.LatLong != null;
}
