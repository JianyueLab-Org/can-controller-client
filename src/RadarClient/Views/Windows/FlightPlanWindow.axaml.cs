using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys FlightPlanWindow。
/// 呼号框输入呼号回车载入计划（本地没有时联机向服务器查询，3 秒内没收到报“没有计划”）。
/// 修改（MOD）/ 新建（CREATE）：字段变为可编辑，回车校验后以 $AM 发服务器，服务器确认后更新本地计划；离线直接改本地。
/// 系统（SYS）：编辑应答机、操作信息、PRL、CFL，回车提交（经标牌同步发 FSD）。跑道框点击打开跑道菜单。
/// 权限同标牌：本席跟踪或无人跟踪才能修改。ESC 退出当前模式。激活 / 起飞 / 关联 / 取消依赖未移植的 FDP2 功能，暂不可用。
/// </summary>
public partial class FlightPlanWindow : Window
{
    private FDP2.FDR? _fdr;
    private bool _busy;

    private TextBox[] FlightFields => new[] { TYPEField1, TYPEField2, TYPEField3, EQUIPField1, EQUIPField2, DEPField, DESField,
        ALTNField, FRField, TASField, RFLField, ETDField, EETField, RTEField, RMKField };

    private TextBox[] SystemFields => new[] { SSRField, OPDATAField, prlField, cflField };

    private static bool CanEdit => Network.IsRealATC || (!Traffic.IsNetworkTraffic && Traffic.SimulationEnabled);

