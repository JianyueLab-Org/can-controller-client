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
// 只能移交给在线的管制席位（用户要求）
var offlineOffer = false;
try { await Traffic.CoordinateAsync(inbound, CanTrackAction.Offer, "TEST_TWR"); } catch (InvalidOperationException) { offlineOffer = true; }
Check(offlineOffer && inbound.HandoffTarget == "", "不在线的席位不能移交");
var testTwr = new NetworkATC { Callsign = "TEST_TWR", ValidATC = true, IsRealATC = true };
Network.SetControllerOnline(testTwr, true);
await Traffic.CoordinateAsync(inbound, CanTrackAction.Offer, "TEST_TWR");
Check(inbound.GetFDR().IsTrackedByMe && inbound.HandoffTarget == "TEST_TWR", "提出移交后保留当前管制员");
await Traffic.CoordinateAsync(inbound, CanTrackAction.Cancel);
Check(inbound.State == MMI.HMIStates.Jurisdiction && inbound.HandoffTarget == "", "撤回移交后仍由本席管制");
Track acceptedSound = null;
Traffic.HandoffAccepted += t => acceptedSound = t;
await Traffic.CoordinateAsync(inbound, CanTrackAction.Offer, "TEST_TWR");
Traffic.Tick(now.AddSeconds(15));
Check(inbound.State == MMI.HMIStates.PostJurisdiction && inbound.TrackingController == "TEST_TWR", "模拟对席接受后进程单应移入后管辖区");
Check(acceptedSound == inbound, "移交被接受时发出 HandoffAccepted（提示音）");
Check(inbound.HandoffFlashing, "移交后标牌闪烁");
MMI.FlashPostJurisdiction = false;
Check(!inbound.HandoffFlashing, "关掉“移交后闪烁”后不闪");
MMI.FlashPostJurisdiction = true;
inbound.FlashAcknowledged = true;
Check(!inbound.HandoffFlashing && inbound.State == MMI.HMIStates.PostJurisdiction, "单击确认后停止闪烁，仍为后管辖");
inbound.FlashAcknowledged = false;
// vatSys PostJurisdictionTimeout：20 秒后转为非管辖，不再一直闪
inbound.PostJurisdictionUntil = DateTime.UtcNow.AddSeconds(-1);
Traffic.ExpirePostJurisdiction(DateTime.UtcNow);
Check(inbound.State == MMI.HMIStates.NonJurisdiction && !inbound.HandoffFlashing, "后管辖到时转为非管辖：" + inbound.State);
await Traffic.CoordinateAsync(inbound, CanTrackAction.Assume);
await Traffic.CoordinateAsync(inbound, CanTrackAction.Release);
Check(inbound.TrackingController == "" && !inbound.GetFDR().IsTracked, "释放后应清除跟踪席位");
// 抑制（vatSys Inhibit）：本席管辖的先释放，航迹转非管辖，进抑制列表；解除后恢复；接管时自动解除
await Traffic.CoordinateAsync(inbound, CanTrackAction.Assume);
FDP2.SetCFL(inbound.GetFDR(), -1, 9000, false);
MMI.Inhibit(inbound.GetFDR());
Check(inbound.GetFDR().Inhibited && inbound.State == MMI.HMIStates.NonJurisdiction && inbound.TrackingController == ""
    && inbound.GetFDR().State == FDP2.FDR.FDRStates.STATE_INHIBITED && inbound.GetFDR().CFLUpper != 9000
    && MMI.InhibitedFlights.Contains(inbound.GetFDR()), "抑制后释放、非管辖、清 CFL、进抑制列表");
MMI.UnInhibit(inbound.GetFDR());
Check(!inbound.GetFDR().Inhibited && inbound.State != MMI.HMIStates.NonJurisdiction && MMI.InhibitedFlights.Count == 0, "解除抑制后恢复");
MMI.Inhibit(inbound.GetFDR());
await Traffic.CoordinateAsync(inbound, CanTrackAction.Assume);
Check(!inbound.GetFDR().Inhibited && inbound.State == MMI.HMIStates.Jurisdiction, "接管时自动解除抑制");
await Traffic.CoordinateAsync(inbound, CanTrackAction.Release);
Network.SetControllerOnline(testTwr, false);
Traffic.SetOnline(true);
Check(Traffic.Tracks.Count == 0 && FDP2.GetFDRs.Count == 0, "上线后应移除模拟数据");

Traffic.UpdatePlan("TEST1", "A320", "ZZAA", "ZZBB", "FIX", 29000);
var planFirst = Traffic.Tracks.Single();
Check(planFirst.GetRadarTrack() == null && planFirst.State == MMI.HMIStates.Preactive, "单独收到计划时，应预激活");
int squawk = Convert.ToInt32("0765", 8);
Traffic.UpdatePilot("TEST1", new(30, 110), 25000, 420, 95, squawk);
Check(planFirst.State == MMI.HMIStates.Announced && planFirst.GetRadarTrack().CoupledFDR == planFirst.GetFDR(), "位置应与已有计划关联");

