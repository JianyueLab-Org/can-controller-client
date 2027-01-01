using Avalonia.Controls;
using RadarClient.Account;
using RadarClient.Extensions;
using RadarClient.ViewModels;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 登录后打开的配置包页面，照 CRC NewProfileDialog：选好配置包才能按“打开”，只有一个时自动选中；
/// “管理配置包…”对应 CRC 的 Manage Installed ARTCCs，只有登录后才能用，关掉后重新读取本机的配置包。
/// 配置包从程序目录 Files\Profiles 读取。
/// </summary>
public partial class ProfileSetupWindow : Window
{
    private List<string> _paths = [];

    /// <summary>选好配置包，参数为路径（已记为上次使用的配置包）。</summary>
    public event Action<string>? ProfileChosen;

    public ProfileSetupWindow()
    {
        InitializeComponent();

        if (CanAccount.CurrentCid is { } cid)
            WelcomeLabel.Text = CanAccount.Password is null ? "请选择本次使用的配置包："
                : CanAccount.Verified ? $"已登录 {cid}，请选择本次使用的配置包："
                : $"账号服务器暂时连不上，{cid} 的密码会在连线时验证。请选择本次使用的配置包：";
        LoadProfiles(AppSettings.LastProfile);

        ManageButton.IsEnabled = CanAccount.IsSignedIn;
        ManageButton.Click += async (_, _) =>
        {
            if (!CanAccount.IsSignedIn) return;
            await new ProfileManageWindow().ShowDialog(this);
            LoadProfiles(ProfileList.SelectedIndex is var i and >= 0 ? _paths[i] : AppSettings.LastProfile);
            await CheckSectorUpdateAsync();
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

    private void LoadProfiles(string? select)
    {
        try { SectorPackages.Recover(); } // 上次更新中途退出时把旧配置包放回来
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _paths = Helpers.FindProfiles().ToList();
        ProfileList.Items.Clear();
        foreach (var path in _paths) ProfileList.Items.Add(Path.GetFileName(path));
        int index = select is null ? -1 : _paths.IndexOf(select);
        ProfileList.SelectedIndex = index >= 0 ? index : _paths.Count == 1 ? 0 : -1;
        ErrorLabel.Text = "本机还没有配置包。请在“管理配置包…”里从服务器安装，或手动放到 " + Helpers.GetProfilesFolder();
        ErrorLabel.IsVisible = _paths.Count == 0;
    }

    /// <summary>从服务器安装的配置包有新版时提示一行；查不到不提示。</summary>
    private async Task CheckSectorUpdateAsync()
    {
        var latest = await SectorPackages.LatestAsync();
        UpdateLabel.IsVisible = latest is not null && SectorPackages.HasOlderThan(latest.Version);
        UpdateLabel.Text = $"配置包有新版 {latest?.Version}，可在“管理配置包…”里更新。";
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ProfileList.Focus();
        await CheckSectorUpdateAsync();
    }
}
