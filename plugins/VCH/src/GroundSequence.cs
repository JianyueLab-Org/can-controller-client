using System;
using System.Collections.Generic;
using System.Linq;

namespace VCH
{
    /// <summary>
    /// The order of the ground list. New aircraft join at the end; the controller
    /// can move one to any position.
    /// <list type="bullet">
    /// <item>An aircraft seen airborne (took off) leaves after a short grace period,
    /// so one odd radar update does not lose its place.</item>
    /// <item>An aircraft that is simply not seen any more (pilot or vatSys
    /// disconnected) keeps its place for <see cref="VchData.Retention"/> and comes
    /// back where it was.</item>
    /// </list>
    /// </summary>
    internal static class GroundSequence
    {
        private static readonly TimeSpan AirborneGrace = TimeSpan.FromSeconds(20);

        private static readonly object Sync = new object();

        private static readonly List<string> Order = new List<string>();

        private static readonly Dictionary<string, DateTime> LastOnGround = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Registers the aircraft now on the ground and now airborne (all of them,
        /// before any airport filter, so filtering does not reset places) and returns
        /// <paramref name="shown"/> in list order.
        /// </summary>
        public static List<string> Update(ICollection<string> onGround, ICollection<string> airborne, ICollection<string> shown)
        {
            DateTime now = DateTime.UtcNow;
            HashSet<string> up = new HashSet<string>(airborne, StringComparer.OrdinalIgnoreCase);
            lock (Sync)
            {
                foreach (string cs in onGround)
                {
                    LastOnGround[cs] = now;
                    if (IndexOf(cs) < 0)
                    {
                        Order.Add(cs);
                    }
                }

                Order.RemoveAll(cs =>
                {
                    if (LastOnGround.TryGetValue(cs, out DateTime seen))
                    {
                        TimeSpan age = now - seen;
                        if (up.Contains(cs) ? age <= AirborneGrace : age <= VchData.Retention)
                        {
                            return false;
                        }
                    }

                    LastOnGround.Remove(cs);
                    return true;
                });

                HashSet<string> wanted = new HashSet<string>(shown, StringComparer.OrdinalIgnoreCase);
                return Order.Where(wanted.Contains).ToList();
            }
        }

        /// <summary>
        /// Moves <paramref name="callsign"/> to <paramref name="position"/> (1-based) of the
        /// list as currently shown; the aircraft from that position on move down one.
        /// </summary>
        public static void MoveTo(string callsign, int position, IList<string> shown)
        {
            lock (Sync)
            {
                int from = IndexOf(callsign);
                if (from < 0)
                {
                    return;
                }

                string cs = Order[from];
                Order.RemoveAt(from);
                List<string> others = shown.Where(s => !string.Equals(s, cs, StringComparison.OrdinalIgnoreCase)).ToList();

                int index;
                if (others.Count == 0)
                {
                    index = Order.Count;
                }
                else if (position <= 1)
                {
                    index = IndexOf(others[0]);
                }
                else if (position > others.Count)
                {
                    index = IndexOf(others[others.Count - 1]) + 1;
                }
                else
                {
                    index = IndexOf(others[position - 1]);
                }

                Order.Insert(index < 0 ? Order.Count : index, cs);
            }
        }

        public static void Clear()
        {
            lock (Sync)
            {
                Order.Clear();
                LastOnGround.Clear();
            }
        }

        /// <summary>The order with the last time each was on the ground, for saving.</summary>
        public static List<KeyValuePair<string, DateTime>> Export()
        {
            lock (Sync)
            {
                return Order.Select(cs => new KeyValuePair<string, DateTime>(cs, LastOnGround.TryGetValue(cs, out DateTime t) ? t : DateTime.UtcNow)).ToList();
            }
        }

        /// <summary>Puts a saved order back in front of anything added this session.</summary>
        public static void Restore(IEnumerable<KeyValuePair<string, DateTime>> saved)
        {
            DateTime now = DateTime.UtcNow;
            lock (Sync)
            {
                int at = 0;
                foreach (KeyValuePair<string, DateTime> kv in saved)
                {
                    if (now - kv.Value > VchData.Retention || IndexOf(kv.Key) >= 0)
                    {
                        continue;
                    }

                    Order.Insert(at++, kv.Key);
                    LastOnGround[kv.Key] = kv.Value;
                }
            }
        }

        private static int IndexOf(string callsign) =>
            Order.FindIndex(cs => string.Equals(cs, callsign, StringComparison.OrdinalIgnoreCase));
    }
}