// 共享标牌数据（vatSys Network 的 TA / SC / BC 收发）：只接受跟踪者或无人跟踪时的修改
var shared = planFirst.GetFDR();
Traffic.ReceiveLabel(new CanLabelUpdate("OTHER_CTR", "TEST1", "TA", ((29000L << 32) + 31000).ToString()));
Check(shared.CFLLower == 29000 && shared.CFLUpper == 31000, "TA 高度块应按 vatSys 编码解出");
Traffic.ReceiveLabel(new CanLabelUpdate("OTHER_CTR", "TEST1", "TA", "0"));
Check(shared.CFLLower == -1 && shared.CFLUpper == 29000, "TA 0 应恢复为 RFL");
Traffic.ReceiveLabel(new CanLabelUpdate("OTHER_CTR", "TEST1", "SC", "H270"));
Traffic.ReceiveLabel(new CanLabelUpdate("OTHER_CTR", "TEST1", "BC", "4321"));
Check(shared.LabelOpData == "H270" && shared.AssignedSSRCode == Convert.ToInt32("4321", 8), "SC / BC 应写入操作信息和指配应答机");
Check(FDP2.TempAltitude(shared) == "0", "单个高度等于 RFL 时发送 0");
Traffic.SetState(planFirst, MMI.HMIStates.HandoverIn, "OWNER_CTR");
Traffic.ReceiveLabel(new CanLabelUpdate("OTHER_CTR", "TEST1", "SC", "IGNORED"));
Check(shared.LabelOpData == "H270", "非跟踪席位的修改应忽略");
Traffic.ReceiveLabel(new CanLabelUpdate("OWNER_CTR", "TEST1", "SC", "OWNER"));
Check(shared.LabelOpData == "OWNER", "跟踪席位的修改应接受");
Check(!shared.HavePermission, "他席跟踪的航班本席不能修改");
int errors = Errors.Current.Count;
FDP2.SetCFL(shared, -1, 12000, false);
FDP2.SetLabelData(shared, "MINE");
Check(shared.CFLUpper == 29000 && shared.LabelOpData == "OWNER" && Errors.Current.Count > errors, "无权限时修改应被拒绝并提示");
var routeBefore = shared.Route;
FDP2.ModifyRoute(shared, "DCT XYZ");
Check(shared.Route == routeBefore, "无权限时不能改航路");
Traffic.SetState(planFirst, MMI.HMIStates.NonJurisdiction);
// 上线前已被他席接管的航班：服务器不补发跟踪，靠 WhoHas 的 IH 回答得知归属（vatSys IHaveTargetReceived）
Traffic.UpdatePlan("TEST3", "A320", "ZZAA", "ZZBB", "FIX", 29000);
var ihTrack = Traffic.Tracks.Single(t => t.Callsign == "TEST3");
Check(ihTrack.TrackingController == "", "新计划起初不知道归属");
Traffic.ReceiveIHave("OWNER2_CTR", "TEST3");
Check(ihTrack.TrackingController == "OWNER2_CTR" && ihTrack.GetFDR().IsTracked && ihTrack.State == MMI.HMIStates.NonJurisdiction, "IH 应设为他席跟踪");
Traffic.ReceiveIHave("THIRD_CTR", "TEST3");
Check(ihTrack.TrackingController == "OWNER2_CTR", "已知归属时不被另一个 IH 改掉");
Traffic.ReceiveLabel(new CanLabelUpdate("THIRD_CTR", "TEST3", "SC", "NOPE"));
Check(ihTrack.GetFDR().LabelOpData == "", "IH 之后非跟踪席位的修改应忽略");
Traffic.Remove("TEST3");
Traffic.UpdatePilot("TEST2", new(31, 112), 12000, 300, 200, squawk, true, false, true);
var pilotFirst = Traffic.Tracks.Single(t => t.Callsign == "TEST2");
Check(pilotFirst.GetFDR() == null && pilotFirst.GetRadarTrack().Identing && !pilotFirst.GetPilot().TransponderModeC, "应保留未关联的航迹和应答机状态");
Traffic.UpdatePlan("test2", "B738", "ZZCC", "ZZAA", "DCT", 31000);
Check(RDP.RadarTracks.Count == 2 && pilotFirst.GetRadarTrack().ASMGCSCoupledFDR == pilotFirst.GetFDR(true), "后到的计划应关联同一地面航迹");
var fdr = pilotFirst.GetFDR();
Traffic.SetState(pilotFirst, MMI.HMIStates.HandoverOut, "TEST_CTR");
FDP2.SetCFL(fdr, -1, 8500, false, sendMessage: false);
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

// 离线：本席跟踪或无人跟踪才能改；跑道照 vatSys 写在航路首尾
var foreign = Traffic.Tracks.First(t => t.State == MMI.HMIStates.HandoverIn).GetFDR();
Check(!foreign.HavePermission, "模拟他席移交来的航班未接受前不能修改");
var free = Traffic.Tracks.First(t => t.TrackingController == "").GetFDR();
Check(free.HavePermission, "无人跟踪的航班可以修改");
FDP2.SetCFL(free, 31000, 29000, true);
Check(free.CFLLower == 29000 && free.CFLUpper == 31000 && free.CFLVisual && free.CFLString == "290B310", "高度块应按上下限排序");
FDP2.SetLabelData(free, "TEST");
Check(free.LabelOpData == "TEST", "离线时操作信息直接修改");
free.DepAirport = "ZZAA"; free.DesAirport = "ZZBB";
string baseRoute = free.Route;
var rwy = new Airspace2.SystemRunway { Name = "36L" };
FDP2.SetDepartureRunway(free, rwy);
FDP2.SetArrivalRunway(free, new Airspace2.SystemRunway { Name = "18R" });
Check(free.Route == $"{free.DepAirport}/36L {string.Join(" ", baseRoute.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(s => s != "DCT"))} {free.DesAirport}/18R",
    "起降跑道应写在航路首尾：" + free.Route);
FDP2.SetDepartureRunway(free, null);
Check(!free.Route.StartsWith(free.DepAirport + "/"), "清除离场跑道应去掉航路开头的 机场/跑道");

// 飞行计划：机型设备拆分（同 vatSys ProcessFlightPlan）、窗口字段校验、离线提交
Check(FDP2.ParseEquipment("2/B738/M-SDE3/LB1") == (2, "B738", "M", "SDE3", "LB1", true), "ICAO 机型设备");
Check(FDP2.ParseEquipment("H/B744/L") == (1, "B744", "", "L", "", false), "FAA 三段写法");
Check(FDP2.ParseEquipment("A320") == (1, "A320", "", "", "", false), "只有机型");
Check(FDP2.EquipmentString(1, "B738", "M", "SDE3", "LB1", true) == "B738/M-SDE3/LB1", "机型设备回写");
static bool Rejects(Action a) { try { a(); return false; } catch (FDRParseException) { return true; } }
Check(Rejects(() => FDP2.ParseFlightPlan("X", "ZBAA", "ZSSS", "", "", "1", "A320", "M", "", "", "450", "330", "", "", "")), "飞行规则校验");
Check(Rejects(() => FDP2.ParseFlightPlan("I", "ZBAA", "ZSSS", "", "", "1", "A320", "M", "", "", "450", "33000", "", "", "")), "巡航高度须为三位");
Check(Rejects(() => FDP2.ParseFlightPlan("I", "ZBAA", "ZSSS", "A:B", "", "1", "A320", "M", "", "", "450", "330", "", "", "")), "航路不能含冒号");
Check(Rejects(() => FDP2.ParseFlightPlan("I", "ZBAA", "ZSSS", "", "", "1", "A320", "M", "", "", "450", "330", "2460", "", "")), "起飞时间校验");
var input = FDP2.ParseFlightPlan("i", "zbaa", "zsss", "dct abc", "rmk", "1", "b738", "m", "sde3", "lb1", "450", "331", "1230", "0215", "zspd");
FDP2.SubmitFlightPlanAsync(free.Callsign, input).GetAwaiter().GetResult();
Check(free.AircraftType == "B738" && free.AircraftEquip == "SDE3" && free.AircraftSurvEquip == "LB1" && free.RFL == 33100 &&
      free.Route == "DCT ABC" && free.AltAirport == "ZSPD" && free.ETD.ToString("HHmm") == "1230" && free.EET == new TimeSpan(2, 15, 0),
    "离线修改计划应直接更新本地");
bool denied = false;
try { FDP2.SubmitFlightPlanAsync(foreign.Callsign, input).GetAwaiter().GetResult(); } catch (FDRParseException) { denied = true; }
Check(denied, "他席移交来的航班不能修改计划");

