using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace vatsys;

public enum CanFsdState { Disconnected, Connecting, Connected }

public sealed record CanFsdLogin(string Host, string Callsign, string RealName, string Cid, int Rating,
    int Facility, int Range, double Latitude, double Longitude, decimal Frequency, string ControllerInfo);

public sealed record CanFsdPilot(string Callsign, double Latitude, double Longitude, int Altitude,
    int GroundSpeed, double Heading, string Squawk, bool OnGround, bool ModeC = true, bool Ident = false);
public sealed record CanFsdPlan(string Callsign, string Aircraft, string Departure, string Arrival,
    string Route, string RequestedAltitude, string Rules, int TAS, string Remarks, string Alternate)
{
    /// <summary>预计 / 实际起飞时间（HHmm）、预计航程时间的小时与分钟，原样保留 FSD 字段。</summary>
    public string DepartureTime { get; init; } = "";
    public string ActualDepartureTime { get; init; } = "";
    public string EnrouteHours { get; init; } = "";
    public string EnrouteMinutes { get; init; } = "";
}
public sealed record CanFsdController(string Callsign, int Facility, int Range, int Rating,
    double Latitude, double Longitude, decimal Frequency)
{
    public IReadOnlyList<decimal> Frequencies { get; init; } = new[] { Frequency };
}

public static partial class CanFsd
{
    public const string ObserverMessage = "观察员（OBS）不能进行管制操作。";
    private const int MaximumPacket = 16 * 1024;
    private static readonly object Sync = new();
    private static Session active;
    private static CanFsdState state;
    private static string status = "未连接";

    public static CanFsdState State { get { lock (Sync) return state; } }
    public static string Status { get { lock (Sync) return status; } }
    public static CanFsdLogin Current { get { lock (Sync) return active?.Login ?? link?.Login; } }

    public static event Action StateChanged;
    public static event Action<CanFsdPilot> PilotUpdated;
    public static event Action<string> PilotRemoved;
    public static event Action<CanFsdPlan> FlightPlanReceived;
    public static event Action<CanFsdController> ControllerUpdated;
    public static event Action<string> ControllerRemoved;
    public static event Action<string, string, string> TextReceived;

    private static bool ValidCoordinate(double lat, double lon) =>
        lat is >= -90 and <= 90 && lon is >= -180 and <= 180;

    private static bool ValidCallsign(string value)
    {
        if (value == null || value.Length is < 2 or > 12 || value is "SERVER" or "CLIENT" or "FP") return false;
        foreach (char c in value)
            if (!(char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '-' or '_')) return false;
        return true;
    }

