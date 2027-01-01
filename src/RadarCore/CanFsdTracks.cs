using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace vatsys;

public enum CanTrackAction { Assume, Offer, Accept, Cancel, Refuse, Release, Acknowledged }
public sealed record CanTrackChange(CanTrackAction Action, string Aircraft, string Controller, string Peer);
public sealed record CanTrackSnapshot(string Aircraft, string Owner, string Peer, string Status);

public static partial class CanFsd
{
    public static event Action<CanTrackChange> TrackChanged;
    public static event Action<IReadOnlyList<CanTrackSnapshot>> TracksSnapshot;

    /// <summary>
    /// 公开航迹快照的地址。正式网络的各条线路是同一台 can-fsd，它的 HTTP 端口只对本机开放，
    /// 对外是 data.ceruleanavi.net；其他服务器读自己的 20350 端口。
    /// </summary>
    internal static Uri TrackFeed(string host) =>
        host.Equals("fsd.ceruleanavi.net", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".fsd.ceruleanavi.net", StringComparison.OrdinalIgnoreCase)
            ? new Uri("https://data.ceruleanavi.net/v1/data.json")
            : new UriBuilder(Uri.UriSchemeHttp, host, 20350, "/v1/data.json").Uri;

    public static Task SendTrackAsync(CanTrackAction action, string aircraft, string peer = "")
    {
        if (!ValidCallsign(aircraft)) throw new ArgumentException("航班呼号无效。");
        if (action is CanTrackAction.Offer or CanTrackAction.Accept or CanTrackAction.Cancel or CanTrackAction.Refuse &&
            !ValidCallsign(peer)) throw new ArgumentException("对方席位呼号无效。");
        var session = ConnectedController();
        return session.TrackCommandAsync(new(action, aircraft, session.Login.Callsign, peer ?? ""));
    }

    private sealed partial class Session
    {
        private readonly SemaphoreSlim commands = new(1);
        private readonly object trackLock = new();
        private readonly Dictionary<string, long> updatedTracks = new();
        private long trackVersion;
        private PendingTrack pendingTrack;
        private static readonly HttpClient FeedClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 16 * 1024 * 1024 };

        private sealed class PendingTrack(Action success)
        {
            public readonly string Tag = Guid.NewGuid().ToString("N");
            public readonly Action Success = success;
            public readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public bool Started;
            public string Error;
        }

        public async Task TrackCommandAsync(CanTrackChange change)
        {
            try
            {
                await commands.WaitAsync(End.Token).ConfigureAwait(false);
                try
                {
                    string local = Login.Callsign, plane = change.Aircraft, peer = change.Peer;
                    if (Stopping) throw new InvalidOperationException("正在断开 FSD。");
                    if (change.Action == CanTrackAction.Accept)
                    {
                        // HA 必须先被服务端接受。HT 才真正转移所有权。
                        await TrackStepAsync($"$HA{local}:{peer}:{plane}", change with { Action = CanTrackAction.Acknowledged }).ConfigureAwait(false);
                    }
                    string packet = change.Action switch
                    {
                        CanTrackAction.Assume => $"$CQ{local}:@94835:IT:{plane}",
                        CanTrackAction.Offer => $"$HO{local}:{peer}:{plane}",
                        CanTrackAction.Accept => $"$CQ{local}:@94835:HT:{plane}:{peer}",
                        CanTrackAction.Cancel or CanTrackAction.Refuse => $"#PC{local}:{peer}:CCP:HC:{plane}",
                        CanTrackAction.Release => $"$CQ{local}:@94835:DR:{plane}",
                        _ => throw new ArgumentException("不支持此移交操作。")
                    };
                    await TrackStepAsync(packet, change).ConfigureAwait(false);
                }
                finally { commands.Release(); }
            }
            catch (Exception ex) when (IsTransportError(ex)) { throw new InvalidOperationException("网络已中断，无法确认航迹操作。", ex); }
            catch (TimeoutException ex) { throw new InvalidOperationException("服务器未确认航迹操作。", ex); }
        }

        private Task TrackStepAsync(string packet, CanTrackChange change) =>
            ConfirmedStepAsync(packet, 1, () => NotifyTrack(change));

        /// <summary>
        /// 发送一条或多条报文并等服务器确认：前后各一个 SERVER ping，中间出现发给本席的 $ER 即为拒绝。
        /// can-fsd 拒绝时不转发，所以只有成功的修改会被其他席位看到。
        /// </summary>
        private async Task ConfirmedStepAsync(string packet, int packetCount, Action success)
        {
            var request = new PendingTrack(success);
            lock (trackLock) pendingTrack = request;
            try
            {
                // can-fsd 串行处理同一连接的报文，成功只转发给其他管制席。两次 SERVER ping
                // 将这个操作的拒绝和其他异步查询错误区分开；三条一起写，避免其他写入穿插。
                string ping = $"$PI{Login.Callsign}:SERVER:{request.Tag}";
                await SendAsync(ping + "b\r\n" + packet + "\r\n" + ping + "e", End.Token, packetCount: packetCount + 2).ConfigureAwait(false);
                await request.Done.Task.WaitAsync(TimeSpan.FromSeconds(8), End.Token).ConfigureAwait(false);
            }
            finally { lock (trackLock) pendingTrack = null; }
        }