// 应答机自动分配（vatSys SquawkAssignment）：规则按顺序匹配，排除组不分配，已占用的不再分配
var ssrXml = Path.Combine(Path.GetTempPath(), "can-ssr-check.xml");
File.WriteAllText(ssrXml, """
<SSRAssignment>
  <Bin><Codes>2101</Codes><Rule Excluded="true"/></Bin>
  <Bin><Codes Start="2100" End="2102"/><Rule Callsign="^ZZZ"/></Bin>
  <Bin><Codes>3301</Codes><Rule Destination="^ZSSS$"/></Bin>
</SSRAssignment>
""");
SquawkAssignment.LoadCodes(ssrXml);
File.Delete(ssrXml);
Check(!SquawkAssignment.IsCodeDiscrete(Convert.ToInt32("2100", 8)) && SquawkAssignment.IsCodeDiscrete(Convert.ToInt32("2101", 8)), "离散码判断");
Check(!SquawkAssignment.IsCodeAvailable(Convert.ToInt32("2101", 8)), "排除组的编码不可用");
foreach (var other in FDP2.GetFDRs) if (other != free && other.AssignedSSRCode == Convert.ToInt32("3301", 8)) other.AssignedSSRCode = -1;
FDP2.SetASSR(free);
Check(free.AssignedSSRCode == Convert.ToInt32("3301", 8), "按目的地规则自动分配：" + Convert.ToString(free.AssignedSSRCode, 8));
Check(!SquawkAssignment.IsCodeAvailable(free.AssignedSSRCode), "已分配的编码不再可用");
var second = FDP2.GetFDRs.First(f => f != free && f.HavePermission);
bool taken = false;
try { FDP2.SetASSR(second, free.AssignedSSRCode); } catch (ArgumentException) { taken = true; }
Check(taken, "指定已占用的编码应报错");

// 文字消息分流（vatSys：SERVER / * / *S → 系统，@49999 → 管制员，呼号 → 私聊，其他 @ → 频率）
int sys = 0, atc = 0, pm = 0;
Network.SystemMessagesChanged += (_, _) => sys++;
Network.ATCMessagesChanged += (_, _) => atc++;
Network.PrivateMessagesChanged += (_, _) => pm++;
Check(Network.ReceiveChat("SERVER", "ME", "hello") && Network.ReceiveChat("SUP1", "*", "all") && Network.ReceiveChat("SUP1", "*S", "help"), "系统消息");
Check(Network.ReceiveChat("ZBAA_APP", "@49999", "hi") && Network.ReceiveChat("ZBAA_APP", "ME", "pm"), "管制员频道与私聊");
Check(!Network.ReceiveChat("CCA101", "@22800", "radio"), "频率消息不进聊天");
Check(sys == 3 && atc == 1 && pm == 1, $"分流计数 {sys}/{atc}/{pm}");
Check(Network.GetSystemMessages.Count(m => m is BroadcastMessage) == 1 && Network.GetPrivateMessages.Single().Address == "ZBAA_APP", "广播标记与私聊对象");

// 放行（CAN 自己的逻辑）：公制高度层方向、离场程序选择、航路改写、离线放行
Check(CanClearance.IsEastboundLevel(8900) && !CanClearance.IsEastboundLevel(9200) && CanClearance.IsEastboundLevel(900) && !CanClearance.IsEastboundLevel(600), "公制高度层东单西双");
Check(CanClearance.ToMetricLevel(29100) == 8900 && CanClearance.ToMetricLevel(33000) == -1 && CanClearance.MetricToFeet(9800) == 32100, "英尺与公制高度层换算");
Check(CanClearance.SuggestLevels(9200, true).SequenceEqual(new[] { 8900, 9500 }), "建议高度层");
var sidFile = Path.Combine(Path.GetTempPath(), "can-sid-check.txt");
File.WriteAllLines(sidFile, new[]
{
    ";test", "[ZZAA]", "T    EXIT1A       EXIT1A       36L,36R ; PBN", "T    EXIT2B       EXIT2B       18 ; PBN", "T    OTHR1A       OTHR1A       36L ; PBN",
    "EXIT1A          DE36L                 ---    36L          30.0   112.0   FO", "EXIT1A                /T001/UA        500+   36L          ---    ---",
    "EXIT1A          EXITP                 ---    ---          30.5   112.5", "EXIT2B          EXITP                 ---    18           30.5   112.5",
    "OTHR1A          OTHRP                 ---    36L          30.5   111.5", "", "[ZZBB]", "T    XX1A       XX1A       09 ; PBN", "XX1A   XXP   ---  09  1  1",
});
CanClearance.UseSidFile(sidFile);
File.Delete(sidFile);
Check(CanClearance.GetSids("ZZAA").Count == 3 && CanClearance.GetSids("ZZAA")[0].ExitFix == "EXITP" && CanClearance.GetSids("ZZBB").Count == 1, "读取离场程序与出口点");
Airspace2.Airports["ZZAA"] = new Airspace2.Airport { ICAOName = "ZZAA", LatLong = new Coordinate(30, 112),
    Runways = { new Airspace2.Airport.Runway("36L", new Coordinate(30, 112)), new Airspace2.Airport.Runway("18", new Coordinate(30, 112)) } };
Airspace2.Airports["ZZBB"] = new Airspace2.Airport { ICAOName = "ZZBB", LatLong = new Coordinate(30, 118) }; // 正东
CanClearance.SettingsPath = Path.Combine(Path.GetTempPath(), "can-clearance-check.json");
CanClearance.Settings("ZZAA").InitialClimb["36L"] = 1200;
var clr = FDP2.GetFDRs.First(f => f != free && f.HavePermission && f != second);
clr.DepAirport = "ZZAA"; clr.DesAirport = "ZZBB"; clr.Route = "ZZAA/18 OTHR1A DCT EXITP W1 ABC"; clr.RFL = 30100; clr.AssignedSSRCode = -1;
Check(CanClearance.FirstFix(clr) == "EXITP" && CanClearance.RouteSid(clr) == "OTHR1A", "航路首点与航路里的程序");
var prop = CanClearance.Propose(clr, "36L");
Check(prop.Sid?.Name == "EXIT1A" && prop.InitialClimb == 1200, "按跑道与首点选程序、跑道起始高度：" + prop.Sid?.Name);
Check(prop.Checks.Any(c => c.Error && c.Message.Contains("9200")) && prop.SuggestedLevels.SequenceEqual(new[] { 8900, 9500 }), "东向用双数高度层应报错并建议");
Check(CanClearance.BuildRoute(clr, "36L", "EXIT1A") == "EXIT1A/36L EXITP W1 ABC", "航路改写为 SID/跑道：" + CanClearance.BuildRoute(clr, "36L", "EXIT1A"));
Check(CanClearance.BuildRoute(clr, "36L", null) == "ZZAA/36L EXITP W1 ABC", "没有程序时 机场/跑道");
Check(CanClearance.Propose(clr, "18").Sid?.Name == "EXIT2B", "换跑道换程序");
clr.Route = "OTHRP W1"; 
Check(CanClearance.Propose(clr, "18").Checks.Any(c => c.Error && c.Message.Contains("36L")), "首点的程序不适用所选跑道");
clr.Route = "ZZAA/18 OTHR1A DCT EXITP W1 ABC";
CanClearance.SetRflAsync(clr, CanClearance.MetricToFeet(8900)).GetAwaiter().GetResult();
CanClearance.IssueAsync(CanClearance.Propose(clr, "36L"), 1200).GetAwaiter().GetResult();
Check(clr.RFL == 29100 && clr.Route == "EXIT1A/36L EXITP W1 ABC" && clr.SID?.Name == "EXIT1A" && clr.DepartureRunway?.Name == "36L" && clr.CFLUpper == CanClearance.MetricToFeet(1200) &&
      clr.AssignedSSRCode > 0 && CanClearance.IsCleared(clr) && !CanClearance.Propose(clr).HasErrors, "离线放行：航路、起始高度、应答机、标记");
