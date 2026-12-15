using Avalonia.Controls;
using Avalonia.Layout;
using RadarClient.Account;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 配置包管理（预留，对应 CRC 的 Manage Installed ARTCCs）。服务器 API 未就绪：
/// 列出本机 Files\Profiles 里的配置包，安装 / 更新 / 卸载按钮不可用。
/// API 好了以后由 <see cref="CanAccount.ListAvailableProfilesAsync"/> 提供服务器列表，在这里补上下载和卸载。
/// </summary>
public partial class ProfileManageWindow : Window
{
    public ProfileManageWindow()
    {
        InitializeComponent();
        var installed = Helpers.FindProfiles().Select(Path.GetFileName).OfType<string>().Order().ToList();
        foreach (var name in installed) ProfileRows.Children.Add(Row(name, "已安装"));
        if (installed.Count == 0)
            ProfileRows.Children.Add(new TextBlock { Classes = { "muted" }, Margin = new(0, 6), Text = "本机没有配置包。" });
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (!CanAccount.IsSignedIn) { Close(); return; } // 只有登录后才能管理配置包
        if (await CanAccount.ListAvailableProfilesAsync() is { } available)
            StatusLabel.Text = $"服务器上有 {available.Count} 个配置包。"; // 接口就绪后在此合并列表
    }

    // CRC ArtccStatusView：两行（名称、状态），右侧 85 宽的按钮
    private static Control Row(string name, string status)
    {
        var grid = new Grid { Margin = new(0, 6), ColumnDefinitions = new("*,85"), RowDefinitions = new("Auto,Auto") };
        grid.Children.Add(new TextBlock { Text = name, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        var state = new TextBlock { Classes = { "caption" }, Text = status };
        Grid.SetRow(state, 1);
        grid.Children.Add(state);
        var button = new Button
        {
            Classes = { "wbutton" }, Content = "卸载", IsEnabled = false, Height = 22,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, "需要服务器接口，暂未开放");
        ToolTip.SetShowOnDisabled(button, true);
        Grid.SetColumn(button, 1);
        Grid.SetRowSpan(button, 2);
        grid.Children.Add(button);
        return grid;
    }
}
