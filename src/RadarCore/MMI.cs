using System;
using System.Collections.Generic;
using System.Linq;
#if WINDOWS
using System.Drawing;
using System.Windows.Forms;
using vatsys.Plugin;
#endif

namespace vatsys;

/// <summary>
/// 人机界面全局状态（vatSys MMI）。这里是已经接入本程序的部分：席位、管辖扇区、动态填充、重绘请求、插件菜单项、GUI 线程调用。
/// 插件引用的其余成员在 Generated.cs（暂为空实现）。宿主（RadarClient）通过 Host* 成员接收通知。
/// </summary>
public static partial class MMI
{
    public enum ClickspotTypes
    {
        Null, BRL, Track_Select, Track_IQL, Label_CPrompt, Label_Runway, Label_Warning, Label_Emerg, Label_ACID_Menu,
        Label_Extend_Toggle, Label_SAR_Popup, Label_CPDLC_Menu, Label_CPDLC_Message_Toggle, Label_CPDLC_Editor,
        Label_Field18_Popup, Label_PRL_Popup, Label_CFL_Popup, Label_NewCFL_Toggle, Label_PRW_Popup, Label_WX_L_Popup,
        Label_WX_R_Popup, Label_OpData_Popup, Label_Toggle, Label_Toggle_1, Label_Toggle_2, Label_Toggle_3, Label_Move,
        Label_Custom_Item, Graphic_Route_PETO, Graphic_Route_Extend, Graphic_Route_Move, LATC, TOP, ATC_List_PM,
        ATC_List_Move, Scale_Marker, TextArea_Edit, TextArea_Move, TextArea_Delete, LatLonPoint_Delete, LatLonPoint_Copy,
        TFMS_Ladder, TFMS_Scroll_Reset, TFMS_Flight, TFMS_Blockout, Strip_CFL_Expand, Strip_Select, Strip_Cock,
        Strip_State, Strip_Controller, Strip_Extend, Strip_ATD, Strip_SIDSTAR, Strip_SIDSTAR_Expand, Strip_Point,
        Strip_Point_Expand, Strip_Point_DCT, Strip_MPR_Arm, Strip_PCL, Strip_ETO, Strip_GlobalOps, Strip_LocalOps,
        Strip_Delete, Strip_ASSR, Strip_PDC_Editor, Strip_PDC_Acknowledge, VSCS_Page_Setup, VSCS_Page_Coord,
        VSCS_Page_DirectText, VSCS_Page_Monitor, VSCS_Button_Freq, VSCS_Button_Freq_Idle, VSCS_Button_Freq_Recv,
        VSCS_Button_Freq_Trans, VSCS_Button_Freq_Edit, VSCS_Button_Freq_Remove, VSCS_Button_Freq_Primary,
        VSCS_Button_Freq_Speaker, VSCS_Button_Line, VSCS_Button_Clear, VSCS_Button_Setup, VSCS_Button_Setup_Devices,
        VSCS_Button_Setup_SelectFreq, VSCS_Button_Setup_SpeakerAll, VSCS_Button_Setup_SpeakerTones,
        VSCS_Button_Setup_MuteInput, VSCS_Button_Group, VSCS_Button_Monitor_ATIS, SequenceLadder_Bar,
        SequenceLadder_Flight_Select, SequenceLadder_Flight_Callsign,
    }

    // ---------- 宿主接口 ----------

    /// <summary>宿主设置：在 GUI 线程执行（InvokeOnGUI 用）。</summary>
    public static Action<Action> HostInvoke { get; set; } = a => a();

    /// <summary>需要重绘雷达显示（RequestRedraw）。</summary>
    public static event EventHandler HostRedrawRequested;

    // ---------- 席位 / 扇区 ----------

    private static LogicalPositions.Position primePosition;
    private static List<SectorsVolumes.Sector> sectorsControlled = new();
    private static bool dynamicInfill = true;

    public static LogicalPositions.Position PrimePosition => primePosition;

    public static event EventHandler PrimePositonChanged;

    public static event EventHandler SectorsControlledChanged;