Check(CanClearance.Phraseology(CanClearance.Propose(clr), 1200, clr.AssignedSSRCode, false).Contains("使用跑道36L，EXITP-1A离场，起始上修正海压1200m，"), "中文放行指令");
CanClearance.StoreMetar("ZZAA", "ZZAA 040300Z 01004MPS 9999 FEW030 05/M10 Q1014 NOSIG");
var zzaa = CanClearance.Settings("ZZAA");
zzaa.NextZh = "北京进近"; zzaa.NextEn = "Beijing Approach"; zzaa.NextFreq = "120.6";
Check(CanClearance.Phraseology(CanClearance.Propose(clr), 1500, Convert.ToInt32("5102", 8), false)
        == clr.Callsign + "，可以按计划航路放行去ZZBB，使用跑道36L，EXITP-1A离场，起始上修正海压1500m，修正海压1014，离地120.6，应答机5102。",
    "中文指令与用户给的格式一致");
Check(CanClearance.Phraseology(CanClearance.Propose(clr), 1500, Convert.ToInt32("5102", 8), true).EndsWith("flight plan route, departure runway 36L, EXITP-1A departure, initial climb 1500 meters, QNH1014, dep120.6. squawk 5102."), "英文指令");
Check(CanClearance.ParseQnh("KJFK 041251Z 00000KT 10SM A2992") == 1013 && CanClearance.ParseQnh("ZBAA 1234Z NOSIG") == null, "QNH 解析");
Check(RangeWeather.Line("ZZAA", "ZZAA 040300Z 01004MPS 330V040 9999 FEW030 05/M10 Q1014 BECMG AT0500 09008MPS") == "ZZAA 01004MPS Q1014"
      && RangeWeather.Line("ZZAA", "METAR ZZAA 040300Z VRB02G12KT CAVOK 05/M10 Q1014 RMK A2995") == "ZZAA VRB02G12KT Q1014"
      && RangeWeather.Line("KJFK", "KJFK 041251Z 00000KT 10SM 12/08 A2992 RMK AO2") == "KJFK 00000KT A2992"
      && RangeWeather.Line("ZZAA", "ZZAA 040300Z /////MPS //// Q1014") == "ZZAA /////MPS Q1014"
      && RangeWeather.Line("ZZAA", "") == "", "左上角天气只留风和修压");
// can-fsd 的实际格式：机场字段为空，机场在说明里；限流的错误没有机场
CanClearance.MarkMetarRequest("ZZAA", true);
Check(!CanClearance.IsSilentMetarError("$ERserver:ME:9::Weather service rate limit exceeded"), "手动取天气被限流时提示");
CanClearance.MarkMetarRequest("ZZBB", false);
Check(CanClearance.IsSilentMetarError("$ERserver:ME:9::No METAR available for ZZBB")
      && CanClearance.IsSilentMetarError("$ERserver:ME:9::Weather service rate limit exceeded")
      && !CanClearance.IsSilentMetarError("$ERserver:ME:8::No flight plan"), "自动取天气的错误不提示，其他错误照常");
Check(!CanClearance.IsSilentMetarError("$ERserver:ME:9::No METAR available for ZZAA"), "手动取天气没有结果时提示");
Check(CanClearance.IsSilentMetarError("$ERserver:ME:9::No METAR available for ZZAA"), "手动请求只提示一次");
CanClearance.SetQnh("ZZAA", 1020);
Check(CanClearance.Qnh("ZZAA") == 1020, "手动 QNH 优先");
CanClearance.SetQnh("ZZAA", null);
zzaa.NextZh = zzaa.NextEn = zzaa.NextFreq = "";
var clrProposal = CanClearance.Propose(clr);
Check(CanClearance.FillTemplate("{CALLSIGN} [{SID} 离场 ]跑道 {RWY}", clrProposal with { Sid = null }, 900, -1) == clr.Callsign + " 跑道 36L"
    && CanClearance.FillTemplate("[应答机 {SQUAWK}]{UNKNOWN}", clrProposal, 900, -1) == "{UNKNOWN}", "模板可选段与未知占位符");
// 用英尺的配置包（日本 RJJJ：Units.txt 的 level=ft）：高度层东单西双，起始高度与指令用英尺，且不影响米的设置
CanClearance.UseFeet = true;
int clrRfl = clr.RFL;
clr.RFL = 36000;
var feetProp = CanClearance.Propose(clr, "36L");
Check(feetProp.Checks.Any(c => c.Error && c.Message.Contains("FL360")) && feetProp.SuggestedLevels.SequenceEqual(new[] { 35000, 37000 }), "英尺：东向双数高度层应报错并建议");
clr.RFL = 43000;
Check(CanClearance.Propose(clr, "36L").SuggestedLevels.SequenceEqual(new[] { 41000, 45000 }), "英尺：FL410 以上高度层");
clr.RFL = 37000;
CanClearance.SetInitialClimb("ZZAA", "36L", 7000);
feetProp = CanClearance.Propose(clr, "36L");
Check(!feetProp.HasErrors && feetProp.InitialClimb == 7000 && CanClearance.ToFeet(7000) == 7000, "英尺：起始高度");
Check(CanClearance.Phraseology(feetProp, 7000, clr.AssignedSSRCode, false).Contains("起始上修正海压7000英尺")
    && CanClearance.Phraseology(feetProp, 7000, clr.AssignedSSRCode, true).Contains("initial climb 7000 feet"), "英尺：放行指令");
CanClearance.UseFeet = false;
clr.RFL = clrRfl;
Check(CanClearance.InitialClimb("ZZAA", "36L") == 1200, "英尺设置不影响米的设置");
File.Delete(CanClearance.SettingsPath);

