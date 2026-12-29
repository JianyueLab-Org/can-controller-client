using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using vatsys;

namespace RadarClient;

/// <summary>
/// 要保存的雷达显示设置（vatSys Properties.Settings 的显示部分），是 client-settings.json 的 Display 节。
/// 标牌过滤、快速查看全部和 SSR 呼号不保存：下次启动时航迹或呼号不见了不容易发现原因。
/// </summary>
public sealed class DisplayState
{
    public static readonly (string Name, int Size)[] FontSizes = [("特小", 16), ("小", 18), ("大", 24), ("特大", 28)];
    public const int DefaultFontSize = 18;

    /// <summary>上次的席位名称，启动时载入（配置包里没有就用第一个）。</summary>
    public string Position { get; set; } = "";
    public int HistoryDots { get; set; } = 4;
    public int VelocityVectors { get; set; }
    public bool ExtendedLabels { get; set; }
    public bool SharedLabels { get; set; }

    public MMI.SRPTypes SrpType { get; set; } = MMI.SRPTypes.Time;
    public int SrpValue { get; set; } = 10;
    public bool SrpDefaultOn { get; set; }

    public bool CompassRose { get; set; }
    public bool AtcList { get; set; }
    public bool AtcList2 { get; set; }
    public bool AtcListFilterNonAtc { get; set; }
    public bool TerrainHeights { get; set; }

    /// <summary>主雷达上比例尺和管制员列表的左上角（画面像素）。</summary>
    public double ScaleX { get; set; } = 240;
    public double ScaleY { get; set; } = 100;
    public double AtcListX { get; set; } = 8;
    public double AtcListY { get; set; } = 300;

    public int MapFontSize { get; set; } = DefaultFontSize;
    public int LabelFontSize { get; set; } = DefaultFontSize;
    /// <summary>新航迹的标牌引线长度：0 短，1 中，2 长。</summary>
    public int LeaderLength { get; set; } = 1;
    /// <summary>各类亮度，1 = 配置包原色。</summary>
    public Dictionary<Colours.BrightnessCategory, float> Brightness { get; set; } = new();

    /// <summary>各窗口上次的位置，键是窗口名（进程单窗口另存在 StripWindows）。</summary>
    public Dictionary<string, ClientSettings.WindowPlacement> Windows { get; set; } = new();
    public bool MainMaximized { get; set; }

    [JsonIgnore] public int EffectiveMapFontSize => Math.Clamp(MapFontSize, 8, 48);
    [JsonIgnore] public int EffectiveLabelFontSize => Math.Clamp(LabelFontSize, 8, 48);

    /// <summary>启动时把保存的值设到雷达。</summary>
    public void Apply()
    {
        MMI.HistoryDots = Math.Clamp(HistoryDots, 0, 9);
        MMI.VelocityVectors = Math.Clamp(VelocityVectors, 0, 15);
        (MMI.ExtendedLabels, MMI.SharedLabels) = (ExtendedLabels, SharedLabels);
        MMI.SetGlobalShortRouteProbe(SrpType, SrpValue, SrpDefaultOn);
        (MMI.CompassRose, MMI.ATCList, MMI.ATCList2, MMI.ATCListFilterNonATC, MMI.TerrainHeights) = (CompassRose, AtcList, AtcList2, AtcListFilterNonAtc, TerrainHeights);
        Track.LABEL_LENGTH_DEFAULT = Math.Clamp(LeaderLength, 0, 2);
        foreach (var category in Enum.GetValues<Colours.BrightnessCategory>())
            Colours.SetBrightness(category, Brightness.GetValueOrDefault(category, 1));
    }

    /// <summary>把雷达当前的值记下来并保存（菜单和显示设置窗口改过之后调用）。</summary>
    public static void Remember()
    {
        var s = ClientSettings.Current.Display;
        (s.HistoryDots, s.VelocityVectors, s.ExtendedLabels, s.SharedLabels) = (MMI.HistoryDots, MMI.VelocityVectors, MMI.ExtendedLabels, MMI.SharedLabels);
        (s.SrpType, s.SrpValue, s.SrpDefaultOn) = (MMI.SRPType, MMI.SRPValue, MMI.SRPDefaultOn);
        (s.CompassRose, s.AtcList, s.AtcList2, s.AtcListFilterNonAtc, s.TerrainHeights) = (MMI.CompassRose, MMI.ATCList, MMI.ATCList2, MMI.ATCListFilterNonATC, MMI.TerrainHeights);
        s.LeaderLength = Track.LABEL_LENGTH_DEFAULT;
        s.Brightness = Enum.GetValues<Colours.BrightnessCategory>().Where(c => Colours.GetBrightness(c) != 1).ToDictionary(c => c, Colours.GetBrightness);
        ClientSettings.Current.Save();
    }

    /// <summary>窗口打开前恢复位置（能调大小的连同大小），关闭时记下。标题栏不在任何屏幕上时不恢复。</summary>
    public static void TrackPlacement(Window window, string key)
    {
        bool sized = window is { CanResize: true, SizeToContent: SizeToContent.Manual };
        if (ClientSettings.Current.Display.Windows.TryGetValue(key, out var p) &&
            window.Screens.All.Any(s => s.WorkingArea.Contains(new PixelPoint(p.X + 60, p.Y + 10))))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(p.X, p.Y);
            if (sized && p.Width >= Math.Max(80, window.MinWidth) && p.Height >= Math.Max(60, window.MinHeight)) (window.Width, window.Height) = (p.Width, p.Height);
        }
        window.Closing += (_, _) =>
        {
            if (window.WindowState != WindowState.Normal) return;
            ClientSettings.Current.Display.Windows[key] = new(window.Position.X, window.Position.Y, window.Bounds.Width, window.Bounds.Height);
            ClientSettings.Current.Save();
        };
    }
}