        private bool HandleTrackPacket(string line)
        {
            if (line.StartsWith("$POSERVER:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("$ER", StringComparison.Ordinal))
            {
                lock (trackLock)
                {
                    var request = pendingTrack;
                    if (request == null) return false;
                    if (line.StartsWith("$ER", StringComparison.Ordinal))
                    {
                        if (!request.Started || !line.StartsWith($"$ERserver:{Login.Callsign}:", StringComparison.OrdinalIgnoreCase)) return false;
                        request.Error = ErrorMessage(line);
                        return true;
                    }
                    string key = $"$POSERVER:{Login.Callsign}:{request.Tag}";
                    if (line == key + "b") { request.Started = true; return true; }
                    if (line != key + "e" || !request.Started) return false;
                    request.Started = false;
                    if (request.Error != null) request.Done.TrySetException(new InvalidOperationException(request.Error));
                    else if (Stopping || End.IsCancellationRequested) request.Done.TrySetCanceled();
                    else
                    {
                        request.Success?.Invoke();
                        request.Done.TrySetResult();
                    }
                    return true;
                }
            }
            if (HandleLabelPacket(line)) return true;
            if (!(line.StartsWith("$HO", StringComparison.Ordinal) || line.StartsWith("$HA", StringComparison.Ordinal) ||
                line.StartsWith("$CQ", StringComparison.Ordinal) || line.StartsWith("#PC", StringComparison.Ordinal))) return false;
            var f = line[3..].Split(':');
            if (f.Length < 3 || !ValidCallsign(f[0])) return false;
            var action = line[..3] switch
            {
                "$HO" when f[1] == Login.Callsign => new CanTrackChange(CanTrackAction.Offer, f[2], f[0], f[1]),
                "$HA" when f[1] == Login.Callsign => new CanTrackChange(CanTrackAction.Acknowledged, f[2], f[0], f[1]),
                "#PC" when f.Length >= 5 && f[1] == Login.Callsign && f[2] == "CCP" && f[3] == "HC" =>
                    new CanTrackChange(CanTrackAction.Cancel, f[4], f[0], f[1]),
                "$CQ" when f.Length >= 4 && f[1] == "@94835" => f[2] switch
                {
                    "IT" => new CanTrackChange(CanTrackAction.Assume, f[3], f[0], ""),
                    "DR" => new CanTrackChange(CanTrackAction.Release, f[3], f[0], ""),
                    "HT" => new CanTrackChange(CanTrackAction.Accept, f[3], f[0], f.Length >= 5 ? f[4] : ""),
                    _ => null
                },
                _ => null
            };
            if (action == null || !ValidCallsign(action.Aircraft)) return false;
            lock (trackLock) NotifyTrack(action);
            return true;
        }

        private void NotifyTrack(CanTrackChange change)
        {
            updatedTracks[change.Aircraft] = ++trackVersion;
            TrackChanged?.Invoke(change);
        }

        private async Task ReadTrackSnapshotsAsync(Uri uri, CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    long version;
                    lock (trackLock) { version = trackVersion; updatedTracks.Clear(); }
                    try
                    {
                        // 仅用同一服务器的公开跟踪数据，无账号、令牌、Cookie 或重定向。
                        using var response = await FeedClient.GetAsync(uri, token).ConfigureAwait(false);
                        if (response.IsSuccessStatusCode)
                        {
                            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
                            PublishSnapshot(document.RootElement, version, token);
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { }
                    await Task.Delay(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        private void PublishSnapshot(JsonElement root, long version, CancellationToken token)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("pilots", out var pilots) ||
                pilots.ValueKind != JsonValueKind.Array) return;
            var list = new List<CanTrackSnapshot>();
            foreach (var pilot in pilots.EnumerateArray())
            {
                string plane = StringField(pilot, "callsign");
                if (!ValidCallsign(plane)) continue;
                pilot.TryGetProperty("track", out var track);
                string owner = StringField(track, "owner"), peer = StringField(track, "handoff_peer");
                if (owner.Length == 0) owner = StringField(pilot, "tracked_by");
                if (owner.Length > 0 && !ValidCallsign(owner) || peer.Length > 0 && !ValidCallsign(peer)) continue;
                list.Add(new CanTrackSnapshot(plane, owner, peer, StringField(track, "status")));
            }
            lock (trackLock)
            {
                if (Stopping || token.IsCancellationRequested) return;
                list.RemoveAll(t => updatedTracks.TryGetValue(t.Aircraft, out var newer) && newer > version);
                TracksSnapshot?.Invoke(list);
            }
        }

        private static string StringField(JsonElement o, string key) => o.ValueKind == JsonValueKind.Object &&
            o.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : "";
    }
}