// 进程单的 SID / STAR（vatSys SetSID / SetSTAR，航路首尾 “程序/跑道”）
var starFile = Path.Combine(Path.GetTempPath(), "can-star-check.txt");
File.WriteAllLines(starFile, new[] { "[ZZBB]", "T    ABC1A       ABC1A       09 ; PBN", "ABC1A   ABC   ---  ---  1  1", "ABC1A   IF09   ---  09  1  1",
    "T    OTH2B       OTH2B       09,27 ; PBN", "OTH2B   OTHX   ---  ---  1  1" });
CanClearance.UseStarFile(starFile);
File.Delete(starFile);
Check(CanClearance.GetStars("ZZBB")[0].ExitFix == "ABC", "STAR 进场点取第一个航路点");
Airspace2.Airports["ZZBB"].Runways.Add(new Airspace2.Airport.Runway("09", new Coordinate(30, 118)));
Airspace2.Airports["ZZBB"].Runways.Add(new Airspace2.Airport.Runway("27", new Coordinate(30, 118)));
FDP2.SetArrivalRunway(clr, Airspace2.GetRunway("ZZBB", "09"));
Check(clr.Route == "EXIT1A/36L EXITP W1 ABC ABC1A/09" && clr.STAR?.Name == "ABC1A" && clr.ArrivalRunway?.Name == "09", "进场跑道自动选进场点在航路里的 STAR：" + clr.Route);
FDP2.SetSTAR(clr, new Airspace2.SIDSTAR { Name = "OTH2B" });
Check(clr.Route.EndsWith(" ABC OTH2B/09") && clr.STAR?.Name == "OTH2B", "选 STAR");
FDP2.SetArrivalRunway(clr, Airspace2.GetRunway("ZZBB", "27"));
Check(clr.Route.EndsWith(" ABC OTH2B/27"), "STAR 适用新跑道时保留");
FDP2.SetSTAR(clr, null);
Check(clr.Route.EndsWith(" ABC ZZBB/27") && clr.STAR == null, "STAR 选 None 时为 目的地/跑道");
FDP2.SetSID(clr, null);
Check(clr.Route.StartsWith("ZZAA/36L EXITP") && clr.SID == null, "SID 选 None");
FDP2.SetSID(clr, new Airspace2.SIDSTAR { Name = "EXIT1A" });
Check(clr.Route.StartsWith("EXIT1A/36L EXITP") && clr.SID?.Name == "EXIT1A" && clr.DepartureRunway?.Name == "36L" && clr.SIDSTARString == (FDP2.IsDeparted(clr) ? "" : "EXIT1A"), "选 SID");
FDP2.SetDepartureRunway(clr, Airspace2.GetRunway("ZZAA", "18"));
Check(clr.Route.StartsWith("EXIT2B/18 EXITP"), "换离场跑道时改选适用的 SID：" + clr.Route);