    private static bool ValidField(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.IndexOf(':') < 0 && !HasControl(value);

    private static bool HasControl(string value)
    {
        foreach (char c in value) if (char.IsControl(c)) return true;
        return false;
    }

    private static string[] InfoLines(string info) =>
        (info ?? "").ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static bool ValidInfo(string info)
    {
        var lines = InfoLines(info);
        if (lines.Length > 64) return false;
        foreach (var line in lines)
            if (HasControl(line) || Encoding.UTF8.GetByteCount(line) > MaximumPacket - 100) return false;
        return true;
    }

    public static string ValidateLogin(CanFsdLogin login, string password)
    {
        if (login == null || Uri.CheckHostName(login.Host) == UriHostNameType.Unknown) return "请选择 FSD 服务器。";
        if (!ValidCallsign(login.Callsign)) return "呼号须为 2 至 12 位大写字母、数字、下划线或连字符，并避开保留呼号。";
        if (!ValidField(login.RealName)) return "请输入姓名，姓名不能含半角冒号或控制字符。";
        if (!ValidField(login.Cid)) return "请输入有效的 CAN 账号。";
        if (!ValidField(password)) return "请输入密码，FSD 登录字段不能含半角冒号或控制字符。";
        if (Encoding.UTF8.GetByteCount(login.RealName) + Encoding.UTF8.GetByteCount(login.Cid) +
            Encoding.UTF8.GetByteCount(password) > MaximumPacket - 100) return "登录资料过长。";
        if (login.Rating is < 1 or > 12 || login.Facility is < 0 or > 6) return "请选择管制等级和席位类型。";
        if (login.Range is < 1 or > 1500 || !ValidCoordinate(login.Latitude, login.Longitude)) return "可见范围或席位坐标无效。";
        if (login.Frequency is < 100 or >= 200) return "主频率无效。";
        if (!ValidInfo(login.ControllerInfo)) return "管制员信息过长或含控制字符。";
        return null;
    }

    public static Task ConnectAsync(CanFsdLogin login, string password) => ConnectAsync(login, password, 6809, 20350);

    /// <summary>连接指定端口（服务器目录给出的端口）；航迹快照端口固定 20350。</summary>
    public static Task ConnectAsync(CanFsdLogin login, string password, int port) => ConnectAsync(login, password, port, 20350);

    internal static Task ConnectAsync(CanFsdLogin login, string password, int port, int? feedPort = null)
    {
        var error = ValidateLogin(login, password);
        if (error != null) throw new ArgumentException(error);
        // …_OBS 呼号一律是观察员，不看席位类型选了什么；观察员没有主频率
        if (login.Callsign.EndsWith("_OBS", StringComparison.OrdinalIgnoreCase)) login = login with { Facility = 0 };
        if (login.Facility == 0) login = login with { Frequency = 199.998m };
        Session session;
        lock (Sync)
        {
            if (active != null || link != null) throw new InvalidOperationException("已有连接正在使用中。");
            active = session = new Session(login);
            state = CanFsdState.Connecting;
            status = "正在连接";
        }
        StateChanged?.Invoke();
        _ = session.RunAsync(password, port, feedPort);
        return session.Ready.Task;
    }

    public static Task DisconnectAsync()
    {
        Session session;
        LocalLink local;
        lock (Sync) (session, local) = (active, link);
        return session?.StopAsync() ?? local?.LeaveAsync() ?? Task.CompletedTask;
    }

    public static void UpdatePosition(int range, double latitude, double longitude, decimal frequency)
    {
        if (range is < 1 or > 1500 || !ValidCoordinate(latitude, longitude) || frequency is < 100 or >= 200)
            throw new ArgumentException("无效的席位位置、范围或频率。");
        lock (Sync)
        {
            if (active == null) return;
            var old = active.Login;
            if (old.Facility == 0) frequency = 199.998m;
            if (old.Range == range && old.Latitude == latitude && old.Longitude == longitude && old.Frequency == frequency) return;
            if (old.Frequency != frequency) active.Frequencies = new[] { frequency };
            active.Login = active.Login with { Range = range, Latitude = latitude, Longitude = longitude, Frequency = frequency };
            active.WakePosition();
        }
        loginChanged?.Invoke();
    }

    /// <summary>
    /// 次要可见中心（vatSys PDUSecondaryVisCenter，FSD 包 'CALLSIGN:序号:纬度:经度）。主中心仍由 <see cref="UpdatePosition"/> 的坐标给出。
    /// 只在服务器 CAPS 回答带 SECPOS=1 时发送（同 vatSys serverCapabilities.SecPos）；最多 3 个。
    /// </summary>
    public static void UpdateSecondaryCenters(IReadOnlyList<(double Latitude, double Longitude)> centers)
    {
        var values = (centers ?? Array.Empty<(double, double)>()).Take(3).ToArray();
        if (values.Any(c => !ValidCoordinate(c.Latitude, c.Longitude))) throw new ArgumentException("可见中心坐标无效。");
        lock (Sync)
        {
            if (active == null || active.Secondary.SequenceEqual(values)) return;
            active.Secondary = values;
            active.WakePosition();
        }
    }

    /// <summary>服务器支持次要可见中心（CAPS 里 SECPOS=1）。未连线为 false。</summary>
    public static bool SupportsSecondaryCenters
    {
        get { lock (Sync) return active is { SecondaryAllowed: true }; }
    }

    public static void UpdateFrequencies(IReadOnlyList<decimal> frequencies)
    {
        var values = frequencies.Distinct().ToArray();
        if (values.Length == 0) values = new[] { 199.998m };
        if (values.Length > 64 || values.Any(f => f is < 100 or >= 200)) throw new ArgumentException("FSD 发射频率无效。");
        lock (Sync)
        {
            if (active is { Login.Facility: 0 }) values = new[] { 199.998m };
            if (active == null || active.Frequencies.SequenceEqual(values)) return;
            active.Frequencies = values;
            active.Login = active.Login with { Frequency = values[0] };
            active.WakePosition();
        }
        loginChanged?.Invoke();
    }

    /// <summary>修改管制员信息。联机时停止修改 1 秒后主动发给服务器，不等它每 60 秒一次的查询。</summary>
    public static void UpdateControllerInfo(string info)
    {
        if (!ValidInfo(info)) throw new ArgumentException("管制员信息过长或含控制字符。");
        if (Forward("info", info ?? "") is { } forwarded) { _ = Ignore(forwarded); return; }
        lock (Sync)
        {
            if (active == null || active.Login.ControllerInfo == info) return;
            active.Login = active.Login with { ControllerInfo = info };
            if (state == CanFsdState.Connected) _ = active.PublishInfoAsync(active.Login);
        }
        loginChanged?.Invoke();

        static async Task Ignore(Task task) { try { await task.ConfigureAwait(false); } catch (InvalidOperationException) { } }
    }

    public static Task SendTextAsync(string recipient, string message) => SendTextAsync(recipient, message, null);

    private static async Task SendTextAsync(string recipient, string message, object origin)
    {
        if (!ValidField(recipient) || string.IsNullOrWhiteSpace(message) || HasControl(message))
            throw new ArgumentException("文字消息的收件人或内容无效。");
        if (Forward("text", recipient, message) is { } forwarded) { await forwarded.ConfigureAwait(false); return; }
        Task sending;
        lock (Sync)
        {
            if (state != CanFsdState.Connected || active.Stopping) throw new InvalidOperationException("尚未连接 FSD。");
            // 观察员可以私聊、发管制员频道和呼叫监督员，不能在频率上发文字
            if (active.Login.Facility == 0 && recipient.StartsWith('@') && recipient != "@49999")
                throw new InvalidOperationException(ObserverMessage);
            sending = active.SendAsync($"#TM{active.Login.Callsign}:{recipient}:{message}", active.End.Token);
        }
        await sending.ConfigureAwait(false);
        ownText?.Invoke(origin, recipient, message);
    }

    private sealed partial class Session
    {
        public volatile CanFsdLogin Login;
        public volatile decimal[] Frequencies;
        public volatile (double Latitude, double Longitude)[] Secondary = Array.Empty<(double, double)>();
        public volatile bool SecondaryAllowed;
        public readonly CancellationTokenSource End = new();
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TcpClient socket = new() { NoDelay = true };
        private readonly SemaphoreSlim writeGate = new(1);
        private readonly SemaphoreSlim positionChanged = new(0, 1);
        // false 表示等待查询。已由服务器广播的计划无需再请求一次。
        private readonly ConcurrentDictionary<string, bool> knownPlans = new(StringComparer.Ordinal);
        private readonly Channel<string> planRequests = Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        private long nextWrite;
        private NetworkStream stream;
        private bool accepted;
        private int stopping;
        public bool Stopping => Volatile.Read(ref stopping) != 0;

        public Session(CanFsdLogin login) { Login = login; Frequencies = new[] { login.Frequency }; }

        // 调用者持有 Sync。合并连续移动可见中心或修改范围造成的更新。
        public void WakePosition()
        {
            if (positionChanged.CurrentCount == 0) positionChanged.Release();
        }

        public async Task StopAsync()
        {
            if (Interlocked.Exchange(ref stopping, 1) == 0)
            {
                try
                {
                    if (State == CanFsdState.Connected)
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                        await SendAsync($"#DA{Login.Callsign}:{Login.Cid}", timeout.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (IsTransportError(ex)) { }
                finally { End.Cancel(); }
            }
            await finished.Task.ConfigureAwait(false);
        }

        internal static bool IsTransportError(Exception ex) =>
            ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException;

        public async Task SendAsync(string line, CancellationToken cancel, int packetCount = 1)
        {
            byte[] packet = Encoding.UTF8.GetBytes(line + "\r\n");
            if (packet.Length >= MaximumPacket) throw new ArgumentException("FSD 消息过长。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await writeGate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                long now = Stopwatch.GetTimestamp();
                if (nextWrite > now)
                    await Task.Delay(Stopwatch.GetElapsedTime(now, nextWrite), timeout.Token).ConfigureAwait(false);
                await stream.WriteAsync(packet, timeout.Token).ConfigureAwait(false);
                // can-fsd 默认每秒接收 60 条 / 128 KiB；进场时多个计划查询和情报行可同时抵达。
                nextWrite = Stopwatch.GetTimestamp() + (long)(Math.Max(0.025 * packetCount, packet.Length / 100000.0) * Stopwatch.Frequency);
            }
            finally { writeGate.Release(); }
        }

        public async Task RunAsync(string password, int port, int? feedPort)
        {
            string reason = "服务器已关闭连接";
            Task heartbeat = Task.CompletedTask;
            Task queries = Task.CompletedTask;
            Task snapshots = Task.CompletedTask;
            using var loginTimeout = CancellationTokenSource.CreateLinkedTokenSource(End.Token);
            loginTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                var token = loginTimeout.Token;
                var login = Login;
                await socket.ConnectAsync(login.Host, port, token).ConfigureAwait(false);
                stream = socket.GetStream();
                // can-fsd 先处理席位资格，再答 CAPS。一次写入后立即收取服务器的接受或拒绝。
                var opening = Encoding.UTF8.GetBytes($"#AA{login.Callsign}:SERVER:{login.RealName}:{login.Cid}:{password}:{login.Rating}:100\r\n" +
                    PositionPacket(Login) + $"\r\n$CQ{login.Callsign}:SERVER:CAPS\r\n");
                password = null;
                try { await stream.WriteAsync(opening, token).ConfigureAwait(false); }
                finally { Array.Clear(opening); }

                var pending = new List<string>();
                int pendingSize = 0;
                await foreach (var line in ReadLines(token).ConfigureAwait(false))
                {
                    if (Stopping) break;
                    if (!accepted)
                    {
                        if (line.StartsWith("$DI", StringComparison.Ordinal)) continue;
                        if (line.StartsWith("$ER", StringComparison.Ordinal)) { reason = ErrorMessage(line); break; }
                        if (line.StartsWith("$!!", StringComparison.Ordinal)) { reason = "服务器已终止连接"; break; }
                        if (!line.StartsWith($"$CRSERVER:{login.Callsign}:CAPS:", StringComparison.OrdinalIgnoreCase))
                        {
                            // 一个附近席位可同时产生 #AA 与 %，默认服务器上限 600 人。
                            // 按占用量设限，使整批首帧按收包顺序等待登录确认。
                            pendingSize += line.Length * sizeof(char) + 64;
                            if (pendingSize > 8 * 1024 * 1024) throw new InvalidDataException();
                            pending.Add(line);
                            continue;
                        }
                        loginTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
                        SecondaryAllowed = line.Split(':').Skip(3).Any(c => c.Equals("SECPOS=1", StringComparison.OrdinalIgnoreCase));
                        lock (Sync)
                        {
                            if (Stopping) break;
                            accepted = true;
                            state = CanFsdState.Connected;
                            status = "已连接";
                        }
                        StateChanged?.Invoke();
                        Ready.TrySetResult();
                        heartbeat = ReportPositionAsync(End.Token);
                        queries = RequestPlansAsync(End.Token);
                        if (feedPort.HasValue) snapshots = ReadTrackSnapshotsAsync(feedPort.Value, End.Token);
                        foreach (var earlier in pending) await HandleAsync(earlier, token).ConfigureAwait(false);
                        pending.Clear();
                        continue;
                    }
                    if (line.StartsWith("$!!", StringComparison.Ordinal)) { reason = "服务器已终止连接"; break; }
                    await HandleAsync(line, token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (IsTransportError(ex))
            {
                reason = ex is OperationCanceledException && !accepted ? "FSD 登录超时" : "FSD 网络连接中断，请检查服务器地址和网络。";
            }
            catch (InvalidDataException) { reason = "服务器发来了无效的 FSD 数据。"; }
            finally
            {
                End.Cancel();
                socket.Dispose();
                await Task.WhenAll(heartbeat, queries, snapshots).ConfigureAwait(false);
                lock (Sync)
                {
                    active = null;
                    state = CanFsdState.Disconnected;
                    status = Stopping ? "已断开" : reason;
                }
                try { StateChanged?.Invoke(); }
                finally
                {
                    Ready.TrySetResult();
                    finished.TrySetResult();
                }
            }
        }

        // can-fsd 的 Scanner 上限为 16 KiB。跨 TCP 分段累计，收到换行后统一解码。
        private async IAsyncEnumerable<string> ReadLines([EnumeratorCancellation] CancellationToken cancel)
        {
            var buffer = new byte[MaximumPacket];
            int used = 0;
            while (true)
            {
                int count = await stream.ReadAsync(buffer.AsMemory(used), cancel).ConfigureAwait(false);
                if (count == 0) yield break;
                int end = used + count, start = 0;
                for (int i = used; i < end; i++)
                {
                    if (buffer[i] != '\n') continue;
                    int length = i - start;
                    if (length > 0 && buffer[i - 1] == '\r') length--;
                    if (length > 0) yield return Encoding.UTF8.GetString(buffer, start, length);
                    start = i + 1;
                }
                used = end - start;
                if (used == MaximumPacket) throw new InvalidDataException();
                if (start > 0) Buffer.BlockCopy(buffer, start, buffer, 0, used);
            }
        }

        private string PositionPacket(CanFsdLogin p)
        {
            var frequencies = string.Join("&", Frequencies.Select(f => ((int)Math.Round(f * 1000) - 100000)
                .ToString("D5", System.Globalization.CultureInfo.InvariantCulture)));
            return FormattableString.Invariant($"%{p.Callsign}:{frequencies}:{p.Facility}:{p.Range}:{p.Rating}:{p.Latitude:F5}:{p.Longitude:F5}:0");
        }

        private async Task ReportPositionAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (await positionChanged.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false))
                        await Task.Delay(500, token).ConfigureAwait(false);
                    await SendAsync(PositionPacket(Login), token).ConfigureAwait(false);
                    if (SecondaryAllowed)
                    {
                        var secondary = Secondary;
                        for (int i = 0; i < secondary.Length; i++)
                            await SendAsync(FormattableString.Invariant(
                                $"'{Login.Callsign}:{i}:{secondary[i].Latitude:F5}:{secondary[i].Longitude:F5}"), token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (IsTransportError(ex)) { End.Cancel(); }
        }

        private async Task RequestPlansAsync(CancellationToken token)
        {
            try
            {
                await foreach (var callsign in planRequests.Reader.ReadAllAsync(token).ConfigureAwait(false))
                    if (knownPlans.TryUpdate(callsign, true, false))
                        await SendAsync($"$CQ{Login.Callsign}:SERVER:FP:{callsign}", token).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsTransportError(ex)) { End.Cancel(); }
        }
    }
}
