using System;
using System.Collections.Generic;
using System.Linq;

namespace vatsys;

// VSCS（语音通信控制系统）的数据模型，移植自 vatSys VSCSFrequency / VSCSLine / Audio 的 VSCS 部分。
// FSD 提供频率文字；语音（地空）和内话（地地）都由宿主的语音模块经 CAN 语音服务器实现，见 VoiceHost。

public enum VSCSLineStates { None, Open, Closed, Inbound, Outbound }

public enum VSCSLineTypes { None, Hotline, Coldline, MonitorIn, MonitorOut }

public sealed partial class VSCSFrequency
{
    private const uint FREQ_NONE = 199998000u;
    private const uint HF_UPPER_BOUND = 30000000u;

    public static readonly VSCSFrequency None = new(FREQ_NONE);

    private readonly List<string> textmessages = new();
    private bool receive;
    private bool receiving;
    private bool transmit;
    private uint frequency;

    public string Name { get; } = "";
    public string FriendlyName { get; } = "";

    public uint Frequency
    {
        get => frequency;
        internal set
        {
            frequency = value;
            IsHF = frequency < HF_UPPER_BOUND;
        }
    }

    public uint AliasFrequency { get; internal set; } = FREQ_NONE;
    public bool IsHF { get; private set; }
    public IList<string> TextMessages => textmessages.AsReadOnly();
    public IList<string> ReceivingCallsigns { get; internal set; } = Array.Empty<string>();

    public event EventHandler TransmitChanged;
    public event EventHandler ReceiveChanged;
    public event EventHandler ReceivingChanged;

