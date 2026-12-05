using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using vatsys;

namespace VCH
{
    /// <summary>Leading-zero behaviour of the request sequence number (".vch leadzero").</summary>
    internal enum LeadZeroMode
    {
        /// <summary>Never a leading zero: 1, 2 ... 10.</summary>
        None = 1,

        /// <summary>Always a leading zero: 01, 02 ... 10.</summary>
        Always = 2,

        /// <summary>Leading zero once ten or more requests of that type are pending.</summary>
        WhenTenOrMore = 3,
    }

    /// <summary>
    /// The colourable items, with the short names the original ".vch color" command used.
    /// </summary>
    internal enum VchColourItem
    {
        Hos,
        Rqc,
        Rqp,
        Rqs,
        Rqt,
        Rqd,
        Ctl,
        Nlc,
        Cft,
        Rem,
        Nrm,

        // Ground list (new in the vatSys port).
        GlBackground,
        GlTitleBar,
        GlTitleText,
        GlHeader,
        GlText,
        GlDeparture,
        GlArrival,
        GlClr,
        GlStup,
        GlPush,
        GlTaxi,
        GlDepa,
    }

    /// <summary>
    /// Key=value settings in %APPDATA%\VCH\settings.txt, the vatSys stand-in for
    /// EuroScope's SaveDataToSettings. Every setter saves immediately.
    /// </summary>
    internal static class VchSettings
    {
        private static readonly string FilePath = Path.Combine(
            VchPaths.Folder, "settings.txt");

        private static readonly object Sync = new object();

        private static readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Plugin defaults, same as the original (Constant.hpp TAG_*).</summary>
        public static readonly IReadOnlyDictionary<VchColourItem, Color> DefaultColours = new Dictionary<VchColourItem, Color>
        {
            [VchColourItem.Hos] = Color.FromArgb(220, 220, 0),   // yellow
            [VchColourItem.Rqc] = Color.FromArgb(0, 220, 0),     // green
            [VchColourItem.Rqp] = Color.FromArgb(220, 220, 0),   // yellow
            [VchColourItem.Rqs] = Color.FromArgb(220, 220, 0),   // yellow
            [VchColourItem.Rqt] = Color.FromArgb(255, 190, 0),   // orange
            [VchColourItem.Rqd] = Color.FromArgb(255, 0, 0),     // red
            [VchColourItem.Ctl] = Color.FromArgb(0, 220, 0),     // green
            [VchColourItem.Nlc] = Color.FromArgb(255, 0, 0),     // red
            [VchColourItem.Cft] = Color.FromArgb(255, 190, 0),   // orange
            [VchColourItem.Rem] = Color.FromArgb(0, 220, 220),   // cyan
            [VchColourItem.Nrm] = Color.FromArgb(130, 130, 130), // grey

            // Ground list. The list text and callsigns default to dark blue; the
            // window parts follow vatSys until set (see VatSysDefaults), and their
            // value here is only the starting colour of the colour dialog.
            [VchColourItem.GlBackground] = Color.FromArgb(0, 0, 0),
            [VchColourItem.GlTitleBar] = Color.FromArgb(60, 60, 60),
            [VchColourItem.GlTitleText] = Color.FromArgb(220, 220, 220),
            [VchColourItem.GlHeader] = Color.FromArgb(0, 64, 128),       // blue
            [VchColourItem.GlText] = Color.FromArgb(0, 40, 150),         // dark blue
            [VchColourItem.GlDeparture] = Color.FromArgb(0, 40, 150),    // dark blue
            [VchColourItem.GlArrival] = Color.FromArgb(0, 40, 150),      // dark blue

            // Ground list states: same as the matching request colours.
            [VchColourItem.GlClr] = Color.FromArgb(0, 220, 0),     // green
            [VchColourItem.GlStup] = Color.FromArgb(220, 220, 0),  // yellow
            [VchColourItem.GlPush] = Color.FromArgb(220, 220, 0),  // yellow
            [VchColourItem.GlTaxi] = Color.FromArgb(255, 190, 0),  // orange
            [VchColourItem.GlDepa] = Color.FromArgb(255, 0, 0),    // red
        };