    public static IList<SectorsVolumes.Sector> SectorsControlled => sectorsControlled.AsReadOnly();

    /// <summary>当前主显示中心（vatSys MainASDCentre），由雷达显示更新。</summary>
    public static Coordinate MainASDCentre { get; set; } = Coordinate.Zero;

    /// <summary>在雷达上显示可见中心和可见范围圈（vatSys MMI.VisCenters）。</summary>
    public static bool VisCenters { get; set; }

    /// <summary>在雷达上显示比例尺（vatSys MMI.ScaleMarker）。</summary>
    public static bool ScaleMarker { get; set; } = true;

    public static bool DynamicInfill
    {
        get => dynamicInfill;
        set
        {
            if (dynamicInfill == value) return;
            dynamicInfill = value;
            RequestRedraw(redrawBackground: true);
        }
    }

    /// <summary>选择席位（vatSys SetPrimePosition）：未连线时以席位的扇区为管辖扇区。</summary>
    public static void SetPrimePosition(LogicalPositions.Position position)
    {
        if (primePosition == position) return;
        primePosition = position;
        if (position != null)
            SetControlledSectors(position.Sectors.ToList());
        PrimePositonChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void SetControlledSectors() => SetControlledSectors(sectorsControlled.Where(s => !s.IsDummy).ToList());

    /// <summary>设置管辖扇区，重建动态填充（vatSys MMI.SetControlledSectors 中与显示有关的部分）。</summary>
    public static void SetControlledSectors(List<SectorsVolumes.Sector> sectors)
    {
        sectorsControlled = sectors.ToList();
        DisplayMaps.UpdateDynamicInfill();
        SectorsControlledChanged?.Invoke(null, EventArgs.Empty);
        RequestRedraw(redrawBackground: true);
    }

    public static void RequestRedraw(bool redrawBackground = false, bool coloursChanged = false, bool fontChanged = false) =>
        HostRedrawRequested?.Invoke(null, EventArgs.Empty);

#if WINDOWS
    // ---------- 插件菜单项 ----------

    public static List<CustomToolStripMenuItem> PluginMenuItems { get; private set; } = new();
    public static CustomToolStripMenuItem[] SnapshotPluginMenuItems()
    {
        lock (PluginMenuItems) return PluginMenuItems.ToArray();
    }

    /// <summary>插件菜单项增删（宿主把它们放进对应菜单）。参数：菜单项、是否删除。</summary>
    public static event Action<CustomToolStripMenuItem, bool> HostPluginMenuItemsChanged;

    public static void AddCustomMenuItem(CustomToolStripMenuItem item)
    {
        if (item == null) return;
        lock (PluginMenuItems)
        {
            if (PluginMenuItems.Contains(item)) return;
            PluginMenuItems.Add(item);
        }
        HostPluginMenuItemsChanged?.Invoke(item, false);
    }

    public static void RemoveCustomMenuItem(CustomToolStripMenuItem item)
    {
        lock (PluginMenuItems)
            if (item == null || !PluginMenuItems.Remove(item)) return;
        HostPluginMenuItemsChanged?.Invoke(item, true);
    }

    public static void InvokeOnGUI(MethodInvoker method) => HostInvoke(() => method());

    // ---------- 字体（与 vatSys 相同：Terminus (TTF) 像素字号） ----------

    public static Font eurofont_xlrg = new("Terminus (TTF)", 28f, FontStyle.Bold, GraphicsUnit.Pixel);
    public static Font eurofont_lrg = new("Terminus (TTF)", 24f, FontStyle.Bold, GraphicsUnit.Pixel);
    public static Font eurofont_sml = new("Terminus (TTF)", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
    public static Font eurofont_xsml = new("Terminus (TTF)", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
    public static Font eurofont_winsml = new("Terminus (TTF)", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
    public static Font eurofont_winverysml = new("Terminus (TTF)", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
    public static float FontWidth_Extrasmall = -1f;
    public static float FontHeight_Extrasmall = -1f;

    public static Font ASDMainFont => eurofont_sml;
    public static Font ASDMapFont => eurofont_sml;
#endif
}
