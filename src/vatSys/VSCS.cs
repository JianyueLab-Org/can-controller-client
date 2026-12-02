using System;
using System.Collections.Generic;
using System.Linq;

namespace vatsys;

// VSCS（语音通信控制系统）的数据模型，移植自 vatSys VSCSFrequency / VSCSLine / Audio 的 VSCS 部分。
// FSD 提供频率文字，语音和内话分别依赖 AFV 和 Mumble。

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

    public bool Receive
    {
        get => receive;
        set
        {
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
            transmit = value;
            TransmitChanged?.Invoke(this, EventArgs.Empty);
        }
    }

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

    public VSCSLineTypes Type { get; }
    public string Name { get; }
    public SectorsVolumes.Sector Sector { get; }
    public bool External { get; internal set; }

    /// <summary>对方管制员（vatSys NetworkATC）。未连线时没有线路，这里保留名字以便以后接入。</summary>
    public object ATCInfo { get; }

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
        var station = SectorsVolumes.Sectors.FirstOrDefault(s => string.Equals(s.Callsign, stationName, StringComparison.OrdinalIgnoreCase));
        if (Network.IsConnected && station != null && station.Frequency > 0)
        {
            AddVSCSFrequency(new VSCSFrequency(station.Callsign, station.Frequency));
            return;
        }
        Errors.Add(new Exception("无法加载频率，请检查网络连接及配置包中的台站呼号。"), "VSCS");
    }

    internal static void AddVSCSFrequency(VSCSFrequency freq)
    {
        lock (vscsLock)
        {
            if (vscsFrequencies.Any(f => f.Name == freq.Name)) return;
            if (vscsFrequencies.Count + 1 > MaxFrequencies)
            {
                Errors.Add(new Exception("Maximum number of frequencies " + MaxFrequencies), "VSCS");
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

    /// <summary>拨出（vatSys OutboundVSCSLine）：同名线路已打开时报错；未连接内话服务器时不能拨号。</summary>
    public static void Call(VSCSLine line)
    {
        if (line == null || !Mumble.IsConnected) return;
        if (line.State == VSCSLineStates.Outbound) return;
        if (VSCSLines.Any(l => l.Name == line.Name && (l.Type == VSCSLineTypes.Coldline || l.Type == VSCSLineTypes.Hotline) && l.State != VSCSLineStates.Closed))
        {
            Errors.Add(new Exception("Line to " + line.Name + " already open."), "VSCS");
            return;
        }
        line.State = VSCSLineStates.Outbound;
    }

    /// <summary>接听（vatSys OpenVSCSLine）。</summary>
    public static void Answer(VSCSLine line)
    {
        if (line == null || line.State == VSCSLineStates.Open) return;
        line.State = VSCSLineStates.Open;
        VSCSLinesChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>挂断（vatSys CloseVSCSLine）。</summary>
    public static void HangUp(VSCSLine line)
    {
        if (line == null || line.State == VSCSLineStates.Closed) return;
        line.State = VSCSLineStates.Closed;
        VSCSLinesChanged?.Invoke(null, EventArgs.Empty);
    }
}

/// <summary>语音服务器（AFV）连接状态。尚未实现，始终未连接。</summary>
public static partial class AFV
{
    public static bool IsConnected { get; internal set; }

    /// <summary>HF 静噪（vatSys 设置 HfSquelch）。</summary>
    public static bool UseHfSquelch { get; set; }
}

/// <summary>内话（vatSys 用 Mumble 做地对地电话）。尚未实现，始终未连接。</summary>
internal static class Mumble
{
    public static bool IsConnected => false;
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
