using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>CRC 消息类型（决定颜色），见 CRC MessageRenderer。</summary>
public enum CrcMessageType
{
    Server, IncomingPrivate, OutgoingPrivate, Atc, IncomingRadioPrimary, IncomingRadioSecondary, OutgoingRadio,
    Broadcast, Wallop, Info, Error
}

public sealed record CrcMessage(DateTime Time, string Text, CrcMessageType Type)
{
    /// <summary>按类型着色（种类同 CRC），颜色取主题令牌。</summary>
    public IBrush Brush => Type switch
    {
        CrcMessageType.Server => ServerBrush,
        CrcMessageType.IncomingPrivate => CrcToolWindow.Info,
        CrcMessageType.OutgoingPrivate => CrcToolWindow.Text,
        CrcMessageType.Atc => CrcToolWindow.Res("Brush.Success", Brushes.Lime),
        CrcMessageType.IncomingRadioPrimary => CrcToolWindow.Res("Brush.Clock", Brushes.White),
        CrcMessageType.IncomingRadioSecondary => CrcToolWindow.Muted,
        CrcMessageType.OutgoingRadio => CrcToolWindow.Info,
        CrcMessageType.Broadcast => CrcToolWindow.Res("Brush.Line.Incoming", Brushes.Orange),
        CrcMessageType.Wallop => CrcToolWindow.Danger,
        CrcMessageType.Info => CrcToolWindow.Res("Brush.Warning", Brushes.Yellow),
        _ => CrcToolWindow.Danger
    };

    /// <summary>主题里没有紫色，服务器消息用与主题同明度的淡紫。</summary>
    private static readonly IBrush ServerBrush = new SolidColorBrush(Color.FromRgb(0xB4, 0x9A, 0xE8));
}

/// <summary>消息窗口的一个标签页：主（Key 为空）或与某呼号的私聊。</summary>
public sealed class CrcTab
{
    public string Key { get; init; } = "";
    public bool IsMain => Key.Length == 0;
    public string Header => IsMain ? "主" : Key;
    public List<CrcMessage> Entries { get; } = new();

    /// <summary>有新消息未看（CRC HasMessageWaiting：标签青色）。</summary>
    public bool Waiting { get; internal set; }
}

/// <summary>
/// 消息数据与命令行，照 CRC MessagesAreaViewModel / MainTabViewModel：
/// <list type="bullet">
/// <item>主页：频率文字（主频率白色，其他频率灰色“X on 频率: …”，自己发的青色“席位名: …”）、[ATC] 绿色、[SERVER] 紫、
///   [BROADCAST] 橙、[WALLOP] 红、错误红（出错时切回主页并响 Error）。</item>
/// <item>私聊：每个呼号一页，收到青色，自己发浅灰；发给没开页的呼号在主页记“Private message sent to …”（黄）。</item>
/// <item>未读：只有未选中的那一页亮（青色）；消息窗口没开时，即使是选中页也算未读。</item>
/// <item>命令行：直接输入 = 频率文字（选了航空器时前加“呼号, ”）；/ = 管制员频道；.msg / .chat / .wallop / .broadcast / .clear；
///   Tab = 航空器选择（唯一匹配，否则响 Error）；Esc = 先清命令行，再清已选航空器；私聊页直接输入 = 私聊。</item>
/// </list>
/// 消息本身仍走 vatsys.Network，插件看到的相同。
/// </summary>
public static class MessageCenter
{
    private const int MaxEntries = 1000;
    private static bool _initialized;

    public static List<CrcTab> Tabs { get; } = [new CrcTab()];
    public static CrcTab Main => Tabs[0];
    public static CrcTab Selected { get; private set; } = Tabs[0];
    public static string SelectedAircraft { get; private set; } = "";

    /// <summary>消息窗口是否显示（未显示时选中页也记未读）。</summary>
    public static bool WindowVisible { get; set; }

    /// <summary>标签页增删、选中或未读变化。</summary>
    public static event Action? TabsChanged;

    /// <summary>某页新增一条（窗口追加显示）。</summary>
    public static event Action<CrcTab, CrcMessage>? EntryAdded;

    /// <summary>某页被清空或需要整页重画。</summary>
    public static event Action<CrcTab>? TabReset;

    /// <summary>需要打开消息窗口并聚焦命令行（打开私聊、Quicktext 等）。</summary>
    public static event Action? ShowRequested;

