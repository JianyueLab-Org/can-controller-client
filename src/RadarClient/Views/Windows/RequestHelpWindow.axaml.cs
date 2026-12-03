using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys RequestHelpWindow：显示选中的飞行员、本席显示中心，向监督员发 Wallop（*S）。
/// 已连线即可发送，空内容为“Requesting Supervisor at 显示中心”；发送后打开系统消息窗口并关闭本窗口。
/// “最后发话”依赖语音，未接入时为空（与 vatSys 无语音时相同）。
/// </summary>
public partial class RequestHelpWindow : Window
{
    public RequestHelpWindow()
    {
        InitializeComponent();
        foreach (var label in new[] { nameLabel, freqLabel, locationLabel })
        {
            label.Width = 340;
            label.TextAlignment = TextAlignment.Left;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        SetName();
        locationLabel.Text = MMI.MainASDCentre.ToString();
        sendButton.IsEnabled = Network.IsConnected;
        MMI.SelectedTrackChanged += OnSelected;
        Network.ValidATCChanged += OnNetwork;
        Closed += (_, _) => { MMI.SelectedTrackChanged -= OnSelected; Network.ValidATCChanged -= OnNetwork; };
        sendButton.Click += async (_, _) =>
        {
            try
            {
                await Network.SendWallopAsync(textField.Text ?? "");
                MMI.HostInvoke(() => (Owner as MainWindow)?.OpenWindowByName("ChatWindow/System"));
                Close();
            }
            catch (Exception ex) { Errors.Add(new Exception("请求监督员失败：" + ex.Message), "FSD"); }
        };
        Opened += (_, _) => textField.Focus();
    }

    private void OnSelected(object? sender, EventArgs e) => Dispatcher.UIThread.Post(SetName);

    private void OnNetwork(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => sendButton.IsEnabled = Network.IsConnected);

    /// <summary>vatSys SetNameText。</summary>
    private void SetName()
    {
        var pilot = MMI.SelectedTrack?.GetPilot();
        nameLabel.Text = pilot == null ? "未选中飞行员" : pilot.Callsign + (string.IsNullOrEmpty(pilot.RealName) ? "" : " - " + pilot.RealName);
    }
}
