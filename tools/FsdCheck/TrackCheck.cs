using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using vatsys;

internal static class TrackCheck
{
    // 对应 can_server_test.go，连接 can-fsd 自带的内存测试服务与第二席位。
    public static async Task RunAgainstCanFsdAsync(int port)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var events = Channel.CreateUnbounded<CanTrackChange>();
        CanFsd.TrackChanged += change => events.Writer.TryWrite(change);
        var labels = Channel.CreateUnbounded<CanLabelUpdate>();
        CanFsd.LabelReceived += u => labels.Writer.TryWrite(u);
        var login = new CanFsdLogin("127.0.0.1", "TEST_TWR", "Test Controller", "1001", 5, 4, 50,
            31.1967, 121.335, 128.55m, "");
        await CanFsd.ConnectAsync(login, "secret", port).WaitAsync(token);
        Assert(CanFsd.State == CanFsdState.Connected, "can-fsd 登录：" + CanFsd.Status);
        async Task Receive(CanTrackAction action, string from)
        {
            while (await events.Reader.ReadAsync(token) is { } change)
                if (change.Action == action && change.Controller == from && change.Aircraft == "CCA101") return;
        }
        try
        {
            await CanFsd.SendTrackAsync(CanTrackAction.Assume, "CCA101").WaitAsync(token);
            // 标牌共享经真实服务器转发给附近席位，并收到对方的修改
            await CanFsd.SendLabelAsync("CCA101", new[] { ("TA", "35000"), ("SC", "H270") }).WaitAsync(token);
            var label = await labels.Reader.ReadAsync(token);
            Assert(label == new CanLabelUpdate("OTHER_TWR", "CCA101", "SC", "ABC"), "收到其他席位的 SC");
            await CanFsd.SendTrackAsync(CanTrackAction.Offer, "CCA101", "OTHER_TWR").WaitAsync(token);
            await Receive(CanTrackAction.Accept, "OTHER_TWR");
            await ExpectFailure(CanFsd.SendTrackAsync(CanTrackAction.Release, "CCA101").WaitAsync(token));
            await Receive(CanTrackAction.Offer, "OTHER_TWR");
            await CanFsd.SendTrackAsync(CanTrackAction.Accept, "CCA101", "OTHER_TWR").WaitAsync(token);
            await CanFsd.SendTrackAsync(CanTrackAction.Release, "CCA101").WaitAsync(token);
        }
        finally { await CanFsd.DisconnectAsync(); }
    }

    public static async Task RunAsync(CanFsdLogin login, string password, CancellationToken token)
    {
        using var fsd = new TcpListener(IPAddress.Loopback, 0);
        using var feed = new TcpListener(IPAddress.Loopback, 0);
        fsd.Start(); feed.Start();
        var changes = Channel.CreateUnbounded<CanTrackChange>();
        var snapshot = new TaskCompletionSource<IReadOnlyList<CanTrackSnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Receive(CanTrackChange change) => changes.Writer.TryWrite(change);
        void Snapshot(IReadOnlyList<CanTrackSnapshot> state) => snapshot.TrySetResult(state);
        CanFsd.TrackChanged += Receive; CanFsd.TracksSnapshot += Snapshot;
        int port = ((IPEndPoint)fsd.LocalEndpoint).Port;
        const string mine = "TEST_TWR", other = "OTHER_TWR", plane = "CCA101";
        var utf8 = new UTF8Encoding(false);
        try
        {
            var connect = CanFsd.ConnectAsync(login, password, port, new Uri($"http://{feed.LocalEndpoint}/v1/data.json"));
            using var socket = await fsd.AcceptTcpClientAsync(token);
            using var rx = new StreamReader(socket.GetStream(), utf8, leaveOpen: true);
            using var tx = new StreamWriter(socket.GetStream(), utf8, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
            for (int n = 0; n < 3; n++) await rx.ReadLineAsync(token);
            await tx.WriteLineAsync("$CRSERVER:TEST_TWR:CAPS:ATCINFO=1");
            await connect.WaitAsync(token);
            using var http = await feed.AcceptTcpClientAsync(token);
            using var httpIn = new StreamReader(http.GetStream(), utf8, leaveOpen: true);
            var request = new List<string>();
            while (await httpIn.ReadLineAsync(token) is { Length: > 0 } line) request.Add(line);
            Assert(request[0].StartsWith("GET /v1/data.json ") && !request.Any(s => s.Contains(password) || s.StartsWith("Authorization:")), "匿名公开快照");

            async Task Change(CanTrackAction action, string controller, string peer)
            {
                var change = await changes.Reader.ReadAsync(token);
                Assert(change == new CanTrackChange(action, plane, controller, peer), "跟踪事件 " + action);
            }
            async Task Confirm(string expected, bool refuse = false)
            {
                string begin = (await rx.ReadLineAsync(token))!;
                Assert(begin.StartsWith("$PITEST_TWR:SERVER:") && begin.EndsWith('b'), "开始确认序列");
                Assert(await rx.ReadLineAsync(token) == expected, "航迹操作 " + expected);
                string end = (await rx.ReadLineAsync(token))!;
                Assert(end == begin[..^1] + "e", "结束确认序列");
                string ping = begin.Split(':')[2][..^1];
                await tx.WriteLineAsync("$POSERVER:TEST_TWR:" + ping + "b");
                if (refuse) await tx.WriteLineAsync("$ERserver:TEST_TWR:14::You are not tracking CCA101");
                await tx.WriteLineAsync("$POSERVER:TEST_TWR:" + ping + "e");
            }
            async Task ConfirmMany(string[] expected, bool refuse = false)
            {
                string begin = (await rx.ReadLineAsync(token))!;
                Assert(begin.StartsWith("$PITEST_TWR:SERVER:") && begin.EndsWith('b'), "开始确认序列");
                foreach (var line in expected) Assert(await rx.ReadLineAsync(token) == line, "标牌报文 " + line);
                string end = (await rx.ReadLineAsync(token))!;
                Assert(end == begin[..^1] + "e", "结束确认序列");
                string ping = begin.Split(':')[2][..^1];
                await tx.WriteLineAsync("$POSERVER:TEST_TWR:" + ping + "b");
                if (refuse) await tx.WriteLineAsync("$ERserver:TEST_TWR:14::Active controller required");
                await tx.WriteLineAsync("$POSERVER:TEST_TWR:" + ping + "e");
            }
            var assume = CanFsd.SendTrackAsync(CanTrackAction.Assume, plane);
            await Confirm("$CQTEST_TWR:@94835:IT:CCA101");
            await assume.WaitAsync(token); await Change(CanTrackAction.Assume, mine, "");

            string json = """{"pilots":[{"callsign":"CCA101","tracked_by":"STALE_TWR"},{"callsign":"CCA102","track":{"owner":"OTHER_TWR","handoff_peer":"TEST_TWR","status":"pending_handoff"}},{"callsign":"CCA103"}]}""";
            await http.GetStream().WriteAsync(utf8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {utf8.GetByteCount(json)}\r\nConnection: close\r\n\r\n" + json), token);
            var states = await snapshot.Task.WaitAsync(token);
            Assert(states.Count == 2 && states[0] == new CanTrackSnapshot("CCA102", other, mine, "pending_handoff") &&
                states[1].Owner == "", "不覆盖在途实时事件，恢复其他航班权威状态");

            var offer = CanFsd.SendTrackAsync(CanTrackAction.Offer, plane, other);
            await Confirm("$HOTEST_TWR:OTHER_TWR:CCA101"); await offer; await Change(CanTrackAction.Offer, mine, other);
            await tx.WriteLineAsync("#PCOTHER_TWR:TEST_TWR:CCP:HC:CCA101"); await Change(CanTrackAction.Cancel, other, mine);
            var recall = CanFsd.SendTrackAsync(CanTrackAction.Cancel, plane, other);
            await Confirm("#PCTEST_TWR:OTHER_TWR:CCP:HC:CCA101"); await recall; await Change(CanTrackAction.Cancel, mine, other);
            await tx.WriteLineAsync("$HOOTHER_TWR:TEST_TWR:CCA101"); await Change(CanTrackAction.Offer, other, mine);
            var refuse = CanFsd.SendTrackAsync(CanTrackAction.Refuse, plane, other);
            await Confirm("#PCTEST_TWR:OTHER_TWR:CCP:HC:CCA101"); await refuse; await Change(CanTrackAction.Refuse, mine, other);
            var rejected = CanFsd.SendTrackAsync(CanTrackAction.Accept, plane, other);
            await Confirm("$HATEST_TWR:OTHER_TWR:CCA101", true);
            await ExpectFailure(rejected);
            Assert(!changes.Reader.TryPeek(out _), "拒绝时不发布成功事件");
            var accept = CanFsd.SendTrackAsync(CanTrackAction.Accept, plane, other);
            await Confirm("$HATEST_TWR:OTHER_TWR:CCA101"); await Change(CanTrackAction.Acknowledged, mine, other);
            await Confirm("$CQTEST_TWR:@94835:HT:CCA101:OTHER_TWR"); await accept; await Change(CanTrackAction.Accept, mine, other);
            await tx.WriteLineAsync("$HAOTHER_TWR:TEST_TWR:CCA101"); await Change(CanTrackAction.Acknowledged, other, mine);
            await tx.WriteLineAsync("$CQOTHER_TWR:@94835:HT:CCA101:TEST_TWR"); await Change(CanTrackAction.Accept, other, mine);
            var release = CanFsd.SendTrackAsync(CanTrackAction.Release, plane);
            await Confirm("$CQTEST_TWR:@94835:DR:CCA101"); await release; await Change(CanTrackAction.Release, mine, "");
            await tx.WriteLineAsync("$CQOTHER_TWR:@94835:IT:CCA101"); await Change(CanTrackAction.Assume, other, "");
            await tx.WriteLineAsync("$CQOTHER_TWR:@94835:DR:CCA101"); await Change(CanTrackAction.Release, other, "");
            await LabelChecks(rx, tx, ConfirmMany, token);
            CanFsd.UpdateFrequencies(new[] { 118.125m, 125.55m });
            Assert((await rx.ReadLineAsync(token))!.StartsWith("%TEST_TWR:18125&25550:"), "多发射频率");

            var lost = CanFsd.SendTrackAsync(CanTrackAction.Release, plane);
            await rx.ReadLineAsync(token);
            socket.Dispose();
            await ExpectFailure(lost);
            Assert(!changes.Reader.TryPeek(out _), "断线时不发布成功事件");
        }
        finally
        {
            await CanFsd.DisconnectAsync();
            CanFsd.TrackChanged -= Receive; CanFsd.TracksSnapshot -= Snapshot;
        }
    }

    /// <summary>标牌共享，照 vatSys Network：TA / SC / GD / BC、#PC CCP 共享状态、WhoHas / IH、$AM 改航路。</summary>
    private static async Task LabelChecks(StreamReader rx, StreamWriter tx, Func<string[], bool, Task> confirm, CancellationToken token)
    {
        const string plane = "CCA101";
        var labels = Channel.CreateUnbounded<CanLabelUpdate>();
        var whoHas = Channel.CreateUnbounded<(string, string)>();
        var plan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Label(CanLabelUpdate u) => labels.Writer.TryWrite(u);
        void WhoHas(string from, string aircraft) => whoHas.Writer.TryWrite((from, aircraft));
        var iHave = Channel.CreateUnbounded<(string, string)>();
        void IHave(string from, string aircraft) => iHave.Writer.TryWrite((from, aircraft));
        CanFsd.IHaveReceived += IHave;
        CanFsdPlan received = null;
        void Plan(CanFsdPlan p) { if (p.Callsign == plane) { received = p; plan.TrySetResult(); } }
        CanFsd.LabelReceived += Label; CanFsd.WhoHasReceived += WhoHas; CanFsd.FlightPlanReceived += Plan;
        try
        {
            string block = ((29000L << 32) + 31000).ToString();
            var send = CanFsd.SendLabelAsync(plane, new[] { ("TA", block), ("SC", "H270") });
            await confirm(new[] { $"$CQTEST_TWR:@94835:TA:{plane}:{block}", $"$CQTEST_TWR:@94835:SC:{plane}:H270" }, false);
            await send.WaitAsync(token);

            var refused = CanFsd.SendLabelAsync(plane, new[] { ("GD", "X") });
            await confirm(new[] { $"$CQTEST_TWR:@94835:GD:{plane}:X" }, true);
            await ExpectFailure(refused);

            await tx.WriteLineAsync($"$CQOTHER_TWR:@94835:TA:{plane}:35000");
            Assert(await labels.Reader.ReadAsync(token) == new CanLabelUpdate("OTHER_TWR", plane, "TA", "35000"), "收到 $CQ TA");
            await tx.WriteLineAsync($"#PCOTHER_TWR:TEST_TWR:CCP:IH:{plane}");
            await tx.WriteLineAsync($"#PCOTHER_TWR:TEST_TWR:CCP:SC:{plane}:A:B");
            Assert(await labels.Reader.ReadAsync(token) == new CanLabelUpdate("OTHER_TWR", plane, "SC", "A:B"), "收到 #PC SC，IH 不产生标牌事件");
            Assert(await iHave.Reader.ReadAsync(token) == ("OTHER_TWR", plane), "收到 IH 归属声明");
            await tx.WriteLineAsync($"#PCOTHER_TWR:THIRD_TWR:CCP:SC:{plane}:NOTME");
            await tx.WriteLineAsync($"$CQOTHER_TWR:@94835:WH:{plane}");
            Assert(await whoHas.Reader.ReadAsync(token) == ("OTHER_TWR", plane), "收到 WhoHas");
            Assert(!labels.Reader.TryPeek(out _), "发给其他席位的 #PC 不处理");

            await CanFsd.ReplyWhoHasAsync("OTHER_TWR", plane, true, new[] { ("SC", "X"), ("BC", "4321") });
            Assert(await rx.ReadLineAsync(token) == $"#PCTEST_TWR:OTHER_TWR:CCP:IH:{plane}", "回答 IH");
            Assert(await rx.ReadLineAsync(token) == $"#PCTEST_TWR:OTHER_TWR:CCP:SC:{plane}:X", "回答 SC");
            Assert(await rx.ReadLineAsync(token) == $"#PCTEST_TWR:OTHER_TWR:CCP:BC:{plane}:4321", "回答 BC");
            await CanFsd.SendWhoHasAsync(plane);
            Assert(await rx.ReadLineAsync(token) == $"$CQTEST_TWR:@94835:WH:{plane}", "发出 WhoHas");

            var metar = new TaskCompletionSource<(string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Metar(string icao, string report) => metar.TrySetResult((icao, report));
            CanFsd.MetarReceived += Metar;
            try
            {
                await CanFsd.RequestMetarAsync("zbaa");
                Assert(await rx.ReadLineAsync(token) == "$AXTEST_TWR:SERVER:METAR:ZBAA", "请求 METAR");
                await tx.WriteLineAsync("$ARserver:TEST_TWR:METAR:ZBAA 040300Z 01004MPS 9999 Q1014 NOSIG");
                Assert(await metar.Task.WaitAsync(token) == ("ZBAA", "ZBAA 040300Z 01004MPS 9999 Q1014 NOSIG"), "收到 METAR");
            }
            finally { CanFsd.MetarReceived -= Metar; }

            await tx.WriteLineAsync($"$FP{plane}:*A:I:A320:460:ZBAA:1100:1105:30100:ZSSS:2:3:4:5:ZSPD:RMK:FIX1 FIX2");
            await plan.Task.WaitAsync(token);
            var amend = CanFsd.AmendRouteAsync(plane, "ZBAA/36L FIX1 FIX2 ZSSS/34L");
            await confirm(new[] { $"$AMTEST_TWR:SERVER:{plane}:I:A320:460:ZBAA:1100:1105:30100:ZSSS:2:3:4:5:ZSPD:RMK:ZBAA/36L FIX1 FIX2 ZSSS/34L" }, false);
            await amend.WaitAsync(token);
            var refusedAmend = CanFsd.AmendRouteAsync(plane, "FIX1");
            await confirm(new[] { $"$AMTEST_TWR:SERVER:{plane}:I:A320:460:ZBAA:1100:1105:30100:ZSSS:2:3:4:5:ZSPD:RMK:FIX1" }, true);
            await ExpectFailure(refusedAmend);
            var again = CanFsd.AmendRouteAsync(plane, "FIX2");
            await confirm(new[] { $"$AMTEST_TWR:SERVER:{plane}:I:A320:460:ZBAA:1100:1105:30100:ZSSS:2:3:4:5:ZSPD:RMK:FIX2" }, false);
            await again.WaitAsync(token);
            Assert(received is { DepartureTime: "1100", ActualDepartureTime: "1105", EnrouteHours: "2", EnrouteMinutes: "3" }, "$FP 起飞时间与航程时间");

            // vatSys SendFlightPlanChange：完整计划，油量（null）沿用服务器原值
            var full = CanFsd.AmendPlanAsync(plane, new[] { "I", "B738/M-SDE3FGHIRWY/LB1", "450", "ZBAA", "1200", null, "33100", "ZSSS", "1", "45", null, null, "ZSPD", "NEW RMK", "FIX3" });
            await confirm(new[] { $"$AMTEST_TWR:SERVER:{plane}:I:B738/M-SDE3FGHIRWY/LB1:450:ZBAA:1200:1105:33100:ZSSS:1:45:4:5:ZSPD:NEW RMK:FIX3" }, false);
            await full.WaitAsync(token);
            var refusedPlan = CanFsd.AmendPlanAsync(plane, new[] { "I", "A320", "450", "ZBAA", "", null, "33100", "ZSSS", "1", "0", null, null, "", "", "X" });
            await confirm(new[] { $"$AMTEST_TWR:SERVER:{plane}:I:A320:450:ZBAA::1105:33100:ZSSS:1:0:4:5:::X" }, true);
            await ExpectFailure(refusedPlan);
            await CanFsd.RequestFlightPlanAsync("CES202");
            Assert(await rx.ReadLineAsync(token) == "$CQTEST_TWR:SERVER:FP:CES202", "查询飞行计划");
        }
        finally { CanFsd.LabelReceived -= Label; CanFsd.WhoHasReceived -= WhoHas; CanFsd.FlightPlanReceived -= Plan; CanFsd.IHaveReceived -= IHave; }
    }

    private static async Task ExpectFailure(Task task)
    {
        try { await task; }
        catch (InvalidOperationException) { return; }
        throw new Exception("应被拒绝的航迹操作成功了。");
    }
    private static void Assert(bool condition, string name)
    { if (!condition) throw new InvalidOperationException(name); }
}
