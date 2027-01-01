using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace vatsys;

/// <summary>
/// 多开：同一台电脑上的几个客户端进程共用一条 FSD 连接（用户要求，只共享 FSD，语音不共享）。
/// <list type="bullet">
/// <item>连上服务器的进程是主进程，在 127.0.0.1 的随机端口上开共享；端口和一次性令牌写在数据目录的 local-fsd，
/// 文件在共享期间一直由主进程占用，退出（包括崩溃）时删除。密码不在里面，也不经过这条连接。</item>
/// <item>其他进程（<see cref="IsLinked"/>）不连服务器：先收到一份当前状态，之后转发收到的事件；
/// 它们的操作交给主进程执行，结果（或拒绝原因）原样返回。本席自己的修改服务器不回显，由主进程转给其余进程。</item>
/// <item>协议：第一行是令牌，之后每行一个 JSON：{"t":类型,"d":数据}；操作为 {"id":n,"m":操作,"a":[字符串…]}，回答 {"t":"done","id":n,"e":错误}。</item>
/// </list>
/// </summary>
public static partial class CanFsd
{
    /// <summary>本进程经本机主进程联机（自己没有服务器连接）。</summary>
    public static bool IsLinked { get { lock (Sync) return link != null; } }

    /// <summary>本机有主进程在共享 FSD（不含本进程）。</summary>
    public static bool LocalAvailable { get { lock (Sync) if (hub != null) return false; return File.Exists(LocalFile); } }

    /// <summary>本席在另一个进程里发出的文字（收件人、内容）。</summary>
    public static event Action<string, string> TextSent;

    private static string LocalFile => Path.Combine(Helpers.GetClientDataFolder(), "local-fsd");
    private static LocalHub hub;
    private static LocalLink link;
    private static bool sharing;
    private static int joining;
    private static string declined; // 用户主动退出的那次共享，不再自动加入

    // 本席的修改经服务器确认后触发；第一个参数是发起的子进程，本进程发起时为 null。
    private static Action<object, CanLabelUpdate> ownLabel;
    private static Action<object, CanFsdPlan> ownPlan;
    private static Action<object, string, string> ownText;
    private static Action loginChanged;

    /// <summary>程序启动时调用一次：以后本进程连上服务器就共享给本机其他进程。</summary>
    public static void EnableLocalSharing()
    {
        lock (Sync)
        {
            if (sharing) return;
            sharing = true;
        }
        // 转发必须排在本进程自己的处理之后：新进程加入时的状态才不会漏掉正在处理的事件
        RuntimeHelpers.RunClassConstructor(typeof(Traffic).TypeHandle);
        CanClearance.ListenForMetars();
        Network.InitializeFsd();
        StateChanged += () =>
        {
            LocalHub old = null, started = null;
            lock (Sync)
            {
                if (state == CanFsdState.Connected && active != null && hub == null) started = hub = LocalHub.TryStart();
                else if (state == CanFsdState.Disconnected) (old, hub) = (hub, null);
            }
            old?.Dispose();
            started?.Run();
        };
        PilotUpdated += p => Relay(h => { h.Pilots[p.Callsign] = p; h.Send("pilot", p); });
        PilotRemoved += c => Relay(h => { h.Pilots.Remove(c); h.Plans.Remove(c); h.Send("pilotGone", c); });
        FlightPlanReceived += p => Relay(h => { h.Plans[p.Callsign] = p; h.Send("plan", p); });
        ControllerUpdated += c => Relay(h => { h.Controllers[c.Callsign] = c; h.Send("atc", c); });
        ControllerRemoved += c => Relay(h => { h.Controllers.Remove(c); h.Send("atcGone", c); });
        TextReceived += (from, to, body) => Relay(h => h.Send("text", new[] { from, to, body }));
        TrackChanged += c => Relay(h => h.Send("track", c));
        TracksSnapshot += list => Relay(h => h.Send("tracks", list));
        LabelReceived += u => Relay(h => h.Send("label", u));
        IHaveReceived += (from, aircraft) => Relay(h => h.Send("have", new[] { from, aircraft }));
        MetarReceived += (icao, report) => Relay(h => h.Send("metar", new[] { icao, report }));
        BreakRequestChanged += (from, on) => Relay(h => h.Send("break", new[] { from, on ? "BY" : "HI" }));
        AtisReceived += (from, lines) => Relay(h => h.Send("atis", lines.Prepend(from).ToArray()));
        loginChanged += () => Relay(h => { if (Current is { } login) h.Send("login", login); });
        ownLabel += (origin, u) => Relay(h =>
        {
            if (origin != null) Traffic.ReceiveLabel(u);
            h.Send("label", u, origin);
        });
        ownPlan += (origin, p) => Relay(h =>
        {
            h.Plans[p.Callsign] = p;
            if (origin != null) Traffic.ReceivePlan(p);
            h.Send("ownPlan", p, origin);
        });
        ownText += (origin, to, body) => Relay(h =>
        {
            if (origin != null) TextSent?.Invoke(to, body);
            h.Send("sent", new[] { to, body }, origin);
        });
    }

