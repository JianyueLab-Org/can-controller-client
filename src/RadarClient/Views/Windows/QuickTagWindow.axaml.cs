using Avalonia.Controls;
using Avalonia.Input;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>仿 vatSys QuickTagWindow：给没有计划的航迹标上呼号和应答机编码。编码留空或不可用时自动分配。</summary>
public partial class QuickTagWindow : Window
{
    private Track? _track;

    public QuickTagWindow()
    {
        InitializeComponent();
        callsignField.MaxLength = 10;
        ssrField.MaxLength = 4;
        enterButton.IsDefault = true;
        enterButton.Click += (_, _) => Apply();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Opened += (_, _) => callsignField.Focus();
        SetTrack(MMI.SelectedTrack);
    }

    public void SetTrack(Track? track)
    {
        _track = track;
        var tag = track?.GetQuickTag();
        callsignField.Text = tag?.Callsign ?? "";
        ssrField.Text = tag == null ? "" : Convert.ToString(tag.AssignedSSRCode, 8).PadLeft(4, '0');
    }

    private void Apply()
    {
        var text = (ssrField.Text ?? "").Trim();
        if (text.Length is not (0 or 4) || text.Any(c => c is < '0' or > '7'))
        {
            Errors.Add(new Exception("应答机编码应为 4 位八进制数字，留空则自动分配。"), "快速标记");
            return;
        }
        try
        {
            if (_track == null || !Traffic.Tracks.Contains(_track)) throw new InvalidOperationException("只能标记没有飞行计划的雷达航迹。");
            RDP.AddQuickTag(_track, callsignField.Text ?? "", text.Length == 0 ? -1 : Convert.ToInt32(text, 8));
            MMI.RequestRedraw();
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { Errors.Add(ex, "快速标记"); }
    }
}
