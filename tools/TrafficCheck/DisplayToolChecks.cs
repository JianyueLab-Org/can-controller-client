using System.Text;
using vatsys;

/// <summary>雷达显示工具的计算部分：过滤、航路探测、冲突区域、最接近点、改航、快速标记、限制区、地形、亮度。</summary>
internal static class DisplayToolChecks
{
    private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException("显示工具检查失败：" + message); }
    private static bool Throws(Action action) { try { action(); return false; } catch (Exception) { return true; } }
    private static bool Near(double a, double b, double tolerance) => Math.Abs(a - b) <= tolerance;

    public static void Run()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        // 应答机过滤：两位表示整段，四位表示起止编码
        var filter = new SSRCodeFilter("21", "2177");
        Check(filter.IsMatch(Convert.ToInt32("2100", 8)) && filter.IsMatch(Convert.ToInt32("2177", 8)) && !filter.IsMatch(Convert.ToInt32("2200", 8)), "编码段");
        Check(Throws(() => new SSRCodeFilter("2800", "2900")) && Throws(() => new SSRCodeFilter("2200", "2100")) && Throws(() => new SSRCodeFilter("", "")), "无效编码");

        // 前方航迹：正东 600 节，10 分钟 100 海里
        var here = new Coordinate(30, 110);
        Coordinate East(double nm) => Conversions.CalculateLLFromBearingRange(here, nm, 90);
        var east = new TrackPath("EAST", [here, East(200)], 600);
        Check(Near(Conversions.CalculateDistance(here, east.At(100)), 100, 0.5) && east.At(999) == east.Points[^1], "沿航迹取点");
        Check(east.Until(100).Count == 2 && Near(Conversions.CalculateDistance(here, east.Until(100)[^1]), 100, 0.5), "截取航迹");
        Check(east.TimeAt(100, now) == now.AddMinutes(10), "过点时间");

        // 交叉航迹：在前方 100 海里处垂直相交，15 海里范围 = 交点前后各 15 海里
        var crossing = east.At(100);
        Coordinate From(double bearing, double nm) => Conversions.CalculateLLFromBearingRange(crossing, nm, bearing);
        var north = new TrackPath("NORTH", [From(180, 100), From(0, 100)], 600);
        var area = new ConflictArea(east, north, 15, now);
        Check(area.Segments.Count == 2 && area.Segments.Select(s => s.Callsign).SequenceEqual(["EAST", "NORTH"]), "两架各一段冲突区域");
        foreach (var s in area.Segments)
            Check(Near((s.Start - now).TotalMinutes, 8.5, 0.3) && Near((s.End - now).TotalMinutes, 11.5, 0.3), $"冲突区域时间 {s.Callsign} {s.Start:HH:mm:ss} {s.End:HH:mm:ss}");
        var far = new TrackPath("FAR", [Conversions.CalculateLLFromBearingRange(here, 60, 0), Conversions.CalculateLLFromBearingRange(East(200), 60, 0)], 600);
        Check(new ConflictArea(east, far, 15, now).Segments.Count == 0, "平行 60 海里没有冲突区域");
        var long1 = new TrackPath("LONG", [new Coordinate(30, 60), new Coordinate(45, 170)], 480);
        Check(new ConflictArea(long1, long1, 15, now).Segments is [{ } whole, _] && Near((whole.End - whole.Start).TotalHours, long1.Length / 480, 0.05), "同一条长航路整段都在区域内");

        // 最接近点：同时到达交点；晚 6 分钟时两架相差 60 海里，最近距离 60 / √2
        var same = new ClosestApproach(east, north, now);
        Check(same.DistanceNm < 1 && Near((same.Time - now).TotalMinutes, 10, 0.1), $"同时到达 {same.DistanceNm} {same.Time:HH:mm:ss}");
        var late = new ClosestApproach(east, new TrackPath("LATE", [From(180, 160), From(0, 100)], 600), now);
        Check(Near(late.DistanceNm, 60 / Math.Sqrt(2), 1) && Near((late.Time - now).TotalMinutes, 13, 0.2), $"错开到达 {late.DistanceNm} {late.Time:HH:mm:ss}");

        // 航迹过滤、航路探测开关、快速标记
        Traffic.SetOnline(false);
        int squawk = Convert.ToInt32("2101", 8);
        Traffic.UpdatePilot("TOOL1", here, 25000, 420, 90, squawk);
        var track = Traffic.Tracks.Single(t => t.Callsign == "TOOL1");
        var state = track.State;
        track.State = MMI.HMIStates.NonJurisdiction;
        Check(!MMI.IsFiltered(track), "默认不过滤");
        MMI.LowerLevelFilter = 26000;
        Check(MMI.IsFiltered(track), "低于下限");
        track.IQL = true;
        Check(!MMI.IsFiltered(track), "单独快速查看不过滤");
        track.IQL = false;
        track.State = MMI.HMIStates.Jurisdiction;
        Check(!MMI.IsFiltered(track), "本席管辖不过滤");
        track.State = MMI.HMIStates.NonJurisdiction;
        MMI.LowerLevelFilter = 25000;
        Check(!MMI.IsFiltered(track), "正好在下限");
        MMI.LowerLevelFilter = 0;
        MMI.SSRCodeFilter1 = filter;
        Check(MMI.IsFiltered(track), "应答机过滤");
        track.GetRadarTrack().ActualAircraft.TransponderCode = Convert.ToInt32("7700", 8);
        MMI.UpperLevelFilter = 10000;
        Check(!MMI.IsFiltered(track), "紧急应答机不过滤");
        (MMI.SSRCodeFilter1, MMI.UpperLevelFilter) = (null, 99900);
        track.GetRadarTrack().ActualAircraft.TransponderCode = squawk;
        track.State = state;

        Check(!track.ShowsSRP, "航路探测默认关");
        track.ToggleSRP();
        Check(track.ShowsSRP, "单独打开");
        track.ToggleSRP();
        MMI.SetGlobalShortRouteProbe(MMI.SRPTypes.Distance, 30, true);
        Check(!track.ShowsSRP && MMI.SRPValue == 30, "单独关闭优先于全局");
        track.SRPVisible = MMI.SRPVisibilities.Global;
        Check(track.ShowsSRP, "跟随全局");
        MMI.SetGlobalShortRouteProbe(MMI.SRPTypes.Time, 10, false);

        Check(Throws(() => RDP.AddQuickTag(track, "A B")), "快速标记的呼号");
        var tag = RDP.AddQuickTag(track, "abc123", Convert.ToInt32("4321", 8));
        Check(track.GetQuickTag() == tag && tag.Callsign == "ABC123" && tag.AssignedSSRCode == Convert.ToInt32("4321", 8), "快速标记");
        Check(!SquawkAssignment.IsCodeAvailable(tag.AssignedSSRCode), "快速标记占用编码");
        Check(RDP.AddQuickTag(track, "ABC123", Convert.ToInt32("4321", 8)).AssignedSSRCode == Convert.ToInt32("4321", 8), "重新标记沿用编码");
        Check(RDP.AddQuickTag(track, "ABC123", Convert.ToInt32("2000", 8)).AssignedSSRCode != Convert.ToInt32("2000", 8), "非离散编码改为自动分配");
        RDP.RemoveQuickTag(track.GetQuickTag());
        Check(track.GetQuickTag() == null, "去掉快速标记");
        RDP.AddQuickTag(track, "ABC123");
        Traffic.UpdatePlan("TOOL1", "A320", "ZZAA", "ZZBB", "FIX", 29000);
        Check(track.GetFDR() != null && track.GetQuickTag() == null, "收到计划后快速标记失效");

        Reroute();
        Areas(now);
        Heights();

        // 亮度只影响该类颜色，恢复 1 后与原色相同
        var map = Colours.GetColour(Colours.Identities.PrimaryMap);
        var other = Colours.GetColour(Colours.Identities.SecondaryMap);
        Colours.SetBrightness(Colours.BrightnessCategory.PrimaryMap, float.NaN);
        Check(Colours.GetBrightness(Colours.BrightnessCategory.PrimaryMap) == 1, "无效亮度当作 1");
        Colours.SetBrightness(Colours.BrightnessCategory.PrimaryMap, 0);
        Check(Colours.GetColour(Colours.Identities.SecondaryMap) == other, "其他类别不变");
        Colours.SetBrightness(Colours.BrightnessCategory.PrimaryMap, 1);
        Check(Colours.GetColour(Colours.Identities.PrimaryMap) == map, "恢复原色");

        Check(Conversions.ConvertToReadableLatLongDDDMMSS(new Coordinate { Latitude = 30.39999, Longitude = -118.99999 }) == "30 24 00N 119 00 00W", "经纬度文字不出现 60 秒");
        Check(Network.NormalizeSelcal("ab-cd") == "AB-CD" && Network.NormalizeSelcal("ABCD") == "AB-CD", "SELCAL 编码");
        Check(new[] { "BACD", "ABAB", "AICD", "ABC", "", null }.All(c => Network.NormalizeSelcal(c) == null), "无效 SELCAL");
        Check(Network.SelcalOf(new FDP2.FDR { Remarks = "PBN/A1 SEL/ABCD RMK/TCAS" }) == "AB-CD" && Network.SelcalOf(new FDP2.FDR { Remarks = "" }) == null, "备注里的 SELCAL");
        Console.WriteLine("显示工具：过滤、航路探测、冲突区域、最接近点、改航、快速标记、限制区、地形、亮度、SELCAL 均通过。");
    }

    /// <summary>正东航路 ZZAA(112E) → 113E → 114E → 115E → ZZBB(118E)，都在北纬 30 度附近。</summary>
    private static void Reroute()
    {
        var saved = (Airspace2.GetAirport("ZZAA"), Airspace2.GetAirport("ZZBB"));
        Airspace2.Airports["ZZAA"] = new Airspace2.Airport { ICAOName = "ZZAA", LatLong = new Coordinate(30, 112) };
        Airspace2.Airports["ZZBB"] = new Airspace2.Airport { ICAOName = "ZZBB", LatLong = new Coordinate(30, 118) };
        var fdr = new FDP2.FDR { DepAirport = "ZZAA", DesAirport = "ZZBB", Route = "3000N11300E 3000N11400E 3000N11500E" };
        FDP2.ParseRunways(fdr);
        var here = new Coordinate(30, 113.5);
        var fixes = RouteParser.RerouteFixes(fdr, here, 90);
        Check(fixes.Select(f => f.Name).SequenceEqual(["3000N11400E", "3000N11500E", "ZZBB"]) && !fixes[^1].CanStart, "可接回的点：" + string.Join(" ", fixes.Select(f => f.Name)));
        (string, Coordinate) via = ("", new Coordinate(31, 114.5));
        string route = RouteParser.Reroute(fdr, here, 90, null, [via], "3000N11500E");
        Check(route == "3000N11330E DCT 3100N11430E DCT 3000N11500E", "从当前位置改航：" + route);
        route = RouteParser.Reroute(fdr, here, 90, "3000N11400E", [via], "ZZBB");
        Check(route == "3000N11300E 3000N11400E DCT 3100N11430E DCT", "从航路点改航：" + route);
        Check(RouteParser.Reroute(fdr, new Coordinate(30, 116), 90, null, [via], "3000N11500E") == null, "已飞过接回点");
        Check(RouteParser.Reroute(fdr, here, 90, "ZZBB", [], "ZZBB") == null, "目的地不能作为起点");
        if (saved.Item1 != null) Airspace2.Airports["ZZAA"] = saved.Item1; else Airspace2.Airports.Remove("ZZAA");
        if (saved.Item2 != null) Airspace2.Airports["ZZBB"] = saved.Item2; else Airspace2.Airports.Remove("ZZBB");
    }

    private static void Areas(DateTime noon)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """
                <RestrictedAreas><Areas>
                  <RestrictedArea Type="Restricted" Name="R1" AltitudeFloor="0" AltitudeCeiling="20000" LinePattern="Dashed" InfillType="None">
                    <Area>+300000.000+1100000.000/+310000.000+1100000.000/+310000.000+1110000.000</Area>
                    <Activations><Activation Start="1205" End="1300" /></Activations>
                  </RestrictedArea>
                  <RestrictedArea Type="Danger" Name="D1" AltitudeFloor="0" AltitudeCeiling="5000" LinePattern="None">
                    <Area>+300000.000+1100000.000/+310000.000+1100000.000/+310000.000+1110000.000</Area>
                    <Activations><Activation H24="true" /></Activations>
                  </RestrictedArea>
                  <RestrictedArea Type="Danger" Name="BAD"><Area>+300000.000+1100000.000</Area></RestrictedArea>
                </Areas></RestrictedAreas>
                """, Encoding.UTF8);
            var areas = RestrictedAreas.Read(file);
            Check(areas.Count == 2 && areas[0].Area.List.Count == 3 && Near(areas[0].Area.List[2].Longitude, 111, 0.01), "读取限制区，无效的跳过");
            Check(!areas[0].IsActive(noon) && areas[0].IsActive(noon.AddMinutes(15)) && !areas[0].IsActive(noon.AddHours(1)), "生效时段");
            Check(new RestrictedAreas.RestrictedArea.Activation("2300", "0100") is var night && night.Covers(noon.AddHours(11.5)) && night.Covers(noon.AddHours(12.5)) && !night.Covers(noon), "跨零点");
            RestrictedAreas.Instance.Areas = areas;
            areas[0].Activations = [new() { H24 = true }];
            DisplayMaps.UpdateDynamicRMaps();
            Check(DisplayMaps.DynamicRestrictedAreas.Lines is [{ Name: "R1", Pattern: DisplayMaps.Map.Patterns.Dashed }] && DisplayMaps.DynamicRestrictedAreaInfills.Infills.Count == 0, "只画有线型且生效的");
            RestrictedAreas.Instance.Areas = [];
            DisplayMaps.UpdateDynamicRMaps();
            Check(DisplayMaps.DynamicRestrictedAreas.Lines.Count == 0, "清空动态图");
        }
        finally { File.Delete(file); }
    }

    private static void Heights()
    {
        // 2 行 3 列，西北角 31N 110E，间隔 1 度
        var header = "BYTEORDER M\nNROWS 2\nNCOLS 3\nNODATA -9999\nULXMAP 110\nULYMAP 31\nXDIM 1\nYDIM 1\n";
        short[] metres = [100, 200, 300, 1000, -9999, 0];
        var tile = Terrain.Tile.Read(new MemoryStream(Encoding.ASCII.GetBytes(header)), new MemoryStream(metres.SelectMany(m => new[] { (byte)(m >> 8), (byte)m }).ToArray()));
        Check(tile.HeightAt(new Coordinate(31, 110)) == 328 && tile.HeightAt(new Coordinate(30, 110)) == 3281 && tile.HeightAt(new Coordinate(30.9, 111.9)) == 984, "地形高度（英尺）");
        Check(tile.HeightAt(new Coordinate(30, 111)) == Terrain.NoData && tile.HeightAt(new Coordinate(35, 110)) == Terrain.NoData && tile.HeightAt(new Coordinate(31, 108)) == Terrain.NoData, "没有数据和范围外");
        Check(Throws(() => Terrain.Tile.Read(new MemoryStream(Encoding.ASCII.GetBytes(header)), new MemoryStream(new byte[4]))), "数据不完整");
    }
}
