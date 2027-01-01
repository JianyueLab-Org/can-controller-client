using System;
using System.Collections.Generic;
using System.Linq;
using vatsys.Plugin;

namespace vatsys;

/// <summary>一个呼号对应同一航班。FSD 的位置和飞行计划可以按任意顺序到达。</summary>
public static partial class Traffic
{
    private static readonly Dictionary<string, Track> flights = new(StringComparer.OrdinalIgnoreCase);
    private static volatile Track[] snapshot = Array.Empty<Track>();
    private static readonly List<SimulatedFlight> simulations = new();
    private static LogicalPositions.Position position;
    private static bool online;
    private static DateTime lastTick;

    /// <summary>
    /// 未连线时是否生成本地模拟航班。默认关闭（与 vatSys 未连线时一样没有航迹）；
    /// 设环境变量 CAN_SIMULATED_TRAFFIC=1 或由测试工具打开。
    /// </summary>
    public static bool SimulationEnabled
    {
        get => simulationEnabled;
        set { if (simulationEnabled == value) return; simulationEnabled = value; if (!online) Reset(); }
    }
    private static bool simulationEnabled = Environment.GetEnvironmentVariable("CAN_SIMULATED_TRAFFIC") is "1" or "true";

    public static IReadOnlyList<Track> Tracks => snapshot;
    public static event Action Changed;
    internal static void NotifyChanged() => Changed?.Invoke();

    static Traffic()
    {
        ListenForHandoffs();
        ListenForLabels();
        CanFsd.StateChanged += () =>
        {
            bool connected = CanFsd.State == CanFsdState.Connected;
            MMI.HostInvoke(() => SetOnline(connected));
        };
        CanFsd.PilotUpdated += p => MMI.HostInvoke(() =>
        {
            if (online) UpdatePilot(p.Callsign, new Coordinate(p.Latitude, p.Longitude), p.Altitude, p.GroundSpeed,
                p.Heading, p.Squawk is { Length: 4 } && p.Squawk.All(c => c is >= '0' and <= '7')
                    ? Convert.ToInt32(p.Squawk, 8) : -1, p.OnGround, p.ModeC, p.Ident);
        });
        CanFsd.PilotRemoved += callsign => MMI.HostInvoke(() => { if (online) Remove(callsign); });
        CanFsd.FlightPlanReceived += p => MMI.HostInvoke(() =>
        {
            // vatSys ProcessFlightPlan：本席跟踪的航班以本席的计划为准，不被网络上的计划覆盖。
            if (flights.TryGetValue(p.Callsign, out var tracked) && tracked.FlightPlan is { IsTrackedByMe: true }) return;
            ReceivePlan(p);
        });
        online = CanFsd.State == CanFsdState.Connected;
    }

    /// <summary>采用一份计划，不管是否由本席跟踪（本席在另一个进程里改的计划也从这里进来）。界面线程。</summary>
    internal static void ReceivePlan(CanFsdPlan p)
    {
        if (!online) return;
        string alt = new((p.RequestedAltitude ?? "").Where(char.IsAsciiDigit).ToArray());
        int rfl = int.TryParse(alt, out var level) && alt.Length <= 5 ? level * (alt.Length <= 3 ? 100 : 1) : -1;
        var etd = FDP2.ParseTime(p.DepartureTime);
        TimeSpan? eet = int.TryParse(p.EnrouteHours, out var h) && int.TryParse(p.EnrouteMinutes, out var m) && h is >= 0 and < 100 && m is >= 0 and < 60
            ? new TimeSpan(h, m, 0) : null;
        UpdatePlan(p.Callsign, p.Aircraft, p.Departure, p.Arrival, p.Route, rfl, p.Rules, p.TAS, p.Remarks, p.Alternate,
            etd == DateTime.MinValue ? null : etd, eet);
    }

    public static void SetPosition(LogicalPositions.Position value)
    {
        if (ReferenceEquals(value, position)) return;
        var previous = position;
        position = value;
        if (!online && simulationEnabled && (value == null || previous == null || simulations.Count == 0 ||
            Conversions.CalculateDistance(previous.DefaultCenter, value.DefaultCenter) > Math.Max(3, value.DefaultRange * .5)))
            Reset();
    }

    public static void SetOnline(bool value)
    {
        if (online == value) return;
        online = value;
        Reset();
    }

    private static void Reset()
    {
        var removed = snapshot;
        coordination.Clear();
        flights.Clear();
        snapshot = Array.Empty<Track>();
        simulations.Clear();
        foreach (var track in removed) Finish(track);
        lastTick = DateTime.UtcNow;
        if (!online && simulationEnabled && position?.DefaultCenter != null)
        {
            foreach (var sim in SimulatedFlight.Create(position))
            {
                simulations.Add(sim);
                sim.Start();
            }
        }
        NotifyChanged();
    }