// 航路显示的进离场程序：离场 跑道段 → 公共段 → 过渡段，进场 过渡段 → 公共段 → 跑道段
{
    string sidLegs = Path.GetTempFileName(), starLegs = Path.GetTempFileName();
    File.WriteAllLines(sidLegs, new[] { "[ZZAA]", "T    SIDX1A       SIDX1A       18,36L ; PBN",
        "SIDX1A          DE36L                 ---    36L          30.1   112.0   FO", "SIDX1A                /T001/UA        500+   36L          ---    ---",
        "SIDX1A          DE18                  ---    18           29.9   112.0", "SIDX1A          MIDP  /LT/H181/UA     ---    ---          30.2   112.5",
        "SIDX1A          SOUT                  3000+  ---          30.2   113.0", "SIDX1A.TRANA    TRANA                 ---    ---          30.5   113.5",
        "SIDX1A.TRANB    TRANB                 ---    ---          29.5   113.5" });
    File.WriteAllLines(starLegs, new[] { "[ZZBB]", "T    STRX1A       STRX1A       09,27 ; PBN", "TRANC.STRX1A    TRANC                 ---    ---          30.5   116.0",
        "STRX1A          ENTR                  ---    ---          30.2   116.5", "STRX1A          DOWN                  ---    ---          30.1   118.5",
        "STRX1A          BASE                  ---    27           30.0   118.6", "STRX1A          FIN9                  ---    09           30.0   117.5" });
    CanClearance.UseSidFile(sidLegs);
    CanClearance.UseStarFile(starLegs);
    string Names(string route, bool procedures = true)
    {
        var f = new FDP2.FDR { DepAirport = "ZZAA", DesAirport = "ZZBB", Route = route };
        FDP2.ParseRunways(f);
        return string.Join(" ", RouteParser.Points(f, procedures).Select(p => p.Name));
    }
    Check(Names("SIDX1A/36L 3030N11430E STRX1A/27") == "ZZAA DE36L MIDP SOUT 3030N11430E ENTR DOWN BASE ZZBB", "航路显示含进离场程序：" + Names("SIDX1A/36L 3030N11430E STRX1A/27"));
    Check(Names("SIDX1A/18 3030N11430E STRX1A/09") == "ZZAA DE18 MIDP SOUT 3030N11430E ENTR DOWN FIN9 ZZBB", "换跑道换跑道段");
    Check(Names("SIDX1A 3030N11430E STRX1A") == "ZZAA MIDP SOUT 3030N11430E ENTR DOWN ZZBB", "跑道不明时只画公共段");
    Check(Names("SIDX1A/36L TRANB 3030N11430E TRANC STRX1A/27") == "ZZAA DE36L MIDP SOUT TRANB 3030N11430E TRANC ENTR DOWN BASE ZZBB", "过渡段按相接的航路点选");
    Check(Names("SIDX1A/36L MIDP 3030N11430E DOWN STRX1A/27") == "ZZAA DE36L MIDP 3030N11430E DOWN BASE ZZBB", "从程序中间接入 / 离开");
    Check(Names("ZZAA/36L 3030N11430E ZZBB/27") == "ZZAA 3030N11430E ZZBB" && Names("SIDX1A/36L 3030N11430E STRX1A/27", false) == "ZZAA 3030N11430E ZZBB", "没有程序、进程单不加程序的点");
    var leg = new FDP2.FDR { DepAirport = "ZZAA", DesAirport = "ZZBB", Route = "SIDX1A/36L 3030N11430E STRX1A/27" };
    FDP2.ParseRunways(leg);
    var full = RouteParser.Points(leg, procedures: true);
    // 五边前的三边与机场平行、相隔 6 海里：正切机场时仍在三边上，不能跳到机场
    Check(full[RouteParser.NextOnRoute(full, new Coordinate(30.11, 118.0), 90, false)].Name == "DOWN", "三边正切机场时下一点仍是三边终点");
    Check(full[RouteParser.NextOnRoute(full, new Coordinate(30.0, 118.3), 270, false)].Name == "ZZBB", "五边上下一点是机场");
    Check(RouteParser.NextOnRoute(full, new Coordinate(30, 112), 0, true) == 1 && RouteParser.NextOnRoute(full, new Coordinate(30, 118), 0, true) == full.Count - 1, "在地面时");
    // 放行机场只限管制范围内：扇区水平范围（含下属扇区、不看高度），没有边界的席位按呼号
    {
        var old = MMI.SectorsControlled.ToList();
        var apt = Airspace2.GetAirport("ZZAA").LatLong;
        SectorsVolumes.Sector Box(string callsign, double lon) => new()
        {
            Callsign = callsign, FullName = callsign, Volumes = { new SectorsVolumes.Volume { LowerLevel = 20000, Boundary = {
                new Coordinate(apt.Latitude - 0.5, lon - 0.5), new Coordinate(apt.Latitude + 0.5, lon - 0.5), new Coordinate(apt.Latitude + 0.5, lon + 0.5), new Coordinate(apt.Latitude - 0.5, lon + 0.5), new Coordinate(apt.Latitude - 0.5, lon - 0.5) } } }
        };
        bool In(params SectorsVolumes.Sector[] s) { MMI.SetControlledSectors(s.ToList()); return CanClearance.InControlArea("ZZAA"); }
        Check(In(Box("ZZXX_CTR", apt.Longitude)) && !CanClearance.InControlArea("ZZBB") && !CanClearance.InControlArea(""), "范围内的机场可放行，范围外不可");
        Check(!In(Box("ZZXX_CTR", apt.Longitude + 3)) && !In(), "扇区不覆盖或没有扇区时不可放行");
        Check(In(new SectorsVolumes.Sector { Callsign = "ZZXX_CTR", SubSectors = { Box("ZZXX_1_CTR", apt.Longitude) } }), "下属扇区覆盖的机场");
        Check(In(new SectorsVolumes.Sector { Callsign = "ZZAA_E_TWR" }), "没有边界的塔台按呼号认机场");
        MMI.SetControlledSectors(old);
    }
    // 直飞：已飞过的部分 + 当前位置 DCT + 该点及后面的部分
    string Direct(string route, Coordinate at, string to)
    {
        var f = new FDP2.FDR { DepAirport = "ZZAA", DesAirport = "ZZBB", Route = route };
        FDP2.ParseRunways(f);
        var o = RouteParser.DirectOptions(f, at, 90).FirstOrDefault(p => p.Name == to).Route;
        if (o == null) return "";
        // 改完的航路再解析一次：位置点之后紧接直飞的点
        f.Route = o;
        FDP2.ParseRunways(f);
        var names = RouteParser.Points(f, true).Select(p => p.Name).ToList();
        int here = names.FindLastIndex(n => n.Length == 11 && n != "3030N11430E" && n != "3030N11500E");
        Check(here >= 0 && names[here + 1] == to && names[^1] == "ZZBB", $"直飞 {to} 后的航路：{o} = {string.Join(" ", names)}");
        return o;
    }
    const string long1 = "SIDX1A/36L SOUT 3030N11430E 3030N11500E STRX1A/27";
    Check(Direct(long1, new Coordinate(30.3, 113.5), "3030N11500E") == "SIDX1A/36L SOUT 3018N11330E DCT 3030N11500E STRX1A/27", "离场飞完后直飞航路点");
    Check(Direct(long1, new Coordinate(30.2, 112.7), "3030N11430E") == "ZZAA/36L 3012N11242E DCT 3030N11430E 3030N11500E STRX1A/27", "离场中直飞：去掉离场程序、保留跑道");
    Check(Direct(long1, new Coordinate(30.45, 114.7), "DOWN") == "SIDX1A/36L SOUT 3027N11442E DCT DOWN STRX1A/27", "直飞进场程序中间的点：" + Direct(long1, new Coordinate(30.45, 114.7), "DOWN"));
    Check(Direct(long1, new Coordinate(30.45, 114.7), "ZZBB") == "SIDX1A/36L SOUT 3027N11442E DCT ZZBB/27", "直飞目的机场：去掉进场程序、保留跑道");
    Check(Direct("SIDX1A/36L SOUT 3018N11330E DCT 3030N11500E STRX1A/27", new Coordinate(30.4, 114.2), "ENTR") == "SIDX1A/36L SOUT 3024N11412E DCT ENTR STRX1A/27", "再次直飞不累积位置点");
    Check(Direct(long1, new Coordinate(30.2, 112.7), "MIDP") == "" && Direct(long1, new Coordinate(29.9999, 113.9999), "3030N11500E").Contains(" 3000N11400E "), "飞过的点不列；经纬度不出现 60 分");
    {
        T Table<T>(string name) => (T)typeof(Airspace2).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var w = new Airspace2.Airway { Name = "W99" };
        foreach (var (n, lon) in new[] { ("AWYA", 113.5), ("AWYB", 114.0), ("AWYC", 114.5), ("AWYD", 115.0) })
        {
            var fix = new Airspace2.Intersection(n, new Coordinate(30.3, lon));
            w.Intersections.Add(fix);
            Table<Dictionary<string, List<Airspace2.Intersection>>>("Intersections")[n] = new List<Airspace2.Intersection> { fix };
        }
        Table<Dictionary<string, Airspace2.Airway>>("Airways")["W99"] = w;
        Check(Direct("AWYA W99 AWYD STRX1A/27", new Coordinate(30.3, 114.2), "AWYD") == "AWYA W99 AWYB 3018N11412E DCT AWYD STRX1A/27", "航路中间直飞出口");
        Check(Direct("AWYA W99 AWYD STRX1A/27", new Coordinate(30.32, 113.7), "AWYC") == "AWYA 3019N11342E DCT AWYC W99 AWYD STRX1A/27", "直飞航路中间的点，后面接着飞航路");
    }
    File.Delete(sidLegs);
    File.Delete(starLegs);
}