        /// <summary>Ground list items whose plugin default is a vatSys colour.</summary>
        public static readonly IReadOnlyDictionary<VchColourItem, Colours.Identities> VatSysDefaults = new Dictionary<VchColourItem, Colours.Identities>
        {
            [VchColourItem.GlBackground] = Colours.Identities.WindowBackground,
            [VchColourItem.GlTitleBar] = Colours.Identities.WindowBackground,
            [VchColourItem.GlTitleText] = Colours.Identities.GenericText,
        };

        public static readonly IReadOnlyDictionary<VchColourItem, string> ColourCaptions = new Dictionary<VchColourItem, string>
        {
            [VchColourItem.Hos] = "Hold Short",
            [VchColourItem.Rqc] = "Request Clearance",
            [VchColourItem.Rqp] = "Request Pushback",
            [VchColourItem.Rqs] = "Request Startup",
            [VchColourItem.Rqt] = "Request Taxi",
            [VchColourItem.Rqd] = "Request Departure",
            [VchColourItem.Ctl] = "Cleared to Land",
            [VchColourItem.Nlc] = "Not Cleared to Land",
            [VchColourItem.Cft] = "Cleared for Takeoff",
            [VchColourItem.Rem] = "Reminder On",
            [VchColourItem.Nrm] = "Reminder Off",
            [VchColourItem.GlBackground] = "Background",
            [VchColourItem.GlTitleBar] = "Title bar",
            [VchColourItem.GlTitleText] = "Title text",
            [VchColourItem.GlHeader] = "Column headers",
            [VchColourItem.GlText] = "Text",
            [VchColourItem.GlDeparture] = "Callsign departure",
            [VchColourItem.GlArrival] = "Callsign arrival",
            [VchColourItem.GlClr] = "State CLR",
            [VchColourItem.GlStup] = "State STUP",
            [VchColourItem.GlPush] = "State PUSH",
            [VchColourItem.GlTaxi] = "State TAXI",
            [VchColourItem.GlDepa] = "State DEPA",
        };

        public static bool IsGroundListColour(VchColourItem item) => item >= VchColourItem.GlBackground;

        public const double DefaultCtlDistance = 40;
        public const double DefaultCtlBlinkDistance = 40;
        public const double DefaultCtlSpeed = 40;
        public const double DefaultCftDistance = 2;
        public const string DefaultReminderOn = "@";
        public const string DefaultReminderOff = "_";
        public const int MaxReminderLength = 20;

        public static event EventHandler Changed;

