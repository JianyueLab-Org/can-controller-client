using System;
using System.Collections.Generic;
using System.Linq;

namespace vatsys;

internal sealed class SimulatedFlight(string callsign, Airspace2.Intersection[] route, Airspace2.Airport departure,
    Airspace2.Airport arrival, int index, bool ground)
{
    private Track track;
    private int next = 1;
    private int direction = 1;
    private double altitude;
    private double speed;

    internal static IEnumerable<SimulatedFlight> Create(LogicalPositions.Position seat)
    {
        var centre = seat.DefaultCenter;
        double radius = Math.Clamp(seat.DefaultRange * .32, 2, 60);
        var airports = Airspace2.ProfileAirports.OrderBy(a => Conversions.CalculateDistance(centre, a.LatLong)).Take(4).ToArray();
        var fixes = Airspace2.ProfileFixes.Where(f => Conversions.CalculateDistance(centre, f.LatLong) < radius * 1.6).ToArray();
        for (int i = 0; i < 4; i++)
        {
            var route = new List<Airspace2.Intersection>();
            for (int j = 0; j < 3; j++)
            {
                var anchor = Conversions.CalculateLLFromBearingRange(centre, radius * (1 - j * .14), i * 91 + j * 65 + 20);
                var fix = fixes.Where(f => route.All(previous => Conversions.CalculateDistance(previous.LatLong, f.LatLong) > 1))
                    .MinBy(f => Conversions.CalculateDistance(anchor, f.LatLong));
                if (fix == null || Conversions.CalculateDistance(anchor, fix.LatLong) > radius / 2)
                    fix = new Airspace2.Intersection(Conversions.ConvertToFlightplanLatLong(anchor), anchor);
                route.Add(fix);
            }
            yield return new SimulatedFlight("SIM" + (101 + i), route.ToArray(),
                airports.ElementAtOrDefault(i % Math.Max(airports.Length, 1)),
                airports.ElementAtOrDefault((i + 1) % Math.Max(airports.Length, 1)), i, false);
        }
        var airport = seat.ASMGCSAirport ?? airports.FirstOrDefault();
        if (airport != null)
        {
            var path = airport.Runways.Select(r => new Airspace2.Intersection(r.Name, r.LatLong)).Take(2).ToList();
            if (path.Count == 0) path.Add(new Airspace2.Intersection(airport.ICAOName, airport.LatLong));
            if (path.Count == 1 || Conversions.CalculateDistance(path[0].LatLong, path[1].LatLong) < .05)
            {
                path.RemoveRange(1, path.Count - 1);
                var end = Conversions.CalculateLLFromBearingRange(path[0].LatLong, .5, 90);
                path.Add(new Airspace2.Intersection(Conversions.ConvertToFlightplanLatLong(end), end));
            }
            yield return new SimulatedFlight("SIM201", path.ToArray(), airport, airports.Skip(1).FirstOrDefault(), 4, true);
        }
    }

    internal void Start()
    {
        string type = index % 2 == 0 ? "A320" : "B738";
        string routeText = string.Join(' ', route.Select(f => f.Name));
        int cruise = 16000 + 4000 * index;
        Traffic.UpdatePlan(callsign, type, departure?.ICAOName, arrival?.ICAOName, routeText, cruise, "I", 400 + index * 7);
        track = Traffic.Tracks.First(t => t.Callsign == callsign);
        altitude = ground ? Math.Max(0, departure.Elevation) : 6500 + index * 3600;
        speed = ground ? 12 : 210 + index * 37;
        var fdr = track.GetFDR();
        fdr.AssignedSSRCode = Convert.ToInt32("3101", 8) + index;
        fdr.AircraftWake = "M"; // 本地生成的 A320 和 B738 都属于中型。
        UpdateNextFixes(fdr);
        fdr.CFLUpper = ground ? -1 : (index % 2 == 0 ? cruise : (int)altitude - 1800);
        fdr.ETD = DateTime.UtcNow.AddMinutes(-10 - index * 3);
        fdr.EET = TimeSpan.FromMinutes(50 + index * 9);
        Traffic.UpdateRadar(track, route[0].LatLong, (int)altitude, speed,
            Conversions.CalculateTrack(route[0].LatLong, route[1].LatLong), fdr.AssignedSSRCode, ground, DateTime.UtcNow);
        Traffic.SetState(track, index switch
        {
            0 => MMI.HMIStates.Jurisdiction, 1 => MMI.HMIStates.HandoverIn,
            2 => MMI.HMIStates.Preactive, _ => MMI.HMIStates.Announced
        });
    }

    internal void Advance(double seconds, DateTime now)
    {
        var radar = track.GetRadarTrack();
        var fdr = track.GetFDR();
        var location = radar.LatLong;
        double targetSpeed = ground ? 15 : altitude < 10000 ? 240 : 320 + index * 12;
        speed += Math.Clamp(targetSpeed - speed, -seconds, seconds);
        double distance = speed * seconds / 3600;
        double heading = radar.Heading;
        // 超过航路点的余量用于下一段，抵达最后一点后沿原路返回。
        while (distance > 0)
        {
            var target = route[next].LatLong;
            double remaining = Conversions.CalculateDistance(location, target);
            heading = Conversions.CalculateTrack(location, target);
            if (remaining > distance)
            {
                location = Conversions.CalculateLLFromBearingRange(location, distance, heading);
                break;
            }
            location = target;
            distance -= remaining;
            if (next == 0 || next == route.Length - 1) direction = -direction;
            next += direction;
        }
        UpdateNextFixes(fdr);
        int targetAltitude = Math.Max(fdr.CFLLower, fdr.CFLUpper);
        if (!ground && targetAltitude > 2)
            altitude += Math.Clamp(targetAltitude - altitude, -seconds * 25, seconds * 30);
        Traffic.UpdateRadar(track, location, (int)Math.Round(altitude), speed, heading, fdr.AssignedSSRCode, ground, now);
    }

    private void UpdateNextFixes(FDP2.FDR fdr)
    {
        fdr.NextFixName = route[next].Name;
        int following = next + (next == 0 || next == route.Length - 1 ? -direction : direction);
        fdr.NextPlusOneFixName = route[following].Name;
    }
}
