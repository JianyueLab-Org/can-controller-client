using System;
using System.Collections.Generic;
using System.Linq;
using vatsys;

namespace VCH
{
    /// <summary>
    /// VCH's own ground state. EuroScope has STUP / PUSH / TAXI / DEPA ground states
    /// and a clearance flag built in; vatSys has neither, so VCH keeps them itself
    /// (set from the request or state menu). They drive the same automatic request
    /// clean-up and the CFT flag as in the original.
    /// </summary>
    internal enum GroundState
    {
        None,
        Startup,
        Pushback,
        Taxi,
        Departure,
    }

    /// <summary>A pending request (original: requestBox).</summary>
    internal sealed class Request
    {
        public char Type;

        public DateTime Time;

        /// <summary>
        /// Place in the queue of its request type (C1, C2 ...). Starts as the request
        /// time; moving a request in the queue changes only this, so the waiting time
        /// shown stays the real one.
        /// </summary>
        public double Order;

        public DateTime LastSeen;

        /// <summary>Counted for sequence numbers only while the aircraft is still being seen.</summary>
        public bool Active(DateTime now) => now - LastSeen < TimeSpan.FromSeconds(10);

        /// <summary>Unseen for the retention time (disconnected for good): thrown away.</summary>
        public bool Expired(DateTime now) => now - LastSeen > VchData.Retention;

        public TimeSpan Age(DateTime now) => now - Time;
    }

    /// <summary>Everything VCH tracks for one callsign. EuroScope kept most of it in strip annotations.</summary>
    internal sealed class FlightData
    {
        public Request Request;

        /// <summary>Up to 5 characters (original: strip annotation 4).</summary>
        public string HoldShort = "";

        /// <summary>Cleared to land (original: strip annotation 3).</summary>
        public bool ClearedToLand;

        /// <summary>Reminder (original: strip annotation 8).</summary>
        public bool Reminder;

        /// <summary>EuroScope's clearance flag.</summary>
        public bool Cleared;

        public GroundState State;

        public DateTime LastSeen;

        public bool IsEmpty => Request == null && HoldShort.Length == 0 && !ClearedToLand && !Reminder && !Cleared && State == GroundState.None;
    }

    /// <summary>What the label/strip code needs to know about an aircraft right now.</summary>
    internal struct FlightContext
    {
        public string Callsign;

        public FDP2.FDR Fdr;

        public double GroundSpeed;

        public double VerticalSpeed;

        public bool OnGround;

        public Coordinate Position;