        public static void Load()
        {
            lock (Sync)
            {
                Values.Clear();
                try
                {
                    if (!File.Exists(FilePath))
                    {
                        return;
                    }

                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0)
                        {
                            Values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1);
                        }
                    }
                }
                catch (Exception)
                {
                    // Unreadable settings: run with defaults.
                }
            }
        }

        private static void Save()
        {
            lock (Sync)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    File.WriteAllLines(FilePath, Values.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => kv.Key + "=" + kv.Value));
                }
                catch (Exception)
                {
                    // Not fatal: the setting still applies for this session.
                }
            }

            Changed?.Invoke(null, EventArgs.Empty);
        }

        private static string Get(string key)
        {
            lock (Sync)
            {
                return Values.TryGetValue(key, out string v) ? v : null;
            }
        }

        private static void Set(string key, string value)
        {
            lock (Sync)
            {
                if (value == null)
                {
                    Values.Remove(key);
                }
                else
                {
                    Values[key] = value;
                }
            }

            Save();
        }

        private static bool GetBool(string key, bool fallback) =>
            bool.TryParse(Get(key), out bool b) ? b : fallback;

        private static double GetDouble(string key, double fallback) =>
            double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0 ? d : fallback;

        private static void SetDouble(string key, double value) =>
            Set(key, value.ToString(CultureInfo.InvariantCulture));

        /// <summary>".vch blink": blinking of request, hold short and CTL items.</summary>
        public static bool Blink
        {
            get => GetBool("blink", true);
            set => Set("blink", value.ToString());
        }

        /// <summary>".vch option rqX on/off": visibility of a request type in the request menu.</summary>
        public static bool IsRequestOptionVisible(char type) => GetBool("option_" + char.ToLowerInvariant(type), true);

        public static void SetRequestOptionVisible(char type, bool visible) => Set("option_" + char.ToLowerInvariant(type), visible.ToString());

        /// <summary>
        /// ".vch color": null means "vatSys default colour" (EuroScope's 001001001),
        /// otherwise the custom or plugin-default colour.
        /// </summary>
        public static Color? GetColour(VchColourItem item)
        {
            string v = Get("colour_" + item.ToString().ToLowerInvariant());
            if (string.Equals(v, "default", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (v != null)
            {
                string[] parts = v.Split(',');
                if (parts.Length == 3
                    && byte.TryParse(parts[0], out byte r)
                    && byte.TryParse(parts[1], out byte g)
                    && byte.TryParse(parts[2], out byte b))
                {
                    return Color.FromArgb(r, g, b);
                }
            }

            return VatSysDefaults.ContainsKey(item) ? (Color?)null : DefaultColours[item];
        }

        /// <summary>The colour to draw with: the setting, or the vatSys colour it falls back to.</summary>
        public static Color ResolveColour(VchColourItem item, Colours.Identities fallback)
        {
            Color? c = GetColour(item);
            if (c.HasValue)
            {
                return c.Value;
            }

            return Colours.GetColour(VatSysDefaults.TryGetValue(item, out Colours.Identities id) ? id : fallback);
        }

        public static void SetColour(VchColourItem item, Color colour) =>
            Set("colour_" + item.ToString().ToLowerInvariant(), colour.R + "," + colour.G + "," + colour.B);

        /// <summary>Use vatSys' own colour for the item (EuroScope's 001001001).</summary>
        public static void SetColourVatSysDefault(VchColourItem item) => Set("colour_" + item.ToString().ToLowerInvariant(), "default");

        /// <summary>Back to the plugin default (EuroScope's 002002002).</summary>
        public static void ResetColour(VchColourItem item) => Set("colour_" + item.ToString().ToLowerInvariant(), null);

        /// <summary>".vch ctldist": distance to destination (NM) at which CTL shows.</summary>
        public static double CtlDistance
        {
            get => GetDouble("ctldist", DefaultCtlDistance);
            set => SetDouble("ctldist", value);
        }

        /// <summary>".vch ctlblinkdist": distance to destination (NM) at which a pending CTL starts blinking.</summary>
        public static double CtlBlinkDistance
        {
            get => GetDouble("ctlblinkdist", DefaultCtlBlinkDistance);
            set => SetDouble("ctlblinkdist", value);
        }

        /// <summary>".vch ctlspeed": CTL shows at or above this ground speed (kt) and clears below it after landing.</summary>
        public static double CtlSpeed
        {
            get => GetDouble("ctlspeed", DefaultCtlSpeed);
            set => SetDouble("ctlspeed", value);
        }

        /// <summary>".vch ctltrack": when true, CTL shows and switches without tracking the aircraft.</summary>
        public static bool CtlNoTrackingRequired
        {
            get => GetBool("ctlnotrack", false);
            set => Set("ctlnotrack", value.ToString());
        }

        /// <summary>".vch cftdist": distance from origin (NM) within which CFT shows.</summary>
        public static double CftDistance
        {
            get => GetDouble("cftdist", DefaultCftDistance);
            set => SetDouble("cftdist", value);
        }

        /// <summary>".vch reminderon": text of an active reminder.</summary>
        public static string ReminderOn
        {
            get => NonEmpty(Get("reminderon"), DefaultReminderOn);
            set => Set("reminderon", Clip(value));
        }

        /// <summary>".vch reminderoff": text of an inactive reminder.</summary>
        public static string ReminderOff
        {
            get => NonEmpty(Get("reminderoff"), DefaultReminderOff);
            set => Set("reminderoff", Clip(value));
        }

        /// <summary>".vch leadzero rqX n".</summary>
        public static LeadZeroMode GetLeadZero(char type) =>
            int.TryParse(Get("leadzero_" + char.ToLowerInvariant(type)), out int v) && Enum.IsDefined(typeof(LeadZeroMode), v)
                ? (LeadZeroMode)v
                : LeadZeroMode.WhenTenOrMore;

        public static void SetLeadZero(char type, LeadZeroMode mode) => Set("leadzero_" + char.ToLowerInvariant(type), ((int)mode).ToString(CultureInfo.InvariantCulture));

        // ---- Ground list ----------------------------------------------------

        /// <summary>Whether the ground list window is open (restored at start-up).</summary>
        public static bool GroundListVisible
        {
            get => GetBool("gndlist_visible", false);
            set => Set("gndlist_visible", value.ToString());
        }

        /// <summary>Ground list stays above the vatSys windows while vatSys is in front (default on).</summary>
        public static bool GroundListTopMost
        {
            get => GetBool("gndlist_topmost", true);
            set => Set("gndlist_topmost", value.ToString());
        }

        /// <summary>Airports ticked active in manual mode, e.g. "ZBAA ZBAD"; none shows every aircraft on the ground.</summary>
        public static string[] GroundListAirports
        {
            get => (Get("gndlist_airports") ?? "")
                .Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant())
                .Distinct()
                .ToArray();
            set => Set("gndlist_airports", string.Join(" ", value ?? new string[0]));
        }

        /// <summary>
        /// How the ground list picks its airports: automatically from the position
        /// logged in as (see GroundListAirportFilter), or the airports ticked in the
        /// airport window. Settings from before there was a mode keep their airports
        /// (manual); otherwise it starts in AUTO.
        /// </summary>
        public static bool GroundListAirportsAuto
        {
            get
            {
                string v = Get("gndlist_airport_mode");
                if (v == null)
                {
                    return GroundListAirports.Length == 0;
                }

                return !string.Equals(v, "manual", StringComparison.OrdinalIgnoreCase);
            }

            set => Set("gndlist_airport_mode", value ? "auto" : "manual");
        }

        /// <summary>Background opacity of the ground list in percent; 100 (default) is a solid vatSys window, 0 is see-through.</summary>
        public static int GroundListBackground
        {
            get => int.TryParse(Get("gndlist_bg"), out int v) ? Math.Max(0, Math.Min(100, v)) : 100;
            set => Set("gndlist_bg", Math.Max(0, Math.Min(100, value)).ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// The hidden ground list columns, one header per line, in GroundListColumns.txt
        /// in the VCH data folder (CAN: VchPaths.Folder; the original kept it next to VCH.dll).
        /// </summary>
        private static readonly string HiddenColumnsPath = Path.Combine(
            VchPaths.Folder, "GroundListColumns.txt");

        private static HashSet<string> hiddenColumns;

        private static HashSet<string> HiddenColumns
        {
            get
            {
                if (hiddenColumns == null)
                {
                    hiddenColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        if (File.Exists(HiddenColumnsPath))
                        {
                            foreach (string line in File.ReadAllLines(HiddenColumnsPath))
                            {
                                if (line.Trim().Length > 0)
                                {
                                    hiddenColumns.Add(line.Trim());
                                }
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // Unreadable: show every column.
                    }
                }

                return hiddenColumns;
            }
        }

        public static bool IsGroundListColumnHidden(string header)
        {
            lock (Sync)
            {
                return HiddenColumns.Contains(header);
            }
        }

        public static void SetGroundListColumnHidden(string header, bool hidden)
        {
            lock (Sync)
            {
                if (hidden)
                {
                    HiddenColumns.Add(header);
                }
                else
                {
                    HiddenColumns.Remove(header);
                }

                try
                {
                    Directory.CreateDirectory(VchPaths.Folder);
                    File.WriteAllLines(HiddenColumnsPath, HiddenColumns.OrderBy(h => h, StringComparer.OrdinalIgnoreCase));
                }
                catch (Exception)
                {
                    // Not fatal: the change still applies for this session.
                }
            }

            Changed?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>Screen position of the ground list, or null before it was first moved.</summary>
        public static Point? GroundListLocation
        {
            get
            {
                string[] parts = (Get("gndlist_pos") ?? "").Split(',');
                return parts.Length == 2
                    && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
                    && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)
                    ? new Point(x, y)
                    : (Point?)null;
            }
            set => Set("gndlist_pos", value.HasValue
                ? value.Value.X.ToString(CultureInfo.InvariantCulture) + "," + value.Value.Y.ToString(CultureInfo.InvariantCulture)
                : null);
        }

        private static string NonEmpty(string value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value;

        private static string Clip(string value)
        {
            value = (value ?? "").Trim();
            return value.Length > MaxReminderLength ? value.Substring(0, MaxReminderLength) : value;
        }
    }
}
