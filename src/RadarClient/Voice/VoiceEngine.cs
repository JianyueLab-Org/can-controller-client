using System.Text.Json;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Voice;

/// <summary>
/// 语音（地空话音 + 内话），照 can-audio-client 的 MainWindowViewModel.Backend：界面、设置、PTT、电台栈规则在 C#，
/// 语音引擎（can-audio 的 controller/bridge.py）只照做。
/// <list type="bullet">
/// <item>FSD 上线后（设置里“上线时自动连接语音”）用同一个 CID 和密码连语音服务器，FSD 断开时一起断开。</item>
/// <item>频率：语音开关 / Landline 共用的 VSCSFrequency（RX / TX / XC）编成 sync 计划；观察员不能发射。</item>
/// <item>内话只在高级面板（Landline）可用；选简易面板（语音开关）时来电自动拒接、PTT3 / PTT4 不发。</item>
/// <item>PTT1 / PTT2 发地空（有接通的内话时发内话，同 FAA 语音交换：通话中手柄 PTT 归内话），PTT3 / PTT4 总是发内话。</item>
/// <item>内话：Audio.LineRequested → line 命令；引擎的 line 事件 → VoiceHost。对方的 CID 从数据源按呼号查。</item>
/// <item>距离静音：每 15 秒读数据源，把超出收听范围的 CID 发给引擎（range_audio）。</item>
/// </list>
/// 所有公开方法和事件都在界面线程。
/// </summary>
public sealed class VoiceEngine
{
    public static VoiceEngine Instance { get; } = new();

    private readonly VoiceBridge _bridge = new();
    private readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _feedTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly HashSet<VSCSFrequency> _watched = new();
    private readonly Dictionary<string, string> _cidByCallsign = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _callsignByCid = new();
    private bool _initialized, _refreshing, _rangeSending;
    private string? _cid, _password;
    private DateTime _lastFeed = DateTime.MinValue;
    private Dictionary<string, bool>? _lastPolicy;
    private bool _radioKey, _lineKey;
    private string? _pttTarget;

    public VoiceSettings Settings { get; private set; } = VoiceSettings.Load();
    public bool IsConnected { get; private set; }
    public bool IsConnecting { get; private set; }

    /// <summary>传输方式（UDP / TCP）与延迟，来自引擎每秒的 connection 事件。</summary>
    public string Transport { get; private set; } = "";
    public int? LatencyMs { get; private set; }

    /// <summary>连接状态、传输信息变化。</summary>
    public event Action? Changed;

    /// <summary>麦克风校准事件（设置窗口用）。</summary>
    public event Action<JsonElement>? Calibration;

    public static bool Available => VoiceBridge.Available;

    /// <summary>内话只在高级面板（Landline）里用；简易面板（语音开关）没有内话。</summary>
    public static bool IntercomEnabled => ClientSettings.Current.AdvancedVoicePanel;

    /// <summary>按呼号查对方的 CAN ID（来自最近一次数据源），查不到为空。</summary>
    public string CidOf(string callsign) => _cidByCallsign.GetValueOrDefault(callsign, "");

