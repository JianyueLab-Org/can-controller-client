using System.Globalization;
using RadarClient.Extensions;
using RadarClient.Views;
using vatsys;
using vatsys.Plugin;

namespace CANPlugin;

/// <summary>
/// CAN 公制高度层插件。向 vatSys 兼容层登记（Plugins.RegisterHost），提供配置包 Labels.xml / Strips.xml 里的公制项：
///   LABEL_ITEM_CFL_METRIC  许可高度（百米三位，块高度 “084B092”，目视 “VSA”）；左键打开 S / FT 双制式菜单
///   LABEL_ITEM_RFL_METRIC  申请巡航高度
///   LABEL_ITEM_MCL_METRIC  当前高度
///   LABEL_ITEM_GS_METRIC   地速（十公里 / 小时三位，850 km/h → 085）
/// </summary>
public sealed class Plugin : ICanPlugin, ILabelPlugin, IStripPlugin
{
    public string Name => "公制高度层";

    public void Initialize(MainWindow mainWindow, string pluginDirectory) => Plugins.RegisterHost(this);

    public void Dispose()
    {
        Plugins.UnregisterHost(this);
        MetricCflMenu.CloseCurrent();
    }

    public void OnFDRUpdate(FDP2.FDR updated) { }

    public void OnRadarTrackUpdate(RDP.RadarTrack updated) { }

    public CustomColour? SelectASDTrackColour(Track track) => null;

    public CustomColour? SelectGroundTrackColour(Track track) => null;

    public CustomLabelItem? GetCustomLabelItem(string itemType, Track track, FDP2.FDR fdr, RDP.RadarTrack radarTrack)
    {
        if (ItemText(itemType, fdr, radarTrack) is not { } text) return null;
        var item = new CustomLabelItem { Type = itemType, Text = text };
        if (itemType == "LABEL_ITEM_CFL_METRIC")
        {
            // 同原生 CFL 项：新指令高度高亮；中键 Label_NewCFL_Toggle 由客户端处理
            if (track is { NewCFL: true }) item.ForeColourIdentity = Colours.Identities.CFLHighlight;
            item.OnMouseClick = e => OnCflClick(e, fdr, fromLabel: true);
        }
        return item;
    }

    public CustomStripItem? GetCustomStripItem(string itemType, Track track, FDP2.FDR fdr, RDP.RadarTrack radarTrack)
    {
        if (ItemText(itemType, fdr, radarTrack) is not { } text) return null;
        var item = new CustomStripItem { Type = itemType, Text = text };
        if (itemType == "LABEL_ITEM_CFL_METRIC") item.OnMouseClick = e => OnCflClick(e, fdr, fromLabel: false);
        return item;
    }

    private static string? ItemText(string itemType, FDP2.FDR? fdr, RDP.RadarTrack? radar) => itemType switch
    {
        "LABEL_ITEM_CFL_METRIC" => CflText(fdr),
        "LABEL_ITEM_RFL_METRIC" => fdr is { RFL: > 0 } ? MetricLevels.Hectometres(fdr.RFL) : "   ",
        "LABEL_ITEM_MCL_METRIC" => radar is { CorrectedAltitude: >= 0 } ? MetricLevels.Hectometres(radar.CorrectedAltitude) : "   ",
        "LABEL_ITEM_GS_METRIC" => radar is { GroundSpeed: >= 0 }
            ? Math.Round(radar.GroundSpeed * 1.852 / 10, MidpointRounding.AwayFromZero).ToString("000", CultureInfo.InvariantCulture)
            : "   ",
        _ => null
    };

    /// <summary>vatSys 的 CFL 取值：-1 未设，1 = 000（地面），2 = VSA；块高度 CFLLower + CFLUpper。</summary>
    private static string CflText(FDP2.FDR? fdr)
    {
        if (fdr == null) return "   ";
        static string Level(int feet) => feet switch { 2 => "VSA", 1 => "000", < 0 => "", _ => MetricLevels.Hectometres(feet) };
        if (fdr.CFLLower >= 0 && fdr.CFLUpper >= 0) return Level(fdr.CFLLower) + "B" + Level(fdr.CFLUpper);
        int single = Math.Max(fdr.CFLLower, fdr.CFLUpper);
        return single < 0 ? "   " : Level(single);
    }

    private static void OnCflClick(CustomLabelItemMouseClickEventArgs e, FDP2.FDR? fdr, bool fromLabel)
    {
        // 只接管左键；没有修改权限时交给客户端原有处理
        if (e.Button != CustomLabelItemMouseButton.Left || fdr is not { HavePermission: true } || LabelClick.Source is not { } source) return;
        e.Handled = true;
        MetricCflMenu.Open(source, LabelClick.Screen, fdr, e.Track, markNew: fromLabel);
    }
}