    public static void Tick(DateTime utcNow)
    {
        double seconds = (utcNow - lastTick).TotalSeconds;
        if (seconds < 2.5) return;
        lastTick = utcNow;
        ExpirePostJurisdiction(utcNow);
        if (online)
        {
            UpdateCoasting(utcNow);
            return;
        }
        if (simulations.Count == 0) return;
        foreach (var simulation in simulations) simulation.Advance(Math.Min(15, seconds), utcNow);
        foreach (var track in snapshot)
            if (track.SimulatedAcceptance <= utcNow && track.State == MMI.HMIStates.HandoverOut)
                ApplyCoordination(track, track.HandoffTarget, "");
        NotifyChanged();
    }

    private static void UpdateCoasting(DateTime now)
    {
        bool redraw = false;
        // can-fsd 仅在登出时发送 #DP。离开可见范围的航迹也应在最后一次报告后消失。
        foreach (var track in snapshot)
        {
            var radar = track.Radar;
            if (radar == null) continue;
            double age = (now - radar.Timestamp).TotalSeconds;
            if (age < 5.3) continue;
            redraw = true;
            if (age < 25.3)
            {
                if (!radar.Coasting) { radar.Coasting = true; Plugins.OnRadarTrackUpdate(radar); }
            }
            else if (track.FlightPlan == null) Remove(track.Callsign);
            else
            {
                radar.Cancelled = true;
                radar.CoupledFDR = null;
                radar.ASMGCSCoupledFDR = null;
                track.FlightPlan.CoupledTrack = null;
                track.Radar = null;
                Plugins.OnRadarTrackUpdate(radar);
                FDP2.Notify(track.FlightPlan);
            }
        }
        if (redraw) NotifyChanged();
    }

    private static Track GetOrCreate(string callsign)
    {
        if (flights.TryGetValue(callsign, out var track)) return track;
        track = new Track(callsign) { State = MMI.HMIStates.NonJurisdiction };
        flights.Add(callsign, track);
        snapshot = flights.Values.ToArray();
        if (coordination.TryGetValue(callsign, out var existing))
            ApplyCoordination(track, existing.Owner, existing.Peer, existing.Offerer);
        return track;
    }

    public static void Remove(string callsign)
    {
        coordination.Remove(callsign);
        if (!flights.Remove(callsign, out var removed)) return;
        snapshot = flights.Values.ToArray();
        Finish(removed);
        NotifyChanged();
    }

    private static void Finish(Track track)
    {
        if (MMI.SelectedTrack == track) MMI.SelectOrDeselectTrack(track);
        if (MMI.SelectedGroundTrack == track) MMI.SelectOrDeselectGroundTrack(track);
        if (track.Radar is { } radar)
        {
            radar.Cancelled = true;
            Plugins.OnRadarTrackUpdate(radar);
        }
        if (track.FlightPlan is { } fdr)
        {
            fdr.State = FDP2.FDR.FDRStates.STATE_FINISHED;
            FDP2.Notify(fdr);
        }
    }

    public static void UpdatePlan(string callsign, string aircraftType, string departure, string destination, string route,
        int requestedAltitudeFeet, string rules = "I", int tas = 0, string remarks = "", string alternate = "",
        DateTime? etd = null, TimeSpan? eet = null)
    {
        if (string.IsNullOrWhiteSpace(callsign)) return;
        var track = GetOrCreate(callsign);
        bool firstPlan = track.FlightPlan == null;
        var fdr = track.FlightPlan ??= new FDP2.FDR { Callsign = callsign };
        var equipment = FDP2.ParseEquipment(aircraftType);
        fdr.AircraftType = equipment.Type;
        fdr.AircraftCount = equipment.Count;
        if (equipment.Wake != "") fdr.AircraftWake = equipment.Wake;
        fdr.AircraftEquip = equipment.Equip;
        fdr.AircraftSurvEquip = equipment.Surv;
        fdr.IsICAOFormat = equipment.Icao;
        if (etd is { } departureTime) fdr.ETD = departureTime;
        if (eet is { } enroute) fdr.EET = enroute;
        fdr.DepAirport = departure ?? "";
        fdr.DesAirport = destination ?? "";
        fdr.AltAirport = alternate ?? "";
        fdr.Route = route ?? "";
        fdr.RFL = requestedAltitudeFeet;
        fdr.FlightRules = rules ?? "";
        fdr.Remarks = remarks ?? "";
        fdr.TAS = tas;
        FDP2.ParseRunways(fdr);
        if (firstPlan && track.State == MMI.HMIStates.NonJurisdiction && track.TrackingController == "")
            track.State = track.Radar == null ? MMI.HMIStates.Preactive : MMI.HMIStates.Announced;
        if (track.Radar != null)
        {
            track.Radar.CoupledFDR = fdr;
            track.Radar.QuickTag = null;
            if (track.Radar.OnGround) track.Radar.ASMGCSCoupledFDR = fdr;
            track.Radar.ActualAircraft.AircraftType = fdr.AircraftType;
            fdr.CoupledTrack = track.Radar;
        }
        UpdateFlightCoordination(track, fdr);
        FDP2.Notify(fdr);
        NotifyChanged();
        // vatSys：新收到计划后发 WhoHas，持有者回答操作信息、CFL 等共享状态。
        if (firstPlan && online) _ = CanFsd.SendWhoHasAsync(callsign);
    }

