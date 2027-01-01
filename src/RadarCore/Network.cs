using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using RossCarlson.Vatsim.Network;

namespace vatsys;

public static partial class Network
{
    private const decimal NoFrequency = 199.998m;
    private static readonly Dictionary<string, NetworkATC> controllers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<RadioMessage> messages = new();
    private static bool initialized;
    private static decimal primaryMHz = NoFrequency;

    public static bool IsConnected => CanFsd.State == CanFsdState.Connected;
    public static bool IsOfficialServer => IsConnected;
    public static bool IsValidATC => ValidATC;
    public static NetworkFacility Facility => IsConnected && CanFsd.Current is { } login ? (NetworkFacility)login.Facility : NetworkFacility.OBS;
    /// <summary>以观察员（OBS）身份连线：只能看、收听、发私聊和管制员频道消息，不能做管制操作（用户要求）。未连线为 false。</summary>
    public static bool IsObserver => IsConnected && CanFsd.Current is { Facility: 0 };
    public const string ObserverMessage = CanFsd.ObserverMessage;
    public static string ControllerId => IsConnected ? CanFsd.Current?.Cid ?? "" : "";
    public static string ServerIP => CanFsd.Current?.Host ?? "";
    public static string[] ControllerInfo
    {
        get => (CanFsd.Current?.ControllerInfo ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        set => CanFsd.UpdateControllerInfo(string.Join("\n", value ?? Array.Empty<string>()));
    }
    public static decimal PrimaryMHz => primaryMHz;
    public static bool PrimaryFrequencySet => primaryMHz != NoFrequency;
    public static List<NetworkATC> GetOnlineATCs { get { lock (controllers) return controllers.Values.ToList(); } }
    /// <summary>该呼号是否为在线的管制席（观察员不算）。移交只能交给这样的席位（用户要求）。</summary>
    public static bool IsControllerOnline(string callsign)
    {
        if (string.IsNullOrEmpty(callsign)) return false;
        lock (controllers)
            return controllers.Values.Any(a => a.IsRealATC && string.Equals(a.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
    }
    /// <summary>测试用：直接加入 / 移除在线管制员。</summary>
    internal static void SetControllerOnline(NetworkATC atc, bool online)
    {
        lock (controllers)
        {
            if (online) controllers[atc.Callsign] = atc;
            else controllers.Remove(atc.Callsign);
        }
    }
    public static List<NetworkPilot> GetOnlinePilots => IsConnected
        ? Traffic.Tracks.Select(t => t.GetPilot()).Where(p => p != null).ToList() : new();
    public static List<RadioMessage> GetRadioMessages { get { lock (messages) return messages.ToList(); } }
    // 与 vatSys 相同：未连线时也返回对象（ValidATC / IsRealATC 为 false），ATOP、PACOTS 等插件直接读 Me.IsRealATC。
    public static NetworkATC Me => new NetworkATC
    {
        Callsign = Callsign, Facility = Facility, ValidATC = ValidATC, IsRealATC = IsRealATC, ATIS = ControllerInfo,
        Frequencies = Audio.VSCSFrequencies.Where(f => f.Transmit).Select(f => f.GetFSDFrequency()).DefaultIfEmpty(99998).ToArray(),
        RequestingBreak = RequestingBreak
    };

    public static event EventHandler Connected;
    public static event EventHandler Disconnected;
    public static event EventHandler ValidATCChanged;
    public static event EventHandler PrimaryFrequencyChanged;
    public static event EventHandler<ATCUpdateEventArgs> OnlineATCChanged;
    public static event EventHandler<GenericMessageEventArgs> PrivateMessagesChanged;
    public static event EventHandler<GenericMessageEventArgs> RadioTextReceived;

    public static void InitializeFsd()
    {
        if (initialized) return;
        initialized = true;
        InitializeTools();
        CanFsd.StateChanged += () =>
        {
            var state = CanFsd.State;
            var login = CanFsd.Current;
            MMI.HostInvoke(() => ApplyState(state, login));
        };
        CanFsd.ControllerUpdated += atc => MMI.HostInvoke(() =>
        {
            var updated = new NetworkATC
            {
                Callsign = atc.Callsign, Facility = (NetworkFacility)atc.Facility, ValidATC = true, IsRealATC = atc.Facility > 0,
                Frequencies = atc.Frequencies.Select(f => (int)(f * 1000) - 100000).ToArray()
            };
            updated.Position = new Coordinate(atc.Latitude, atc.Longitude);
            lock (controllers)
            {
                // 每次位置报文都换新对象，请求休息的状态要带过来
                if (controllers.TryGetValue(updated.Callsign, out var old)) updated.RequestingBreak = old.RequestingBreak;
                controllers[updated.Callsign] = updated;
            }
            OnlineATCChanged?.Invoke(null, new ATCUpdateEventArgs { UpdatedATC = updated });
        });
        CanFsd.ControllerRemoved += callsign => MMI.HostInvoke(() =>
        {
            lock (controllers) controllers.Remove(callsign);
            OnlineATCChanged?.Invoke(null, new ATCUpdateEventArgs());
        });
        CanFsd.TextReceived += (from, to, body) => MMI.HostInvoke(() => ReceiveText(from, to, body));
        CanFsd.TextSent += (to, body) => MMI.HostInvoke(() => StoreSent(to, body));
    }

    private static void ApplyState(CanFsdState state, CanFsdLogin login)
    {
        if (state == CanFsdState.Connecting) return;
        if (state == CanFsdState.Connected && login != null)
        {
            if (ValidATC) return;
            Callsign = login.Callsign;
            ValidATC = true;
            IsRealATC = login.Facility > 0;
            // 同 vatSys：上线时载入本台站频率，但不自动打开收发；主频率保持 199.998，直到在 VSCS 上点“发射”。
            if (FindStation(Callsign) is { } station)
                Audio.AddVSCSFrequency(new VSCSFrequency(station.Callsign, station.Frequency));
            RefreshPrimaryFrequency();
            Connected?.Invoke(null, EventArgs.Empty);
        }
        else
        {
            if (!ValidATC) return;
            Callsign = "";
            ValidATC = IsRealATC = false;
            lock (controllers) controllers.Clear();
            lock (messages) messages.Clear();
            foreach (var freq in Audio.VSCSFrequencies) Audio.RemoveFrequency(freq);
            RefreshPrimaryFrequency();
            Disconnected?.Invoke(null, EventArgs.Empty);
        }
        ValidATCChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// 台站频率（vatSys 由 AFV 按呼号查）：配置包里同呼号的扇区；没有时按“前缀 + 后缀”找同类扇区（ZBAA_X_APP → ZBAA_…_APP），
    /// 优先当前席位的扇区。
    /// </summary>
    public static SectorsVolumes.Sector FindStation(string callsign)
    {
        if (!Profile.Loaded || string.IsNullOrWhiteSpace(callsign)) return null;
        var candidates = (MMI.PrimePosition?.Sectors ?? Enumerable.Empty<SectorsVolumes.Sector>())
            .Concat(SectorsVolumes.Sectors).Where(s => s.Frequency > 0).ToList();
        var exact = candidates.FirstOrDefault(s => string.Equals(s.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        var parts = callsign.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        return candidates.FirstOrDefault(s => s.Callsign?.Split('_') is { Length: >= 2 } p &&
            string.Equals(p[0], parts[0], StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p[^1], parts[^1], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 本席主频率（MHz），与是否打开发射无关：连线后按登录呼号，未连线时按席位。
    /// 观察员、查不到频率的呼号和席位为 0（界面显示 199.998）。
    /// </summary>
    public static decimal StationFrequency(LogicalPositions.Position position)
    {
        if (IsConnected && !IsRealATC) return 0;
        var station = IsConnected ? FindStation(Callsign)
            : FindStation(position?.Name) ?? position?.Sectors.FirstOrDefault(s => s.Frequency > 0);
        return station == null ? 0 : station.Frequency / 1000000m;
    }

    internal static void RefreshPrimaryFrequency()
    {
        var frequencies = Audio.VSCSFrequencies.Where(f => f.Transmit).Select(f => (100000 + f.GetFSDFrequency()) / 1000m).ToArray();
        var value = frequencies.FirstOrDefault(NoFrequency);
        if (IsConnected) CanFsd.UpdateFrequencies(frequencies);
        if (primaryMHz == value) return;
        primaryMHz = value;
        PrimaryFrequencyChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void ReceiveText(string from, string to, string body)
    {
        if (ReceiveChat(from, to, body)) return;
        var tuned = Audio.VSCSFrequencies.Where(f => f.Transmit || f.Receive).Select(f => f.GetFSDFrequency()).ToHashSet();
        var received = to.Split('&').Select(s => int.TryParse(s.TrimStart('@'), out var code) ? code : -1).Where(tuned.Contains).ToList();
        if (received.Count > 0) StoreRadio(new RadioMessage { Address = from, Message = body, TimeStamp = DateTime.UtcNow, FSDFrequencies = received });
    }

    private static void StoreRadio(RadioMessage message)
    {
        lock (messages)
        {
            if (messages.Count >= 250) messages.RemoveAt(0);
            messages.Add(message);
        }
        RadioTextReceived?.Invoke(null, new GenericMessageEventArgs { Message = message });
    }

    public static async Task BroadcastAsync(string message)
    {
        var frequencies = Audio.VSCSFrequencies.Where(f => f.Transmit).Select(f => f.GetFSDFrequency()).Distinct().ToList();
        if (!IsConnected || frequencies.Count == 0) throw new InvalidOperationException("请先连接网络并选择发射频率。");
        var recipient = string.Join("&", frequencies.Select(f => "@" + f.ToString(CultureInfo.InvariantCulture)));
        await CanFsd.SendTextAsync(recipient, message);
        StoreRadio(new RadioMessage { Address = Callsign, Sent = true, Message = message, TimeStamp = DateTime.UtcNow, FSDFrequencies = frequencies });
    }

    public static async void SendRadioMessage(string message)
    {
        try { await BroadcastAsync(message); }
        catch (Exception) { Errors.Add(new Exception("频率文字发送失败。"), "FSD"); }
    }

    public partial class ATCUpdateEventArgs : EventArgs { public NetworkATC UpdatedATC; }
    public partial class GenericMessageEventArgs : EventArgs { public GenericMessage Message; }
}

public partial class NetworkATC
{
    public NetworkFacility Facility;
    public string Callsign = "";
    public bool ValidATC;
    public bool IsRealATC { get; internal set; }
    public int[] Frequencies { get; internal set; } = Array.Empty<int>();
    public string[] ATIS { get; internal set; } = Array.Empty<string>();
}

public partial class GenericMessage
{
    public string Address { get; internal set; } = "";
    public string Message { get; internal set; } = "";
    public bool Sent { get; internal set; }
    public DateTime TimeStamp { get; internal set; }
}

public partial class RadioMessage : GenericMessage
{
    public IList<int> FSDFrequencies { get; internal set; } = Array.Empty<int>();
}
