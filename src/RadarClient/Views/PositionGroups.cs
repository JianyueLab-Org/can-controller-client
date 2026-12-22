using vatsys;

namespace RadarClient.Views;

/// <summary>
/// 席位的分组和顺序。顶栏“席位”菜单和“添加次要频率”的设施列表共用：
/// 有分组的 ASD 席位按组名排序，组内按席位名排序；没有分组的（Name 为空）排在最后。
/// </summary>
internal static class PositionGroups
{
    public static List<(string Name, List<LogicalPositions.Position> Positions)> All()
    {
        var asd = LogicalPositions.Positions.Where(p => p.Type == LogicalPositions.PositionTypes.ASD).ToList();
        var groups = asd.Select(p => p.Group).Distinct().Where(g => !string.IsNullOrWhiteSpace(g)).Order()
            .Select(g => (g, asd.Where(p => p.Group == g).OrderBy(p => p.Name).ToList())).ToList();
        var single = asd.Where(p => string.IsNullOrWhiteSpace(p.Group)).OrderBy(p => p.Name).ToList();
        if (single.Count > 0) groups.Add(("", single));
        return groups;
    }

    /// <summary>席位的台站（取频率用）：呼号同席位名的扇区，没有就取它的第一个有频率的扇区。</summary>
    public static SectorsVolumes.Sector? Station(LogicalPositions.Position p) =>
        SectorsVolumes.Sectors.FirstOrDefault(s => s.Frequency > 0 && s.Callsign.Equals(p.Name, StringComparison.OrdinalIgnoreCase))
        ?? p.Sectors.FirstOrDefault(s => s.Frequency > 0);
}
