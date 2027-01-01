using Avalonia.Controls;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys METWindow：向网络要机场的 METAR，或在线席位的 ATIS（管制员信息）。
/// “请求”查询并显示在本窗口，下面记录本次查过的内容；“显示”把当前内容放到单独的小窗口。
/// 配置包 MET.xml 里的 TAF / NOTAM 网址没有接（多数已停用）。
/// </summary>
public partial class METWindow : Window
{
    private string _waiting = "";
    private string _title = "";

    public METWindow()
    {
        InitializeComponent();
        scrollBar1.IsVisible = false; // 文本框自带滚动条
        typeDropDown.Items.Add("METAR");
        typeDropDown.Items.Add("ATIS");
        typeDropDown.SelectedIndex = 0;
        textLabel2.Text = "机场";
        typeDropDown.SelectionChanged += (_, _) => { textLabel2.Text = IsAtis ? "呼号" : "机场"; Update(); };
        icaoField.MaxLength = 12;
        icaoField.TextChanged += (_, _) => Update();
        requestButton.IsDefault = true;
        requestButton.Click += async (_, _) => await RequestAsync();
        displayButton.Click += (_, _) =>
        {
            if (Owner is Window owner) new InfoDisplayWindow(_title, infoDisplayBox.Text ?? "").Show(owner);
        };
        CanFsd.AtisReceived += OnAtis;
        CanClearance.MetarChanged += OnMetar;
        Closed += (_, _) => { CanFsd.AtisReceived -= OnAtis; CanClearance.MetarChanged -= OnMetar; };
        Opened += (_, _) => icaoField.Focus();
        Update();
    }

    private bool IsAtis => typeDropDown.SelectedIndex == 1;
    private string Address => (icaoField.Text ?? "").Trim().ToUpperInvariant();

    private void Update()
    {
        requestButton.IsEnabled = Network.IsConnected && (IsAtis ? Address.Length >= 2 : Address.Length == 4);
        displayButton.IsEnabled = !string.IsNullOrEmpty(infoDisplayBox.Text) && _title.Length > 0;
    }

    private async Task RequestAsync()
    {
        var address = _waiting = Address;
        _title = "";
        infoDisplayBox.Text = "正在请求…";
        Update();
        try
        {
            if (IsAtis) await CanFsd.RequestAtisAsync(address);
            else CanClearance.RequestMetar(address, force: true);
        }
        catch (Exception ex) { infoDisplayBox.Text = "请求失败：" + ex.Message; _waiting = ""; return; }
        DispatcherTimer.RunOnce(() => { if (_waiting == address) { infoDisplayBox.Text = "没有收到回答。"; _waiting = ""; } }, TimeSpan.FromSeconds(10));
    }

    private void OnMetar(string airport) { if (!IsAtis) Dispatcher.UIThread.Post(() => Show(airport, "METAR", CanClearance.Metar(airport))); }

    private void OnAtis(string callsign, string[] lines) =>
        Dispatcher.UIThread.Post(() => Show(callsign, "ATIS", lines.Length > 0 ? string.Join("\n", lines) : "该席位没有 ATIS。"));

    private void Show(string address, string type, string text)
    {
        if (_waiting != address) return;
        _waiting = "";
        _title = $"{address} {type}";
        infoDisplayBox.Text = text;
        richTextBox.Text = $"{DateTime.UtcNow:HH:mm} {_title}\n{text}\n\n{richTextBox.Text}";
        Update();
    }
}
