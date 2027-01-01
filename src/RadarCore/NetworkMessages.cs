using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace vatsys;

/// <summary>vatSys BroadcastMessage：全网广播（#TM…:*），显示时带“(BROADCAST)”。</summary>
public partial class BroadcastMessage : GenericMessage
{
}

/// <summary>
/// vatSys Network 的文字消息部分：私聊（#TM 发给呼号）、管制员频道（@49999）、系统消息（SERVER、广播 *、监督员 *S）。
/// 收发都记在列表里，窗口打开时载入历史。广播和监督员消息要求监督员等级（SUP 及以上），同 vatSys。
/// </summary>
public static partial class Network
{
    public const string ATCChannel = "@49999";
    private const int MaxMessages = 500;
    private static readonly List<GenericMessage> privateMessages = new(), atcMessages = new(), systemMessages = new();

    public static event EventHandler<GenericMessageEventArgs> ATCMessagesChanged;
    public static event EventHandler<GenericMessageEventArgs> SystemMessagesChanged;

    public static List<GenericMessage> GetPrivateMessages { get { lock (privateMessages) return privateMessages.ToList(); } }
    public static List<GenericMessage> GetATCMessages { get { lock (atcMessages) return atcMessages.ToList(); } }
    public static List<GenericMessage> GetSystemMessages { get { lock (systemMessages) return systemMessages.ToList(); } }

    /// <summary>本席网络等级（vatSys NetworkRating 的数值：11 = SUP，12 = ADM）。</summary>
    public static int RatingValue => CanFsd.Current?.Rating ?? 0;

    public static bool IsSupervisor => ValidATC && RatingValue >= 11;

    private static void Store(List<GenericMessage> list, GenericMessage message, EventHandler<GenericMessageEventArgs> changed)
    {
        lock (list)
        {
            if (list.Count >= MaxMessages) list.RemoveAt(0);
            list.Add(message);
        }
        changed?.Invoke(null, new GenericMessageEventArgs { Message = message });
    }

    private static GenericMessage Message(string address, bool sent, string text, bool broadcast = false)
    {
        var m = broadcast ? new BroadcastMessage() : new GenericMessage();
        m.Address = address;
        m.Sent = sent;
        m.Message = text;
        m.TimeStamp = DateTime.UtcNow;
        return m;
    }

    /// <summary>vatSys VATSIM_TextMessageReceived / ATCMessageReceived / BroadcastMessageReceived / WallopReceived 的分流。</summary>
    internal static bool ReceiveChat(string from, string to, string body)
    {
        if (from.Equals("SERVER", StringComparison.OrdinalIgnoreCase))
            Store(systemMessages, Message(from, false, body), SystemMessagesChanged);
        else if (to == ATCChannel)
            Store(atcMessages, Message(from, false, body), ATCMessagesChanged);
        else if (to == "*")
            Store(systemMessages, Message(from, from == Callsign, body, broadcast: true), SystemMessagesChanged);
        else if (to == "*S")
            Store(systemMessages, Message(from, false, body), SystemMessagesChanged);
        else if (to.StartsWith('@'))
            return false;
        else
            Store(privateMessages, Message(from, false, body), PrivateMessagesChanged);
        return true;
    }

    /// <summary>本席在本机另一个进程里发出的文字，照本进程发出的一样记下。</summary>
    private static void StoreSent(string to, string body)
    {
        if (to == ATCChannel) Store(atcMessages, Message(to, true, body), ATCMessagesChanged);
        else if (to == "*") Store(systemMessages, Message(Callsign, true, body, broadcast: true), SystemMessagesChanged);
        else if (to == "*S") Store(systemMessages, Message("WALLOP", true, body), SystemMessagesChanged);
        else if (to.StartsWith('@'))
            StoreRadio(new RadioMessage
            {
                Address = Callsign, Sent = true, Message = body, TimeStamp = DateTime.UtcNow,
                FSDFrequencies = to.Split('&').Select(s => int.TryParse(s.TrimStart('@'), out var code) ? code : 0).ToList()
            });
        else Store(privateMessages, Message(to, true, body), PrivateMessagesChanged);
    }

