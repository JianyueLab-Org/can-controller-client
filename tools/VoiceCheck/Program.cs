using System.Text.Json;
using RadarClient.Voice;
using vatsys;

// 语音模块的检查：不连语音服务器、不需要声卡。最后一段真的起语音引擎（找不到引擎时跳过并说明）。
//   dotnet run --project tools/VoiceCheck
//   CAN_AUDIO_DIR=<can-audio 检出> 可指定引擎源码（需已建 .venv）

static void Check(bool condition, string explanation)
{
    if (!condition) throw new Exception(explanation);
}

static string Json(object value) => JsonSerializer.Serialize(value);

// ---------- sync 计划 ----------
var app = new VSCSFrequency("ZSSS_APP", 125_350_000u);
var twr = new VSCSFrequency("ZSSS_TWR", 118_100_000u);
var hf = new VSCSFrequency("HF", 8_942_000u);
app.Transmit = true;
twr.Receive = true;
hf.Receive = true;
var plan = Json(VoiceEngine.BuildPlan([app, twr, hf], transmitAllowed: true, primaryMHz: 125.35m));
Check(plan.Contains("\"rx\":[118100,125350]") && plan.Contains("\"tx\":[125350]") && plan.Contains("\"selected\":125350")
      && plan.Contains("\"locked\":[125350]"), "发射频率应同时接收、作主频率并锁定，HF 不进计划：" + plan);
var observer = Json(VoiceEngine.BuildPlan([app, twr], transmitAllowed: false, primaryMHz: 125.35m));
Check(observer.Contains("\"tx\":[]") && observer.Contains("\"locked\":[]") && observer.Contains("\"rx\":[118100,125350]"),
    "观察员只收不发：" + observer);
app.CrossCouple = true;
twr.Transmit = true;
twr.CrossCouple = true;
var coupled = Json(VoiceEngine.BuildPlan([app, twr], true, 125.35m));
Check(coupled.Contains("\"xc\":[118100,125350]") && coupled.Contains("\"selected\":125350"), "交叉耦合须在发射的频率上：" + coupled);

// ---------- 距离静音 ----------
var peers = new List<NetworkPeer>
{
    new("1000", "ZSSS_APP", true, RangeAudio.Approach, 31.2, 121.3),
    new("2000", "CES123", false, 0, 31.5, 121.5),       // 约 20 海里
    new("3000", "CCA999", false, 0, 39.9, 116.4),       // 北京，远超 300 海里
    new("4000", "ZBAA_CTR", true, RangeAudio.Center, 40, 116),
    new("5000", "NOPOS", false, 0, null, null),
};
var policy = RangeAudio.BuildPolicy("1000", peers, out var unavailable);
Check(unavailable is null && policy["2000"] && !policy["3000"] && policy["4000"] && !policy.ContainsKey("5000"),
    "APP 300 海里内放行、远处静音、管制员之间不设限、没坐标的不写：" + Json(policy));
Check(Json(RangeAudio.ToWire(policy)) == "{\"3000\":false}", "发给引擎的只有被静音的 CID");
Check(RangeAudio.BuildPolicy("9999", peers, out var why).Count == 0 && why is not null, "自己不在数据源里时全部放行");

// ---------- 服务器目录 / 数据源 ----------
using (var doc = JsonDocument.Parse("""
    {"status":200,"data":{"audio":[
      {"kind":"audio","name":"CAN","host":"audio.ceruleanavi.net","port":64738,"location":"HK"},
      {"kind":"audio","name":"dup","host":"AUDIO.ceruleanavi.net","port":64738},
      {"kind":"audio","name":"bad","host":"https://x","port":64738},
      {"kind":"fsd","name":"FSD","host":"fsd.ceruleanavi.net","port":6809}]}}
    """))
{
    var servers = VoiceDirectory.ParseServers(doc.RootElement);
    Check(servers.Count == 1 && servers[0].Host == "audio.ceruleanavi.net" && servers[0].ToString() == "CAN · HK",
        "只收 kind = audio、地址合法、不重复的条目");
}
using (var doc = JsonDocument.Parse("""
    {"general":{"update_timestamp":1000},
     "pilots":[{"cid":2000,"callsign":"CES123","latitude":31.5,"longitude":121.5,"position_time":990},
               {"cid":2001,"callsign":"OLD","latitude":31.5,"longitude":121.5,"position_time":800}],
     "controllers":[{"cid":"1000","callsign":"ZSSS_APP","facility":5,"latitude":"31.2","longitude":"121.3","send_time":995}]}
    """))
{
    var parsed = VoiceDirectory.ParsePeers(doc.RootElement);
    Check(parsed.Count == 3 && parsed.Single(p => p.Cid == "1000").HasPosition && parsed.Single(p => p.Cid == "1000").Facility == 5
          && !parsed.Single(p => p.Cid == "2001").HasPosition, "坐标可为字符串；过期坐标当作没有");
}