    /// <summary>在界面线程上按顺序处理；没有共享时什么都不做。</summary>
    private static void Relay(Action<LocalHub> action)
    {
        LocalHub current;
        lock (Sync) current = hub;
        if (current != null) MMI.HostInvoke(() => current.Invoke(action));
    }

    /// <summary>
    /// 加入本机主进程。自动调用（manual = false）时，用户主动退出过的那次共享不再加入。没有主进程或本进程已连线时返回 false。
    /// </summary>
    public static async Task<bool> JoinLocalAsync(bool manual = false)
    {
        lock (Sync) if (active != null || link != null || hub != null) return false;
        if (!File.Exists(LocalFile) || Interlocked.Exchange(ref joining, 1) != 0) return false;
        LocalLink joined = null;
        try
        {
            string[] info;
            using (var file = new FileStream(LocalFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(file)) info = (await reader.ReadToEndAsync().ConfigureAwait(false)).Split('\n');
            if (info.Length < 2 || !int.TryParse(info[0], out int port) || port is < 1 or > 65535) return false;
            if (!manual && info[1] == declined) return false;
            joined = new LocalLink(info[1]);
            await joined.OpenAsync(port).ConfigureAwait(false);
            lock (Sync)
            {
                if (active != null || link != null || hub != null) return false;
                link = joined;
                state = CanFsdState.Connected;
                status = "已通过本机另一个客户端连接";
                declined = null;
            }
            StateChanged?.Invoke();
            _ = joined.RunAsync();
            joined = null;
            return true;
        }
        catch (Exception ex) when (Session.IsTransportError(ex) || ex is UnauthorizedAccessException or JsonException or InvalidDataException) { return false; }
        finally
        {
            joined?.Dispose();
            Volatile.Write(ref joining, 0);
        }
    }

    /// <summary>子进程：把操作交给主进程。不是子进程时返回 null。</summary>
    private static Task Forward(string method, params string[] args)
    {
        LocalLink current;
        lock (Sync) current = link;
        return current?.CallAsync(method, args);
    }

    /// <summary>主进程替子进程执行。参数检查和权限（观察员等）都在这些方法里。</summary>
    private static Task ExecuteAsync(object origin, string method, string[] a)
    {
        switch (method)
        {
            case "text" when a.Length == 2: return SendTextAsync(a[0], a[1], origin);
            case "track" when a.Length == 3 && Enum.TryParse<CanTrackAction>(a[0], out var action): return SendTrackAsync(action, a[1], a[2]);
            case "label" when a.Length % 2 == 1:
                return SendLabelAsync(a[0], a.Skip(1).Chunk(2).Select(p => (p[0], p[1])).ToList(), origin);
            case "route" when a.Length == 2: return AmendRouteAsync(a[0], a[1], origin);
            case "plan" when a.Length == 16: return AmendPlanAsync(a[0], a[1..], origin);
            case "break" when a.Length == 1: return SendBreakRequestAsync(a[0] == "BY");
            case "atis" when a.Length == 1: return RequestAtisAsync(a[0]);
            case "kill" when a.Length == 2: return SendKillAsync(a[0], a[1]);
            case "fp" when a.Length == 1: return RequestFlightPlanAsync(a[0]);
            case "info" when a.Length == 1: UpdateControllerInfo(a[0]); return Task.CompletedTask;
            default: throw new ArgumentException("主进程不支持此操作，请确认几个客户端的版本相同。");
        }
    }

    private static string Packet(string type, object data) => JsonSerializer.Serialize(new { t = type, d = data });

    /// <summary>主进程一侧。除收发线程外，成员只在界面线程（<see cref="MMI.HostInvoke"/>）使用。</summary>
    private sealed class LocalHub : IDisposable
    {
        public readonly Dictionary<string, CanFsdPilot> Pilots = new();
        public readonly Dictionary<string, CanFsdPlan> Plans = new();
        public readonly Dictionary<string, CanFsdController> Controllers = new();
        private readonly List<Client> clients = new();
        private readonly CancellationTokenSource end = new();
        private readonly TcpListener listener;
        private readonly FileStream file;
        private readonly byte[] token;

        private sealed class Client(TcpClient socket)
        {
            public readonly TcpClient Socket = socket;
            // 子进程卡住时不无限堆积：排满就断开它
            public readonly Channel<string> Output = Channel.CreateBounded<string>(new BoundedChannelOptions(50000) { SingleReader = true });
            public void Send(string line) { if (!Output.Writer.TryWrite(line)) Socket.Dispose(); }
        }

        private LocalHub(TcpListener listener, FileStream file, string token)
        {
            (this.listener, this.file, this.token) = (listener, file, Encoding.ASCII.GetBytes(token + "\n"));
        }

        /// <summary>已有别的进程在共享（文件被占用）或端口开不了时返回 null，本进程照常单独使用。</summary>
        public static LocalHub TryStart()
        {
            FileStream file = null;
            TcpListener listener = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LocalFile));
                var options = new FileStreamOptions
                {
                    Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.Read | FileShare.Delete, Options = FileOptions.DeleteOnClose
                };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                file = new FileStream(LocalFile, options);
                listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
                listener.Start();
                string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                file.Write(Encoding.ASCII.GetBytes($"{((IPEndPoint)listener.LocalEndpoint).Port}\n{token}"));
                file.Flush();
                return new LocalHub(listener, file, token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SocketException)
            {
                listener?.Dispose();
                file?.Dispose();
                return null;
            }
        }

