using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views;

/// <summary>
/// 消息菜单（vatSys MainForm 的 messagesToolStripMenuItem）：
/// 系统 / 管制员消息窗口；收到消息而窗口没开时菜单项显示未读数，“消息”菜单标红（vatSys 用勾选的不确定状态）。
/// 收到新私聊时在分隔线后加入该呼号，左键打开 / 关闭窗口，中键删除；“发送”子菜单为呼号输入和在线管制员列表。
/// </summary>
public partial class MainWindow
{
    private const string SystemChat = "ChatWindow/System", AtcChat = "ChatWindow/ATC", PmChat = "ChatWindow/PM:";
    private readonly Dictionary<string, int> _unread = new();
    private readonly List<string> _pmPartners = new();

    private void InitializeMessages()
    {
        MMI.HostOpenPMWindow = callsign => OpenWindow(PmChat + callsign);
        Network.SystemMessagesChanged += (_, e) => Dispatcher.UIThread.Post(() => Incoming(SystemChat, e.Message));
        Network.ATCMessagesChanged += (_, e) => Dispatcher.UIThread.Post(() => Incoming(AtcChat, e.Message));
        Network.PrivateMessagesChanged += (_, e) => Dispatcher.UIThread.Post(() =>
        {
            AddPartner(e.Message.Address);
            Incoming(PmChat + e.Message.Address, e.Message);
        });
        SendMenu.SubmenuOpened += (_, _) => FillSendMenu();
        UpdateMessageHeaders();
    }

    /// <summary>vatSys Network_New…MessageEvent：自己发的不算；窗口没开时记未读。</summary>
    private void Incoming(string window, GenericMessage message)
    {
        if (message.Sent || _openWindows.ContainsKey(window)) return;
        _unread[window] = _unread.GetValueOrDefault(window) + 1;
        UpdateMessageHeaders();
    }

    private void ClearUnread(string window)
    {
        if (_unread.Remove(window)) UpdateMessageHeaders();
    }

    private string Header(string title, string window) =>
        _unread.TryGetValue(window, out var n) && n > 0 ? $"{title} ({n})" : title;

    private void UpdateMessageHeaders()
    {
        SystemMessagesMenu.Header = Header("系统", SystemChat);
        AtcMessagesMenu.Header = Header("管制员", AtcChat);
        foreach (var item in MessagesMenu.Items.OfType<MenuItem>())
            if (item.Tag is string tag && tag.StartsWith(PmChat, StringComparison.Ordinal))
                item.Header = MenuText(Header(tag[PmChat.Length..], tag));
        bool any = _unread.Values.Any(n => n > 0);
        if (any && this.TryFindResource("Brush.Warning", ActualThemeVariant, out var brush) && brush is IBrush b)
            MessagesMenu.Foreground = b;
        else
            MessagesMenu.ClearValue(ForegroundProperty);
    }

    private void OnChatMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string name }) ToggleChat(name);
    }

    /// <summary>vatSys：菜单再点一次关闭已开的消息窗口。</summary>
    private void ToggleChat(string name)
    {
        if (_openWindows.TryGetValue(name, out var open)) open.Close();
        else OpenWindow(name);
    }

    private void AddPartner(string callsign)
    {
        if (string.IsNullOrEmpty(callsign) || _pmPartners.Contains(callsign)) return;
        _pmPartners.Add(callsign);
        var tag = PmChat + callsign;
        var item = new MenuItem { Header = MenuText(callsign), Tag = tag };
        item.Click += (_, _) => { ToggleChat(tag); MessagesMenu.Close(); };
        // vatSys pm_MouseUp：中键删除这个私聊（关闭窗口）。
        item.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Middle) return;
            e.Handled = true;
            if (_openWindows.TryGetValue(tag, out var w)) w.Close();
            _pmPartners.Remove(callsign);
            _unread.Remove(tag);
            MessagesMenu.Items.Remove(item);
            UpdateMessageHeaders();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        MessagesMenu.Items.Insert(MessagesMenu.Items.IndexOf(PrivateMessagesSeparator) + 1, item);
    }

    /// <summary>vatSys sendToolStripMenuItem：呼号输入 + 在线管制员（ATIS 除外）。</summary>
    private void FillSendMenu()
    {
        while (SendMenu.Items.Count > 1) SendMenu.Items.RemoveAt(1);
        var atcs = Network.GetOnlineATCs.Where(a => !a.Callsign.EndsWith("_ATIS", StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Callsign).OrderBy(c => c, StringComparer.Ordinal).ToList();
        if (atcs.Count > 0) SendMenu.Items.Add(new Separator());
        foreach (var callsign in atcs)
        {
            var item = new MenuItem { Header = MenuText(callsign) };
            item.Click += (_, _) => OpenPrivateChat(callsign);
            SendMenu.Items.Add(item);
        }
    }

    private void OpenPrivateChat(string callsign)
    {
        callsign = callsign.Trim().ToUpperInvariant();
        if (callsign.Length == 0) return;
        AddPartner(callsign);
        OpenWindow(PmChat + callsign);
    }

    /// <summary>vatSys pmCallsignTextField：输入呼号回车打开私聊。</summary>
    private void OnNewPrivateMessage(object? sender, RoutedEventArgs e)
    {
        var box = new TextBox { Width = 140, MaxLength = 10, PlaceholderText = "呼号" };
        var dialog = new Window
        {
            Title = "私聊", Classes = { "vatsys" }, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel
            {
                Children = { new TitleBar { Title = "私聊", [DockPanel.DockProperty] = Dock.Top }, new Border { Padding = new(6), Child = box } }
            }
        };
        box.KeyDown += (_, k) =>
        {
            if (k.Key == Key.Enter) { k.Handled = true; var text = box.Text ?? ""; dialog.Close(); OpenPrivateChat(text); }
            else if (k.Key == Key.Escape) { k.Handled = true; dialog.Close(); }
        };
        dialog.Opened += (_, _) => box.Focus();
        dialog.Show(this);
    }
}