    /// <summary>切换了语音面板：改成简易面板时挂断所有内话。</summary>
    public void OnPanelChanged()
    {
        if (IntercomEnabled) return;
        foreach (var line in Audio.VSCSLines.Where(l => l.State != VSCSLineStates.Closed)) Audio.HangUp(line);
        SetPtt(false, false);
    }

    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        VoiceHost.Initialize();
        _bridge.Message += msg => Dispatcher.UIThread.Post(() => Handle(msg));
        _syncTimer.Tick += async (_, _) => { _syncTimer.Stop(); await SyncAsync(); };
        _feedTimer.Tick += async (_, _) => await RefreshFeedAsync();
        Network.Connected += (_, _) => { if (Settings.AutoConnect) _ = ConnectAsync(); };
        Network.Disconnected += (_, _) => _ = DisconnectAsync();
        Network.ValidATCChanged += (_, _) => QueueSync();
        Network.PrimaryFrequencyChanged += (_, _) => QueueSync();
        Audio.VSCSFrequenciesChanged += (_, _) => { WatchFrequencies(); QueueSync(); };
        Audio.LineRequested += (line, op) => _ = LineAsync(line, op);
        Audio.MuteInputChanged += (_, _) => Dispatcher.UIThread.Post(() => SetPtt(true, _radioKey));
        WatchFrequencies();
        if (!Available) VoiceHost.SetStatus("找不到语音引擎（Voice/can-voice），语音不可用");
    }

    /// <summary>连接窗口登录 FSD 时交来的凭据（启动时登录的 CID 和密码），只在内存里，用来连语音服务器。</summary>
    public void SetCredentials(string cid, string password)
    {
        _cid = cid.Trim();
        _password = password;
        Account.Privacy.Protect(_cid, _password);
    }

    // ---------- 连接 ----------

    public async Task ConnectAsync()
    {
        if (IsConnected || IsConnecting) return;
        // 多开只共享 FSD：同一账号不能连两次语音，话音都走主进程
        if (CanFsd.IsLinked) { VoiceHost.SetStatus("语音由直接连线的那个客户端负责，请在那边收发"); return; }
        if (!Network.IsConnected) { VoiceHost.SetStatus("请先连线 FSD，语音用同一个 CAN 账号"); return; }
        if (string.IsNullOrEmpty(_cid) || string.IsNullOrEmpty(_password)) { VoiceHost.SetStatus("没有本次登录的账号，请重新连线"); return; }
        if (!Available) { VoiceHost.SetStatus("找不到语音引擎（Voice/can-voice），语音不可用"); return; }
        IsConnecting = true;
        Changed?.Invoke();
        try
        {
            var server = Settings.ServerHost.Length > 0
                ? new VoiceServer("", Settings.ServerHost, Settings.ServerPort)
                : (await VoiceDirectory.FetchServersAsync())[0];
            VoiceLog.Info($"连接语音服务器 {server.Host}:{server.Port}（{Settings.IpFamily}）");
            VoiceHost.SetStatus($"正在连接语音服务器 {server.Host} …");
            var devices = AudioDevices.Parse(await _bridge.SendAsync("devices"));
            var result = await _bridge.SendAsync("connect", new
            {
                host = server.Host, port = server.Port, cid = _cid, password = _password,
                input = devices.Input(Settings.InputDevice), output = devices.Output(OutputDevice),
                ip_family = Settings.IpFamily
            });
            if (result.ValueKind != JsonValueKind.True) return; // 原因走 state 事件
            IsConnected = true;
            await ApplyAudioAsync(devices);
            await SyncAsync();
            _feedTimer.Start();
            await RefreshFeedAsync();
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or FileNotFoundException or ObjectDisposedException
                                       or System.ComponentModel.Win32Exception)
        {
            VoiceLog.Error("语音连接失败", ex);
            VoiceHost.SetConnected(false, "语音连接失败：" + ex.Message);
        }
        finally
        {
            IsConnecting = false;
            Changed?.Invoke();
        }
    }

    public async Task DisconnectAsync()
    {
        _feedTimer.Stop();
        _lastPolicy = null;
        _radioKey = _lineKey = false;
        _pttTarget = null;
        if (!IsConnected && !IsConnecting) return;
        IsConnected = false;
        try { await _bridge.SendAsync("disconnect", timeout: TimeSpan.FromSeconds(10)); }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException) { }
        VoiceHost.SetConnected(false, "语音已断开");
        Changed?.Invoke();
    }

    public async Task ShutdownAsync()
    {
        try { await DisconnectAsync(); }
        finally
        {
            try { await _bridge.SendAsync("quit", timeout: TimeSpan.FromSeconds(3)); }
            catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or FileNotFoundException) { }
            await _bridge.DisposeAsync();
        }
    }

    private string? OutputDevice => Audio.VSCSAllToSpeaker && !string.IsNullOrEmpty(Settings.SpeakerDevice)
        ? Settings.SpeakerDevice : Settings.HeadsetDevice;

    // ---------- 设置 ----------

    /// <summary>设备表（设置窗口用）；引擎没起来时会先启动它。</summary>
    public async Task<AudioDevices> DevicesAsync() => AudioDevices.Parse(await _bridge.SendAsync("devices"));

    public async Task SaveSettingsAsync(VoiceSettings settings)
    {
        Settings = settings;
        settings.Save();
        if (IsConnected) await ApplyAudioAsync();
    }

    /// <summary>耳机 / 扬声器切换（VSCS 的“扬声器”）后重新选输出设备。</summary>
    public Task ApplyOutputAsync() => IsConnected ? ApplyAudioAsync() : Task.CompletedTask;

    private async Task ApplyAudioAsync(AudioDevices? devices = null)
    {
        if (!IsConnected) return;
        try
        {
            devices ??= await DevicesAsync();
            await _bridge.SendAsync("audio", new
            {
                mic = VoiceSettings.Percent(Settings.InputVolumeDb),
                baseline = Settings.BaselineFor(devices.InputName(Settings.InputDevice), Settings.Denoise) ?? 0,
                speaker = VoiceSettings.Percent(Settings.OutputVolumeDb),
                denoise = Settings.Denoise,
                line = Settings.LineVolume,
                input = devices.Input(Settings.InputDevice),
                output = devices.Output(OutputDevice)
            });
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
            VoiceLog.Error("应用音频设置失败", ex);
        }
    }

    public Task CalibrateAsync(string? inputDevice, bool denoise, AudioDevices devices) =>
        _bridge.SendAsync("calibrate", new { input = devices.Input(inputDevice), denoise });

    public Task CancelCalibrationAsync() => _bridge.SendAsync("calibrate_cancel", timeout: TimeSpan.FromSeconds(5));

    // ---------- 频率 ----------

    private void WatchFrequencies()
    {
        var current = Audio.VSCSFrequencies.ToHashSet();
        foreach (var f in _watched.Where(f => !current.Contains(f)).ToList())
        {
            f.ReceiveChanged -= OnFrequencyChanged;
            f.TransmitChanged -= OnFrequencyChanged;
            f.SpeakerChanged -= OnFrequencyChanged;
            _watched.Remove(f);
        }
        foreach (var f in current.Where(_watched.Add))
        {
            f.ReceiveChanged += OnFrequencyChanged;
            f.TransmitChanged += OnFrequencyChanged;
            f.SpeakerChanged += OnFrequencyChanged;
        }
    }

    private void OnFrequencyChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(QueueSync);

    private void QueueSync()
    {
        if (!IsConnected) return;
        _syncTimer.Stop();
        _syncTimer.Start();
    }

    /// <summary>地空频率（千赫），只认 118.000–136.990 的甚高频。</summary>
    private static int? Khz(VSCSFrequency f)
    {
        var khz = (int)(f.Frequency / 1000);
        return khz is >= 118000 and < 137000 ? khz : null;
    }

    /// <summary>编 sync 计划（协议见 can-audio controller/README.md）。只有正式管制席位能发射。</summary>
    internal static object BuildPlan(IEnumerable<VSCSFrequency> frequencies, bool transmitAllowed, decimal primaryMHz)
    {
        var list = frequencies.Select(f => (f, khz: Khz(f))).Where(p => p.khz is not null).ToList();
        int[] Pick(Func<VSCSFrequency, bool> filter) => list.Where(p => filter(p.f)).Select(p => p.khz!.Value).Distinct().Order().ToArray();
        var rx = Pick(f => f.Receive || f.Transmit);
        var tx = transmitAllowed ? Pick(f => f.Transmit) : [];
        var xc = transmitAllowed ? Pick(f => f.Transmit && (f.CrossCouple || f.CrossCoupleAcross)) : [];
        var primary = (int)Math.Round(primaryMHz * 1000);
        int? selected = tx.Contains(primary) ? primary : tx.Length > 0 ? tx[0] : rx.Length > 0 ? rx[0] : null;
        var locked = transmitAllowed && selected is { } s && tx.Contains(s) ? new[] { s } : [];
        return new { rx, tx, xc, selected, locked, volumes = rx.ToDictionary(k => k.ToString(), _ => 100) };
    }

    private async Task SyncAsync()
    {
        if (!IsConnected) return;
        try
        {
            var plan = BuildPlan(Audio.VSCSFrequencies, Network.IsRealATC, Network.PrimaryMHz);
            await _bridge.SendAsync("sync", plan);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
            VoiceLog.Error("频率同步失败", ex);
        }
    }

    // ---------- PTT ----------

    /// <summary>
    /// PTT 按下 / 松开（可在任意线程调用）。radio = PTT1/PTT2，否则 PTT3/PTT4（内话）。
    /// 地空键在有接通的内话时发内话；松开时停止当前这一次发话。
    /// </summary>
    public void Ptt(bool radio, bool active) => Dispatcher.UIThread.Post(() => SetPtt(radio, active), DispatcherPriority.Send);

    private void SetPtt(bool radio, bool active)
    {
        if (radio) _radioKey = active; else _lineKey = active && IntercomEnabled;
        if (!IsConnected) return;
        var lineOpen = Audio.VSCSLines.Any(l => l.State == VSCSLineStates.Open);
        // MUTE（麦克风静音）时任何 PTT 都不发
        string? target = Audio.MuteInput ? null : _lineKey ? "line" : _radioKey ? (lineOpen ? "line" : "radio") : null;
        if (target == _pttTarget) return;
        var previous = _pttTarget;
        _pttTarget = target;
        _ = SendPttAsync(previous, target);
    }

    private async Task SendPttAsync(string? previous, string? target)
    {
        try
        {
            if (previous is not null) await _bridge.SendAsync("ptt", new { active = false, target = previous }, TimeSpan.FromSeconds(10));
            if (target is not null) await _bridge.SendAsync("ptt", new { active = true, target }, TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
            VoiceLog.Error("PTT 指令失败", ex);
        }
    }

    // ---------- 内话 ----------

    private async Task LineAsync(VSCSLine line, string op)
    {
        var id = line.CallId;
        if (id is null) return;
        try
        {
            if (op == "call")
            {
                var cid = line.Cid.Length > 0 ? line.Cid : _cidByCallsign.GetValueOrDefault(line.Name, "");
                if (cid.Length == 0 && !await RefreshFeedAsync()) cid = "";
                if (cid.Length == 0) cid = _cidByCallsign.GetValueOrDefault(line.Name, "");
                if (cid.Length == 0)
                {
                    VoiceHost.RemoteHungUp(id);
                    VoiceHost.SetStatus($"找不到 {line.Name} 的 CAN ID，无法拨打内话");
                    return;
                }
                VoiceHost.SetLineCid(line, cid);
                var result = await _bridge.SendAsync("line", new
                {
                    op, id, cid, kind = line.Hot ? "hot" : "cold", callsign = Network.Callsign
                });
                if (result.ValueKind != JsonValueKind.True)
                {
                    VoiceHost.RemoteHungUp(id);
                    VoiceHost.SetStatus($"{line.Name} 不在语音服务器上");
                }
                return;
            }
            await _bridge.SendAsync("line", new { op, id, callsign = Network.Callsign });
            if (op == "hangup" && !Audio.VSCSLines.Any(l => l.State == VSCSLineStates.Open) && _pttTarget == "line" && !_lineKey)
                SetPtt(true, _radioKey); // 内话挂断后，还按着地空键就改发地空
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
            VoiceLog.Error($"内话 {op} 失败", ex);
            if (op != "hangup") VoiceHost.RemoteHungUp(id);
        }
    }

    // ---------- 引擎事件 ----------

    private void Handle(JsonElement msg)
    {
        if (!msg.TryGetProperty("event", out var kind)) return;
        switch (kind.GetString())
        {
            case "state":
                OnState(Str(msg, "state"), Str(msg, "message"));
                break;
            case "connection":
                Transport = Str(msg, "transport");
                LatencyMs = msg.TryGetProperty("latency_ms", out var l) && l.ValueKind == JsonValueKind.Number ? (int)l.GetDouble() : null;
                Changed?.Invoke();
                break;
            case "rx":
                if (msg.TryGetProperty("khz", out var khz) && khz.TryGetInt32(out var value))
                {
                    var cid = Str(msg, "callsign");
                    VoiceHost.SetReceiving(value, msg.TryGetProperty("active", out var a) && a.GetBoolean(),
                        _callsignByCid.GetValueOrDefault(cid, cid));
                }
                break;
            case "tx":
                VoiceHost.SetTransmitting(msg.TryGetProperty("active", out var t) && t.GetBoolean());
                break;
            case "line":
                OnLine(Str(msg, "op"), Str(msg, "id"), Str(msg, "cid"), Str(msg, "kind"), Str(msg, "callsign"));
                break;
            case "calibration":
                Calibration?.Invoke(msg);
                break;
            case "fatal":
                IsConnected = false;
                VoiceHost.SetConnected(false, Str(msg, "message"));
                Changed?.Invoke();
                break;
        }
    }

    private void OnState(string state, string message)
    {
        VoiceLog.Info($"语音状态 {state}：{message}");
        switch (state)
        {
            case "online":
                VoiceHost.SetConnected(true, message);
                break;
            case "offline" or "error" or "stopped":
                VoiceHost.SetConnected(false, message);
                IsConnected = false;
                _feedTimer.Stop();
                break;
            default:
                VoiceHost.SetStatus(message);
                break;
        }
        Changed?.Invoke();
    }

    private void OnLine(string op, string id, string cid, string kind, string callsign)
    {
        if (id.Length == 0) return;
        switch (op)
        {
            case "call":
                if (callsign.Length == 0) callsign = _callsignByCid.GetValueOrDefault(cid, cid);
                if (!IntercomEnabled)
                {
                    // 简易面板没有内话：拒接，对方那边线路随即断开
                    _ = _bridge.SendAsync("line", new { op = "hangup", id, callsign = Network.Callsign });
                    VoiceHost.SetStatus($"{callsign} 打来内话；语音开关（简易面板）不接内话，切换到 Landline 后可用");
                    break;
                }
                if (VoiceHost.IncomingCall(id, cid, callsign, kind == "hot") is null)
                    _ = _bridge.SendAsync("line", new { op = "hangup", id, callsign = Network.Callsign });
                else if (kind != "hot") Sounds.Play(ClientSound.Intercom);
                break;
            case "answer":
                VoiceHost.RemoteAnswered(id);
                break;
            case "hangup":
                VoiceHost.RemoteHungUp(id);
                if (_pttTarget == "line" && !Audio.VSCSLines.Any(l => l.State == VSCSLineStates.Open)) SetPtt(true, _radioKey);
                break;
        }
    }

    // ---------- 数据源 ----------

    /// <summary>读数据源：更新呼号 ↔ CID 对照，推距离静音策略。成功返回 true。</summary>
    private async Task<bool> RefreshFeedAsync()
    {
        if (_refreshing || !IsConnected) return false;
        _refreshing = true;
        try
        {
            var peers = await VoiceDirectory.FetchPeersAsync();
            _lastFeed = DateTime.UtcNow;
            _cidByCallsign.Clear();
            _callsignByCid.Clear();
            foreach (var p in peers.Where(p => p.Callsign.Length > 0))
            {
                _cidByCallsign[p.Callsign] = p.Cid;
                _callsignByCid.TryAdd(p.Cid, p.Callsign);
            }
            if (_cid is { Length: > 0 } me) SubmitPolicy(RangeAudio.BuildPolicy(me, peers, out _));
            return true;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            VoiceLog.Info("数据源读取失败：" + ex.Message);
            // 读不到太久就不再相信上一份快照，全部放行
            if (DateTime.UtcNow - _lastFeed > RangeAudio.PolicyLifetime && _lastPolicy?.ContainsValue(false) == true)
                SubmitPolicy(new Dictionary<string, bool>());
            return false;
        }
        finally { _refreshing = false; }
    }

    private void SubmitPolicy(Dictionary<string, bool> policy)
    {
        if (_lastPolicy is not null && RangeAudio.SameAs(_lastPolicy, policy) || _rangeSending) return;
        _lastPolicy = policy;
        _rangeSending = true;
        _ = Task.Run(async () =>
        {
            try { await _bridge.SendAsync("range_audio", RangeAudio.ToWire(policy), TimeSpan.FromSeconds(10), boundWrite: false); }
            catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
            {
                VoiceLog.Info("距离静音策略发送失败：" + ex.Message);
                Dispatcher.UIThread.Post(() => _lastPolicy = null);
            }
            finally { Dispatcher.UIThread.Post(() => _rangeSending = false); }
        });
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}

/// <summary>引擎 devices 命令的设备表（照 can-audio-client 的 AudioDevices）：同名只认第一个，保存的是设备名。</summary>
public sealed class AudioDevices
{
    public const int MmeNameLength = 31;
    private readonly Dictionary<string, int> _inputs = [];
    private readonly Dictionary<string, int> _outputs = [];
    public List<string> InputNames { get; } = [];
    public List<string> OutputNames { get; } = [];

    public static AudioDevices Parse(JsonElement devices)
    {
        var result = new AudioDevices();
        if (devices.ValueKind != JsonValueKind.Array) return result;
        foreach (var device in devices.EnumerateArray())
        {
            var name = device.GetProperty("name").GetString() ?? "";
            var index = device.GetProperty("index").GetInt32();
            if (device.GetProperty("input").GetBoolean() && result._inputs.TryAdd(name, index)) result.InputNames.Add(name);
            if (device.GetProperty("output").GetBoolean() && result._outputs.TryAdd(name, index)) result.OutputNames.Add(name);
        }
        return result;
    }

    public int? Input(string? saved) => Find(_inputs, saved) is { } name ? _inputs[name] : null;
    public int? Output(string? saved) => Find(_outputs, saved) is { } name ? _outputs[name] : null;
    public string? InputName(string? saved) => Find(_inputs, saved);
    public string? OutputName(string? saved) => Find(_outputs, saved);

    private static string? Find(Dictionary<string, int> devices, string? saved)
    {
        if (string.IsNullOrEmpty(saved)) return null;
        if (devices.ContainsKey(saved)) return saved;
        var matches = devices.Keys.Where(name => name.Length >= MmeNameLength && saved.StartsWith(name, StringComparison.Ordinal)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }
}
