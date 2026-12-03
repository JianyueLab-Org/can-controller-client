using System.Collections.Generic;

namespace vatsys;

public static partial class Airspace2
{
    /// <summary>vatSys SIDSTAR（形状相同）。本程序只填 Name / Airport，程序航路点在 CanClearance 里（NavData sids.txt / stars.txt）。</summary>
    public partial class SIDSTAR
    {
        public SIDSTAR() { }
        public Airport Airport;
        public string Name = "";
        public List<Intersection> Route = new();
        public Dictionary<string, List<Intersection>> RunwaySpecificRoute = new();
        public List<Airport.Runway> Runways = new();
        public Dictionary<string, List<Intersection>> Transitions = new();
        public Types Type;
        public enum Types { Fix, Navaid, Airport, Unknown }
    }
}

public static partial class FDP2
{
    public partial class FDR
    {
        /// <summary>航路开头 “SID/跑道” 解析出的离场程序。</summary>
        public Airspace2.SIDSTAR SID { get; set; }
        /// <summary>航路末尾 “STAR/跑道” 解析出的进场程序。</summary>
        public Airspace2.SIDSTAR STAR { get; set; }
    }
}