    private static string Clean(string message)
    {
        var text = new string((message ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (text.Length == 0) throw new ArgumentException("消息为空。");
        return text;
    }

    /// <summary>vatSys SendTextMessage：私聊。</summary>
    public static async Task SendTextMessageAsync(string to, string message)
    {
        to = (to ?? "").Trim().ToUpperInvariant();
        var text = Clean(message);
        if (!IsConnected) throw new InvalidOperationException("尚未连接网络。");
        await CanFsd.SendTextAsync(to, text);
        MMI.HostInvoke(() => Store(privateMessages, Message(to, true, text), PrivateMessagesChanged));
    }

    /// <summary>vatSys SendATCMessage：管制员频道 @49999。</summary>
    public static async Task SendATCMessageAsync(string message)
    {
        var text = Clean(message);
        if (!ValidATC) throw new InvalidOperationException("尚未以管制员身份连线。");
        await CanFsd.SendTextAsync(ATCChannel, text);
        MMI.HostInvoke(() => Store(atcMessages, Message(ATCChannel, true, text), ATCMessagesChanged));
    }

    /// <summary>vatSys SendSupervisorMessage（Wallop，*S）。监督员发送；服务器会回一条系统消息确认。</summary>
    public static async Task SendSupervisorMessageAsync(string message)
    {
        var text = Clean(message);
        if (!IsSupervisor) throw new InvalidOperationException("需要监督员等级。");
        await CanFsd.SendTextAsync("*S", text);
        MMI.HostInvoke(() => Store(systemMessages, Message("WALLOP", true, text), SystemMessagesChanged));
    }

    /// <summary>
    /// vatSys SendWallop（请求监督员窗口）：任何已连线席位都可以发，空内容时为“Requesting Supervisor at 显示中心”。
    /// 记为“(WALLOP) 内容”的系统消息；服务器会再回一条系统消息确认。
    /// </summary>
    public static async Task SendWallopAsync(string message)
    {
        // 多行内容合成一行（FSD 一条报文一行）。
        var text = string.Join(" ", (message ?? "").Split('\r', '\n')
            .Select(l => new string(l.Where(c => !char.IsControl(c)).ToArray()).Trim()).Where(l => l.Length > 0));
        if (text.Length == 0) text = "Requesting Supervisor at " + MMI.MainASDCentre;
        if (!IsConnected) throw new InvalidOperationException("尚未连接网络。");
        await CanFsd.SendTextAsync("*S", text);
        MMI.HostInvoke(() => Store(systemMessages, Message("WALLOP", true, "(WALLOP) " + text), SystemMessagesChanged));
    }

    /// <summary>vatSys SendBroadcast：全网广播（*），需要监督员等级。</summary>
    public static async Task SendBroadcastAsync(string message)
    {
        var text = Clean(message);
        if (!IsSupervisor) throw new InvalidOperationException("需要监督员等级。");
        await CanFsd.SendTextAsync("*", text);
        MMI.HostInvoke(() => Store(systemMessages, Message(Callsign, true, text, broadcast: true), SystemMessagesChanged));
    }

    internal static void SendTextMessage(string to, string message) => Fire(SendTextMessageAsync(to, message));
    internal static void SendATCMessage(string message) => Fire(SendATCMessageAsync(message));
    internal static void SendSupervisorMessage(string message) => Fire(SendSupervisorMessageAsync(message));
    internal static void SendBroadcast(string message) => Fire(SendBroadcastAsync(message));

    private static async void Fire(Task task)
    {
        try { await task; }
        catch (Exception ex) { MMI.HostInvoke(() => Errors.Add(new Exception("消息发送失败：" + ex.Message), "FSD")); }
    }
}

public static partial class MMI
{
    /// <summary>宿主设置：打开与某呼号的私聊窗口（vatSys OpenPMWindow）。</summary>
    public static Action<string> HostOpenPMWindow { get; set; }

    public static void OpenPMWindow(string callsign)
    {
        callsign = (callsign ?? "").Trim().ToUpperInvariant();
        if (callsign.Length > 0) HostInvoke(() => HostOpenPMWindow?.Invoke(callsign));
    }
}
