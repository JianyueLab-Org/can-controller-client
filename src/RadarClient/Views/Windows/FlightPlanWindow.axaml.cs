using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys FlightPlanWindow：在呼号框输入呼号回车（或从航空器菜单打开）载入飞行计划，显示各字段和状态（STS）。
/// “接受 / 移交”按钮同 vatSys：未管制时接受，本席管制时打开移交窗口。ESC 清空。
/// 修改 / 新建 / 取消 / 激活 / 起飞需要向 FSD 发送计划修改，CanFsd 还不支持，暂不可用（vatSys 未连线时同样不可用）。
/// </summary>
public partial class FlightPlanWindow : Window
{
    private FDP2.FDR? _fdr;

    public FlightPlanWindow()
    {
        InitializeComponent();
        ACIDField.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            var callsign = (ACIDField.Text ?? "").Trim();
            var fdr = FDP2.GetFDRs.FirstOrDefault(f => string.Equals(f.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
            if (fdr == null) { ResetFields(); ACIDField.Text = callsign.ToUpperInvariant(); ErrorLabel.Text = "找不到飞行计划：" + callsign.ToUpperInvariant(); }
            else LoadFDR(fdr);
        };
        ESCAPEButton.Click += (_, _) => { ResetFields(); ACIDField.Focus(); };
        acceptButton.Click += (_, _) =>
        {
            if (_fdr == null || MMI.FindTrack(_fdr) is not { } track) return;
            if (_fdr.State == FDP2.FDR.FDRStates.STATE_CONTROLLED) TagMenus.OpenHandoff(this, track);
            else MMI.AcceptJurisdiction(_fdr);
        };
        Closed += (_, _) => Unsubscribe();
        Opened += (_, _) => ACIDField.Focus();
        ResetFields();
    }

    /// <summary>vatSys FlightPlanWindow.LoadFDR。</summary>
    public void LoadFDR(FDP2.FDR? fdr)
    {
        ResetFields();
        if (fdr == null) return;
        _fdr = fdr;
        _fdr.PropertyChanged += OnFdrChanged;
        Title = fdr.Callsign;
        ACIDField.Text = fdr.Callsign;
        bool online = Network.ValidATC;
        (STSText.Text, acceptButton.IsEnabled) = fdr.State switch
        {
            FDP2.FDR.FDRStates.STATE_INACTIVE => ("NACT", false),
            FDP2.FDR.FDRStates.STATE_FINISHED => ("FIN", false),
            FDP2.FDR.FDRStates.STATE_HANDOVER or FDP2.FDR.FDRStates.STATE_HANDOVER_FIRST => ("HND", true),
            FDP2.FDR.FDRStates.STATE_INHIBITED => ("INHI", true),
            FDP2.FDR.FDRStates.STATE_SUSPENDED => ("SUS", false),
            FDP2.FDR.FDRStates.STATE_UNCONTROLLED => ("UCTL", true),
            FDP2.FDR.FDRStates.STATE_PREACTIVE => ("PREA", false),
            FDP2.FDR.FDRStates.STATE_COORDINATED => ("COOR", !fdr.IsTracked),
            FDP2.FDR.FDRStates.STATE_CONTROLLED => ("CONT", true),
            _ => ("", false)
        };
        acceptButton.Content = fdr.State == FDP2.FDR.FDRStates.STATE_CONTROLLED ? "移交" : "接受";
        if (!online && !Traffic.SimulationEnabled) acceptButton.IsEnabled = false;
        CSECText.Text = fdr.ControllingSector?.Name ?? fdr.ControllerTracking?.Callsign ?? "";
        LoadFieldData();
    }

    private void LoadFieldData()
    {
        if (_fdr is not { } f) return;
        var inv = CultureInfo.InvariantCulture;
        TYPEField1.Text = "1";
        TYPEField2.Text = f.AircraftType;
        TYPEField3.Text = f.AircraftWake;
        DEPField.Text = f.DepAirport;
        DESField.Text = f.DesAirport;
        ALTNField.Text = f.AltAirport;
        FRField.Text = f.FlightRules;
        TASField.Text = f.TAS > 0 ? f.TAS.ToString(inv) : "";
        RFLField.Text = f.RFL >= 0 ? (f.RFL / 100).ToString("D3", inv) : "";
        ETDField.Text = f.ETD == default ? "" : f.ETD.ToString("HHmm", inv);
        EETField.Text = f.EET == default ? "" : f.EET.ToString("hhmm", inv);
        RTEField.Text = f.Route;
        RMKField.Text = f.Remarks;
        OPDATAField.Text = f.LabelOpData;
        SSRField.Text = f.AssignedSSRCode >= 0 ? Convert.ToString(f.AssignedSSRCode, 8).PadLeft(4, '0') : "";
        cflField.Text = f.CFLString;
        prlField.Text = f.PRL >= 0 ? (f.PRL / 100).ToString("D3", inv) : "";
        rwyField.Text = (f.CoupledTrack is { OnGround: false } ? f.ArrivalRunway : f.DepartureRunway)?.Name ?? "";
    }

    private void OnFdrChanged(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() => { if (_fdr != null) LoadFDR(_fdr); });

    private void Unsubscribe()
    {
        if (_fdr != null) _fdr.PropertyChanged -= OnFdrChanged;
        _fdr = null;
    }

    /// <summary>vatSys ResetFields：清空并禁用所有操作按钮。</summary>
    private void ResetFields()
    {
        Unsubscribe();
        Title = "飞行计划";
        foreach (var box in new[] { ACIDField, TYPEField1, TYPEField2, TYPEField3, EQUIPField1, EQUIPField2, DEPField, DESField,
                     ALTNField, FRField, TASField, RFLField, ETDField, EETField, ATDField, RTEField, RMKField, OPDATAField, SSRField,
                     cflField, prlField, rwyField, sidstarField })
        {
            box.Text = "";
            box.IsReadOnly = box != ACIDField;
        }
        STSText.Text = CSECText.Text = ErrorLabel.Text = "";
        acceptButton.Content = "接受";
        foreach (var button in new Control[] { systemButton, acceptButton, coupleButton, ESTButton, DEPButton, CREATEButton, MODButton, CNLButton, ENTERButton })
            button.IsEnabled = false;
    }
}
