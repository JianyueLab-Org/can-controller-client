using Avalonia.Media;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 进程单的颜色（用户要求与客户端统一）：全部取自主题令牌，不用配置包的进程单颜色。
/// 配置包布局和插件里写的颜色标识按含义换成主题色；插件自己给出的 RGB 照用。
/// </summary>
internal static class StripTheme
{
    public const double Radius = 4;

    public static IBrush Window => Res("Brush.Bg.App");
    public static IBrush Back => Res("Brush.Bg.Panel");
    public static IBrush Line => Res("Brush.Border");
    public static IBrush CardLine => Res("Brush.Border.Control");
    public static IBrush FieldLine => Res("Brush.Border.Hover");
    public static IBrush Text => Res("Brush.Text");
    public static IBrush Muted => Res("Brush.Text.Muted");
    public static IBrush Hover => Res("Brush.Border.Control");
    public static IBrush Pressed => Res("Brush.Accent.Muted");
    public static IBrush Selected => Res("Brush.Accent.Subtle");
    public static IBrush SelectedLine => Res("Brush.Accent");
    public static IBrush Warning => Res("Brush.Warning");
    public static IBrush OnWarning => Res("Brush.Bg.App");

    private static IBrush Res(string key) => CrcToolWindow.Res(key, Brushes.Gray);

    /// <summary>次要字段用灰字，突出呼号、高度和航路。</summary>
    public static bool IsSecondary(string type) => type is "FDRState" or "ControllingSector" or "FlightRules" or "WakeTurbCategory" or "TAS";

    /// <summary>管辖绿、移交黄、已通报青，其余灰。</summary>
    public static IBrush State(MMI.HMIStates state) => state switch
    {
        MMI.HMIStates.Jurisdiction => Res("Brush.Success"),
        MMI.HMIStates.HandoverIn or MMI.HMIStates.HandoverOut => Res("Brush.Warning"),
        MMI.HMIStates.Announced or MMI.HMIStates.GhostJurisdiction => Res("Brush.Info"),
        _ => Muted
    };

    /// <summary>颜色标识对应的主题色；没有特别含义的（缺省、进程单底色和文字色、地图颜色等）返回 null。</summary>
    public static IBrush? Identity(Colours.Identities id) => id switch
    {
        Colours.Identities.Jurisdiction or Colours.Identities.JurisdictionIQL => State(MMI.HMIStates.Jurisdiction),
        Colours.Identities.Handover => State(MMI.HMIStates.HandoverIn),
        Colours.Identities.Announced or Colours.Identities.GhostJurisdiction => State(MMI.HMIStates.Announced),
        Colours.Identities.Preactive or Colours.Identities.PostJurisdiction or Colours.Identities.NonJurisdiction
            or Colours.Identities.NonJurisdictionIQL or Colours.Identities.NonInteractiveText => Muted,
        Colours.Identities.Warning or Colours.Identities.WindowWarning or Colours.Identities.CFLHighlight => Warning,
        Colours.Identities.Emergency or Colours.Identities.WindowEmergency => Res("Brush.Danger"),
        Colours.Identities.InteractiveText or Colours.Identities.HighlightedText => SelectedLine,
        _ => null
    };
}
