using System;
#if WINDOWS
using System.Windows.Forms;
#endif

namespace vatsys.Plugin;

// 插件接口与自定义项，与 vatSys vatsys.Plugin 命名空间下的同名类型一致。

public interface IPlugin
{
    string Name { get; }
    void OnFDRUpdate(FDP2.FDR updated);
    void OnRadarTrackUpdate(RDP.RadarTrack updated);
}

public interface ILabelPlugin : IPlugin
{
    CustomLabelItem GetCustomLabelItem(string itemType, Track track, FDP2.FDR flightDataRecord, RDP.RadarTrack radarTrack);
    CustomColour SelectASDTrackColour(Track track);
    CustomColour SelectGroundTrackColour(Track track);
}

public interface IStripPlugin : IPlugin
{
    CustomStripItem GetCustomStripItem(string itemType, Track track, FDP2.FDR flightDataRecord, RDP.RadarTrack radarTrack);
}

public class CustomColour
{
    public byte R;
    public byte A;
    public byte B;
    public byte G;

    public CustomColour(byte red, byte green, byte blue) : this(red, green, blue, byte.MaxValue) { }

    public CustomColour(byte red, byte green, byte blue, byte alpha)
    {
        R = red;
        G = green;
        B = blue;
        A = alpha;
    }
}

public enum CustomLabelItemMouseButton { Left, Middle, Right }

public class CustomLabelItem
{
    public string Type;
    public Colours.Identities ForeColourIdentity;
    public CustomColour CustomForeColour;
    public Colours.Identities BackColourIdentity;
    public CustomColour CustomBackColour;
    public Colours.Identities BorderColourIdentity;
    public CustomColour CustomBorderColour;
    public string Text;
    public BorderFlags Border;
    public Action<CustomLabelItemMouseClickEventArgs> OnMouseClick;

    public bool Click(CustomLabelItemMouseButton button, Track track) => Click(button, MMI.ClickspotTypes.Label_Custom_Item, track);

    public bool Click(CustomLabelItemMouseButton button, MMI.ClickspotTypes action, Track track)
    {
        if (OnMouseClick == null) return false;
        var args = new CustomLabelItemMouseClickEventArgs(button, action, this, track);
        try { OnMouseClick(args); }
        catch (Exception ex) { Errors.Add(ex, "Plugins"); }
        return args.Handled;
    }
}

public class CustomStripItem
{
    public string Type;
    public Colours.Identities ForeColourIdentity;
    public CustomColour CustomForeColour;
    public Colours.Identities BackColourIdentity;
    public CustomColour CustomBackColour;
    public Colours.Identities BorderColourIdentity;
    public CustomColour CustomBorderColour;
    public string Text;
    public BorderFlags Border;
    public Action<CustomLabelItemMouseClickEventArgs> OnMouseClick;
}

public class CustomLabelItemMouseClickEventArgs : EventArgs
{
    public CustomLabelItemMouseButton Button { get; }
    public MMI.ClickspotTypes ClickspotType { get; }
    public CustomLabelItem Item { get; }
    public Track Track { get; }
    public bool Handled { get; set; }

    public CustomLabelItemMouseClickEventArgs(CustomLabelItemMouseButton button, MMI.ClickspotTypes clickspot, CustomLabelItem item, Track track)
    {
        Button = button;
        ClickspotType = clickspot;
        Item = item;
        Track = track;
    }
}

public class CustomStripItemMouseClickEventArgs : EventArgs
{
    public CustomLabelItemMouseButton Button { get; }
    public MMI.ClickspotTypes ClickspotType { get; }
    public CustomStripItem Item { get; }
    public Track Track { get; }
    public bool Handled { get; set; }

    internal CustomStripItemMouseClickEventArgs(CustomLabelItemMouseButton button, MMI.ClickspotTypes clickspot, CustomStripItem item, Track track)
    {
        Button = button;
        ClickspotType = clickspot;
        Item = item;
        Track = track;
    }
}

public enum CustomToolStripMenuItemCategory { Custom, Settings, Windows, Maps, Tools, Messages, Info }

public enum CustomToolStripMenuItemWindowType { Main, ASD, ASMGCS }

#if WINDOWS
public class CustomToolStripMenuItem
{
    public CustomToolStripMenuItemWindowType Window;
    public CustomToolStripMenuItemCategory Category;
    public string CustomCategoryName;
    public ToolStripItem Item;

    public CustomToolStripMenuItem(CustomToolStripMenuItemWindowType window, CustomToolStripMenuItemCategory existingCategory, ToolStripItem item)
    {
        Window = window;
        Category = existingCategory;
        Item = item;
    }

    public CustomToolStripMenuItem(CustomToolStripMenuItemWindowType window, string customCategory, ToolStripItem item)
    {
        Window = window;
        Category = CustomToolStripMenuItemCategory.Custom;
        CustomCategoryName = customCategory;
        Item = item;
    }
}
#endif