    // 语音开关（CRC Voice Switch）的规则，所有界面共用：发射必然接收；关接收同时关发射；耦合只在发射时有效。
    public bool Receive
    {
        get => receive;
        set
        {
            if (!value && transmit) Transmit = false;
            receive = value;
            if (!receive) receiving = false;
            if (receive && IsHF && !AFV.UseHfSquelch) receiving = true;
            ReceiveChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool Transmit
    {
        get => transmit;
        set
        {
            if (Network.IsObserver) value = false; // 观察员只能收听
            transmit = value;
            if (value && !receive) Receive = true;
            if (!value && (crossCouple || crossCoupleAcross)) { crossCouple = crossCoupleAcross = false; SpeakerChanged?.Invoke(this, EventArgs.Empty); }
            TransmitChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool speaker, crossCouple, crossCoupleAcross;

    /// <summary>跨频率交叉耦合（CRC XCA）：打开时同时算作耦合（XC 也亮），须在发射。</summary>
    public bool CrossCoupleAcross
    {
        get => crossCoupleAcross;
        set
        {
            if (value && !transmit) Transmit = true;
            value &= transmit;
            crossCoupleAcross = value;
            if (value) crossCouple = true;
            SpeakerChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>声音走扬声器（否则走耳机），CRC SPKR。语音尚未接入，只保存选择。</summary>
    public bool Speaker
    {
        get => speaker;
        set { speaker = value; SpeakerChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>交叉耦合（CRC XC）：须在发射。</summary>
    public bool CrossCouple
    {
        get => crossCouple;
        set
        {
            if (value && !transmit) Transmit = true;
            value &= transmit;
            crossCouple = value;
            if (!value) crossCoupleAcross = false;
            SpeakerChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>扬声器或耦合变化。</summary>
    public event EventHandler SpeakerChanged;

    public bool Receiving
    {
        get => receiving;
        internal set
        {
            if (receiving == value) return;
            receiving = value;
            ReceivingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private VSCSFrequency(uint freq) => Frequency = freq;

    internal VSCSFrequency(string freqname, string freq) : this(freqname, Conversions.FrequencyToUInt(freq)) { }

    internal VSCSFrequency(string freqname, string freq, string aliasFreq)
        : this(freqname, Conversions.FrequencyToUInt(freq), Conversions.FrequencyToUInt(aliasFreq)) { }

    internal VSCSFrequency(string freqname, uint freq) : this(freqname, freq, FREQ_NONE) { }

    internal VSCSFrequency(string freqname, uint freq, uint aliasFreq)
    {
        if (freqname.Trim().Length < 1) throw new Exception("No frequency name entered.");
        Name = freqname;
        Frequency = Conversions.Normalize25KhzFrequency(freq);
        AliasFrequency = Conversions.Normalize25KhzFrequency(aliasFreq);
        var sector = SectorsVolumes.Sectors.FirstOrDefault(s => s.Callsign == freqname && (s.Frequency == Frequency || s.Frequency == AliasFrequency));
        if (sector != null) FriendlyName = sector.FullName;
    }

    public int GetFSDFrequency() =>
        Conversions.VSCSFrequencyToFSDFrequency(AliasFrequency != FREQ_NONE ? AliasFrequency : Frequency);
}

public sealed partial class VSCSLine
{
    private VSCSLineStates state = VSCSLineStates.Closed;

    public VSCSLineTypes Type { get; internal set; }
    public string Name { get; }
    public SectorsVolumes.Sector Sector { get; }
    public bool External { get; internal set; }

    /// <summary>对方管制员（vatSys NetworkATC）。对方打进来、但不在在线列表里时为 null。</summary>
    public object ATCInfo { get; internal set; }

    /// <summary>当前这通电话的编号（没有通话时为 null），由主叫生成，两端一致。</summary>
    public string CallId { get; internal set; }

    /// <summary>当前这通电话是不是热线（OVR，对方自动接通）；冷线（IA）要对方接听。</summary>
    public bool Hot { get; internal set; }

    /// <summary>对方的 CAN ID（语音服务器上的用户名），宿主查到后填。</summary>
    public string Cid { get; internal set; } = "";

    public event EventHandler StateChanged;

    public VSCSLineStates State
    {
        get => state;
        internal set
        {
            state = value;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal VSCSLine(object controller, VSCSLineTypes linetype, string linename, bool externalline = false)
    {
        ATCInfo = controller;
        Type = linetype;
        Name = linename;
        Sector = SectorsVolumes.Sectors.FirstOrDefault(s => s.Callsign.ToUpperInvariant() == linename);
        External = externalline;
    }
}

/// <summary>语音状态（vatSys Audio 的 VSCS 部分）。</summary>
public static partial class Audio
{
    private const int MaxFrequencies = 8;

    private static readonly object vscsLock = new();
    private static readonly List<VSCSFrequency> vscsFrequencies = new();
    private static readonly List<VSCSLine> vscsLines = new();
    private static bool tonesToSpeaker;
    private static bool allToSpeaker;
    private static bool groupFrequencies;
    private static bool transmitting;
    private static bool muteInput;

    public static event EventHandler VSCSFrequenciesChanged;
    public static event EventHandler VSCSLinesChanged;
    public static event EventHandler TransmittingChanged;
    public static event EventHandler MuteInputChanged;
    public static event EventHandler FrequencyErrorStateChanged;

    public static IList<VSCSLine> VSCSLines
    {
        get { lock (vscsLock) return vscsLines.ToList().AsReadOnly(); }
    }

    public static IList<VSCSFrequency> VSCSFrequencies
    {
        get { lock (vscsLock) return vscsFrequencies.ToList().AsReadOnly(); }
    }

    /// <summary>当前席位的 ATIS 频率（监听 ATIS 用）；未连线时为空。</summary>
    public static VSCSFrequency VSCSATISMonitor { get; internal set; }

    public static bool VSCSTonesToSpeaker
    {
        get => tonesToSpeaker;
        set => tonesToSpeaker = value;
    }

    public static bool VSCSAllToSpeaker
    {
        get => allToSpeaker;
        set => allToSpeaker = value;
    }

    /// <summary>合并频率（仅正式管制员可用）。</summary>
    public static bool GroupFrequencies
    {
        get => groupFrequencies;
        set => groupFrequencies = value;
    }

    /// <summary>正在发射（按下 PTT）。</summary>
    public static bool Transmitting
    {
        get => transmitting;
        internal set
        {
            if (transmitting == value) return;
            transmitting = value;
            TransmittingChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    public static bool MuteInput
    {
        get => muteInput;
        set
        {
            if (muteInput == value) return;
            muteInput = value;
            MuteInputChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    // ---------- 频率 ----------

    /// <summary>FSD 文字席位使用配置包定义的扇区频率。</summary>
    public static void LoadFrequency(string stationName, bool searchGroup)
    {
        if (!TryLoadFrequency(stationName, "", out var error)) Errors.Add(new Exception(error), "语音");
    }

    /// <summary>
    /// 加频率：先找配置包里同呼号的台站，再找在线管制员（用他的主频率）；都没有时用自定义频率（118.000~136.990）。
    /// 填了自定义频率时以它为准（名称仍为输入的呼号）。须已连线 FSD。
    /// </summary>
    public static bool TryLoadFrequency(string stationName, string customFrequency, out string error)
    {
        error = "";
        var name = (stationName ?? "").Trim().ToUpperInvariant();
        var custom = (customFrequency ?? "").Trim();
        if (!Network.IsConnected) { error = "尚未连接网络。"; return false; }
        if (name.Length == 0 && custom.Length == 0) { error = "请输入席位呼号或频率。"; return false; }
        uint hz = 0;
        if (custom.Length > 0)
        {
            if (!TryParseVhf(custom, out hz)) { error = "频率无效，应为 118.000~136.990。"; return false; }
            if (name.Length == 0) name = Conversions.FrequencyToString(hz);
        }
        else if (SectorsVolumes.Sectors.FirstOrDefault(s => string.Equals(s.Callsign, name, StringComparison.OrdinalIgnoreCase) && s.Frequency > 0) is { } station)
            hz = station.Frequency;
        else if (Network.GetOnlineATCs.FirstOrDefault(a => string.Equals(a.Callsign, name, StringComparison.OrdinalIgnoreCase)) is { } atc &&
                 atc.Frequencies.FirstOrDefault(f => f is > 0 and < 99998) is var fsd && fsd > 0)
            hz = (uint)(100000 + fsd) * 1000u;
        else { error = $"找不到席位 {name}，请填写频率。"; return false; }
        lock (vscsLock)
        {
            if (vscsFrequencies.Any(f => f.Name == name)) { error = $"{name} 已在频率列表里。"; return false; }
        }
        AddVSCSFrequency(new VSCSFrequency(name, hz));
        return true;
    }

    /// <summary>解析 VHF 航空频率（MHz，如 118.1、121.725）。</summary>
    public static bool TryParseVhf(string text, out uint hz)
    {
        hz = 0;
        if (!decimal.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var mhz) || mhz < 118m || mhz > 136.99m) return false;
        hz = (uint)Math.Round(mhz * 1000000m);
        return true;
    }

    /// <summary>把刚移除的频率放回（VSCS 修改频率失败时用）。</summary>
    public static void RestoreFrequency(VSCSFrequency freq) => AddVSCSFrequency(freq);

    internal static void AddVSCSFrequency(VSCSFrequency freq)
    {
        lock (vscsLock)
        {
            if (vscsFrequencies.Any(f => f.Name == freq.Name)) return;
            if (vscsFrequencies.Count + 1 > MaxFrequencies)
            {
                Errors.Add(new Exception($"最多只能有 {MaxFrequencies} 个频率"), "语音");
                return;
            }
            vscsFrequencies.Add(freq);
            freq.TransmitChanged += OnTransmitSelectionChanged;
        }
        VSCSFrequenciesChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void RemoveFrequency(VSCSFrequency freq)
    {
        if (freq == null) return;
        freq.Transmit = false;
        freq.Receive = false;
        lock (vscsLock) vscsFrequencies.Remove(freq);
        freq.TransmitChanged -= OnTransmitSelectionChanged;
        VSCSFrequenciesChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void OnTransmitSelectionChanged(object sender, EventArgs e) => Network.RefreshPrimaryFrequency();

    internal static void RaiseFrequencyErrorStateChanged() => FrequencyErrorStateChanged?.Invoke(null, EventArgs.Empty);

    // ---------- 内话线路 ----------

    /// <summary>拨出（vatSys OutboundVSCSLine）按线路自身类型：热线直接接通，冷线等对方接听。</summary>
    public static void Call(VSCSLine line) => Call(line, line?.Type == VSCSLineTypes.Hotline);

    /// <summary>
    /// 拨出：hot 为热线（FAA 语音交换的 OVR，对方自动接通），否则冷线（IA，对方振铃接听）。
    /// 同一线路已经在通话时不重拨；未连接语音时不能拨号。
    /// </summary>
    public static void Call(VSCSLine line, bool hot)
    {
        if (line == null || !Mumble.IsConnected || Network.IsObserver) return;
        if (line.State != VSCSLineStates.Closed) return;
        line.CallId = Guid.NewGuid().ToString("N")[..16];
        line.Hot = hot;
        line.State = VSCSLineStates.Outbound;
        VSCSLinesChanged?.Invoke(null, EventArgs.Empty);
        LineRequested?.Invoke(line, "call");
    }

    /// <summary>接听来电（vatSys OpenVSCSLine）。</summary>
    public static void Answer(VSCSLine line)
    {
        if (line == null || line.State != VSCSLineStates.Inbound) return;
        line.State = VSCSLineStates.Open;
        VSCSLinesChanged?.Invoke(null, EventArgs.Empty);
        LineRequested?.Invoke(line, "answer");
    }

    /// <summary>挂断 / 拒接 / 取消（vatSys CloseVSCSLine）。</summary>
    public static void HangUp(VSCSLine line)
    {
        if (line == null || line.State == VSCSLineStates.Closed) return;
        line.State = VSCSLineStates.Closed;
        VSCSLinesChanged?.Invoke(null, EventArgs.Empty);
        if (line.CallId != null) LineRequested?.Invoke(line, "hangup");
        line.CallId = null;
        line.Hot = false;
    }

    /// <summary>宿主的语音模块执行内话操作：call / answer / hangup（线路状态已经改好）。</summary>
    public static event Action<VSCSLine, string> LineRequested;
}

/// <summary>语音服务器（地空话音）连接状态，由宿主的语音模块经 VoiceHost 设置。</summary>
public static partial class AFV
{
    public static bool IsConnected { get; internal set; }

    /// <summary>HF 静噪（vatSys 设置 HfSquelch）。</summary>
    public static bool UseHfSquelch { get; set; }
}

/// <summary>内话（地对地电话）是否可用：和地空话音同一条语音连接，由 VoiceHost 设置。</summary>
internal static class Mumble
{
    public static bool IsConnected { get; internal set; }
}

/// <summary>网络状态中 VSCS 用到的部分。尚未连接网络。</summary>
public static partial class Network
{
    /// <summary>以有效管制员身份连线（可以发射、发送文字）。</summary>
    public static bool ValidATC { get; internal set; }

    /// <summary>以正式管制员（非观察员）身份连线，可使用“合并频率”。</summary>
    public static bool IsRealATC { get; internal set; }

    public static string Callsign { get; internal set; } = "";
}
