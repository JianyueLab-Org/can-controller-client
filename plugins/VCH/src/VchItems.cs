using System;
using System.Drawing;

namespace VCH
{
    /// <summary>
    /// The item types to put in Labels.xml / Strips.xml (Type="VCH_REQ" etc.).
    /// They correspond to the original EuroScope tag items.
    /// </summary>
    internal static class VchItemTypes
    {
        /// <summary>"Pending request": R1C, R2T ...</summary>
        public const string Request = "VCH_REQ";

        /// <summary>"Pending request (short)": C1, T2 ...</summary>
        public const string RequestShort = "VCH_REQ_SHORT";

        /// <summary>"Pending request time": minutes since the request.</summary>
        public const string RequestTime = "VCH_REQ_TIME";

        /// <summary>"Active Hold Short".</summary>
        public const string HoldShort = "VCH_HOS";

        /// <summary>"Pending Landing Clearance": CTL, red until cleared, then green.</summary>
        public const string ClearedToLand = "VCH_CTL";

        /// <summary>"CTL flag only when active".</summary>
        public const string ClearedToLandActive = "VCH_CTL_ACTIVE";

        /// <summary>"Cleared For Takeoff": CFT while lined up (state DEPA) near the origin.</summary>
        public const string ClearedForTakeoff = "VCH_CFT";

        /// <summary>"Reminder": on / off text.</summary>
        public const string Reminder = "VCH_REM";

        /// <summary>"Reminder only when active".</summary>
        public const string ReminderActive = "VCH_REM_ACTIVE";

        /// <summary>New in the vatSys port: VCH's own ground state (CLR / STUP / PUSH / TAXI / DEPA).</summary>
        public const string State = "VCH_STATE";

        public static bool IsVch(string type) => type != null && type.StartsWith("VCH_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Text and colour of one VCH item; null colour means vatSys' own colour.</summary>
    internal struct VchItem
    {
        public string Text;

        public Color? Colour;

        public VchItem(string text, Color? colour)
        {
            Text = text;
            Colour = colour;
        }
    }

    /// <summary>Original OnGetTagItem, item by item.</summary>
    internal static class VchItemBuilder
    {
        private const string Placeholder = "-";

        private static readonly Color TimeGrey = Color.FromArgb(130, 130, 130);

        private static readonly Color TimeYellow = Color.FromArgb(220, 220, 0);

        private static readonly Color TimeRed = Color.FromArgb(255, 0, 0);

        /// <summary>
        /// The original flashed the full colour for one timer tick every ~5 s and
        /// showed a washed-out colour in between.
        /// </summary>
        private static bool Flash => Environment.TickCount % 5000 < 1000;

        public static VchItem? Build(string itemType, FlightContext ctx)
        {
            FlightData f = VchData.Snapshot(ctx.Callsign);
            DateTime now = DateTime.UtcNow;

            switch (itemType.ToUpperInvariant())
            {
                case VchItemTypes.Request:
                    if (f.Request == null)
                    {
                        return new VchItem(Placeholder, null);
                    }

                    return new VchItem("R" + VchData.GetSequence(ctx.Callsign) + f.Request.Type, BlinkColour(VchData.RequestColourItem(f.Request.Type)));

                case VchItemTypes.RequestShort:
                    if (f.Request == null)
                    {
                        return new VchItem(Placeholder, null);
                    }

                    return new VchItem(f.Request.Type + VchData.GetSequence(ctx.Callsign), BlinkColour(VchData.RequestColourItem(f.Request.Type)));

                case VchItemTypes.RequestTime:
                    if (f.Request == null)
                    {
                        return new VchItem(Placeholder, null);
                    }

                    double seconds = f.Request.Age(now).TotalSeconds;
                    Color timeColour = seconds >= 300 ? TimeRed : seconds >= 120 ? TimeYellow : TimeGrey;
                    return new VchItem((int)Math.Floor(seconds / 60) + "m", timeColour);

                case VchItemTypes.HoldShort:
                    if (f.HoldShort.Length == 0)
                    {
                        return new VchItem(Placeholder, null);
                    }

                    return new VchItem(f.HoldShort, BlinkColour(VchColourItem.Hos));

                case VchItemTypes.ClearedToLand:
                case VchItemTypes.ClearedToLandActive:
                    return BuildCtl(itemType.Equals(VchItemTypes.ClearedToLandActive, StringComparison.OrdinalIgnoreCase), ctx, f);

                case VchItemTypes.ClearedForTakeoff:
                    double? fromOrigin = VchData.DistanceFromOrigin(ctx);
                    if (f.State == GroundState.Departure && fromOrigin.HasValue && fromOrigin.Value <= VchSettings.CftDistance
                        && ctx.GroundSpeed < 30)
                    {
                        return new VchItem("CFT", VchSettings.GetColour(VchColourItem.Cft));
                    }

                    return new VchItem("", null);

                case VchItemTypes.Reminder:
                    return f.Reminder
                        ? new VchItem(VchSettings.ReminderOn, VchSettings.GetColour(VchColourItem.Rem))
                        : new VchItem(VchSettings.ReminderOff, VchSettings.GetColour(VchColourItem.Nrm));

                case VchItemTypes.ReminderActive:
                    return f.Reminder
                        ? new VchItem(VchSettings.ReminderOn, VchSettings.GetColour(VchColourItem.Rem))
                        : new VchItem("", null);

                case VchItemTypes.State:
                    string state = VchData.StateText(f.State);
                    if (state.Length == 0)
                    {
                        state = f.Cleared ? "CLR" : Placeholder;
                    }

                    return new VchItem(state, null);

                default:
                    return null;
            }
        }

        private static VchItem BuildCtl(bool onlyWhenActive, FlightContext ctx, FlightData f)
        {
            double? toDest = VchData.DistanceToDestination(ctx);
            bool show = toDest.HasValue && toDest.Value <= VchSettings.CtlDistance
                        && ctx.GroundSpeed >= VchSettings.CtlSpeed
                        && VchData.PassesCtlTracking(ctx.Fdr);
            if (!show)
            {
                return new VchItem("", null);
            }

            if (f.ClearedToLand)
            {
                return new VchItem("CTL", VchSettings.GetColour(VchColourItem.Ctl));
            }

            if (onlyWhenActive)
            {
                return new VchItem("", null);
            }

            // Not yet cleared: blinks once the aircraft is within the blink distance.
            Color? colour = toDest.Value <= VchSettings.CtlBlinkDistance
                ? BlinkColour(VchColourItem.Nlc)
                : VchSettings.GetColour(VchColourItem.Nlc);
            return new VchItem("CTL", colour);
        }

        /// <summary>Original getTextColor.</summary>
        private static Color? BlinkColour(VchColourItem item)
        {
            Color? colour = VchSettings.GetColour(item);
            if (colour == null || Flash || !VchSettings.Blink)
            {
                return colour;
            }

            Color c = colour.Value;
            return Color.FromArgb(Wash(c.R), Wash(c.G), Wash(c.B));
        }

        private static int Wash(int channel) => channel <= 130 ? 130 : 220;
    }
}
