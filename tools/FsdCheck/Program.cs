using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Text;
using vatsys;

if (args is ["--can-harness", var localPort])
{
    await TrackCheck.RunAgainstCanFsdAsync(int.Parse(localPort));
    return;
}

using var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
int port = ((IPEndPoint)listener.LocalEndpoint).Port;
var login = new CanFsdLogin("127.0.0.1", "TEST_TWR", "测试", "10000", 4, 4, 50, 31, 121, 118.125m, "第一行\n第二行");
const string password = "local-test";
var utf8 = new UTF8Encoding(false);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = timeout.Token;
Check(CanFsd.ValidateLogin(login, "bad:password") != null, "invalid password separator");
Check(CanFsd.ValidateLogin(login with { Callsign = "SERVER" }, password) != null, "reserved callsign");
// 正式网络各线路是同一台 can-fsd，它的 20350 不对外开放；其他服务器仍读自己的端口
foreach (var host in new[] { "fsd.ceruleanavi.net", "hz.cn.fsd.ceruleanavi.net", "FSD.CeruleanAvi.net" })
    Check(CanFsd.TrackFeed(host).AbsoluteUri == "https://data.ceruleanavi.net/v1/data.json", "HTTPS track feed for " + host);
foreach (var host in new[] { "127.0.0.1", "sweatbox.ceruleanavi.net", "evilfsd.ceruleanavi.net", "fsd.ceruleanavi.net.example" })
    Check(CanFsd.TrackFeed(host).AbsoluteUri == $"http://{host}:20350/v1/data.json", "own track feed for " + host);

var pilot = new TaskCompletionSource<CanFsdPilot>();
var plan = new TaskCompletionSource<CanFsdPlan>();
var atc = new TaskCompletionSource<CanFsdController>();
var text = new TaskCompletionSource<string>();
var departed = new TaskCompletionSource<string>();
var removedController = new TaskCompletionSource<string>();
CanFsd.PilotUpdated += p => pilot.TrySetResult(p);
CanFsd.FlightPlanReceived += p => plan.TrySetResult(p);
CanFsd.ControllerUpdated += p => atc.TrySetResult(p);
CanFsd.TextReceived += (from, to, body) => text.TrySetResult(body);
CanFsd.PilotRemoved += callsign => departed.TrySetResult(callsign);
CanFsd.ControllerRemoved += callsign => removedController.TrySetResult(callsign);

