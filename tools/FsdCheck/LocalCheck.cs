using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using vatsys;

/// <summary>多开：另起一个进程经本机共享加入，核对初始状态、双向操作、拒绝、断开，以及服务器始终只有一条连接。</summary>
internal static class LocalCheck
{
    private const string Plane = "CCA101", Me = "TEST_TWR", Other = "OTHER_TWR";

    // 模拟界面线程：按顺序逐个执行
    private static void StartGuiThread()
    {
        var queue = new BlockingCollection<Action>();
        new Thread(() => { foreach (var action in queue.GetConsumingEnumerable()) action(); }) { IsBackground = true }.Start();
        MMI.HostInvoke = queue.Add;
    }

    private static Task<T> Gui<T>(Func<T> read)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        MMI.HostInvoke(() => { try { done.SetResult(read()); } catch (Exception ex) { done.SetException(ex); } });
        return done.Task;
    }

    private static async Task Until(Func<bool> condition, string name)
    {
        for (int i = 0; i < 200; i++)
        {
            if (await Gui(condition)) return;
            await Task.Delay(50);
        }
        throw new InvalidOperationException("多开检查失败：" + name);
    }

    private static Track Flight() => Traffic.Tracks.FirstOrDefault(t => t.Callsign == Plane)!;
    private static FDP2.FDR Plan() => Flight()?.GetFDR()!;

    /// <summary>子进程：每完成一步向标准输出写一行，从标准输入等主进程的下一步。</summary>
    public static async Task RunLinkedAsync()
    {
        StartGuiThread();
        CanFsd.EnableLocalSharing();
        async Task Step(string name) { Console.WriteLine(name); await Console.In.ReadLineAsync(); }

        if (!await CanFsd.JoinLocalAsync()) throw new InvalidOperationException("没能加入");
        if (!CanFsd.IsLinked || CanFsd.Current.Callsign != Me) throw new InvalidOperationException("登录信息不对");
        await Until(() => Plan() is { Route: "FIX1 DCT FIX2", LabelOpData: "HOST" } && Flight().State == MMI.HMIStates.Jurisdiction
            && Network.IsControllerOnline(Other) && CanClearance.Metar("ZBAA") != "", "加入时的状态");
        await Step("joined");

        await CanFsd.SendTextAsync(Other, "来自子进程");
        await Gui(() => { FDP2.SetLabelData(Plan(), "CHILD"); return 0; });
        await Step("label");

        await CanFsd.AmendRouteAsync(Plane, "FIX1 DCT FIX3");
        await Step("route");

        try { await CanFsd.SendTrackAsync(CanTrackAction.Release, Plane); throw new InvalidOperationException("应被拒绝"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("没有跟踪")) { }
        await CanFsd.SendTrackAsync(CanTrackAction.Release, Plane);
        await Until(() => Flight().TrackingController == "", "释放后的归属");
        await Step("released");

        await Until(() => Plan().LabelOpData == "AGAIN" && Network.GetPrivateMessages.Any(m => m.Sent && m.Message == "来自主进程")
            && Network.GetPrivateMessages.Any(m => !m.Sent && m.Message == "你好") && !Network.IsControllerOnline(Other), "主进程和服务器的变化");
        await CanFsd.DisconnectAsync();
        if (CanFsd.IsLinked || await CanFsd.JoinLocalAsync()) throw new InvalidOperationException("主动退出后不应自动加入");
        if (!await CanFsd.JoinLocalAsync(manual: true)) throw new InvalidOperationException("应能手动重新加入");
        await Until(() => Plan() != null, "重新加入");
        await Step("rejoined");

        await Until(() => CanFsd.State == CanFsdState.Disconnected && Traffic.Tracks.Count == 0, "主进程断开");
        Console.WriteLine("ended");
    }

    public static async Task RunAsync(CanFsdLogin login, string password)
    {
        var data = Directory.CreateTempSubdirectory("can-local-check").FullName;
        Environment.SetEnvironmentVariable("CAN_CLIENT_DATA", data);
        StartGuiThread();
        CanFsd.EnableLocalSharing();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = limit.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var connecting = CanFsd.ConnectAsync(login with { ControllerInfo = "" }, password, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var peer = await listener.AcceptTcpClientAsync(token);
        var utf8 = new UTF8Encoding(false);
        using var reader = new StreamReader(peer.GetStream(), utf8);
        using var writer = new StreamWriter(peer.GetStream(), utf8) { NewLine = "\r\n", AutoFlush = true };
        var received = new ConcurrentQueue<string>();
        string refuse = "";
        // 假服务器：ping 回 pong，遇到 refuse 里的报文回一次拒绝
        _ = Task.Run(async () =>
        {
            while (await reader.ReadLineAsync(token) is { } line)
            {
                received.Enqueue(line);
                if (line.EndsWith(":CAPS")) await writer.WriteLineAsync($"$CRSERVER:{Me}:CAPS:ATCINFO=1");
                else if (line.StartsWith("$PI")) await writer.WriteLineAsync($"$POSERVER:{Me}:{line.Split(':')[2]}");
                else if (refuse != "" && line.StartsWith(refuse))
                {
                    refuse = "";
                    await writer.WriteLineAsync($"$ERserver:{Me}:014::You are not tracking {Plane}");
                }
            }
        });
        bool Sent(string line) => received.Contains(line);
        await connecting.WaitAsync(token);
        await writer.WriteLineAsync($"%{Other}:19550:4:50:4:30.3:120.8:0");
        await writer.WriteLineAsync($"@N:{Plane}:2000:1:30:120:10000:290:0:0");
        await writer.WriteLineAsync($"$FP{Plane}:*A:I:A320:460:ZBAA:1100:1105:30100:ZSSS:2:3:4:5:ZSPD:RMK:FIX1 DCT FIX2");
        await writer.WriteLineAsync($"$ARserver:{Me}:METAR:ZBAA 040300Z 01004MPS 9999 05/M10 Q1014");
        await Until(() => Plan() != null, "主进程收到计划");
        await CanFsd.SendTrackAsync(CanTrackAction.Assume, Plane);
        await Gui(() => { FDP2.SetLabelData(Plan(), "HOST"); return 0; });
        await Until(() => Sent($"$CQ{Me}:@94835:SC:{Plane}:HOST"), "主进程标牌");

        // 没有计划的自动查询不再作为系统消息显示
        await writer.WriteLineAsync($"$ERserver:{Me}:008::No flight plan for XYZ1");

        // 令牌不对的连接直接断开，不给任何数据
        var port = int.Parse(ReadShared(Path.Combine(data, "local-fsd")).Split('\n')[0]);
        using (var intruder = new TcpClient())
        {
            await intruder.ConnectAsync(IPAddress.Loopback, port, token);
            await intruder.GetStream().WriteAsync(Encoding.ASCII.GetBytes(new string('0', 64) + "\n"), token);
            int count = 0;
            try { count = await intruder.GetStream().ReadAsync(new byte[16], token); } catch (IOException) { }
            Assert(count == 0, "令牌错误应断开");
        }

        var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet") start.ArgumentList.Add(typeof(LocalCheck).Assembly.Location);
        start.ArgumentList.Add("--linked");
        using var child = Process.Start(start)!;
        try
        {
            async Task Step(string name) => Assert(await child.StandardOutput.ReadLineAsync(token) == name, "子进程 " + name);
            Task Next() => child.StandardInput.WriteLineAsync();

            await Step("joined");
            await Next();
            await Step("label");
            await Until(() => Plan().LabelOpData == "CHILD" && Network.GetPrivateMessages.Any(m => m.Sent && m.Message == "来自子进程"), "子进程的标牌和文字");
            Assert(Sent($"#TM{Me}:{Other}:来自子进程") && Sent($"$CQ{Me}:@94835:SC:{Plane}:CHILD"), "子进程的报文经主进程发出");
            await Next();
            await Step("route");
            await Until(() => Plan().Route == "FIX1 DCT FIX3", "本席跟踪的航班也采用子进程改的航路");
            refuse = $"$CQ{Me}:@94835:DR:";
            await Next();
            await Step("released");
            await Until(() => Flight().TrackingController == "", "主进程同步释放");
            await Gui(() => { FDP2.SetLabelData(Plan(), "AGAIN"); return 0; });
            await CanFsd.SendTextAsync(Other, "来自主进程");
            await writer.WriteLineAsync($"#TM{Other}:{Me}:你好");
            await writer.WriteLineAsync($"#DA{Other}:1");
            await Next();
            await Step("rejoined");
            Assert(!listener.Pending() && received.Count(l => l.StartsWith("#AA")) == 1, "服务器只有一条连接");
            Assert(received.Count(l => l.Contains(":WH:" + Plane)) == 1, "子进程不重复询问归属");
            Assert(!await Gui(() => Network.GetSystemMessages.Any(m => m.Message.Contains("飞行计划"))), "没有飞行计划不提示");
            await Next();
            await CanFsd.DisconnectAsync();
            await Step("ended");
            Assert(!File.Exists(Path.Combine(data, "local-fsd")), "断开后删除共享文件");
        }
        finally
        {
            if (!child.HasExited && !child.WaitForExit(3000)) child.Kill();
        }
        Directory.Delete(data, recursive: true);
    }

    private static string ReadShared(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    private static void Assert(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("多开检查失败：" + name);
    }
}
