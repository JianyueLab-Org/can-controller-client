using vatsys;

static void Check(bool condition, string explanation)
{
    if (!condition) throw new Exception(explanation);
}

Check(!Traffic.SimulationEnabled, "默认不应生成模拟航班");
Traffic.SimulationEnabled = true;
var seat = new LogicalPositions.Position { Name = "测试席位", DefaultCenter = new(30, 110), DefaultRange = 100 };
Traffic.SetPosition(seat);
var local = Traffic.Tracks.First();
var initial = local.GetLocation();
var now = DateTime.UtcNow;
Traffic.Tick(now.AddSeconds(5));
Check(Conversions.CalculateDistance(initial, local.GetLocation()) > .05 && local.GetRadarTrack().PositionHistory.Count == 1,
    "模拟航班应沿航路移动并留下历史点");
var inbound = Traffic.Tracks.First(t => t.State == MMI.HMIStates.HandoverIn);
Check(Traffic.CanCoordinate(inbound, CanTrackAction.Accept) && !Traffic.CanCoordinate(inbound, CanTrackAction.Offer), "移入应等待接受或拒绝");
await Traffic.CoordinateAsync(inbound, CanTrackAction.Refuse);
Check(inbound.TrackingController == "SIM_CTR" && inbound.HandoffTarget == "" && !inbound.GetFDR().IsTrackedByMe, "拒绝后原管制员继续跟踪");
await Traffic.CoordinateAsync(inbound, CanTrackAction.Assume);
await Traffic.CoordinateAsync(inbound, CanTrackAction.Offer, "TEST_TWR");
Check(inbound.GetFDR().IsTrackedByMe && inbound.HandoffTarget == "TEST_TWR", "提出移交后保留当前管制员");
await Traffic.CoordinateAsync(inbound, CanTrackAction.Cancel);
Check(inbound.State == MMI.HMIStates.Jurisdiction && inbound.HandoffTarget == "", "撤回移交后仍由本席管制");
await Traffic.CoordinateAsync(inbound, CanTrackAction.Offer, "TEST_TWR");
Traffic.Tick(now.AddSeconds(15));
Check(inbound.State == MMI.HMIStates.PostJurisdiction && inbound.TrackingController == "TEST_TWR", "模拟对席接受后进程单应移入后管辖区");
await Traffic.CoordinateAsync(inbound, CanTrackAction.Assume);
await Traffic.CoordinateAsync(inbound, CanTrackAction.Release);
Check(inbound.TrackingController == "" && !inbound.GetFDR().IsTracked, "释放后应清除跟踪席位");
Traffic.SetOnline(true);
Check(Traffic.Tracks.Count == 0 && FDP2.GetFDRs.Count == 0, "上线后应移除模拟数据");

Traffic.UpdatePlan("TEST1", "A320", "ZZAA", "ZZBB", "FIX", 29000);
var planFirst = Traffic.Tracks.Single();
Check(planFirst.GetRadarTrack() == null && planFirst.State == MMI.HMIStates.Preactive, "单独收到计划时，应预激活");
int squawk = Convert.ToInt32("0765", 8);
Traffic.UpdatePilot("TEST1", new(30, 110), 25000, 420, 95, squawk);
Check(planFirst.State == MMI.HMIStates.Announced && planFirst.GetRadarTrack().CoupledFDR == planFirst.GetFDR(), "位置应与已有计划关联");
Traffic.UpdatePilot("TEST2", new(31, 112), 12000, 300, 200, squawk, true, false, true);
var pilotFirst = Traffic.Tracks.Single(t => t.Callsign == "TEST2");
Check(pilotFirst.GetFDR() == null && pilotFirst.GetRadarTrack().Identing && !pilotFirst.GetPilot().TransponderModeC, "应保留未关联的航迹和应答机状态");
Traffic.UpdatePlan("test2", "B738", "ZZCC", "ZZAA", "DCT", 31000);
Check(RDP.RadarTracks.Count == 2 && pilotFirst.GetRadarTrack().ASMGCSCoupledFDR == pilotFirst.GetFDR(true), "后到的计划应关联同一地面航迹");
var fdr = pilotFirst.GetFDR();
Traffic.SetState(pilotFirst, MMI.HMIStates.HandoverOut, "TEST_CTR");
FDP2.SetCFL(fdr, -1, 8500, false);
Traffic.UpdatePlan("TEST2", "B738", "ZZCC", "ZZAA", "DCT FIX", 33000);
Check(pilotFirst.HandoffTarget == "TEST_CTR" && fdr.IsHandoff && fdr.CFLString == "085" && fdr.RFL == 33000, "计划更新应保留移交和人工许可高度");
Traffic.SetState(pilotFirst, MMI.HMIStates.Jurisdiction);
Check(fdr.IsTrackedByMe && pilotFirst.HandoffTarget.Length == 0, "接管后应清除移交目标");
now = DateTime.UtcNow;
Traffic.Tick(now.AddSeconds(10));
Check(pilotFirst.GetRadarTrack().Coasting, "缺少新报告应进入惯推");
Traffic.Tick(now.AddSeconds(30));
Check(pilotFirst.GetRadarTrack() == null && pilotFirst.GetFDR() == fdr, "过期回波应消失并保留计划");
Traffic.UpdatePilot("TEST2", new(31, 112), 14000, 300, 200, squawk);
Check(pilotFirst.GetRadarTrack().CoupledFDR == fdr && !pilotFirst.GetRadarTrack().Coasting, "重新进入范围时应恢复航迹");
Traffic.Remove("test2");
Check(Traffic.Tracks.Count == 1 && fdr.State == FDP2.FDR.FDRStates.STATE_FINISHED, "登出应结束并移除航班");
Traffic.SetOnline(false);
Check(Traffic.Tracks.All(t => t.Callsign.StartsWith("SIM")) && Traffic.Tracks.Count >= 4, "断开后应恢复本地模拟");
Console.WriteLine("航班模拟、在线关联、移交、许可高度、过期回波和断开均通过。");
