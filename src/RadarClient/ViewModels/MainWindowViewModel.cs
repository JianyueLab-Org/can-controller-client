using System.Diagnostics;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using vatsys;

namespace RadarClient.ViewModels;

/// <summary>
/// 主窗口：菜单栏状态项（UTC 时钟、席位、频率、范围）与配置包加载。
/// 与 vatSys 相同，一次运行只加载一个配置包（vatsys.Profile 是全局的）；切换配置包会记下选择并重启程序。
/// </summary>
public partial class MainWindowViewModel : ViewModelBase
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    [ObservableProperty] private string _clock = "";
    [ObservableProperty] private string _positionName = "Position"; // vatSys positionToolStripDisplay 未选席位时的文字
    /// <summary>已连线（vatSys 把席位显示反色：GenericText 底、WindowBackground 字）。</summary>
    [ObservableProperty] private bool _online;
    [ObservableProperty] private string _frequency = "199.998"; // 未开频时 vatSys 显示 199.998
    [ObservableProperty] private string _rangeText = "";
    [ObservableProperty] private string _statusText = "";

    /// <summary>配置包已加载（地图、扇区、席位可用）。</summary>
    [ObservableProperty] private bool _profileLoaded;
    [ObservableProperty] private string? _loadingMessage;

    public IReadOnlyList<string> ProfilePaths { get; } = Helpers.FindProfiles().ToList();

    public MainWindowViewModel()
    {
        UpdateClock();
        _timer.Tick += (_, _) => UpdateClock();
        _timer.Start();
    }

    private void UpdateClock() => Clock = DateTime.UtcNow.ToString("HH:mm:ss");

    /// <summary>选择配置包：尚未加载则直接加载；已加载则记下选择并重启程序（vatSys 的“切换配置”也是重启）。</summary>
    public async Task SelectProfileAsync(string path)
    {
        if (vatsys.Profile.Loaded)
        {
            AppSettings.LastProfile = path;
            Restart();
            return;
        }
        LoadingMessage = $"正在加载配置包 {System.IO.Path.GetFileName(path)}…";
        try
        {
            await Task.Run(() => vatsys.Profile.Load(path));
            AppSettings.LastProfile = path;
            LoadingMessage = null;
            ProfileLoaded = true;
        }
        catch (Exception ex)
        {
            LoadingMessage = $"加载失败：{ex.Message}";
        }
    }

    /// <summary>启动时打开上次使用的配置包，没有则取第一个。</summary>
    public Task LoadInitialProfileAsync()
    {
        var path = AppSettings.LastProfile is { } last && ProfilePaths.Contains(last) ? last : ProfilePaths.FirstOrDefault();
        if (path is null)
        {
            LoadingMessage = "未找到 ccc 配置包：" + Helpers.GetProfilesFolder();
            return Task.CompletedTask;
        }
        return SelectProfileAsync(path);
    }

    /// <summary>重启程序；chooseProfile 为 true 时重启后回到配置包选择页（登录保留）。</summary>
    public static void Restart(bool chooseProfile = false)
    {
        if (Environment.ProcessPath is { } exe)
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (Account.CanAccount.CurrentCid is { } cid) // 重启后沿用本次登录
            {
                start.ArgumentList.Add(App.ResumeArgument);
                start.ArgumentList.Add(cid);
                if (chooseProfile) start.ArgumentList.Add(App.ChooseProfileArgument);
            }
            Process.Start(start);
        }
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }
}

/// <summary>极简的本地设置（只记住上次的配置包）。</summary>
internal static class AppSettings
{
    private static string FilePath => System.IO.Path.Combine(Helpers.GetClientDataFolder(), "last-profile.txt");

    public static string? LastProfile
    {
        get => File.Exists(FilePath) ? File.ReadAllText(FilePath).Trim() : null;
        set
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, value ?? "");
        }
    }
}
