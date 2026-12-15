using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using RadarClient.Account;
using RadarClient.ViewModels;
using RadarClient.Views;
using RadarClient.Views.Windows;

namespace RadarClient;

public partial class App : Application
{
    /// <summary>重启（切换配置包）时带上，后面跟 CID：沿用本次登录，不再弹登录窗口。</summary>
    public const string ResumeArgument = "--signed-in";

    /// <summary>与 <see cref="ResumeArgument"/> 一起用：重启后先回到配置包选择页（设置 → 切换配置…）。</summary>
    public const string ChooseProfileArgument = "--choose-profile";

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            if (ResumedCid(args) is { } cid)
            {
                CanAccount.Resume(cid);
                desktop.MainWindow = args.Contains(ChooseProfileArgument) ? ProfileSetup(desktop, null) : CreateMainWindow();
            }
            else
            {
                // 登录 → 选择配置包（仿 CRC New Profile）→ 主窗口。
                // 每一步先显示下一个窗口再关上一个，程序不会因“最后一个窗口关闭”退出。
                var login = new LoginWindow();
                login.SignedIn += () => ProfileSetup(desktop, login);
                desktop.MainWindow = login;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>打开配置包选择页；previous 不为空时显示后关掉它。选好后打开主窗口。</summary>
    private static Window ProfileSetup(IClassicDesktopStyleApplicationLifetime desktop, Window? previous)
    {
        var setup = new ProfileSetupWindow();
        setup.ProfileChosen += _ =>
        {
            var main = CreateMainWindow();
            desktop.MainWindow = main;
            main.Show();
            setup.Close();
        };
        if (previous != null)
        {
            desktop.MainWindow = setup;
            setup.Show();
            previous.Close();
        }
        return setup;
    }

    private static MainWindow CreateMainWindow() => new() { DataContext = new MainWindowViewModel() };

    private static string? ResumedCid(string[] args)
    {
        int i = Array.IndexOf(args, ResumeArgument);
        if (i >= 0 && i + 1 < args.Length) return args[i + 1];
        // 测试工具（截图等）跳过登录
        return Environment.GetEnvironmentVariable("CAN_SKIP_LOGIN") == "1" ? "0" : null;
    }
}