    public FlightPlanWindow()
    {
        InitializeComponent();
        // vatSys：窗口里回车 = ENTER，航路 / 备注不换行。
        RTEField.AcceptsReturn = RMKField.AcceptsReturn = false;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; if (ENTERButton.IsEnabled) EnterPressed(); }
            else if (e.Key == Key.Escape) { e.Handled = true; EscapePressed(); }
        }, RoutingStrategies.Tunnel);
        ENTERButton.Click += (_, _) => EnterPressed();
        ESCAPEButton.Click += (_, _) => EscapePressed();
        MODButton.IsCheckedChanged += (_, _) => OnModChanged();
        CREATEButton.IsCheckedChanged += (_, _) => OnCreateChanged();
        systemButton.IsCheckedChanged += (_, _) => OnSystemChanged();
        acceptButton.Click += (_, _) =>
        {
            if (_fdr == null || MMI.FindTrack(_fdr) is not { } track) return;
            if (_fdr.State == FDP2.FDR.FDRStates.STATE_CONTROLLED) TagMenus.OpenHandoff(this, track);
            else MMI.AcceptJurisdiction(_fdr);
        };
        rwyField.PointerPressed += (_, _) =>
        {
            if (_fdr == null || !systemButton.IsChecked.GetValueOrDefault() || MMI.FindTrack(_fdr) is not { } track) return;
            TagMenus.OpenRunways(rwyField, track, _fdr);
            systemButton.IsChecked = false;
        };
        Closed += (_, _) => Unsubscribe();
        Opened += (_, _) => ACIDField.Focus();
        ResetFields();
    }

    /// <summary>vatSys FlightPlanWindow.LoadFDR：按状态和权限启用按钮。</summary>
    public void LoadFDR(FDP2.FDR? fdr)
    {
        ResetFields();
        if (fdr == null) return;
        _fdr = fdr;
        _fdr.PropertyChanged += OnFdrChanged;
        Title = fdr.Callsign;
        ACIDField.Text = fdr.Callsign;
        bool mayEdit = CanEdit && (fdr.HavePermission || !fdr.IsTracked);
        CREATEButton.IsEnabled = MODButton.IsEnabled = mayEdit;
        bool accept = Network.IsRealATC || (!Traffic.IsNetworkTraffic && Traffic.SimulationEnabled);
        switch (fdr.State)
        {
            case FDP2.FDR.FDRStates.STATE_INACTIVE:
                STSText.Text = "NACT";
                break;
            case FDP2.FDR.FDRStates.STATE_FINISHED:
                STSText.Text = "FIN";
                MODButton.IsEnabled = false;
                break;
            case FDP2.FDR.FDRStates.STATE_HANDOVER or FDP2.FDR.FDRStates.STATE_HANDOVER_FIRST:
                STSText.Text = "HND";
                systemButton.IsEnabled = fdr.HavePermission;
                acceptButton.IsEnabled = accept;
                CREATEButton.IsEnabled = false;
                break;
            case FDP2.FDR.FDRStates.STATE_INHIBITED:
                STSText.Text = "INHI";
                systemButton.IsEnabled = fdr.HavePermission;
                acceptButton.IsEnabled = accept;
                CREATEButton.IsEnabled = false;
                break;
            case FDP2.FDR.FDRStates.STATE_SUSPENDED:
                STSText.Text = "SUS";
                CREATEButton.IsEnabled = false;
                break;
            case FDP2.FDR.FDRStates.STATE_UNCONTROLLED:
                STSText.Text = "UCTL";
                CREATEButton.IsEnabled = false;
                acceptButton.IsEnabled = accept;
                break;
            case FDP2.FDR.FDRStates.STATE_PREACTIVE:
                STSText.Text = "PREA";
                systemButton.IsEnabled = fdr.HavePermission;
                CREATEButton.IsEnabled = false;
                break;
            case FDP2.FDR.FDRStates.STATE_COORDINATED:
                STSText.Text = "COOR";
                systemButton.IsEnabled = fdr.HavePermission;
                acceptButton.IsEnabled = accept && !fdr.IsTracked;
                CREATEButton.IsEnabled = false;
                break;
            case FDP2.FDR.FDRStates.STATE_CONTROLLED:
                STSText.Text = "CONT";
                if (fdr.HavePermission)
                {
                    systemButton.IsEnabled = true;
                    acceptButton.Content = "移交";
                    acceptButton.IsEnabled = accept;
                }
                CREATEButton.IsEnabled = false;
                break;
        }
        LoadFieldData();
    }

    private void LoadFieldData()
    {
        if (_fdr is not { } f) return;
        var inv = CultureInfo.InvariantCulture;
        FRField.Text = f.FlightRules;
        TYPEField1.Text = Math.Max(f.AircraftCount, 1).ToString(inv);
        TYPEField2.Text = f.AircraftType;
        TYPEField3.Text = f.AircraftWake;
        EQUIPField1.Text = f.AircraftEquip;
        EQUIPField2.Text = f.AircraftSurvEquip;
        DEPField.Text = f.DepAirport;
        DESField.Text = f.DesAirport;
        ALTNField.Text = f.AltAirport;
        TASField.Text = f.TAS.ToString(inv);
        RFLField.Text = f.RFL >= 0 ? (f.RFL / 100).ToString("D3", inv) : "";
        ETDField.Text = f.ETD == default ? "" : f.ETD.ToString("HHmm", inv);
        EETField.Text = f.EET == default ? "" : f.EET.ToString("hhmm", inv);
        ATDField.Text = f.ATD == DateTime.MaxValue ? "" : f.ATD.ToString("HHmm", inv);
        RTEField.Text = f.Route;
        RMKField.Text = f.Remarks;
        OPDATAField.Text = f.LabelOpData;
        SSRField.Text = f.AssignedSSRCode > 0 && SquawkAssignment.IsCodeDiscrete(f.AssignedSSRCode) ? Convert.ToString(f.AssignedSSRCode, 8).PadLeft(4, '0') : "";
        cflField.Text = f.CFLString;
        prlField.Text = f.PRL >= 0 ? (f.PRL / 100).ToString("D3", inv) : "";
        rwyField.Text = (f.CoupledTrack is { OnGround: false } ? f.ArrivalRunway : f.DepartureRunway)?.Name ?? "";
        var sector = f.ControllingSector?.Name;
        CSECText.Text = sector is { Length: > 3 } ? sector[..3] + "*" : sector ?? f.ControllerTracking?.Callsign ?? "";
    }

    private void OnFdrChanged(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() => { if (_fdr != null && !Editing) LoadFDR(_fdr); });

    private bool Editing => MODButton.IsChecked == true || CREATEButton.IsChecked == true || systemButton.IsChecked == true;

    private void Unsubscribe()
    {
        if (_fdr != null) _fdr.PropertyChanged -= OnFdrChanged;
    }

    /// <summary>vatSys ResetFields：清空、只读，只留呼号框和 ENTER；新建按钮在可发计划时可用。</summary>
    private void ResetFields()
    {
        Unsubscribe();
        _fdr = null;
        Title = "飞行计划";
        foreach (var box in FlightFields.Concat(SystemFields).Concat(new[] { ATDField, rwyField, sidstarField }))
        {
            box.Text = "";
            box.IsReadOnly = true;
        }
        ACIDField.IsReadOnly = false;
        STSText.Text = CSECText.Text = "";
        ClearError();
        acceptButton.Content = "接受";
        SetChecked(false);
        foreach (var button in new Control[] { systemButton, acceptButton, coupleButton, ESTButton, DEPButton, MODButton, CNLButton })
            button.IsEnabled = false;
        CREATEButton.IsEnabled = CanEdit;
        ENTERButton.IsEnabled = !_busy;
    }

    private bool _settingChecked;

    private void SetChecked(bool value)
    {
        _settingChecked = true;
        MODButton.IsChecked = CREATEButton.IsChecked = systemButton.IsChecked = value;
        _settingChecked = false;
    }

    private void EnterEditMode(bool system)
    {
        Unsubscribe();
        ACIDField.IsReadOnly = true;
        foreach (var box in system ? SystemFields : FlightFields) box.IsReadOnly = false;
        foreach (var button in new Control[] { acceptButton, coupleButton, ESTButton, DEPButton, CNLButton })
            button.IsEnabled = false;
    }

    private void Reload()
    {
        var fdr = _fdr;
        if (fdr != null) LoadFDR(fdr); else ResetFields();
    }

    /// <summary>vatSys MODButton_CheckedChanged。</summary>
    private void OnModChanged()
    {
        if (_settingChecked) return;
        if (MODButton.IsChecked != true) { Reload(); return; }
        if (_fdr == null || !_fdr.HavePermission)
        {
            ShowError(new FDRParseException("本席不持有该计划", ACIDField.Text ?? ""));
            _settingChecked = true; MODButton.IsChecked = false; _settingChecked = false;
            return;
        }
        EnterEditMode(false);
        CREATEButton.IsEnabled = systemButton.IsEnabled = false;
        RTEField.Focus();
    }

    /// <summary>vatSys CREATEButton_CheckedChanged：呼号须为在线航空器；本席不持有的已有计划不能覆盖。</summary>
    private void OnCreateChanged()
    {
        if (_settingChecked) return;
        if (CREATEButton.IsChecked != true) { Reload(); return; }
        var callsign = (ACIDField.Text ?? "").Trim().ToUpperInvariant();
        string? error = callsign == "" ? "呼号无效"
            : _fdr != null && _fdr.Callsign == callsign && !_fdr.HavePermission ? "本席不持有该计划"
            : !Traffic.Tracks.Any(t => string.Equals(t.Callsign, callsign, StringComparison.OrdinalIgnoreCase) && t.GetRadarTrack() != null) ? "该呼号不在线"
            : null;
        if (error != null)
        {
            ShowError(new FDRParseException(error, callsign));
            _settingChecked = true; CREATEButton.IsChecked = false; _settingChecked = false;
            return;
        }
        var keep = _fdr;
        EnterEditMode(false);
        _fdr = keep;
        ACIDField.Text = callsign;
        ETDField.Text = SSRField.Text = OPDATAField.Text = "";
        TYPEField1.Text = "1";
        FRField.Text = "I";
        EQUIPField1.Text = "G";
        EQUIPField2.Text = "C";
        MODButton.IsEnabled = systemButton.IsEnabled = false;
        TYPEField2.Focus();
    }

    /// <summary>vatSys systemButton_CheckedChanged。</summary>
    private void OnSystemChanged()
    {
        if (_settingChecked) return;
        if (systemButton.IsChecked != true) { Reload(); return; }
        if (_fdr == null || !_fdr.HavePermission)
        {
            _settingChecked = true; systemButton.IsChecked = false; _settingChecked = false;
            return;
        }
        EnterEditMode(true);
        MODButton.IsEnabled = CREATEButton.IsEnabled = false;
        cflField.Focus();
    }

    /// <summary>vatSys EnterPressed。</summary>
    private void EnterPressed()
    {
        if (MODButton.IsChecked == true || CREATEButton.IsChecked == true) SubmitPlan();
        else if (systemButton.IsChecked == true) SubmitSystem();
        else Lookup();
    }

    private void SubmitPlan()
    {
        var callsign = MODButton.IsChecked == true ? _fdr?.Callsign ?? "" : (ACIDField.Text ?? "").Trim().ToUpperInvariant();
        FlightPlanInput p;
        try
        {
            p = FDP2.ParseFlightPlan(FRField.Text ?? "", DEPField.Text ?? "", DESField.Text ?? "", RTEField.Text ?? "", RMKField.Text ?? "",
                TYPEField1.Text ?? "", TYPEField2.Text ?? "", TYPEField3.Text ?? "", EQUIPField1.Text ?? "", EQUIPField2.Text ?? "",
                TASField.Text ?? "", RFLField.Text ?? "", ETDField.Text ?? "", EETField.Text ?? "", ALTNField.Text ?? "");
        }
        catch (FDRParseException ex) { ShowError(ex); return; }
        _ = Run();

        async Task Run()
        {
            SetBusy(true, "正在发送…");
            try
            {
                await FDP2.SubmitFlightPlanAsync(callsign, p);
                SetBusy(false);
                SetChecked(false);
                LoadFDR(FDP2.GetFDRs.FirstOrDefault(f => string.Equals(f.Callsign, callsign, StringComparison.OrdinalIgnoreCase)));
            }
            catch (FDRParseException ex) { SetBusy(false); ShowError(ex); }
            catch (Exception ex) { SetBusy(false); ShowError(ex.Message); }
        }
    }

    /// <summary>vatSys EnterPressed 的 systemButton 分支：只提交改过的项。</summary>
    private void SubmitSystem()
    {
        if (_fdr is not { } f) return;
        var inv = CultureInfo.InvariantCulture;
        try
        {
            // vatSys：SSR 留空 = 按 SSRAssignment.xml 自动分配。
            var ssr = (SSRField.Text ?? "").Trim();
            if (ssr.Length == 0) FDP2.SetASSR(f);
            else
            {
                int code;
                try { code = Convert.ToInt32(ssr, 8); } catch { ShowError("应答机编码无效"); return; }
                if (ssr.Length != 4 || code is < 0 or > 4095) { ShowError("应答机编码无效"); return; }
                if (code != f.AssignedSSRCode) FDP2.SetASSR(f, code);
            }
            if ((OPDATAField.Text ?? "") != f.LabelOpData) FDP2.SetLabelData(f, OPDATAField.Text ?? "");
            var prl = (prlField.Text ?? "").Trim();
            if (prl != (f.PRL >= 0 ? (f.PRL / 100).ToString("D3", inv) : "")) FDP2.SetPRL(f, prl);
            var cfl = (cflField.Text ?? "").Trim();
            if (cfl != f.CFLString)
            {
                FDP2.SetCFL(f, cfl);
                if (MMI.FindTrack(f) is { } track) track.NewCFL = true;
            }
        }
        catch (FDRParseException ex) { ShowError(ex); return; }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { ShowError(ex.Message); return; }
        SetChecked(false);
        LoadFDR(f);
    }

    /// <summary>vatSys EnterPressed 的查找分支：本地没有时联机向服务器请求，3 秒内仍没有就报错。</summary>
    private void Lookup()
    {
        var callsign = (ACIDField.Text ?? "").Trim().ToUpperInvariant();
        if (callsign == "") return;
        FDP2.FDR? Find() => FDP2.GetFDRs.FirstOrDefault(f => string.Equals(f.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
        if (Find() is { } found) { LoadFDR(found); return; }
        if (!Traffic.IsNetworkTraffic) { ResetFields(); ACIDField.Text = callsign; ShowError(new FDRParseException("没有该飞行计划", callsign)); return; }
        _ = Run();

        async Task Run()
        {
            SetBusy(true, "正在向服务器查询…");
            try
            {
                await CanFsd.RequestFlightPlanAsync(callsign);
                for (int i = 0; i < 30 && Find() == null; i++) await Task.Delay(100);
            }
            catch (Exception ex) { SetBusy(false); ShowError(ex.Message); return; }
            SetBusy(false);
            if (Find() is { } fdr) LoadFDR(fdr);
            else { ResetFields(); ACIDField.Text = callsign; ShowError(new FDRParseException("没有该飞行计划", callsign)); }
        }
    }

    /// <summary>vatSys ESCAPEButton_Click：退出修改 / 新建 / 系统模式，否则清空。</summary>
    private void EscapePressed()
    {
        if (_busy) return;
        if (MODButton.IsChecked == true || systemButton.IsChecked == true) { SetChecked(false); Reload(); }
        else if (CREATEButton.IsChecked == true) { SetChecked(false); ResetFields(); }
        else ResetFields();
        ACIDField.Focus();
    }

    private void SetBusy(bool busy, string text = "")
    {
        _busy = busy;
        ENTERButton.IsEnabled = ESCAPEButton.IsEnabled = !busy;
        if (busy) { ErrorLabel.Text = text; }
        else ClearError();
    }

    private void ShowError(FDRParseException ex) =>
        ShowError(ex.OffendingElement == "" ? ex.Cause : $"'{ex.OffendingElement}'：{ex.Cause}");

    private void ShowError(string message) => ErrorLabel.Text = message;

    private void ClearError() => ErrorLabel.Text = "";
}