var connecting = CanFsd.ConnectAsync(login, password, port);
using (var peer = await listener.AcceptTcpClientAsync(token))
{
    var stream = peer.GetStream();
    using var reader = new StreamReader(stream, utf8, leaveOpen: true);
    using var writer = new StreamWriter(stream, utf8, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
    async Task Expect(string expected) => Check(await reader.ReadLineAsync(token) == expected, "outgoing " + expected.Split(':')[0]);
    await Expect("#AATEST_TWR:SERVER:测试:10000:local-test:4:100");
    await Expect("%TEST_TWR:18125:4:50:4:31.00000:121.00000:0");
    await Expect("$CQTEST_TWR:SERVER:CAPS");
    await writer.WriteLineAsync("$DISERVER:CLIENT:test");
    // 首次 % 触发附近席位名册；CAPS 之前可有超过 512 条报文。
    await writer.WriteAsync(string.Concat(Enumerable.Repeat("#AAOTHER_TWR:SERVER:Test:99::4:100\r\n", 600)));
    await writer.WriteLineAsync("@Y:TEST0123:1200:1:30.2:120.6:5000:220:1026:20");
    Check(CanFsd.State == CanFsdState.Connecting, "TCP alone cannot accept login");
    await writer.WriteLineAsync("$CRSERVER:TEST_TWR:CAPS:ATCINFO=1");
    await connecting.WaitAsync(token);
    Check(CanFsd.State == CanFsdState.Connected, "registration confirmed");
    await Expect("$CQTEST_TWR:SERVER:FP:TEST0123");
    var p = await pilot.Task.WaitAsync(token);
    Check(p.Altitude == 5020 && p.Heading == 90 && p.OnGround && p.Squawk == "1200" && p.ModeC && p.Ident, "pilot position");
    await writer.WriteLineAsync("$FPTEST0123:*A:I:A320:460:ZBAA:1100:1105:30100:ZSSS:2:3:4:5:ZSPD:RMK:FIX1 DCT FIX2");
    var fp = await plan.Task.WaitAsync(token);
    Check(fp.Arrival == "ZSSS" && fp.TAS == 460 && fp.Route == "FIX1 DCT FIX2", "flight plan");
    await writer.WriteLineAsync("%OTHER_TWR:19550&19900:4:50:4:30.3:120.8:0");
    Check((await atc.Task.WaitAsync(token)).Frequency == 119.550m, "visible controller");
    await writer.WriteLineAsync("#TMOTHER_TWR:TEST_TWR:中文:消息");
    Check(await text.Task.WaitAsync(token) == "中文:消息", "UTF-8 text");
    await CanFsd.SendTextAsync("@18125", "回复");
    await Expect("#TMTEST_TWR:@18125:回复");
    CanFsd.UpdateControllerInfo("新席位\n频率:118.125");
    await writer.WriteLineAsync("$CQSERVER:TEST_TWR:ATIS");
    await Expect("$CRTEST_TWR:SERVER:ATIS:T:新席位");
    await Expect("$CRTEST_TWR:SERVER:ATIS:T:频率:118.125");
    await Expect("$CRTEST_TWR:SERVER:ATIS:E:3");
    await writer.WriteLineAsync("$PISERVER:TEST_TWR:12345");
    await Expect("$POTEST_TWR:SERVER:12345");
    // 请求休息、查询别的席位的 ATIS、踢出（等级不够不发）
    var resting = new TaskCompletionSource<(string, bool)>();
    var info = new TaskCompletionSource<(string, string[])>();
    void OnBreak(string from, bool on) => resting.TrySetResult((from, on));
    void OnAtis(string from, string[] body) => info.TrySetResult((from, body));
    CanFsd.BreakRequestChanged += OnBreak;
    CanFsd.AtisReceived += OnAtis;
    await writer.WriteLineAsync("$CQOTHER_TWR:@94835:BY");
    Check(await resting.Task.WaitAsync(token) == ("OTHER_TWR", true), "break request received");
    await CanFsd.SendBreakRequestAsync(true);
    await Expect("$CQTEST_TWR:@94835:BY");
    await CanFsd.SendBreakRequestAsync(false);
    await Expect("$CQTEST_TWR:@94835:HI");
    await writer.WriteLineAsync("$CROTHER_TWR:TEST_TWR:ATIS:E:1"); // 没有问过的不收
    await writer.WriteLineAsync("$PISERVER:TEST_TWR:67890"); // 等上一行处理完再问
    await Expect("$POTEST_TWR:SERVER:67890");
    await CanFsd.RequestAtisAsync("other_twr");
    await Expect("$CQTEST_TWR:OTHER_TWR:ATIS");
    await writer.WriteLineAsync("$CROTHER_TWR:TEST_TWR:ATIS:T:信息 A: 18L");
    await writer.WriteLineAsync("$CROTHER_TWR:TEST_TWR:ATIS:Z:0900z");
    await writer.WriteLineAsync("$CROTHER_TWR:TEST_TWR:ATIS:T:QNH 1013");
    await writer.WriteLineAsync("$CROTHER_TWR:TEST_TWR:ATIS:E:3");
    var (atisFrom, atisLines) = await info.Task.WaitAsync(token);
    Check(atisFrom == "OTHER_TWR" && atisLines.SequenceEqual(["信息 A: 18L", "QNH 1013"]), "ATIS lines");
    CanFsd.BreakRequestChanged -= OnBreak;
    CanFsd.AtisReceived -= OnAtis;
    bool refusedKill = false;
    try { await CanFsd.SendKillAsync("TEST0123", "原因"); } catch (InvalidOperationException) { refusedKill = true; }
    Check(refusedKill, "kill needs supervisor");
    CanFsd.UpdatePosition(40, 32, 120, 124.450m);
    await Expect("%TEST_TWR:24450:4:40:4:32.00000:120.00000:0");
    // 广播计划可能先于首个 @ 到达。后面只有缺少计划的航班应产生查询。
    await writer.WriteLineAsync("$FPPREFILED:*A:I:A320:460:ZBAA:1100:1105:30100:ZSSS:2:3:4:5:ZSPD:RMK:FIX1");
    await writer.WriteLineAsync("@S:PREFILED:1200:1:30:120:1500:100:0:0");
    var watch = Stopwatch.StartNew();
    for (int n = 0; n < 70; n++)
        await writer.WriteLineAsync($"@N:FLT{n:D3}:2000:1:30:120:10000:290:0:0");
    for (int n = 0; n < 70; n++)
        await Expect($"$CQTEST_TWR:SERVER:FP:FLT{n:D3}");
    Check(watch.ElapsedMilliseconds >= 1000, "plan requests respect server rate limit");
    await writer.WriteLineAsync("#DPTEST0123:1234");
    await writer.WriteLineAsync("#DAOTHER_TWR:5678");
    Check(await departed.Task.WaitAsync(token) == "TEST0123", "pilot left");
    Check(await removedController.Task.WaitAsync(token) == "OTHER_TWR", "controller left");
    var stopping = CanFsd.DisconnectAsync();
    await Expect("#DATEST_TWR:10000");
    await stopping.WaitAsync(token);
    Check(CanFsd.State == CanFsdState.Disconnected && CanFsd.Current == null, "clean logoff");
}

connecting = CanFsd.ConnectAsync(login, password, port);
using (var peer = await listener.AcceptTcpClientAsync(token))
{
    await peer.GetStream().WriteAsync(utf8.GetBytes("$ERserver:TEST_TWR:006::Invalid logon\r\n"), token);
    await connecting.WaitAsync(token);
    Check(CanFsd.State == CanFsdState.Disconnected && CanFsd.Status.Contains("密码"), "login rejected");
}

connecting = CanFsd.ConnectAsync(login, password, port);
using (await listener.AcceptTcpClientAsync(token))
{
    await CanFsd.DisconnectAsync().WaitAsync(token);
    await connecting.WaitAsync(token);
    Check(CanFsd.Status == "已断开", "cancel pending registration");
}

// 新会话使用独立的计划查询状态；服务器主动挂断也应释放会话。
connecting = CanFsd.ConnectAsync(login, password, port);
using (var peer = await listener.AcceptTcpClientAsync(token))
{
    using var reader = new StreamReader(peer.GetStream(), utf8, leaveOpen: true);
    for (int n = 0; n < 3; n++) await reader.ReadLineAsync(token);
    await peer.GetStream().WriteAsync(utf8.GetBytes("$CRSERVER:TEST_TWR:CAPS:ATCINFO=1\r\n@N:FLT000:2000:1:30:120:20000:320:0:0\r\n"), token);
    await connecting.WaitAsync(token);
    Check(await reader.ReadLineAsync(token) == "$CQTEST_TWR:SERVER:FP:FLT000", "new session requests same flight again");
}
while (CanFsd.State != CanFsdState.Disconnected) await Task.Delay(10, token);
Check(CanFsd.Current == null, "closed socket releases session");
await TrackCheck.RunAsync(login, password, token);

// 观察员：_OBS 呼号即使选了塔台类型也按观察员登录；管制操作全部拒绝且不发报文，私聊和管制员频道可用
connecting = CanFsd.ConnectAsync(login with { Callsign = "TEST_OBS" }, password, port);
using (var peer = await listener.AcceptTcpClientAsync(token))
{
    using var reader = new StreamReader(peer.GetStream(), utf8, leaveOpen: true);
    await reader.ReadLineAsync(token);
    Check(await reader.ReadLineAsync(token) == "%TEST_OBS:99998:0:50:4:31.00000:121.00000:0", "observer position");
    await reader.ReadLineAsync(token);
    await peer.GetStream().WriteAsync(utf8.GetBytes("$CRSERVER:TEST_OBS:CAPS:ATCINFO=1\r\n"), token);
    await connecting.WaitAsync(token);
    Check(CanFsd.Current.Facility == 0, "observer facility");
    async Task Refused(string name, Func<Task> action)
    {
        try { await action().WaitAsync(token); }
        catch (Exception ex) when (ex.Message.Contains("观察员")) { return; }
        throw new InvalidOperationException("观察员应被拒绝：" + name);
    }
    foreach (var action in new[] { CanTrackAction.Assume, CanTrackAction.Offer, CanTrackAction.Accept, CanTrackAction.Cancel, CanTrackAction.Refuse, CanTrackAction.Release })
        await Refused(action.ToString(), () => CanFsd.SendTrackAsync(action, "TEST1", "OTHER_TWR"));
    await Refused("label", () => CanFsd.SendLabelAsync("TEST1", new[] { ("TA", "9000") }));
    await Refused("route", () => CanFsd.AmendRouteAsync("TEST1", "FIX"));
    await Refused("plan", () => CanFsd.AmendPlanAsync("TEST1", Enumerable.Repeat("", 15).ToArray()));
    await Refused("frequency text", () => CanFsd.SendTextAsync("@18125", "x"));
    await CanFsd.ReplyWhoHasAsync("OTHER_TWR", "TEST1", true, new[] { ("SC", "X") });

    CanFsd.UpdateFrequencies(new[] { 118.1m });

    // 前面都没有发出报文：下一行就是私聊
    await CanFsd.SendTextAsync("OTHER_TWR", "hi");
    Check(await reader.ReadLineAsync(token) == "#TMTEST_OBS:OTHER_TWR:hi", "observer private message, nothing sent before");
    await CanFsd.SendTextAsync("@49999", "hi");
    Check(await reader.ReadLineAsync(token) == "#TMTEST_OBS:@49999:hi", "observer ATC channel");
    await CanFsd.DisconnectAsync().WaitAsync(token);
}
// 监督员踢出：原因合成一行
connecting = CanFsd.ConnectAsync(login with { Rating = 11 }, password, port);
using (var peer = await listener.AcceptTcpClientAsync(token))
{
    using var reader = new StreamReader(peer.GetStream(), utf8, leaveOpen: true);
    for (int n = 0; n < 3; n++) await reader.ReadLineAsync(token);
    await peer.GetStream().WriteAsync(utf8.GetBytes("$CRSERVER:TEST_TWR:CAPS:ATCINFO=1\r\n"), token);
    await connecting.WaitAsync(token);
    await CanFsd.SendKillAsync("TEST0123", "不听指挥\r\n$!!TEST_TWR:OTHER");
    Check(await reader.ReadLineAsync(token) == "$!!TEST_TWR:TEST0123:不听指挥 $!!TEST_TWR:OTHER", "kill request");
    await CanFsd.DisconnectAsync().WaitAsync(token);
}
Console.WriteLine("CAN FSD 回环验证通过。");

static void Check(bool result, string name)
{
    if (!result) throw new InvalidOperationException("FSD 检查失败：" + name);
}
