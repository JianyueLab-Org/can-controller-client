using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Xml;

namespace vatsys;

/// <summary>
/// 颜色，移植自 vatSys Colours：先读配置包 Colours.xml，缺的再从公共数据目录的 DefaultColours.xml 补齐。
/// 亮度按类别乘到颜色上（显示设置窗口），1 = 配置包原色。
/// </summary>
public static partial class Colours
{
    public enum Identities
    {
        Default, Custom, State, ASDBackground, GroundBackground, HighlightedText, WindowBackground, WindowBorder,
        WindowWarning, WindowEmergency, WindowButtonSelected, WindowButtonDepressed, InteractiveText, NonInteractiveText,
        GenericText, StripBackground, StripText, ListSeparator, ListSeparatorSelected, CPDLCMessageBackground,
        CPDLCDownlink, CPDLCUplink, CPDLCFreetext, CPDLCSendButton, PopupASDWindowBorderFocused, PrimaryMap,
        SecondaryMap, PRDArea, UserMap, Infill, GroundRunway, GroundTaxiway, GroundApron, GroundBuilding, GroundOther,
        Preactive, Jurisdiction, GhostJurisdiction, PostJurisdiction, JurisdictionIQL, Handover, Announced,
        NonJurisdictionIQL, NonJurisdiction, NonJurisdictionLabel, CFLHighlight, IdentFlash, Route,
        PostJurisdictionFlash, GroundUnknown, GroundArrival, GroundDeparture, GroundLocal, Warning, Emergency,
        StaticTools, DynamicTools, Frozen, SuperStable, Stable, Unstable, DelayMinor, DelayMajor, VSCSHotline,
        VSCSOpenHotline, VSCSColdline, VSCSOpenColdline, VSCSActiveFrequency, VSCSReceivingFrequency,
        VSCSButtonSelected, VSCSButtonDepressed, VSCSBackground, VSCSFrequencyWarning,
    }

    /// <summary>亮度类别（vatSys BrightnessCategory）；包含哪些颜色见 <see cref="CategoryOf"/>。</summary>
    public enum BrightnessCategory { PrimaryMap, SecondaryMap, Infill, Tool, Jurisdiction, NonJurisdictionLabel, NonJurisdiction }

    private static readonly float[] brightness = { 1, 1, 1, 1, 1, 1, 1 };

    public static float GetBrightness(BrightnessCategory category) => brightness[(int)category];
    public static void SetBrightness(BrightnessCategory category, float value) =>
        brightness[(int)category] = float.IsFinite(value) ? Math.Clamp(value, 0, 2) : 1;

    public static float ToolBrightness
    {
        get => GetBrightness(BrightnessCategory.Tool);
        set => SetBrightness(BrightnessCategory.Tool, value);
    }

    private static BrightnessCategory? CategoryOf(Identities id) => id switch
    {
        Identities.PrimaryMap or Identities.GroundApron or Identities.GroundBackground or Identities.GroundRunway or Identities.GroundTaxiway => BrightnessCategory.PrimaryMap,
        Identities.SecondaryMap or Identities.PRDArea or Identities.UserMap => BrightnessCategory.SecondaryMap,
        Identities.Infill => BrightnessCategory.Infill,
        Identities.Jurisdiction or Identities.Announced or Identities.PostJurisdiction or Identities.Handover => BrightnessCategory.Jurisdiction,
        Identities.NonJurisdiction => BrightnessCategory.NonJurisdiction,
        Identities.NonJurisdictionLabel => BrightnessCategory.NonJurisdictionLabel,
        Identities.StaticTools or Identities.DynamicTools or Identities.Route => BrightnessCategory.Tool,
        _ => null
    };

    private static Color Dim(Identities id, Color c)
    {
        if (CategoryOf(id) is not { } category || brightness[(int)category] is 1f) return c;
        int Scale(int v) => Math.Clamp((int)Math.Round(v * brightness[(int)category]), 0, 255);
        return Color.FromArgb(c.A, Scale(c.R), Scale(c.G), Scale(c.B));
    }

    private static readonly Dictionary<Identities, Color> allColours = new();
    private static readonly Dictionary<string, Color> customColours = new();
    private static readonly Dictionary<string, Color> customOverrides = new(); // 用户改的，优先于配置包

    public static bool Loaded;

