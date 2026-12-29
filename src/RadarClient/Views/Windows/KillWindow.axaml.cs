using Avalonia.Controls;
using Avalonia.Input;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>仿 vatSys KillWindow：监督员把呼号踢出网络，必须填写原因。结果由服务器回一条系统消息。</summary>
public partial class KillWindow : Window
{
    private string _callsign = "";

    public KillWindow()
    {
        InitializeComponent();
        reasonField.Text = "";
        reasonField.PlaceholderText = "踢出原因";
        reasonField.MaxLength = 200;
        reasonField.AcceptsReturn = false;
        reasonField.TextChanged += (_, _) => Update();
        cancelButton.Click += (_, _) => Close();
        killButton.Click += async (_, _) =>
        {
            killButton.IsEnabled = false;
            try { await CanFsd.SendKillAsync(_callsign, reasonField.Text ?? ""); Close(); }
            catch (Exception ex) { Errors.Add(new Exception("踢出失败：" + ex.Message), _callsign); Update(); }
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Opened += (_, _) => reasonField.Focus();
        Update();
    }

    public void SetCallsign(string callsign)
    {
        // 换了对象时原因要重写，免得把写给别人的原因发出去
        if (_callsign != callsign) reasonField.Text = "";
        _callsign = callsign;
        killButton.Content = "踢出 " + callsign;
        killButton.Width = 130;
        Canvas.SetLeft(killButton, 3);
        Update();
    }

    private void Update() => killButton.IsEnabled = _callsign.Length > 0 && Network.IsSupervisor && !string.IsNullOrWhiteSpace(reasonField.Text);
}