// 航路上的 TC / BOD / TD
{
    var des = Airspace2.GetAirport("ZZBB");
    int elevation = Math.Max(0, des.Elevation);
    RDP.RadarTrack Radar(int altitude, double fpm, double speed = 480)
    {
        var r = new RDP.RadarTrack();
        foreach (var (name, value) in new (string, object)[] { ("CorrectedAltitude", altitude), ("VerticalSpeed", fpm), ("GroundSpeed", speed) })
            typeof(RDP.RadarTrack).GetProperty(name)!.SetValue(r, value);
        // 按给定升降率飞 40 秒，得到趋势和平滑后的升降率
        for (int s = 0; s <= 40; s += 5) r.Vertical.Add(now.AddSeconds(s), (int)Math.Round(altitude + fpm * (s - 40) / 60), false);
        r.VerticalTrend = r.Vertical.Trend;
        return r;
    }
    var plan = new FDP2.FDR { DesAirport = "ZZBB", RFL = 29100, CFLUpper = 29100 };
    // 直飞 300 海里和带一个转折点的航路
    var start = Conversions.CalculateLLFromBearingRange(des.LatLong, 300, 270);
    var straight = new[] { start, des.LatLong };
    double total = Conversions.CalculateDistance(start, des.LatLong), before = (29100 - elevation) / 1000.0 * 3 + 10;
    var climb = RouteProfile.Markers(plan, Radar(19100, 2000), straight);
    Check(climb.Count == 2 && climb[0].Kind == "TC" && Math.Abs(climb[0].DistanceNm - 40) < 0.2 && climb[0].LevelFeet == 29100
          && Math.Abs(Conversions.CalculateDistance(start, climb[0].Position) - 40) < 0.3, "TC：10000 英尺、2000 英尺/分、480 节 = 40 海里");
    Check(climb[1].Kind == "TD" && Math.Abs(climb[1].DistanceNm - (total - before)) < 0.01
          && Math.Abs(Conversions.CalculateDistance(climb[1].Position, des.LatLong) - before) < 0.1, "爬升中按许可高度算 TD");
    var cruise = RouteProfile.Markers(plan, Radar(29100, 0), straight);
    Check(cruise.Count == 1 && cruise[0].Kind == "TD", "平飞只有 TD");
    var bend = Conversions.CalculateLLFromBearingRange(start, 30, 0);
    var turned = RouteProfile.Markers(plan, Radar(19100, 2000), new[] { start, bend, des.LatLong });
    Check(Math.Abs(Conversions.CalculateDistance(bend, turned[0].Position) - 10) < 0.3, "TC 沿航路过转折点");
    plan.CFLUpper = 9100;
    var down = RouteProfile.Markers(plan, Radar(29100, -2000), straight);
    Check(down.Count == 1 && down[0].Kind == "BOD" && Math.Abs(down[0].DistanceNm - 80) < 0.4, "下降中只有 BOD");
    Check(RouteProfile.Markers(plan, Radar(29100, 0, 20), straight).Count == 0
          && RouteProfile.Markers(plan, Radar(29100, 0), new[] { Conversions.CalculateLLFromBearingRange(des.LatLong, 50, 270), des.LatLong }).Count == 0, "地速太低、已过 TD 不显示");
    bool feet = CanClearance.UseFeet;
    CanClearance.UseFeet = false;
    string metric = RouteProfile.Text(climb[0]);
    CanClearance.UseFeet = true;
    Check(metric == "TC 0890 74KM" && RouteProfile.Text(climb[0]) == "TC 291 40NM", "米 / 英尺文字：" + metric);
    CanClearance.UseFeet = feet;
}

// 升降趋势：平飞小幅起伏不变，升降和改平能及时反映，报告间隔很短也不乱跳
{
    var random = new Random(1);
    int Changes(IEnumerable<(double Second, double Feet)> reports, out int last, out double rate)
    {
        var filter = new VerticalFilter();
        int changes = 0; last = 0;
        foreach (var (second, feet) in reports)
        {
            filter.Add(now.AddSeconds(second), (int)Math.Round(feet), false);
            if (filter.Trend != last) { changes++; last = filter.Trend; }
        }
        rate = filter.Rate;
        return changes;
    }
    // 2400 米（7900 英尺）保持，±40 英尺随机起伏，5 秒一报和 0.2~1 秒一报
    Check(Changes(Enumerable.Range(0, 400).Select(i => (i * 5.0, 7900 + random.NextDouble() * 80 - 40)), out _, out _) == 0, "平飞起伏不应出现升降箭头（5 秒一报）");
    double clock = 0;
    Check(Changes(Enumerable.Range(0, 2000).Select(_ => (clock += .2 + random.NextDouble() * .8, 7900 + random.NextDouble() * 80 - 40)), out _, out _) == 0, "平飞起伏不应出现升降箭头（密集报告）");
    // 升降中带 ±10 英尺误差：只变一次
    foreach (int fpm in new[] { 500, 1500, -700, -2500 })
        Check(Changes(Enumerable.Range(0, 60).Select(i => (i * 5.0, 20000 + fpm * i * 5 / 60.0 + random.NextDouble() * 20 - 10)), out var trend, out var rate) == 1
              && trend == Math.Sign(fpm) && Math.Abs(rate - fpm) < 200, $"{fpm} 英尺/分 应稳定显示：{trend} {rate:0}");
    // 1500 英尺/分 爬升一分钟后改平：20 秒内回到平飞，不反向
    Check(Changes(Enumerable.Range(0, 17).Select(i => (i * 5.0, 5000 + 1500 * Math.Min(i * 5, 60) / 60.0)), out var levelled, out _) == 2 && levelled == 0, "改平后回到平飞");
}