        public static FlightContext? From(Track track, FDP2.FDR fdr, RDP.RadarTrack rt)
        {
            if (rt == null)
            {
                rt = track?.GetRadarTrack();
            }

            if (fdr == null)
            {
                fdr = track?.GetFDR(true) ?? rt?.CoupledFDR ?? rt?.ASMGCSCoupledFDR;
            }

            // Key on the pilot's own (network) callsign. On Mode C vatSys couples a
            // track to a plan by squawk code alone, so while the pilot dials in the
            // assigned code the track can sit on another flight's plan for a moment;
            // the plan's callsign would then show that flight's VCH data instead.
            string pilot = rt?.ActualAircraft?.Callsign ?? track?.GetPilot()?.Callsign;
            string callsign = string.IsNullOrWhiteSpace(pilot) ? fdr?.Callsign : pilot;
            if (string.IsNullOrWhiteSpace(callsign))
            {
                return null;
            }

            if (fdr != null && !string.IsNullOrWhiteSpace(pilot)
                && !string.Equals(fdr.Callsign?.Trim(), pilot.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                // Coupled to someone else's plan: use the pilot's own, if there is one.
                fdr = null;
            }

            // Transponder on STBY: vatSys sees the aircraft on SMR only and never
            // couples the track to its flight plan, so look the plan up by callsign.
            if (fdr == null)
            {
                fdr = FindFdr(callsign);
            }

            double gs = rt?.GroundSpeed ?? track?.GetGroundspeed() ?? -1;
            if (gs < 0 && rt?.ActualAircraft != null)
            {
                gs = rt.ActualAircraft.GroundSpeed;
            }

            return new FlightContext
            {
                Callsign = callsign.Trim().ToUpperInvariant(),
                Fdr = fdr,
                GroundSpeed = gs,
                VerticalSpeed = rt?.VerticalSpeed ?? -9999,
                OnGround = rt?.OnGround ?? false,
                Position = rt?.LatLong ?? track?.GetLocation(),
            };
        }

        private static FDP2.FDR FindFdr(string callsign)
        {
            try
            {
                string cs = callsign.Trim();
                FDP2.FDR found = null;
                foreach (FDP2.FDR f in FDP2.GetFDRs)
                {
                    if (f == null || !string.Equals(f.Callsign, cs, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // Prefer a live plan over a finished one.
                    if (found == null || (found.State == FDP2.FDR.FDRStates.STATE_FINISHED && f.State != FDP2.FDR.FDRStates.STATE_FINISHED))
                    {
                        found = f;
                    }
                }

                return found;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// The request / hold short / CTL / reminder store and its automatic handling.
    /// Labels are drawn on the render thread, clicks arrive on the GUI thread and
    /// radar updates on the thread pool, so every access goes through one lock.
    /// </summary>
    internal static class VchData
    {
        /// <summary>
        /// How long VCH remembers an aircraft that is no longer seen. Long enough to
        /// survive a disconnect (of the pilot or of vatSys); also the age limit for
        /// the saved state file.
        /// </summary>
        public static readonly TimeSpan Retention = TimeSpan.FromMinutes(30);

        public static readonly char[] RequestTypes = { 'C', 'S', 'P', 'T', 'D' };

        private static readonly object Sync = new object();

        private static readonly Dictionary<string, FlightData> Flights = new Dictionary<string, FlightData>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, Airspace2.Airport> AirportCache = new Dictionary<string, Airspace2.Airport>(StringComparer.OrdinalIgnoreCase);

        private static DateTime lastClean = DateTime.MinValue;

        public static string RequestName(char type)
        {
            switch (type)
            {
                case 'C': return "Clearance";
                case 'S': return "Startup";
                case 'P': return "Pushback";
                case 'T': return "Taxi";
                case 'D': return "Departure";
                default: return "Request";
            }
        }

        public static VchColourItem RequestColourItem(char type)
        {
            switch (type)
            {
                case 'C': return VchColourItem.Rqc;
                case 'S': return VchColourItem.Rqs;
                case 'P': return VchColourItem.Rqp;
                case 'T': return VchColourItem.Rqt;
                default: return VchColourItem.Rqd;
            }
        }

        /// <summary>The request type that a ground state satisfies (original: checkGroundState).</summary>
        public static char StateChar(GroundState state)
        {
            switch (state)
            {
                case GroundState.Startup: return 'S';
                case GroundState.Pushback: return 'P';
                case GroundState.Taxi: return 'T';
                case GroundState.Departure: return 'D';
                default: return 'X';
            }
        }

        public static string StateText(GroundState state)
        {
            switch (state)
            {
                case GroundState.Startup: return "STUP";
                case GroundState.Pushback: return "PUSH";
                case GroundState.Taxi: return "TAXI";
                case GroundState.Departure: return "DEPA";
                default: return "";
            }
        }

        /// <summary>A copy of the callsign's data, safe to read outside the lock.</summary>
        public static FlightData Snapshot(string callsign)
        {
            lock (Sync)
            {
                if (!Flights.TryGetValue(callsign, out FlightData f))
                {
                    return new FlightData();
                }

                return new FlightData
                {
                    Request = f.Request == null ? null : new Request { Type = f.Request.Type, Time = f.Request.Time, Order = f.Request.Order, LastSeen = f.Request.LastSeen },
                    HoldShort = f.HoldShort,
                    ClearedToLand = f.ClearedToLand,
                    Reminder = f.Reminder,
                    Cleared = f.Cleared,
                    State = f.State,
                    LastSeen = f.LastSeen,
                };
            }
        }

        private static FlightData GetOrAdd(string callsign)
        {
            if (!Flights.TryGetValue(callsign, out FlightData f))
            {
                f = new FlightData { LastSeen = DateTime.UtcNow };
                Flights[callsign] = f;
            }

            return f;
        }

        // ---- Request section ------------------------------------------------

        /// <summary>Original setStatus: replaces any request with a new one, timed now.</summary>
        public static void SetRequest(string callsign, char type)
        {
            DateTime now = DateTime.UtcNow;
            lock (Sync)
            {
                GetOrAdd(callsign).Request = new Request { Type = type, Time = now, Order = now.Ticks, LastSeen = now };
            }
        }

        public static void ClearRequest(string callsign)
        {
            lock (Sync)
            {
                if (Flights.TryGetValue(callsign, out FlightData f))
                {
                    f.Request = null;
                }
            }
        }

        /// <summary>
        /// Original getSequence: position among the active requests of the same type,
        /// with the configured leading zero.
        /// </summary>
        public static string GetSequence(string callsign)
        {
            DateTime now = DateTime.UtcNow;
            lock (Sync)
            {
                if (!Flights.TryGetValue(callsign, out FlightData f) || f.Request == null)
                {
                    return "";
                }

                Request mine = f.Request;
                int seq = 1;
                int total = 0;
                foreach (FlightData other in Flights.Values)
                {
                    Request r = other.Request;
                    if (r == null || r.Type != mine.Type || !r.Active(now))
                    {
                        continue;
                    }

                    total++;
                    if (r.Order < mine.Order || (r.Order == mine.Order && r.Time < mine.Time))
                    {
                        seq++;
                    }
                }

                bool leadZero;
                switch (VchSettings.GetLeadZero(mine.Type))
                {
                    case LeadZeroMode.Always: leadZero = true; break;
                    case LeadZeroMode.None: leadZero = false; break;
                    default: leadZero = total >= 10; break;
                }

                return leadZero && seq < 10 ? "0" + seq : seq.ToString();
            }
        }

        /// <summary>
        /// Moves the callsign's request to <paramref name="position"/> (1-based) in the
        /// queue of its type; the requests from that place on move down one.
        /// </summary>
        public static void MoveRequest(string callsign, int position)
        {
            DateTime now = DateTime.UtcNow;
            lock (Sync)
            {
                if (!Flights.TryGetValue(callsign, out FlightData f) || f.Request == null)
                {
                    return;
                }

                Request mine = f.Request;
                List<Request> others = Flights.Values
                    .Select(o => o.Request)
                    .Where(r => r != null && !ReferenceEquals(r, mine) && r.Type == mine.Type && r.Active(now))
                    .OrderBy(r => r.Order)
                    .ThenBy(r => r.Time)
                    .ToList();

                if (others.Count == 0)
                {
                    return;
                }

                if (position <= 1)
                {
                    mine.Order = others[0].Order - TimeSpan.TicksPerSecond;
                }
                else if (position > others.Count)
                {
                    mine.Order = others[others.Count - 1].Order + TimeSpan.TicksPerSecond;
                }
                else
                {
                    mine.Order = (others[position - 2].Order + others[position - 1].Order) / 2;
                }
            }
        }

        /// <summary>Position (1-based) of the callsign's request in its queue and the queue length.</summary>
        public static int QueuePosition(string callsign, out int count)
        {
            count = 0;
            DateTime now = DateTime.UtcNow;
            lock (Sync)
            {
                if (!Flights.TryGetValue(callsign, out FlightData f) || f.Request == null)
                {
                    return 0;
                }

                Request mine = f.Request;
                int pos = 1;
                foreach (FlightData other in Flights.Values)
                {
                    Request r = other.Request;
                    if (r == null || r.Type != mine.Type || !r.Active(now))
                    {
                        continue;
                    }

                    count++;
                    if (!ReferenceEquals(r, mine) && (r.Order < mine.Order || (r.Order == mine.Order && r.Time < mine.Time)))
                    {
                        pos++;
                    }
                }

                count = Math.Max(count, pos);
                return pos;
            }
        }

        public static int CountRequests(char type)
        {
            DateTime now = DateTime.UtcNow;
            lock (Sync)
            {
                return Flights.Values.Count(f => f.Request != null && f.Request.Type == type && f.Request.Active(now));
            }
        }

        // ---- Hold short / CTL / reminder / state --------------------------------

        public static void SetHoldShort(string callsign, string text)
        {
            text = (text ?? "").Trim().ToUpperInvariant();
            if (text.Length > 5)
            {
                text = text.Substring(0, 5);
            }

            lock (Sync)
            {
                GetOrAdd(callsign).HoldShort = text;
            }
        }

        public static void ToggleClearedToLand(string callsign)
        {
            lock (Sync)
            {
                FlightData f = GetOrAdd(callsign);
                f.ClearedToLand = !f.ClearedToLand;
            }
        }

        public static void ToggleReminder(string callsign)
        {
            lock (Sync)
            {
                FlightData f = GetOrAdd(callsign);
                f.Reminder = !f.Reminder;
            }
        }

        public static void SetCleared(string callsign, bool cleared)
        {
            lock (Sync)
            {
                FlightData f = GetOrAdd(callsign);
                f.Cleared = cleared;
                EraseFulfilledRequest(f);
            }
        }

        public static void SetState(string callsign, GroundState state)
        {
            lock (Sync)
            {
                FlightData f = GetOrAdd(callsign);
                f.State = state;
                EraseFulfilledRequest(f);
            }
        }

        /// <summary>
        /// Position of a request type in the departure flow: C, S, P, T, D. A ground
        /// state fulfils the request of its own stage and of every earlier one.
        /// </summary>
        private static int Stage(char type) => Array.IndexOf(RequestTypes, type);

        /// <summary>
        /// The request is done by the current clearance flag / ground state:
        /// CLR ends a clearance request, STUP / PUSH / TAXI / DEPA end the request of
        /// that stage and of the stages before it.
        /// </summary>
        private static bool IsFulfilled(FlightData f, Request r) => IsFulfilled(f, r.Type);

        public static bool IsFulfilled(FlightData f, char type)
        {
            if (type == 'C' && f.Cleared)
            {
                return true;
            }

            int reached = Stage(StateChar(f.State));
            return reached >= 0 && Stage(type) <= reached;
        }

        /// <summary>Called right after the controller changes CLR or the ground state.</summary>
        private static void EraseFulfilledRequest(FlightData f)
        {
            if (f.Request != null && IsFulfilled(f, f.Request))
            {
                f.Request = null;
            }
        }

        // ---- Saving / restoring (VchStore) ---------------------------------

        /// <summary>Copies of every record, for saving.</summary>
        public static List<KeyValuePair<string, FlightData>> SnapshotAll()
        {
            lock (Sync)
            {
                return Flights.Keys.Select(cs => new KeyValuePair<string, FlightData>(cs, Snapshot(cs))).ToList();
            }
        }

        /// <summary>Puts saved records back, keeping anything already known this session.</summary>
        public static void Restore(IEnumerable<KeyValuePair<string, FlightData>> records)
        {
            DateTime now = DateTime.UtcNow;
            lock (Sync)
            {
                foreach (KeyValuePair<string, FlightData> kv in records)
                {
                    if (kv.Value.IsEmpty || now - kv.Value.LastSeen > Retention || Flights.ContainsKey(kv.Key))
                    {
                        continue;
                    }

                    Flights[kv.Key] = kv.Value;
                }
            }
        }

        /// <summary>Forget everything about a callsign.</summary>
        public static void Reset(string callsign)
        {
            lock (Sync)
            {
                Flights.Remove(callsign);
            }
        }

        public static void ResetAll()
        {
            lock (Sync)
            {
                Flights.Clear();
            }
        }

        // ---- Automatic handling ---------------------------------------------

        /// <summary>
        /// Original: the tail of OnGetTagItem. Marks the aircraft as seen and throws
        /// out requests and CTL flags that are no longer needed.
        /// </summary>
        public static void Process(FlightContext ctx)
        {
            DateTime now = DateTime.UtcNow;
            lock (Sync)
            {
                if (now - lastClean > TimeSpan.FromSeconds(5))
                {
                    lastClean = now;
                    CleanUp(now);
                }

                if (!Flights.TryGetValue(ctx.Callsign, out FlightData f))
                {
                    return;
                }

                f.LastSeen = now;
                Request r = f.Request;
                if (r != null)
                {
                    r.LastSeen = now;
                    if (!IsAmendable(ctx.Fdr))
                    {
                        // Tracked by someone else: not ours to remember.
                        f.Request = null;
                    }
                    else if (r.Age(now) > TimeSpan.FromSeconds(3) && ShouldEraseRequest(f, r, ctx.GroundSpeed))
                    {
                        f.Request = null;
                    }
                }

                // Landed (or crashed, anyway very slow) close to the destination: CTL done.
                if (f.ClearedToLand && IsAmendable(ctx.Fdr) && ctx.GroundSpeed >= 0 && ctx.GroundSpeed < VchSettings.CtlSpeed
                    && (ctx.OnGround || Math.Abs(ctx.VerticalSpeed) < 50))
                {
                    double? dist = DistanceToDestination(ctx);
                    if (dist.HasValue && dist.Value <= 3)
                    {
                        f.ClearedToLand = false;
                    }
                }
            }
        }

        private static bool ShouldEraseRequest(FlightData f, Request r, double gs)
        {
            // Clearance flag set, or ground state at / past the requested stage.
            if (IsFulfilled(f, r))
            {
                return true;
            }

            // Definitely moving: any request but departure is done; departure once rolling.
            if (gs > 20 && r.Type != 'D')
            {
                return true;
            }

            return gs > 50;
        }

        private static void CleanUp(DateTime now)
        {
            List<string> remove = null;
            foreach (KeyValuePair<string, FlightData> kv in Flights)
            {
                FlightData f = kv.Value;
                if (f.Request != null && f.Request.Expired(now))
                {
                    f.Request = null;
                }

                // Aircraft gone for the retention time (disconnected): drop the rest too.
                if (f.IsEmpty || now - f.LastSeen > Retention)
                {
                    (remove ?? (remove = new List<string>())).Add(kv.Key);
                }
            }

            if (remove != null)
            {
                foreach (string key in remove)
                {
                    Flights.Remove(key);
                }
            }
        }

        // ---- Common section -------------------------------------------------

        /// <summary>Original isAmendable: tracked by me or by nobody.</summary>
        public static bool IsAmendable(FDP2.FDR fdr)
        {
            if (fdr == null)
            {
                return true;
            }

            try
            {
                return fdr.IsTrackedByMe || !fdr.IsTracked;
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>Original getTracking: the CTL tracking requirement, unless switched off.</summary>
        public static bool PassesCtlTracking(FDP2.FDR fdr)
        {
            if (VchSettings.CtlNoTrackingRequired)
            {
                return true;
            }

            try
            {
                return fdr != null && fdr.IsTrackedByMe;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static double? DistanceToDestination(FlightContext ctx) => DistanceTo(ctx.Fdr?.DesAirport, ctx.Position);

        public static double? DistanceFromOrigin(FlightContext ctx) => DistanceTo(ctx.Fdr?.DepAirport, ctx.Position);

        private static double? DistanceTo(string icao, Coordinate position)
        {
            if (string.IsNullOrEmpty(icao) || position == null)
            {
                return null;
            }

            Airspace2.Airport airport = FindAirport(icao);
            if (airport?.LatLong == null)
            {
                return null;
            }

            return Conversions.CalculateDistance(position, airport.LatLong);
        }

        public static Airspace2.Airport FindAirport(string icao)
        {
            if (string.IsNullOrEmpty(icao))
            {
                return null;
            }

            lock (AirportCache)
            {
                if (AirportCache.TryGetValue(icao, out Airspace2.Airport cached) && cached != null)
                {
                    return cached;
                }

                Airspace2.Airport airport = null;
                try
                {
                    airport = Airspace2.GetAirport(icao);
                }
                catch (Exception)
                {
                    // Airspace not loaded yet.
                }

                // Missing airports are retried later (the dataset may still be loading).
                if (airport != null)
                {
                    AirportCache[icao] = airport;
                }

                return airport;
            }
        }
    }
}
