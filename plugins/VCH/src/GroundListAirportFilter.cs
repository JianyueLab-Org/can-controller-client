using System;
using System.Collections.Generic;
using System.Linq;
using vatsys;

namespace VCH
{
    /// <summary>
    /// The airports the ground list shows.
    /// <para>
    /// AUTO: logged in as DEL, GND (or RMP) or TWR, the first four letters of the
    /// callsign (ZBAA_GND: ZBAA). As APP, CTR or anything else, every airport that
    /// has an aerodrome sector (DEL / GND / RMP / TWR) in the profile's sectors.
    /// </para>
    /// <para>Manual: the airports ticked active in the airport window.</para>
    /// </summary>
    internal static class GroundListAirportFilter
    {
        private static readonly string[] AerodromeSuffixes = { "_DEL", "_GND", "_RMP", "_TWR" };

        /// <summary>The airports to filter by now; empty means every aircraft on the ground.</summary>
        public static string[] Current() =>
            VchSettings.GroundListAirportsAuto ? Auto() : VchSettings.GroundListAirports;

        private static string[] Auto()
        {
            string me = MyCallsign();
            if (IsAerodrome(me))
            {
                string icao = Icao(me);
                if (icao != null)
                {
                    return new[] { icao };
                }
            }

            return SectorAirports();
        }

        /// <summary>Every airport with a DEL / GND / RMP / TWR sector in the profile, sorted.</summary>
        public static string[] SectorAirports()
        {
            List<SectorsVolumes.Sector> sectors;
            try
            {
                sectors = SectorsVolumes.Sectors?.ToList();
            }
            catch (Exception)
            {
                sectors = null;
            }

            if (sectors == null)
            {
                return new string[0];
            }

            return sectors
                .Select(s => s?.Callsign)
                .Where(IsAerodrome)
                .Select(Icao)
                .Where(i => i != null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(i => i, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static string MyCallsign()
        {
            try
            {
                return Network.IsConnected ? Network.Me?.Callsign : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsAerodrome(string callsign) =>
            !string.IsNullOrWhiteSpace(callsign)
            && AerodromeSuffixes.Any(s => callsign.Trim().EndsWith(s, StringComparison.OrdinalIgnoreCase));

        /// <summary>The first four characters, when they look like an ICAO code.</summary>
        private static string Icao(string callsign)
        {
            string c = callsign.Trim();
            if (c.Length < 4)
            {
                return null;
            }

            string icao = c.Substring(0, 4).ToUpperInvariant();
            return icao.All(ch => (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9')) ? icao : null;
        }
    }
}