// 航路末段的 ILS 进近
{
    var nav = Directory.CreateTempSubdirectory("can-approach").FullName;
    try
    {
        File.WriteAllLines(Path.Combine(nav, "apps.txt"), new[]
        {
            "[ZZAA]", "09   ILSZ WRONG                 MAP    58     1.0         1.0          ----  ", "",
            "[ZZBB]",
            "09   ILSY SOUTH                 IAF    3000+  29.700000    117.500000   SOUTH ",
            "09   ILSY CF09                  SOUTH  2000   30.000000    117.700000   SOUTH ",
            "09   ILSY CF09                  IAF    2000   30.000000    117.700000   ----  ",
            "09   ILSY RW09                  MAP    58     30.000000    118.000000   ----  ",
            "09   ILSZ NORTH                 IAF    3000+  30.300000    117.500000   NORTH ",
            "09   ILSZ TAIL  /T085/UD14.5    NORTH  ---    35.000000    120.000000   NORTH ",
            "09   ILSZ CF09                         2000   30.000000    117.700000   NORTH ",
            "09   ILSZ SOUTH                 IAF    3000+  29.700000    117.500000   SOUTH ",
            "09   ILSZ CF09                  SOUTH  2000   30.000000    117.700000   SOUTH ",
            "09   ILSZ CF09                  IAF    2000   30.000000    117.700000   ----  ",
            "09   ILSZ FI09                  FAF    2000+  30.000000    117.850000   ----  ",
            "09   ILSZ RW09                  MAP    58     30.000000    118.000000   ----  ",
            "09   ILSZ       /T168/UA        ---    500+   ---          ---          ----  ",
            "09   ILSZ MISS                  ---    2960   31.000000    118.500000   ----  ",
            "27   RNVZ RW27                  MAP    58     30.000000    118.010000   ----  ",
        });
        File.WriteAllLines(Path.Combine(nav, "stars.txt"), new[] { "[ZZBB]", "T    ABC1A       ABC1A       09",
            "ABC1A           ABC                   ---    09           29.0         116.0        ",
            "ABC1A           NORTH                 3000+  09           30.300000    117.500000   " });
        ApproachPath.UseFolder(nav);
        var data = await ApproachPath.LoadAsync("ZZBB");
        string Names(string rwy, string star, Coordinate from) => string.Join(" ", ApproachPath.Select(data, rwy, star, from).Select(f => f.Name));
        var south = new Coordinate(29.0, 117.0);
        Check(Names("09", "ABC1A", south) == "NORTH CF09 FI09 RW09", "过渡段接 STAR 最后一点：" + Names("09", "ABC1A", south));
        Check(Names("09", null, south) == "SOUTH CF09 FI09 RW09", "没有 STAR 时取最近的过渡段：" + Names("09", null, south));
        Check(Names("27", null, south) == "", "没有 ILS 的跑道不画");

        var flight = new FDP2.FDR { DepAirport = "ZZAA", DesAirport = "ZZBB", Route = "ABC" };
        var route = new List<(string Name, Coordinate Location)> { ("ZZAA", new(29, 110)), ("ABC", new(29, 116)), ("ZZBB", new(30, 118)) };
        RDP.RadarTrack At(double lat, double lon, double heading) => new() { LatLong = new(lat, lon), Heading = heading, GroundSpeed = 200 };
        string Shown(int next, RDP.RadarTrack r) => string.Join(" ", ApproachPath.Extend(flight, r, route, next).Select(p => p.Name));
        Check(Shown(1, At(29, 115, 90)) == "ABC ZZBB", "没有落地跑道时不变");
        flight.ArrivalRunway = Airspace2.GetRunway("ZZBB", "09");
        Check(flight.ArrivalRunway != null && Shown(1, At(29, 115, 90)) == "ABC SOUTH CF09 FI09 RW09", "机场换成 ILS 进近");
        // 航路带进场程序的点（RouteParser procedures: true）时，程序最后一点就是起始进近点
        var arrival = new List<(string Name, Coordinate Location)> { ("ZZAA", new(29, 110)), ("ABC", new(29, 116)), ("NORTH", new(30.3, 117.5)), ("ZZBB", new(30, 118)) };
        var viaStar = new FDP2.FDR { DepAirport = "ZZAA", DesAirport = "ZZBB", Route = "ABC", ArrivalRunway = flight.ArrivalRunway };
        var joined = string.Join(" ", ApproachPath.Extend(viaStar, At(29, 115, 90), arrival, 1).Select(p => p.Name));
        Check(joined == "ABC NORTH CF09 FI09 RW09", "进场程序接 ILS 进近，相接的点不重复：" + joined);
        Check(Shown(2, At(29.99, 118.0, 270)) == "SOUTH CF09 FI09 RW09", "三边经过跑道旁时仍显示完整进近");
        Check(Shown(2, At(30, 117.75, 90)) == "FI09 RW09", "五边上只画前面的点：" + Shown(2, At(30, 117.75, 90)));
        Check(Shown(2, At(30, 117.8, 200)) == "FI09 RW09", "转弯时不回头");
        Check(Shown(2, At(30, 117.9, 90)) == "RW09" && Shown(2, At(30, 118.1, 90)) == "SOUTH CF09 FI09 RW09", "复飞后重新显示进近");
    }
    finally { ApproachPath.UseFolder(null); Directory.Delete(nav, true); }
}

// 观察员（TEST_OBS）连线：界面和插件用的入口全部拒绝管制操作；断开后恢复
{
    using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    listener.Start();
    using var limit = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20));
    var connecting = CanFsd.ConnectAsync(new CanFsdLogin("127.0.0.1", "TEST_OBS", "Test", "10000", 4, 4, 50, 31, 121, 118.125m, ""), "local-test",
        ((System.Net.IPEndPoint)listener.LocalEndpoint).Port);
    using var peer = await listener.AcceptTcpClientAsync(limit.Token);
    using var reader = new System.IO.StreamReader(peer.GetStream(), leaveOpen: true);
    for (int i = 0; i < 3; i++) await reader.ReadLineAsync(limit.Token);
    await peer.GetStream().WriteAsync(System.Text.Encoding.UTF8.GetBytes("$CRSERVER:TEST_OBS:CAPS:ATCINFO=1\r\n"), limit.Token);
    await connecting.WaitAsync(limit.Token);
    Check(Network.IsObserver, "以观察员连线");
    async Task Refused(string name, Func<Task> action)
    {
        try { await action().WaitAsync(limit.Token); }
        catch (Exception ex) when (ex.Message.Contains("观察员")) { return; }
        throw new InvalidOperationException("观察员应被拒绝：" + name);
    }
    Traffic.SetOnline(false);
    Traffic.SetOnline(true);
    Traffic.UpdatePlan("TEST1", "A320", "ZZAA", "ZZBB", "FIX", 29000);
    var track = Traffic.Tracks.Single();
    Check(Enum.GetValues<CanTrackAction>().All(a => !Traffic.CanCoordinate(track, a)) && !track.GetFDR().HavePermission, "observer cannot coordinate");
    await Refused("assume track", () => Traffic.CoordinateAsync(track, CanTrackAction.Assume));
    await Refused("new plan", () => FDP2.SubmitFlightPlanAsync("NOPLAN", FDP2.ParseFlightPlan("I", "ZBAA", "ZSSS", "FIX", "", "1", "A320", "M", "G", "C", "450", "300", "1200", "0200", "")));
    FDP2.SetCFL(track.GetFDR(), -1, 9000, false);
    Check(track.GetFDR().CFLUpper != 9000, "observer CFL unchanged");
    var radio = new VSCSFrequency("TEST_TWR", "118.100") { Transmit = true };
    radio.CrossCouple = true;
    radio.CrossCoupleAcross = true;
    Check(!radio.Transmit && !radio.CrossCouple && !radio.CrossCoupleAcross, "observer cannot transmit");
    radio.Receive = true;
    Check(radio.Receive, "observer can listen");
    await CanFsd.DisconnectAsync().WaitAsync(limit.Token);
    Check(!Network.IsObserver, "断开后不是观察员");
    radio.Transmit = true;
    Check(radio.Transmit, "断开后可以发射");
    Traffic.SetOnline(false);
}

DisplayToolChecks.Run();

// VSCS 自定义频率
Check(Audio.TryParseVhf("118.1", out var hz1) && hz1 == 118100000 && Audio.TryParseVhf("136.975", out _), "VHF 频率解析");
Check(!Audio.TryParseVhf("117.9", out _) && !Audio.TryParseVhf("137.0", out _) && !Audio.TryParseVhf("abc", out _), "频率范围");
Check(!Audio.TryLoadFrequency("XXXX_CTR", "118.1", out var freqError) && freqError.Contains("连接"), "未连线不能加频率");
Console.WriteLine("航班模拟、在线关联、移交、许可高度、标牌共享与权限、跑道、飞行计划、应答机分配、文字消息、放行、VSCS 频率、过期回波和断开均通过。");
