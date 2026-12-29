using Avalonia.Controls;
using vatsys;
using Category = vatsys.Colours.BrightnessCategory;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys DisplaySettingsWindow：7 类亮度（滑块 5 = 配置包原色）、标牌 / 地图字号、引线长度、罗盘、比例尺、管制员列表。
/// 改动立即生效，关闭窗口时保存。
/// </summary>
public partial class DisplaySettingsWindow : Window
{
    private static readonly string[] Leaders = ["短", "中", "长"];
    private readonly (Slider Slider, Category Category)[] _sliders;

    public DisplaySettingsWindow()
    {
        InitializeComponent();
        _sliders =
        [
            (mapSlider, Category.PrimaryMap), (map2Slider, Category.SecondaryMap), (infillSlider, Category.Infill), (toolSlider, Category.Tool),
            (jurisSlider, Category.Jurisdiction), (nonJurisLabelSlider, Category.NonJurisdictionLabel), (nonJurisTrackSlider, Category.NonJurisdiction)
        ];
        foreach (var (slider, category) in _sliders)
        {
            slider.TickFrequency = 1;
            slider.IsSnapToTickEnabled = true;
            slider.Value = Math.Round(Colours.GetBrightness(category) * 5);
            slider.ValueChanged += (_, _) => { Colours.SetBrightness(category, (float)(slider.Value / 5)); MMI.RequestRedraw(); };
        }
        resetButton.Click += (_, _) => { foreach (var (slider, _) in _sliders) slider.Value = 5; };

        var display = ClientSettings.Current.Display;
        Fonts(labelSizeDropDown, display.LabelFontSize, size => display.LabelFontSize = size);
        Fonts(mapSizeDropDown, display.MapFontSize, size => display.MapFontSize = size);
        foreach (var name in Leaders) leaderSizeDropDown.Items.Add(name);
        leaderSizeDropDown.SelectedIndex = Math.Clamp(Track.LABEL_LENGTH_DEFAULT, 0, 2);
        leaderSizeDropDown.SelectionChanged += (_, _) =>
        {
            // 同 vatSys：新的默认长度也用到已有的标牌
            Track.LABEL_LENGTH_DEFAULT = Math.Max(0, leaderSizeDropDown.SelectedIndex);
            foreach (var track in Traffic.Tracks) track.ASDLabelLeaderLength = track.ASMGCSLabelLeaderLength = Track.LABEL_LENGTH_DEFAULT;
            MMI.RequestRedraw();
        };

        Toggle(compassRoseButton, MMI.CompassRose, on => MMI.CompassRose = on);
        Toggle(scaleMarkerButton, MMI.ScaleMarker, on =>
        {
            ClientSettings.Current.ShowScaleMarker = MMI.ScaleMarker = on;
            ClientSettings.NotifyApplied();
        });
        Toggle(atcListButton, MMI.ATCList, on => MMI.ATCList = on);
        Toggle(atcList2Button, MMI.ATCList2, on => MMI.ATCList2 = on);
        Toggle(atcListFilterButton, MMI.ATCListFilterNonATC, on => MMI.ATCListFilterNonATC = on);
        Closed += (_, _) => DisplayState.Remember();
    }

    private static void Fonts(ComboBox box, int current, Action<int> apply)
    {
        foreach (var (name, _) in DisplayState.FontSizes) box.Items.Add(name);
        box.SelectedIndex = Array.FindIndex(DisplayState.FontSizes, f => f.Size == current);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            apply(DisplayState.FontSizes[box.SelectedIndex].Size);
            MMI.RequestRedraw();
        };
    }

    private static void Toggle(CheckBox box, bool current, Action<bool> apply)
    {
        box.IsChecked = current;
        box.IsCheckedChanged += (_, _) => { apply(box.IsChecked == true); MMI.RequestRedraw(); };
    }
}
