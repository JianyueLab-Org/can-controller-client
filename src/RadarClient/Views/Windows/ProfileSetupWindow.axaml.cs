using Avalonia.Controls;
using RadarClient.Account;
using RadarClient.ViewModels;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 登录后打开的配置包页面，照 CRC NewProfileDialog：选好配置包才能按“打开”，只有一个时自动选中；
/// “管理配置包…”对应 CRC 的 Manage Installed ARTCCs，只有登录后才能用（服务器 API 未就绪，管理页先预留）。
/// 配置包从程序目录 Files\Profiles 读取。
/// </summary>
public partial class ProfileSetupWindow : Window
{
    private readonly List<string> _paths = Helpers.FindProfiles().ToList();

    /// <summary>选好配置包，参数为路径（已记为上次使用的配置包）。</summary>
    public event Action<string>? ProfileChosen;

    public ProfileSetupWindow()
    {
        InitializeComponent();

        if (CanAccount.CurrentCid is { } cid) WelcomeLabel.Text = $"已登录 {cid}，请选择本次使用的配置包：";
        foreach (var path in _paths) ProfileList.Items.Add(Path.GetFileName(path));
        int last = AppSettings.LastProfile is { } p ? _paths.IndexOf(p) : -1;
        if (last >= 0) ProfileList.SelectedIndex = last;
        else if (_paths.Count == 1) ProfileList.SelectedIndex = 0;
        if (_paths.Count == 0)
        {
            ErrorLabel.Text = "未找到配置包，请把配置包放到 " + Helpers.GetProfilesFolder();
            ErrorLabel.IsVisible = true;
        }

        ManageButton.IsEnabled = CanAccount.IsSignedIn;
        ManageButton.Click += (_, _) =>
        {
            if (CanAccount.IsSignedIn) new ProfileManageWindow().ShowDialog(this);
        };
        ProfileList.SelectionChanged += (_, _) => OpenButton.IsEnabled = ProfileList.SelectedIndex >= 0;
        OpenButton.IsEnabled = ProfileList.SelectedIndex >= 0;
        OpenButton.Click += (_, _) =>
        {
            if (ProfileList.SelectedIndex is not (var i and >= 0)) return;
            AppSettings.LastProfile = _paths[i];
            ProfileChosen?.Invoke(_paths[i]);
        };
        CancelButton.Click += (_, _) => Close();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ProfileList.Focus();
    }
}