// ---------- 内话线路（VoiceHost） ----------
var requests = new List<(VSCSLine Line, string Op)>();
Audio.LineRequested += (line, op) => requests.Add((line, op));
VoiceHost.SetConnected(true, "测试");
var incoming = VoiceHost.IncomingCall("call1", "4000", "ZBAA_CTR", hot: false);
Check(incoming is { State: VSCSLineStates.Inbound, Name: "ZBAA_CTR", Cid: "4000" } && requests.Count == 0, "冷线来电振铃，不自动接");
Check(VoiceHost.IncomingCall("call2", "4000", "ZBAA_CTR", hot: false) is null, "同一线路通话中再来电应被拒绝");
Audio.Answer(incoming!);
Check(incoming!.State == VSCSLineStates.Open && requests[^1] == (incoming, "answer"), "接听后接通并发 answer");
Audio.HangUp(incoming);
Check(incoming.State == VSCSLineStates.Closed && requests[^1].Op == "hangup" && incoming.CallId is null, "挂断后关闭并发 hangup");

var hot = VoiceHost.IncomingCall("call3", "4000", "ZBAA_CTR", hot: true);
Check(hot is { State: VSCSLineStates.Open } && requests[^1] == (hot, "answer"), "热线来电自动接通");
VoiceHost.RemoteHungUp("call3");
Check(hot!.State == VSCSLineStates.Closed, "对方挂断后关闭");

Audio.Call(hot, hot: false);
var callId = hot.CallId;
Check(hot.State == VSCSLineStates.Outbound && callId is { Length: > 0 } && requests[^1] == (hot, "call") && !hot.Hot, "冷线呼出");
VoiceHost.RemoteAnswered("someone-else");
Check(hot.State == VSCSLineStates.Outbound, "别的编号的 answer 不影响这条线路");
VoiceHost.RemoteAnswered(callId!);
Check(hot.State == VSCSLineStates.Open, "对方接听后接通");
VoiceHost.SetConnected(false, "断开");
Check(hot.State == VSCSLineStates.Closed && !AFV.IsConnected, "语音断开时所有线路关闭");
Audio.Call(hot, hot: true);
Check(hot.State == VSCSLineStates.Closed, "语音未连接时不能拨号");

// ---------- 内话拨号（Landline 拨号盘） ----------
(string Name, string Freq, string Cid)[] directory =
    [("ZSSS_APP", "125350", "1000"), ("ZSSS_TWR", "118100", "2000"), ("ZSPD_TWR", "118800", "118100"), ("ZBAA_CTR", "", "4000")];
string Dial(string number) => string.Join(",", RadarClient.Views.LandlineView.MatchNumber(number, directory, d => d.Freq, d => d.Cid).Select(d => d.Name));
Check(Dial("125350") == "ZSSS_APP" && Dial("1253") == "ZSSS_APP", "按主频率拨号，可只拨开头几位");
Check(Dial("4000") == "ZBAA_CTR" && Dial("118100") == "ZSPD_TWR", "CAN ID 完全相同时优先");
Check(Dial("118") == "ZSSS_TWR,ZSPD_TWR" && Dial("12") == "" && Dial("999") == "", "多个席位、位数太少、没有这个号码");

// ---------- 真的起一次语音引擎 ----------
if (!VoiceBridge.Available)
{
    Console.WriteLine("没有找到语音引擎（Voice/can-voice 或 can-audio 检出），跳过引擎检查。");
}
else
{
    await using var bridge = new VoiceBridge();
    var devices = AudioDevices.Parse(await bridge.SendAsync("devices"));
    Console.WriteLine($"引擎设备：输入 {devices.InputNames.Count} 个，输出 {devices.OutputNames.Count} 个");
    var lineRejected = false;
    try { await bridge.SendAsync("line", new { op = "call", id = "L1", cid = "1002", kind = "cold" }); }
    catch (IOException) { lineRejected = true; }
    Check(lineRejected, "未连接语音时 line 命令应报错（引擎需要含内话的 can-audio）");
    var ptt = await bridge.SendAsync("ptt", new { active = true, target = "line" });
    Check(ptt.ValueKind == JsonValueKind.Null, "未连接时 ptt 照常回 null");
    // bridge.py 收到 quit 直接退出、不回执，退出本身就是回答
    try { await bridge.SendAsync("quit", timeout: TimeSpan.FromSeconds(5)); }
    catch (IOException) { }
}

Console.WriteLine("语音：sync 计划、距离静音、服务器目录、数据源、内话线路和引擎协议均通过。");