    public static event Action? SelectedAircraftChanged;

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        Network.RadioTextReceived += (_, e) => Post(() => OnRadio(e.Message));
        Network.ATCMessagesChanged += (_, e) => Post(() => OnAtc(e.Message));
        Network.SystemMessagesChanged += (_, e) => Post(() => OnSystem(e.Message));
        Network.PrivateMessagesChanged += (_, e) => Post(() => OnPrivate(e.Message));
        // 在雷达、地面或进程单上选中航班，命令行前的呼号跟着变；取消选中就清空
        MMI.SelectedTrackChanged += (_, _) => Post(() => FollowSelection(MMI.SelectedTrack ?? MMI.SelectedGroundTrack));
        MMI.SelectedGroundTrackChanged += (_, _) => Post(() => FollowSelection(MMI.SelectedGroundTrack ?? MMI.SelectedTrack));
    }

    private static void FollowSelection(Track? track) => SetSelectedAircraft(track?.Callsign ?? "");

    private static void Post(Action a) => Dispatcher.UIThread.Post(a);

    public static bool AnyWaiting => Tabs.Any(t => t.Waiting);

    public static CrcTab? Find(string callsign) =>
        Tabs.FirstOrDefault(t => !t.IsMain && string.Equals(t.Key, callsign, StringComparison.OrdinalIgnoreCase));

    // ---------- 标签页 ----------

    public static void Select(CrcTab tab)
    {
        if (!Tabs.Contains(tab)) return;
        Selected = tab;
        if (WindowVisible) tab.Waiting = false;
        TabsChanged?.Invoke();
    }

    /// <summary>窗口显示出来时，当前页的未读清掉。</summary>
    public static void WindowShown()
    {
        WindowVisible = true;
        Selected.Waiting = false;
        TabsChanged?.Invoke();
    }

    /// <summary>CRC ChatTabRequested：打开（没有则建）某呼号的私聊页并切过去。</summary>
    public static void OpenChat(string callsign)
    {
        callsign = (callsign ?? "").Trim().ToUpperInvariant();
        if (callsign.Length == 0) return;
        var tab = Find(callsign) ?? AddChat(callsign);
        ShowRequested?.Invoke();
        Select(tab);
    }

    /// <summary>显示主页（Quicktext、VSCS“文字”）。</summary>
    public static void ShowMain()
    {
        ShowRequested?.Invoke();
        Select(Main);
    }

    private static CrcTab AddChat(string callsign)
    {
        var tab = new CrcTab { Key = callsign };
        Tabs.Add(tab);
        TabsChanged?.Invoke();
        return tab;
    }

    /// <summary>CRC CloseTab：关闭选中页时选右边一页（最后一页则左边）。主页不能关。</summary>
    public static void Close(CrcTab tab)
    {
        if (tab.IsMain || !Tabs.Contains(tab)) return;
        if (tab == Selected)
        {
            int i = Tabs.IndexOf(tab);
            Selected = Tabs[i != Tabs.Count - 1 ? i + 1 : i - 1];
            if (WindowVisible) Selected.Waiting = false;
        }
        Tabs.Remove(tab);
        TabsChanged?.Invoke();
    }

    public static void SelectNext(int step)
    {
        int i = (Tabs.IndexOf(Selected) + step + Tabs.Count) % Tabs.Count;
        Select(Tabs[i]);
    }

    // ---------- 收到的消息（CRC HandleEvent） ----------

    private static void Add(CrcTab tab, string text, CrcMessageType type, DateTime? time = null)
    {
        if (tab.Entries.Count >= MaxEntries) tab.Entries.RemoveAt(0);
        var entry = new CrcMessage(time ?? DateTime.UtcNow, text, type);
        tab.Entries.Add(entry);
        EntryAdded?.Invoke(tab, entry);
    }

    /// <summary>CRC SetMessageWaitingIndication：只有这一页亮。</summary>
    private static void Waiting(CrcTab tab)
    {
        if (tab == Selected && WindowVisible) return;
        tab.Waiting = true;
        TabsChanged?.Invoke();
    }

    /// <summary>本席的“无线电名称”（CRC Session.PrimaryPosition.RadioName）：配置包扇区全名，没有时用呼号。</summary>
    private static string RadioName =>
        SectorsVolumes.Sectors.FirstOrDefault(s => string.Equals(s.Callsign, Network.Callsign, StringComparison.OrdinalIgnoreCase)) is { FullName.Length: > 0 } s
            ? s.FullName : Network.Callsign;

    private static void OnRadio(GenericMessage m)
    {
        if (m.Sent)
        {
            Add(Main, RadioName + ": " + m.Message, CrcMessageType.OutgoingRadio, m.TimeStamp);
            Select(Main);
            return;
        }
        var primary = Audio.VSCSFrequencies.FirstOrDefault()?.GetFSDFrequency();
        IList<int> freqs = (m as RadioMessage)?.FSDFrequencies ?? Array.Empty<int>();
        if (freqs.Count == 0) Add(Main, m.Address + ": " + m.Message, CrcMessageType.IncomingRadioPrimary, m.TimeStamp);
        foreach (var f in freqs)
        {
            if (f == primary) Add(Main, m.Address + ": " + m.Message, CrcMessageType.IncomingRadioPrimary, m.TimeStamp);
            else Add(Main, $"{m.Address} on {(100 + f / 1000m).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}: {m.Message}",
                CrcMessageType.IncomingRadioSecondary, m.TimeStamp);
        }
        Waiting(Main);
        Sounds.Play(ClientSound.RadioMessage);
    }

    private static void OnAtc(GenericMessage m)
    {
        Add(Main, $"[ATC] {(m.Sent ? Network.Callsign : m.Address)}: {m.Message}", CrcMessageType.Atc, m.TimeStamp);
        if (m.Sent) { Select(Main); return; }
        Waiting(Main);
        Sounds.Play(ClientSound.AtcChat);
    }

    private static void OnSystem(GenericMessage m)
    {
        if (m is BroadcastMessage)
        {
            Add(Main, $"[BROADCAST] {m.Address}: {m.Message}", CrcMessageType.Broadcast, m.TimeStamp);
            if (m.Sent) { Select(Main); return; }
            Waiting(Main);
            Sounds.Play(ClientSound.Broadcast);
        }
        else if (m.Sent)
        {
            Add(Main, $"[WALLOP] {Network.Callsign}: {m.Message.Replace("(WALLOP) ", "")}", CrcMessageType.Wallop, m.TimeStamp);
            Select(Main);
        }
        else if (string.Equals(m.Address, "SERVER", StringComparison.OrdinalIgnoreCase))
        {
            Add(Main, "[SERVER] " + m.Message, CrcMessageType.Server, m.TimeStamp);
            Waiting(Main);
        }
        else
        {
            Add(Main, $"[WALLOP] {m.Address}: {m.Message}", CrcMessageType.Wallop, m.TimeStamp);
            Waiting(Main);
            Sounds.Play(ClientSound.Broadcast);
        }
    }

    private static void OnPrivate(GenericMessage m)
    {
        var callsign = (m.Address ?? "").Trim().ToUpperInvariant();
        if (callsign.Length == 0) return;
        if (m.Sent)
        {
            if (Find(callsign) is { } open) Add(open, Network.Callsign + ": " + m.Message, CrcMessageType.OutgoingPrivate, m.TimeStamp);
            else
            {
                Add(Main, $"Private message sent to {callsign}: {m.Message}", CrcMessageType.Info, m.TimeStamp);
                Select(Main);
            }
            return;
        }
        var tab = Find(callsign) ?? AddChat(callsign);
        Add(tab, callsign + ": " + m.Message, CrcMessageType.IncomingPrivate, m.TimeStamp);
        Sounds.Play(ClientSound.PrivateMessage);
        Waiting(tab);
    }

    /// <summary>CRC ErrorOccurred：主页红字、切到主页、响 Error。</summary>
    public static void Error(string text)
    {
        Add(Main, text, CrcMessageType.Error);
        Select(Main);
        Sounds.Play(ClientSound.Error);
    }

    private static void Info(CrcTab tab, string text) => Add(tab, text, CrcMessageType.Info);

    // ---------- 命令行 ----------

    /// <summary>命令行回车。主页与私聊页共用：私聊页的直接输入发给对方。</summary>
    public static void Process(CrcTab tab, string commandLine)
    {
        var text = (commandLine ?? "").Trim();
        if (text.Length == 0) return;
        if (text.StartsWith('.')) { Dot(tab, text); return; }
        if (text.StartsWith('/'))
        {
            if (text.Length > 1) Run(Network.SendATCMessageAsync(text[1..].Trim()));
            else Error("No message entered.");
            return;
        }
        if (!tab.IsMain) { Run(Network.SendTextMessageAsync(tab.Key, text)); return; }
        if (SelectedAircraft.Length > 0) text = SelectedAircraft + ", " + text;
        Run(Network.BroadcastAsync(text));
    }

    private static void Dot(CrcTab tab, string text, bool aliases = true)
    {
        var parts = text.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string rest = text.Contains(' ') ? text[(text.IndexOf(' ') + 1)..].Trim() : "";
        switch (parts[0].ToLowerInvariant())
        {
            case ".msg" when parts.Length >= 3:
                Run(Network.SendTextMessageAsync(parts[1].ToUpperInvariant(), parts[2]));
                break;
            case ".chat" when parts.Length >= 2:
                OpenChat(parts[1]);
                break;
            case ".wallop":
                Run(Network.SendWallopAsync(rest));
                break;
            case ".broadcast" when rest.Length > 0:
                Run(Network.SendBroadcastAsync(rest));
                break;
            case ".clear":
                tab.Entries.Clear();
                TabReset?.Invoke(tab);
                break;
            case ".help":
                foreach (var line in new[]
                {
                    "直接输入：在发射频率上发频率文字（私聊页里发给对方）    /内容：管制员频道",
                    ".msg 呼号 内容：私聊    .chat 呼号：打开私聊页    .wallop 内容：请求监督员    .broadcast 内容：全网广播（监督员）",
                    ".clear：清空本页    Tab：选择航空器（先输入呼号的一部分）    Esc：清命令行 / 取消选择    Ctrl+Tab / Ctrl+W：切换 / 关闭标签页",
                    $"快捷短语：{Aliases.Count} 条，文件 {Aliases.FilePath}（格式同 CRC，.reloadaliases 重读）",
                })
                    Info(tab, line);
                break;
            case ".reloadaliases":
                Info(tab, $"已重新读取快捷短语：{Aliases.Load()} 条（{Aliases.FilePath}）");
                break;
            default:
                // CRC DotCommandProcessor：不是内置命令就展开快捷短语；结果仍以“.”开头再当命令执行一次，否则作为频率文字发出
                if (!aliases || !Aliases.IsAlias(parts[0])) { Error("Unknown command or alias: " + parts[0].ToLowerInvariant()); break; }
                string expanded;
                try { expanded = Aliases.Expand(text, SelectedAircraft); }
                catch (ArgumentException ex) { Error(ex.Message); break; }
                if (expanded.StartsWith('.')) Dot(tab, expanded, aliases: false);
                else if (expanded.Length > 0) Run(Network.BroadcastAsync(SelectedAircraft.Length > 0 ? SelectedAircraft + ", " + expanded : expanded));
                break;
        }
    }

    /// <summary>CRC HandleAircraftSelectKey 的命令分支：命令行是“.”命令时，在后面加上已选航空器再执行（.wallop 除外）。</summary>
    public static void ProcessWithAircraft(CrcTab tab, string commandLine)
    {
        var text = (commandLine ?? "").Trim();
        if (text.StartsWith(".wallop", StringComparison.OrdinalIgnoreCase)) return;
        Dot(tab, SelectedAircraft.Length > 0 ? text + " " + SelectedAircraft : text);
    }

    /// <summary>CRC HandleAircraftSelectKey：命令行里的呼号片段唯一匹配时选中，否则响 Error。</summary>
    public static bool SelectAircraft(string fragment)
    {
        fragment = (fragment ?? "").Trim().ToUpperInvariant();
        if (fragment.Length == 0 || fragment.Contains(' ')) { Sounds.Play(ClientSound.Error); return false; }
        var known = Traffic.Tracks.Select(t => t.Callsign).Where(c => c.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matches = known.Contains(fragment) ? new List<string> { fragment } : known.Where(c => c.Contains(fragment, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1) { Sounds.Play(ClientSound.Error); return false; }
        SetSelectedAircraft(matches[0].ToUpperInvariant());
        return true;
    }

    public static void SetSelectedAircraft(string callsign)
    {
        SelectedAircraft = callsign ?? "";
        SelectedAircraftChanged?.Invoke();
    }

    private static async void Run(Task task)
    {
        try { await task; }
        catch (Exception ex) { Error(ex.Message); }
    }
}