    public static void UpdatePilot(string callsign, Coordinate location, int altitudeFeet, double speedKnots,
        double heading, int squawk, bool onGround = false, bool modeC = true, bool ident = false)
    {
        if (string.IsNullOrWhiteSpace(callsign) || location == null) return;
        var track = GetOrCreate(callsign);
        UpdateRadar(track, location, altitudeFeet, speedKnots, heading, squawk, onGround, DateTime.UtcNow, modeC, ident);
        NotifyChanged();
    }

    internal static void UpdateRadar(Track track, Coordinate location, int altitudeFeet, double speedKnots,
        double heading, int squawk, bool onGround, DateTime now, bool modeC = true, bool ident = false)
    {
        var radar = track.Radar ??= new RDP.RadarTrack { ActualAircraft = new NetworkPilot { Callsign = track.Callsign } };
        bool first = radar.LatLong == null;
        if (!first)
        {
            radar.PositionHistory.Enqueue(new() { LatLong = radar.LatLong, Timestamp = radar.Timestamp, Heading = radar.Heading, Groundspeed = radar.GroundSpeed });
            while (radar.PositionHistory.Count > 10) radar.PositionHistory.TryDequeue(out _);
        }
        radar.Vertical.Add(now, altitudeFeet, onGround);
        radar.VerticalSpeed = radar.Vertical.Rate;
        radar.VerticalTrend = radar.Vertical.Trend;
        radar.LatLong = location;
        radar.Coasting = false;
        radar.Timestamp = now;
        radar.CorrectedAltitude = altitudeFeet;
        radar.GroundSpeed = speedKnots;
        radar.Heading = heading;
        radar.OnGround = onGround;
        radar.RadarTypes = onGround ? RDP.RadarTypes.SMR_ADSB : modeC ? RDP.RadarTypes.SSR_ModeC : RDP.RadarTypes.PRI;
        radar.ActualAircraft.Heading = (int)heading;
        radar.ActualAircraft.TransponderCode = squawk;
        radar.ActualAircraft.TransponderModeC = modeC;
        radar.Identing = ident;
        if (track.FlightPlan is { } fdr)
        {
            fdr.CoupledTrack = radar;
            radar.CoupledFDR = fdr;
            radar.ASMGCSCoupledFDR = onGround ? fdr : null;
            radar.ActualAircraft.AircraftType = fdr.AircraftType;
            if (first && track.State == MMI.HMIStates.Preactive) track.State = MMI.HMIStates.Announced;
            fdr.State = fdr.Inhibited ? FDP2.FDR.FDRStates.STATE_INHIBITED : FlightState(track.State);
            if (first) FDP2.Notify(fdr);
        }
        Plugins.OnRadarTrackUpdate(radar);
    }

    public static void SetState(Track track, MMI.HMIStates state, string target = "")
    {
        if (!flights.TryGetValue(track.Callsign, out var current) || current != track) return;
        track.State = state;
        track.TrackingController = state switch
        {
            MMI.HMIStates.Jurisdiction or MMI.HMIStates.HandoverOut => LocalController,
            MMI.HMIStates.HandoverIn => target.Length > 0 ? target : "SIM_CTR",
            _ => ""
        };
        track.HandoffTarget = state == MMI.HMIStates.HandoverIn ? LocalController : state == MMI.HMIStates.HandoverOut ? target : "";
        track.HandoffFrom = track.HandoffTarget == "" ? "" : track.TrackingController;
        track.SimulatedAcceptance = DateTime.MaxValue;
        ApplyInhibit(track);
        if (track.FlightPlan is { } fdr)
        {
            UpdateFlightCoordination(track, fdr);
            FDP2.Notify(fdr);
        }
        NotifyChanged();
    }

    private static FDP2.FDR.FDRStates FlightState(MMI.HMIStates state) => state switch
    {
        MMI.HMIStates.Preactive => FDP2.FDR.FDRStates.STATE_PREACTIVE,
        MMI.HMIStates.Announced => FDP2.FDR.FDRStates.STATE_COORDINATED,
        MMI.HMIStates.Jurisdiction => FDP2.FDR.FDRStates.STATE_CONTROLLED,
        MMI.HMIStates.HandoverIn => FDP2.FDR.FDRStates.STATE_HANDOVER_FIRST,
        MMI.HMIStates.HandoverOut => FDP2.FDR.FDRStates.STATE_HANDOVER,
        _ => FDP2.FDR.FDRStates.STATE_UNCONTROLLED
    };
}
