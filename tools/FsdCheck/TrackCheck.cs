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
            var connect = CanFsd.ConnectAsync(login, password, port, ((IPEndPoint)feed.LocalEndpoint).Port);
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

    private static async Task ExpectFailure(Task task)
    {
        try { await task; }
        catch (InvalidOperationException) { return; }
        throw new Exception("应被拒绝的航迹操作成功了。");
    }
    private static void Assert(bool condition, string name)
    { if (!condition) throw new InvalidOperationException(name); }
}