    internal static void LoadColours()
    {
        var doc = new XmlDocument();
        try { doc.Load(Path.Combine(Profile.DatasetPath, "Colours.xml")); }
        catch (Exception ex) { Errors.Add(new Exception(ex.Message), "Colours.xml"); }

        foreach (XmlElement e in doc.GetElementsByTagName("Colour"))
        {
            var id = e.GetAttribute("id");
            if (string.IsNullOrEmpty(id)) continue;
            if (id == "WindowBackgound") id = "WindowBackground"; // vatSys 兼容旧拼写
            if (!Enum.TryParse<Identities>(id, out var identity)) continue;
            if (ReadRgb(e) is not { } colour) continue;
            var name = e["Name"]?.InnerText;
            if (identity == Identities.Custom && !string.IsNullOrEmpty(name))
                customColours.TryAdd(name, colour);
            else
                allColours[identity] = colour;
        }

        XmlDocument defaults = null;
        foreach (var identity in Enum.GetValues<Identities>())
        {
            if (identity is Identities.Default or Identities.Custom or Identities.State || allColours.ContainsKey(identity))
                continue;
            if (defaults == null)
            {
                defaults = new XmlDocument();
                try { defaults.Load(Path.Combine(Helpers.GetCommonDataFolder(), "DefaultColours.xml")); }
                catch
                {
                    Errors.Add(new Exception("找不到 DefaultColours.xml：" + Helpers.GetCommonDataFolder()), "Colours");
                    break;
                }
            }
            if (defaults.SelectSingleNode($"//*[@id='{identity}']") is XmlElement d && ReadRgb(d) is { } c)
                allColours[identity] = c;
        }
        Loaded = true;
    }

    private static Color? ReadRgb(XmlElement e) =>
        e["R"] != null && e["G"] != null && e["B"] != null
            ? Color.FromArgb(ToByte(e["R"].InnerText), ToByte(e["G"].InnerText), ToByte(e["B"].InnerText))
            : null;

    private static int ToByte(string s) => int.TryParse(s, out var v) ? Math.Clamp(v, 0, 255) : 0;

    /// <summary>找不到时返回暗洋红（与 vatSys GetColourDX 一样醒目，便于发现缺失）。</summary>
    public static Color GetColour(Identities id) => allColours.TryGetValue(id, out var c) ? Dim(id, c) : Color.DarkMagenta;

    /// <summary>按钮凹凸边的暗色 / 亮色（vatSys GetDarkColourDX / GetLightColourDX = ControlPaint.DarkDark / LightLight）。</summary>
    public static Color GetDarkColour(Identities id)
    {
#if WINDOWS
        return System.Windows.Forms.ControlPaint.DarkDark(GetColour(id));
#else
        var c = GetColour(id); // 非 Windows：近似为亮度降到很暗
        return Color.FromArgb(c.R / 4, c.G / 4, c.B / 4);
#endif
    }

    public static Color GetLightColour(Identities id)
    {
#if WINDOWS
        return System.Windows.Forms.ControlPaint.LightLight(GetColour(id));
#else
        var c = GetColour(id); // 非 Windows：近似为接近白色
        return Color.FromArgb(c.R + (255 - c.R) * 3 / 4, c.G + (255 - c.G) * 3 / 4, c.B + (255 - c.B) * 3 / 4);
#endif
    }

    /// <summary>SharpDX 颜色（vatSys 绘图用；插件也会调用）。找不到时 DarkMagenta。</summary>
    public static SharpDX.Color GetColourDX(Identities id) =>
        allColours.ContainsKey(id) && GetColour(id) is var c ? new SharpDX.Color(c.R, c.G, c.B) : SharpDX.Color.DarkMagenta;

    public static SharpDX.Color GetCustomColorDX(string name)
    {
        var c = GetCustomColour(name);
        return new SharpDX.Color(c.R, c.G, c.B);
    }

    public static Color GetCustomColour(string name) =>
        customOverrides.TryGetValue(name, out var c) || customColours.TryGetValue(name, out c) ? c : Color.AliceBlue;

    /// <summary>改配置包的自定义颜色（插件用，界面线程调用；配置包载入前后都可以），null 恢复配置包的。</summary>
    public static void OverrideCustomColour(string name, Color? colour)
    {
        if (colour is { } c) customOverrides[name] = c;
        else customOverrides.Remove(name);
    }

    public static bool CustomColourExists(string name) => customColours.ContainsKey(name);
}
