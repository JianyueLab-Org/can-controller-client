using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys ChatWindow，三种：系统消息（SERVER、广播、监督员消息）、管制员消息（@49999 频道）、私聊（与某个呼号）。
/// 窗口名 ChatWindow/System、ChatWindow/ATC、ChatWindow/PM:呼号（MainWindow.OpenWindow 用）。
/// 打开时载入 Network 里的历史；自己发的显示为“(时间)>> 内容”，收到的为“[呼号] (时间): 内容”并着色，广播加“(BROADCAST)”。
/// 发送条件同 vatSys：私聊须已连线，管制员频道须为有效管制员，系统窗口须为监督员（发 Wallop）。回车发送。
/// </summary>
public partial class ChatWindow : Window
{
    public enum Types { Text, ATC, System }

    public Types WindowType { get; private set; } = Types.ATC;
    public string Recipient { get; private set; } = "";

    private readonly SelectableTextBlock _history = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 2) };
    private readonly ScrollViewer _scroll;

    public ChatWindow()
    {
        InitializeComponent();
        // 生成的界面是 vatSys 的 RichTextBox + 自绘滚动条；这里换成可着色的文本块和 ScrollViewer（不改生成的 axaml）。
        var inset = (Border)historyBox.Parent!.Parent!;
        _scroll = new ScrollViewer { Content = _history, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        inset.Child = _scroll;
        inset.Width += scrollBar1.Width + 1;
        scrollBar1.IsVisible = false;
        messageBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Send(); } };
        SendButton.Click += (_, _) => Send();
        Opened += (_, _) => messageBox.Focus();
        Activated += (_, _) => messageBox.Focus();
        Network.ValidATCChanged += OnValidATCChanged;
        Closed += (_, _) => Unsubscribe();
    }

    /// <summary>由窗口名配置类型：ChatWindow/System、ChatWindow/ATC、ChatWindow/PM:呼号。</summary>
    public void Configure(string name)
    {
        var key = name.Length > "ChatWindow/".Length ? name["ChatWindow/".Length..] : "ATC";
        if (key.StartsWith("PM:", StringComparison.Ordinal)) { WindowType = Types.Text; Recipient = key[3..]; }
        else WindowType = key == "System" ? Types.System : Types.ATC;
        var title = WindowType switch { Types.System => "系统消息", Types.ATC => "管制员消息", _ => Recipient };
        Title = title;
        if (this.FindDescendantTitleBar() is { } bar) bar.Title = title;
        LoadMessages();
        SetSendButton();
    }

    private void LoadMessages()
    {
        _history.Inlines!.Clear();
        IEnumerable<GenericMessage> history = WindowType switch
        {
            Types.System => Network.GetSystemMessages,
            Types.ATC => Network.GetATCMessages,
            _ => Network.GetPrivateMessages.Where(m => m.Address == Recipient)
        };
        foreach (var m in history) Append(m);
        switch (WindowType)
        {
            case Types.System: Network.SystemMessagesChanged += OnMessage; break;
            case Types.ATC: Network.ATCMessagesChanged += OnMessage; break;
            default: Network.PrivateMessagesChanged += OnMessage; break;
        }
        ScrollToEnd();
    }

    private void Unsubscribe()
    {
        Network.ValidATCChanged -= OnValidATCChanged;
        Network.SystemMessagesChanged -= OnMessage;
        Network.ATCMessagesChanged -= OnMessage;
        Network.PrivateMessagesChanged -= OnMessage;
    }

    private void OnMessage(object? sender, Network.GenericMessageEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (WindowType == Types.Text && e.Message.Address != Recipient) return;
        Append(e.Message);
        ScrollToEnd();
    });

    private void OnValidATCChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(SetSendButton);

    /// <summary>vatSys ChatWindow.AppendMessage。</summary>
    private void Append(GenericMessage msg)
    {
        if (_history.Inlines!.Count > 0) _history.Inlines.Add(new LineBreak());
        bool broadcast = msg is BroadcastMessage;
        var text = (broadcast ? "(BROADCAST) " : "") + msg.Message;
        if (msg.Sent)
        {
            _history.Inlines.Add(new Run(msg.TimeStamp.ToString("(HH:mm:ss)>> ") + text));
            return;
        }
        var line = WindowType != Types.Text ? msg.Address + msg.TimeStamp.ToString(" (HH:mm:ss): ") + text
            : msg.TimeStamp.ToString("(HH:mm:ss): ") + text;
        var run = new Run(line);
        if (this.TryFindResource(broadcast ? "Brush.Warning" : "Brush.Accent", ActualThemeVariant, out var brush) && brush is IBrush b)
            run.Foreground = b;
        _history.Inlines.Add(run);
    }

    private void ScrollToEnd() => Dispatcher.UIThread.Post(() => _scroll.ScrollToEnd(), DispatcherPriority.Background);

    /// <summary>vatSys SetSendButton。</summary>
    private void SetSendButton()
    {
        bool enabled = WindowType switch
        {
            Types.System => Network.IsSupervisor,
            Types.ATC => Network.ValidATC,
            _ => Network.IsConnected
        };
        messageBox.IsEnabled = SendButton.IsEnabled = enabled;
    }

    /// <summary>vatSys ChatWindow.Send：私聊 / 管制员频道 / 监督员消息。</summary>
    private void Send()
    {
        var text = (messageBox.Text ?? "").Trim();
        if (text.Length == 0 || !SendButton.IsEnabled) return;
        Task task = WindowType switch
        {
            Types.Text => Network.SendTextMessageAsync(Recipient, text),
            Types.ATC => Network.SendATCMessageAsync(text),
            _ => Network.SendSupervisorMessageAsync(text)
        };
        messageBox.Text = "";
        messageBox.Focus();
        _ = Report(task);
    }

    private async Task Report(Task task)
    {
        try { await task; }
        catch (Exception ex)
        {
            if (_history.Inlines!.Count > 0) _history.Inlines.Add(new LineBreak());
            var run = new Run("发送失败：" + ex.Message);
            if (this.TryFindResource("Brush.Danger", ActualThemeVariant, out var brush) && brush is IBrush b) run.Foreground = b;
            _history.Inlines.Add(run);
            ScrollToEnd();
        }
    }
}

internal static class ChatWindowExtensions
{
    public static TitleBar? FindDescendantTitleBar(this Window w) =>
        (w.Content as DockPanel)?.Children.OfType<TitleBar>().FirstOrDefault();
}
