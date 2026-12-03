using Avalonia.Controls;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys BroadcastWindow：全网广播（#TM…:*）。有内容且本席为监督员时“发送”可用，发送后关闭；
/// 结果出现在系统消息窗口。
/// </summary>
public partial class BroadcastWindow : Window
{
    public BroadcastWindow()
    {
        InitializeComponent();
        textField.AcceptsReturn = false;
        textField.TextChanged += (_, _) => Update();
        cancelButton.Click += (_, _) => Close();
        sendButton.Click += async (_, _) =>
        {
            try
            {
                await Network.SendBroadcastAsync(textField.Text ?? "");
                Close();
            }
            catch (Exception ex) { Errors.Add(new Exception("广播发送失败：" + ex.Message), "FSD"); }
        };
        Opened += (_, _) => textField.Focus();
        Update();
    }

    private void Update()
    {
        sendButton.IsEnabled = Network.IsSupervisor && (textField.Text ?? "").Trim().Length > 0;
        if (!Network.IsSupervisor) ToolTip.SetTip(sendButton, "需要以监督员等级连线");
    }
}
