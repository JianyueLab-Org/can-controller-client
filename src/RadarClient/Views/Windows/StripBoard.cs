using System.Runtime.CompilerServices;
using vatsys;

namespace RadarClient.Views.Windows;

internal static class StripBoard
{
    internal enum SortOrder { Alpha, Time, Level }
    internal enum PointKind { Beacon, Departure, Arrival }
    internal sealed record PointFilter(PointKind Kind, string Name)
    {
        public bool Matches(FDP2.FDR fdr) => Kind switch
        {
            PointKind.Departure => string.Equals(fdr.DepAirport, Name, StringComparison.OrdinalIgnoreCase),
            PointKind.Arrival => string.Equals(fdr.DesAirport, Name, StringComparison.OrdinalIgnoreCase),
            _ => fdr.Route.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(p => p.Split('/')[0].Equals(Name, StringComparison.OrdinalIgnoreCase))
        };
        public string Title => (Kind switch { PointKind.Departure => "起飞 ", PointKind.Arrival => "到达 ", _ => "信标 " }) + Name;
    }
    public static readonly (MMI.HMIStates State, string Title)[] Groups =
    [
        (MMI.HMIStates.Preactive, "预激活"), (MMI.HMIStates.Announced, "已通报"), (MMI.HMIStates.HandoverIn, "移交入"),
        (MMI.HMIStates.Jurisdiction, "管辖"), (MMI.HMIStates.HandoverOut, "移交出"), (MMI.HMIStates.PostJurisdiction, "后管辖"),
        (MMI.HMIStates.NonJurisdiction, "其他席位")
    ];
    public static readonly HashSet<MMI.HMIStates> Visible = Groups.Select(g => g.State).ToHashSet();
    public static PointFilter?[] Filters { get; } = new PointFilter?[5];
    public static bool BeaconMode { get; set; }
    public static SortOrder Sort { get; set; }
    public static event Action? SettingsChanged;
    public static void Notify() => SettingsChanged?.Invoke();
    private static readonly ConditionalWeakTable<Track, object> Hidden = new();
    public static bool IsHidden(Track t) => Hidden.TryGetValue(t, out _);
    public static void Hide(Track t) { Hidden.GetOrCreateValue(t); Notify(); }
    public static void RestoreHidden() { Hidden.Clear(); Notify(); }
    public static void Reset()
    {
        Sort = SortOrder.Alpha;
        BeaconMode = false;
        Visible.UnionWith(Groups.Select(g => g.State));
        Array.Clear(Filters);
        RestoreHidden();
    }

    public static IEnumerable<(string Key, string Title)> Windows()
    {
        yield return ("StripWindow", "全部进程单");
        foreach (var g in Groups) yield return ("StripWindow/" + g.State, g.Title);
        for (int i = 0; i < Filters.Length; i++)
            if (Filters[i] is { } filter) yield return ("StripWindow/" + i, filter.Title);
    }
}
