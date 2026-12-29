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
        public string Title => Kind switch { PointKind.Departure => $"起飞 {Name}", PointKind.Arrival => $"到达 {Name}", _ => $"信标 {Name}" };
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

    // ---------- 斜放（vatSys Strip.Cocked），记在航迹上，进程单换分区后仍保留 ----------
    private static readonly ConditionalWeakTable<Track, object> Cocked = new();
    public static bool IsCocked(Track t) => Cocked.TryGetValue(t, out _);
    public static void ToggleCocked(Track t) { if (!Cocked.Remove(t)) Cocked.GetOrCreateValue(t); }

    // ---------- 大小（用户设置，存 client-settings.json） ----------
    public const double MinScale = 0.5, MaxScale = 3, MaxSpacing = 20, DefaultSpacing = 4;

    /// <summary>1 = 原版大小。</summary>
    public static double Scale => Clean(ClientSettings.Current.StripScale, MinScale, MaxScale, 1);
    /// <summary>两张进程单之间的间距（像素），原版为 4。</summary>
    public static double Spacing => Clean(ClientSettings.Current.StripSpacing, 0, MaxSpacing, DefaultSpacing);
    public static bool FitWidth => ClientSettings.Current.StripFitWidth;
    private static double Clean(double v, double min, double max, double fallback) => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    /// <summary>大小或间距变了（不影响分区，也不通知插件）。</summary>
    public static event Action? SizeChanged;
    public static void SetSize(double scale, double spacing, bool fitWidth)
    {
        var s = ClientSettings.Current;
        scale = Math.Round(Clean(scale, MinScale, MaxScale, 1), 2);
        spacing = Math.Round(Clean(spacing, 0, MaxSpacing, DefaultSpacing));
        if (s.StripScale == scale && s.StripSpacing == spacing && s.StripFitWidth == fitWidth) return;
        (s.StripScale, s.StripSpacing, s.StripFitWidth) = (scale, spacing, fitWidth);
        SizeChanged?.Invoke();
    }

    public static void RestoreHidden() { Hidden.Clear(); Notify(); }
    public static void Reset()
    {
        Sort = SortOrder.Alpha;
        BeaconMode = false;
        Visible.UnionWith(Groups.Select(g => g.State));
        Array.Clear(Filters);
        SetSize(1, DefaultSpacing, false);
        ClientSettings.Current.Save();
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
