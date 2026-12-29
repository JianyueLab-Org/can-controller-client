using Avalonia.Controls;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys SELCALWindow：在发射频率上发文字“SELCAL AB-CD”，机组客户端收到后响铃。呼号按计划备注的 SEL/ 查出。
/// 不发 SELCAL 音（语音引擎没有这个接口）。
/// </summary>
public partial class SELCALWindow : Window
{
    public SELCALWindow()
    {
        InitializeComponent();
        foreach (var field in new[] { textField1, textField2 })
        {
            field.MaxLength = 2;
            field.TextChanged += (_, _) =>
            {
                var upper = field.Text?.ToUpperInvariant();
                if (upper != field.Text) { int caret = field.CaretIndex; field.Text = upper; field.CaretIndex = caret; }
                if (field == textField1 && upper?.Length == 2 && field.IsFocused) textField2.Focus();
                Update();
            };
        }
        sendButton.IsDefault = true;
        sendButton.Click += async (_, _) =>
        {
            sendButton.IsEnabled = false;
            try { await Network.SendSelcalAsync(Code!); Close(); }
            catch (Exception ex) { Errors.Add(new Exception("SELCAL 发送失败：" + ex.Message), "SELCAL"); Update(); }
        };
        Opened += (_, _) => textField1.Focus();
        SetFlight(MMI.SelectedTrack?.GetFDR());
    }

    private string? Code => Network.NormalizeSelcal(textField1.Text + textField2.Text);

    public void SetFlight(FDP2.FDR? fdr)
    {
        var code = Network.SelcalOf(fdr);
        (textField1.Text, textField2.Text) = code == null ? ("", "") : (code[..2], code[3..]);
        Update();
    }

    private void Update()
    {
        var code = Code;
        sendButton.IsEnabled = code != null && Network.IsConnected;
        acidLabel.Text = code != null && FDP2.GetFDRs.FirstOrDefault(f => Network.SelcalOf(f) == code) is { } fdr ? fdr.Callsign : "未知";
    }
}
