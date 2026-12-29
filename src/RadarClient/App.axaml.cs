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
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Lang.Install();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 测试工具（截图等）跳过登录
            if (Environment.GetEnvironmentVariable("CAN_SKIP_LOGIN") == "1")
            {
                CanAccount.SkipSignIn();
                desktop.MainWindow = CreateMainWindow();
            }
            else
            {
                // 每次启动（包括切换配置、更新导航数据后的重启）都要登录：密码只在内存里，不带到下一个进程。
                // 登录 → 选择配置包（仿 CRC New Profile）→ 主窗口。
                // 每一步先显示下一个窗口再关上一个，程序不会因“最后一个窗口关闭”退出。
                var login = new LoginWindow();
                login.SignedIn += () => ProfileSetup(desktop, login);
                desktop.MainWindow = login;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>打开配置包选择页；显示后关掉 previous。选好后打开主窗口。</summary>
    private static void ProfileSetup(IClassicDesktopStyleApplicationLifetime desktop, Window previous)
    {
        var setup = new ProfileSetupWindow();
        setup.ProfileChosen += _ =>
        {
            var main = CreateMainWindow();
            desktop.MainWindow = main;
            main.Show();
            setup.Close();
        };
        desktop.MainWindow = setup;
        setup.Show();
        previous.Close();
    }

    private static MainWindow CreateMainWindow() => new() { DataContext = new MainWindowViewModel() };
}
