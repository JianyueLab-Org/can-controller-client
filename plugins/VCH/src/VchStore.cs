using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace VCH
{
    /// <summary>
    /// Keeps VCH's records (requests, ground states, hold short, CTL, reminders and
    /// the ground list order) in %APPDATA%\VCH\state.txt, so a disconnect or a
    /// vatSys restart does not lose them. Saved every few seconds when something
    /// changed; records older than <see cref="VchData.Retention"/> are dropped on
    /// load and by the normal clean-up, so the file stays small.
    /// </summary>
    internal static class VchStore
    {
        private const int Format = 1;

        private static readonly string FilePath = Path.Combine(
            VchPaths.Folder, "state.txt");

        private static readonly object FileLock = new object();

        private static Timer timer;

        private static string lastSaved;

        public static void Start()
        {
            Load();
            timer = new Timer(_ => Save(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        }

        public static void Save()
        {
            try
            {
                string text = Serialize();
                lock (FileLock)
                {
                    if (text == lastSaved)
                    {
                        return;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    string tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, text, Encoding.UTF8);
                    if (File.Exists(FilePath))
                    {
                        File.Replace(tmp, FilePath, null);
                    }
                    else
                    {
                        File.Move(tmp, FilePath);
                    }

                    lastSaved = text;
                }
            }
            catch (Exception)
            {
                // Not fatal: tried again on the next tick.
            }
        }

        private static void Load()
        {
            string[] lines;
            try
            {
                if (!File.Exists(FilePath))
                {
                    return;
                }

                lines = File.ReadAllLines(FilePath, Encoding.UTF8);
            }
            catch (Exception)
            {
                return;
            }

            List<KeyValuePair<string, FlightData>> flights = new List<KeyValuePair<string, FlightData>>();
            List<KeyValuePair<string, DateTime>> order = new List<KeyValuePair<string, DateTime>>();
            foreach (string line in lines)
            {
                string[] p = line.Split('|');
                try
                {
                    if (p[0] == "F" && p.Length >= 10)
                    {
                        FlightData f = new FlightData
                        {
                            HoldShort = p[4],
                            ClearedToLand = p[5] == "1",
                            Reminder = p[6] == "1",
                            Cleared = p[7] == "1",
                            State = Enum.TryParse(p[8], out GroundState s) ? s : GroundState.None,
                            LastSeen = Time(p[9]),
                        };
                        if (p[2].Length == 1 && VchData.RequestTypes.Contains(p[2][0]))
                        {
                            DateTime t = Time(p[3]);
                            f.Request = new Request
                            {
                                Type = p[2][0],
                                Time = t,
                                Order = p.Length >= 11 && double.TryParse(p[10], NumberStyles.Float, CultureInfo.InvariantCulture, out double queue) ? queue : t.Ticks,
                                LastSeen = f.LastSeen,
                            };
                        }

                        flights.Add(new KeyValuePair<string, FlightData>(p[1], f));
                    }
                    else if (p[0] == "S" && p.Length >= 3)
                    {
                        order.Add(new KeyValuePair<string, DateTime>(p[1], Time(p[2])));
                    }
                }
                catch (Exception)
                {
                    // Skip a damaged line.
                }
            }

            VchData.Restore(flights);
            GroundSequence.Restore(order);
        }

        private static string Serialize()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("# VCH state, format ").Append(Format).Append(". Written by the plugin; safe to delete.\n");
            foreach (KeyValuePair<string, FlightData> kv in VchData.SnapshotAll().OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                FlightData f = kv.Value;
                if (f.IsEmpty)
                {
                    continue;
                }

                sb.Append("F|").Append(Clean(kv.Key))
                    .Append('|').Append(f.Request == null ? "" : f.Request.Type.ToString())
                    .Append('|').Append(f.Request == null ? "" : Ticks(f.Request.Time))
                    .Append('|').Append(Clean(f.HoldShort))
                    .Append('|').Append(f.ClearedToLand ? '1' : '0')
                    .Append('|').Append(f.Reminder ? '1' : '0')
                    .Append('|').Append(f.Cleared ? '1' : '0')
                    .Append('|').Append(f.State)
                    .Append('|').Append(Ticks(f.LastSeen))
                    .Append('|').Append(f.Request == null ? "" : f.Request.Order.ToString("R", CultureInfo.InvariantCulture))
                    .Append('\n');
            }

            foreach (KeyValuePair<string, DateTime> kv in GroundSequence.Export())
            {
                sb.Append("S|").Append(Clean(kv.Key)).Append('|').Append(Ticks(kv.Value)).Append('\n');
            }

            return sb.ToString();
        }

        private static string Clean(string s) => (s ?? "").Replace("|", "").Replace("\r", "").Replace("\n", "");

        private static string Ticks(DateTime t) => t.Ticks.ToString(CultureInfo.InvariantCulture);

        private static DateTime Time(string s) => new DateTime(long.Parse(s, CultureInfo.InvariantCulture), DateTimeKind.Utc);
    }
}
