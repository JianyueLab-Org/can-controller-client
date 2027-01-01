using System.Globalization;
using Avalonia.Controls;
using vatsys;
using Area = vatsys.RestrictedAreas.RestrictedArea;
using Patterns = vatsys.DisplayMaps.Map.Patterns;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys RestrictedAreaWindow：按类型列出配置包的限制区，改上下限、线型和生效时段（UTC，HHMM；最多 5 段）。
/// 线型 None = 不画。“应用”只在本次运行有效，不写回配置包。DAIW 告警没有移植，所以该选项不可改。
/// </summary>
public partial class RestrictedAreaWindow : Window
{
    private readonly TextBox[] _starts, _ends;
    private List<Area> _shown = [];

    public RestrictedAreaWindow()
    {
        InitializeComponent();
        _starts = [startField, startField2, startField3, startField4, startField5];
        _ends = [endField, endField2, endField3, endField4, endField5];
        scrollBar.IsVisible = false; // 列表自带滚动条
        areaPanelLabel.Width = double.NaN;
        Canvas.SetLeft(areaPanelLabel, 301);
        DAIWtoggleButton.IsEnabled = false;
        filterDropDownBox.Items.Add("限制区");
        filterDropDownBox.Items.Add("危险区");
        filterDropDownBox.SelectedIndex = 0;
        filterDropDownBox.SelectionChanged += (_, _) => Fill();
        foreach (var pattern in Enum.GetValues<Patterns>()) lineDropDownBox.Items.Add(pattern.ToString());
        areaBox.SelectionChanged += (_, _) => Show(Selected);
        saveButton.Click += (_, _) => Apply();
        cancelButton.Click += (_, _) => Close();
        Fill();
    }

    private Area? Selected => areaBox.SelectedIndex >= 0 && areaBox.SelectedIndex < _shown.Count ? _shown[areaBox.SelectedIndex] : null;

    private void Fill()
    {
        var type = filterDropDownBox.SelectedIndex == 1 ? RestrictedAreas.AreaTypes.Danger : RestrictedAreas.AreaTypes.Restricted;
        _shown = RestrictedAreas.Instance.Areas.Where(a => a.Type == type).OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
        areaBox.Items.Clear();
        foreach (var area in _shown) areaBox.Items.Add(area.Name);
        Show(null);
    }

    private void Show(Area? area)
    {
        saveButton.IsEnabled = area != null;
        areaPanelLabel.Text = area?.Name ?? "";
        lowField.Text = area?.AltitudeFloor.ToString(CultureInfo.InvariantCulture) ?? "";
        hiField.Text = area?.AltitudeCeiling.ToString(CultureInfo.InvariantCulture) ?? "";
        lineDropDownBox.SelectedIndex = area == null ? -1 : (int)area.LinePattern;
        DAIWtoggleButton.IsChecked = area?.DAIWEnabled == true;
        for (int i = 0; i < _starts.Length; i++)
        {
            var activation = area?.Activations.ElementAtOrDefault(i);
            _starts[i].Text = activation is { H24: true } ? "H24" : activation?.RawStart ?? "";
            _ends[i].Text = activation is { H24: true } ? "" : activation?.RawEnd ?? "";
        }
    }

    private void Apply()
    {
        if (Selected is not { } area) return;
        if (!int.TryParse(lowField.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var low) || !int.TryParse(hiField.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var high) || low > high)
        {
            Errors.Add(new Exception("上下限高度无效。"), area.Name);
            return;
        }
        var activations = new List<Area.Activation>();
        for (int i = 0; i < _starts.Length; i++)
        {
            string start = (_starts[i].Text ?? "").Trim().ToUpperInvariant(), end = (_ends[i].Text ?? "").Trim();
            if (start.Length == 0 && end.Length == 0) continue;
            if (start == "H24") { activations.Add(new() { H24 = true }); continue; }
            if (!Area.Activation.TryParse(start, out _) || !Area.Activation.TryParse(end, out _))
            {
                Errors.Add(new Exception("生效时段应为 HHMM（UTC），全天写 H24。"), area.Name);
                return;
            }
            activations.Add(new(start, end));
        }
        (area.AltitudeFloor, area.AltitudeCeiling, area.Activations) = (low, high, activations);
        if (lineDropDownBox.SelectedIndex >= 0) area.LinePattern = (Patterns)lineDropDownBox.SelectedIndex;
        DisplayMaps.UpdateDynamicRMaps();
        MMI.RequestRedraw();
    }
}
