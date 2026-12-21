using System;
using System.Collections.Generic;
using System.Linq;

namespace vatsys;

/// <summary>
/// 宿主（CAN 客户端的语音模块，RadarClient/Voice）与 VSCS 数据之间的接口：语音模块把引擎的事件
/// （连接状态、收发、内话信令）写进 VSCS 数据，界面和插件照常读 Audio / VSCSFrequency / VSCSLine；
/// 本地的内话操作经 <see cref="Audio.LineRequested"/> 交给语音模块。
/// 所有方法都要在界面线程调用（与其余 VSCS 数据一样）。
/// </summary>
public static class VoiceHost
{
    private static bool initialized;

    /// <summary>语音连接状态变化（地空话音与内话可用性）。</summary>
    public static event EventHandler StateChanged;

    /// <summary>界面上显示的语音状态文字（引擎的 state 消息）。</summary>
    public static string StatusText { get; private set; } = "";

    /// <summary>挂上网络事件：在线管制员变化时重建内话线路表。只需调用一次。</summary>
    public static void Initialize()
    {
        if (initialized) return;
        initialized = true;
        Network.OnlineATCChanged += (_, _) => RefreshLines();
        Network.Connected += (_, _) => RefreshLines();
        Network.Disconnected += (_, _) => RefreshLines();
    }

    /// <summary>语音连上 / 断开。断开时所有内话线路关闭、接收指示熄灭。</summary>
    public static void SetConnected(bool connected, string status)
    {
        StatusText = status ?? "";
        if (AFV.IsConnected != connected || Mumble.IsConnected != connected)
        {
            AFV.IsConnected = connected;
            Mumble.IsConnected = connected;
            if (!connected)
            {
                foreach (var line in Audio.VSCSLines.Where(l => l.State != VSCSLineStates.Closed)) CloseLocally(line);
                foreach (var f in Audio.VSCSFrequencies) { f.Receiving = false; f.ReceivingCallsigns = Array.Empty<string>(); }
                Audio.Transmitting = false;
            }
            RefreshLines();
        }
        StateChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>只更新状态文字（重连中、权限提示等），不改连接状态。</summary>
    public static void SetStatus(string status)
    {
        StatusText = status ?? "";
        StateChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void SetTransmitting(bool active) => Audio.Transmitting = active;

    /// <summary>某频率（千赫）开始 / 停止收到话音。callsign 是说话人（引擎给的是 CAN ID）。</summary>
    public static void SetReceiving(int khz, bool active, string callsign)
    {
        foreach (var f in Audio.VSCSFrequencies.Where(f => (int)(f.Frequency / 1000) == khz))
        {
            f.ReceivingCallsigns = active && !string.IsNullOrEmpty(callsign) ? new[] { callsign } : Array.Empty<string>();
            f.Receiving = active && f.Receive;
        }
    }

    /// <summary>对方打来电话：找到（或新建）对方的线路并振铃；热线直接接通。</summary>
    public static VSCSLine IncomingCall(string callId, string cid, string callsign, bool hot)
    {
        var name = string.IsNullOrWhiteSpace(callsign) ? cid : callsign.Trim().ToUpperInvariant();
        var line = Audio.FindLine(name) ?? Audio.AddExternalLine(name);
        if (line.State != VSCSLineStates.Closed)
        {
            // 同一个人又打来一通（比如两边同时拨号）：后来的这通直接挂掉
            return null;
        }
        line.CallId = callId;
        line.Cid = cid ?? "";
        line.Hot = hot;
        line.State = VSCSLineStates.Inbound;
        Audio.RaiseLinesChanged();
        if (hot) Audio.Answer(line);
        return line;
    }

    /// <summary>记下线路对方的 CAN ID（语音模块从数据源查到的）。</summary>
    public static void SetLineCid(VSCSLine line, string cid)
    {
        if (line != null) line.Cid = cid ?? "";
    }

    /// <summary>对方接了我打出去的电话。</summary>
    public static void RemoteAnswered(string callId)
    {
        if (Audio.LineByCall(callId) is not { State: VSCSLineStates.Outbound } line) return;
        line.State = VSCSLineStates.Open;
        Audio.RaiseLinesChanged();
    }

    /// <summary>线路在对方那边断了（对方挂断、下线、本端重连、对方不在语音服务器上）。</summary>
    public static void RemoteHungUp(string callId)
    {
        if (Audio.LineByCall(callId) is { } line) CloseLocally(line);
    }

    private static void CloseLocally(VSCSLine line)
    {
        line.State = VSCSLineStates.Closed;
        line.CallId = null;
        line.Hot = false;
        Audio.RaiseLinesChanged();
    }

    /// <summary>
    /// 内话线路表：每个在线的正式管制席位（不含观察员、通播和自己）一条线路。已有的线路对象保留
    /// （界面和插件可能持有它）；对方下线时如果还在通话，挂断后移除。
    /// </summary>
    public static void RefreshLines()
    {
        var wanted = Network.IsConnected
            ? Network.GetOnlineATCs.Where(a => a.IsRealATC && !string.Equals(a.Callsign, Network.Callsign, StringComparison.OrdinalIgnoreCase)
                                                && !a.Callsign.EndsWith("_ATIS", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(a => a.Callsign.ToUpperInvariant(), a => (object)a)
            : new Dictionary<string, object>();
        Audio.SyncLines(wanted);
    }
}

public static partial class Audio
{
    internal static void RaiseLinesChanged() => VSCSLinesChanged?.Invoke(null, EventArgs.Empty);

    internal static VSCSLine FindLine(string name)
    {
        lock (vscsLock) return vscsLines.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    internal static VSCSLine LineByCall(string callId)
    {
        if (string.IsNullOrEmpty(callId)) return null;
        lock (vscsLock) return vscsLines.FirstOrDefault(l => l.CallId == callId);
    }

    /// <summary>不在在线列表里的人打进来（例如还没收到对方的 FSD 席位）：临时加一条外部线路。</summary>
    internal static VSCSLine AddExternalLine(string name)
    {
        var line = new VSCSLine(null, VSCSLineTypes.Coldline, name, externalline: true);
        lock (vscsLock) vscsLines.Add(line);
        return line;
    }

    /// <summary>按在线管制员重建线路表（键为大写呼号）。通话中的线路即使对方不在列表里也保留，直到挂断。</summary>
    internal static void SyncLines(Dictionary<string, object> wanted)
    {
        var changed = false;
        var closing = new List<VSCSLine>();
        lock (vscsLock)
        {
            foreach (var line in vscsLines.ToList())
            {
                if (wanted.TryGetValue(line.Name.ToUpperInvariant(), out var atc))
                {
                    line.ATCInfo = atc;
                    line.External = false;
                    continue;
                }
                if (line.State != VSCSLineStates.Closed && Mumble.IsConnected) continue;
                if (line.State != VSCSLineStates.Closed) closing.Add(line);
                vscsLines.Remove(line);
                changed = true;
            }
            foreach (var (name, atc) in wanted)
                if (!vscsLines.Any(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    vscsLines.Add(new VSCSLine(atc, VSCSLineTypes.Coldline, name));
                    changed = true;
                }
            vscsLines.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        }
        foreach (var line in closing) HangUp(line);
        if (changed) VSCSLinesChanged?.Invoke(null, EventArgs.Empty);
    }
}