        public async void Run()
        {
            try { while (true) _ = ServeAsync(await listener.AcceptTcpClientAsync(end.Token).ConfigureAwait(false)); }
            catch (Exception ex) when (Session.IsTransportError(ex)) { }
        }

        public void Invoke(Action<LocalHub> action)
        {
            lock (clients) if (!end.IsCancellationRequested) action(this);
        }

        public void Send(string type, object data, object except = null)
        {
            if (clients.Count == 0) return;
            string line = Packet(type, data);
            foreach (var client in clients) if (client != except) client.Send(line);
        }

        private async Task ServeAsync(TcpClient socket)
        {
            var client = new Client(socket);
            using var closed = CancellationTokenSource.CreateLinkedTokenSource(end.Token);
            Task writing = Task.CompletedTask;
            try
            {
                socket.NoDelay = true;
                var stream = socket.GetStream();
                var given = new byte[token.Length];
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(end.Token))
                {
                    limit.CancelAfter(TimeSpan.FromSeconds(5));
                    await stream.ReadExactlyAsync(given, limit.Token).ConfigureAwait(false);
                }
                if (!CryptographicOperations.FixedTimeEquals(given, token)) return;
                MMI.HostInvoke(() => Invoke(_ => Join(client)));
                writing = WriteAsync(client, stream, closed.Token);
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
                while (await reader.ReadLineAsync(closed.Token).ConfigureAwait(false) is { } line)
                {
                    var call = JsonSerializer.Deserialize<Call>(line);
                    _ = AnswerAsync(client, call);
                }
            }
            catch (Exception ex) when (Session.IsTransportError(ex) || ex is JsonException) { }
            finally
            {
                lock (clients) clients.Remove(client);
                closed.Cancel();
                socket.Dispose();
                await writing.ConfigureAwait(false);
            }
        }

        /// <summary>当前状态和之后的事件不重不漏：在界面线程上一次排好再登记。</summary>
        private void Join(Client client)
        {
            if (Current is not { } login) { client.Socket.Dispose(); return; }
            client.Send(Packet("login", login));
            foreach (var c in Controllers.Values) client.Send(Packet("atc", c));
            foreach (var p in Pilots.Values) client.Send(Packet("pilot", p));
            foreach (var p in Plans.Values) client.Send(Packet("plan", p));
            foreach (var c in Traffic.CoordinationChanges()) client.Send(Packet("track", c));
            foreach (var u in Traffic.SharedLabels()) client.Send(Packet("label", u));
            foreach (var (icao, report) in CanClearance.RecentMetars()) client.Send(Packet("metar", new[] { icao, report }));
            clients.Add(client);
        }

        private static async Task AnswerAsync(Client client, Call call)
        {
            string error = null;
            try
            {
                if (call is not { m: not null, a: not null }) throw new ArgumentException("无效的操作。");
                // 几个进程共用每分钟的天气请求次数：交给主进程排队，已有新报文就直接给
                if (call.m == "metar" && call.a.Length == 1) MMI.HostInvoke(() =>
                {
                    var report = CanClearance.Metar(call.a[0], DateTime.UtcNow - RangeWeather.Refresh);
                    if (report != "") client.Send(Packet("metar", new[] { call.a[0], report }));
                    else RangeWeather.Want(call.a[0]);
                });
                else await ExecuteAsync(client, call.m, call.a).ConfigureAwait(false);
            }
            catch (Exception ex) when (Session.IsTransportError(ex)) { error = "网络已中断。"; }
            catch (Exception ex) { error = ex.Message; }
            client.Send(JsonSerializer.Serialize(new { t = "done", id = call?.id ?? 0, e = error }));
        }

        private static async Task WriteAsync(Client client, NetworkStream stream, CancellationToken token)
        {
            try
            {
                await foreach (var line in client.Output.Reader.ReadAllAsync(token).ConfigureAwait(false))
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), token).ConfigureAwait(false);
            }
            catch (Exception ex) when (Session.IsTransportError(ex)) { client.Socket.Dispose(); }
        }

        public void Dispose()
        {
            end.Cancel();
            listener.Dispose();
            file.Dispose(); // DeleteOnClose
        }
    }

    private sealed record Call(long id, string m, string[] a);

    /// <summary>子进程一侧。</summary>
    private sealed class LocalLink(string token) : IDisposable
    {
        public volatile CanFsdLogin Login;
        private readonly TcpClient socket = new() { NoDelay = true };
        private readonly SemaphoreSlim writeGate = new(1);
        private readonly ConcurrentDictionary<long, TaskCompletionSource> calls = new();
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private StreamReader reader;
        private NetworkStream stream;
        private long lastCall;
        private volatile bool leaving;

        public async Task OpenAsync(int port)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await socket.ConnectAsync(IPAddress.Loopback, port, limit.Token).ConfigureAwait(false);
            stream = socket.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes(token + "\n"), limit.Token).ConfigureAwait(false);
            reader = new StreamReader(stream, Encoding.UTF8);
            var first = JsonNode.Parse(await reader.ReadLineAsync(limit.Token).ConfigureAwait(false) ?? throw new IOException());
            if ((string)first["t"] != "login") throw new InvalidDataException();
            Login = first["d"].Deserialize<CanFsdLogin>();
        }

        public async Task RunAsync()
        {
            try
            {
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    var packet = JsonNode.Parse(line);
                    Receive((string)packet["t"], packet["d"], packet);
                }
            }
            catch (Exception ex) when (Session.IsTransportError(ex) || ex is JsonException) { }
            finally
            {
                Dispose();
                lock (Sync)
                {
                    link = null;
                    state = CanFsdState.Disconnected;
                    status = leaving ? "已断开" : "本机主进程已断开";
                }
                foreach (var call in calls.Values) call.TrySetException(new InvalidOperationException("本机主进程已断开。"));
                try { StateChanged?.Invoke(); }
                finally { finished.TrySetResult(); }
            }
        }

        private void Receive(string type, JsonNode d, JsonNode packet)
        {
            string[] s = d is JsonArray && type != "tracks" ? d.Deserialize<string[]>() : null;
            switch (type)
            {
                case "login": Login = d.Deserialize<CanFsdLogin>(); break;
                case "pilot": PilotUpdated?.Invoke(d.Deserialize<CanFsdPilot>()); break;
                case "pilotGone": PilotRemoved?.Invoke((string)d); break;
                case "plan": FlightPlanReceived?.Invoke(d.Deserialize<CanFsdPlan>()); break;
                // 本席在别的进程里改的计划：本席跟踪的航班也要更新
                case "ownPlan": var plan = d.Deserialize<CanFsdPlan>(); MMI.HostInvoke(() => Traffic.ReceivePlan(plan)); break;
                case "atc": ControllerUpdated?.Invoke(d.Deserialize<CanFsdController>()); break;
                case "atcGone": ControllerRemoved?.Invoke((string)d); break;
                case "text": TextReceived?.Invoke(s[0], s[1], s[2]); break;
                case "sent": TextSent?.Invoke(s[0], s[1]); break;
                case "track": TrackChanged?.Invoke(d.Deserialize<CanTrackChange>()); break;
                case "tracks": TracksSnapshot?.Invoke(d.Deserialize<CanTrackSnapshot[]>()); break;
                case "label": LabelReceived?.Invoke(d.Deserialize<CanLabelUpdate>()); break;
                case "have": IHaveReceived?.Invoke(s[0], s[1]); break;
                case "break": BreakRequestChanged?.Invoke(s[0], s[1] == "BY"); break;
                case "atis": AtisReceived?.Invoke(s[0], s[1..]); break;
                case "metar": MetarReceived?.Invoke(s[0], s[1]); break;
                case "done" when calls.TryRemove((long)packet["id"], out var call):
                    if ((string)packet["e"] is { } error) call.TrySetException(new InvalidOperationException(error));
                    else call.TrySetResult();
                    break;
            }
        }

        public async Task CallAsync(string method, string[] args)
        {
            long id = Interlocked.Increment(ref lastCall);
            var done = calls[id] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Call(id, method, args)) + "\n");
                await writeGate.WaitAsync().ConfigureAwait(false);
                try { await stream.WriteAsync(bytes).ConfigureAwait(false); }
                finally { writeGate.Release(); }
                await done.Task.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            }
            catch (Exception ex) when (Session.IsTransportError(ex)) { throw new InvalidOperationException("本机主进程已断开。", ex); }
            catch (TimeoutException ex) { throw new InvalidOperationException("本机主进程没有响应。", ex); }
            finally { calls.TryRemove(id, out _); }
        }

        public Task LeaveAsync()
        {
            leaving = true;
            declined = token;
            Dispose();
            return finished.Task;
        }

        public void Dispose() => socket.Dispose();
    }
}
