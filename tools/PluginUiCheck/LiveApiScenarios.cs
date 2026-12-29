using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RadarClient.Account;
using RadarClient.Extensions;
using RadarClient.Views.Windows;

/// <summary>
/// 对线上 API 走一遍登录（故意用错的密码）和扇区包安装，截图存到 CAN_LIVE_API 指定的目录。
/// 平时不跑：登录失败计入服务器限流，扇区包约 7 MB。
/// </summary>
internal static class LiveApiScenarios
{
    public static void Run(string output)
    {
        Directory.CreateDirectory(output);
        var login = Wait(CanAccount.SignInAsync("9999999", "not-a-password"));
        Check(!login.Success && login.Error!.Contains("不正确") && !CanAccount.IsSignedIn, "错误密码应被拒绝：" + login.Error);

        CanAccount.SkipSignIn();
        var setup = new ProfileSetupWindow();
        setup.Show();
        Save(setup, output, "setup-empty");
        var manage = new ProfileManageWindow();
        manage.Show();
        var install = manage.FindControl<Button>("InstallButton")!;
        Until(() => install.IsEnabled, 20);
        Save(manage, output, "manage-before");
        install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Until(() => Equals(install.Content, "已是最新"), 60);
        Save(manage, output, "manage-after");
        var installed = SectorPackages.List();
        Check(installed.Count >= 11 && installed.All(p => p is { Present: true, Version: not null }), "安装全部配置包");
        manage.Close();
        setup.Close();
        setup = new ProfileSetupWindow();
        setup.Show();
        Check(setup.FindControl<ComboBox>("ProfileList")!.ItemCount == installed.Count, "选择页列出配置包");
        Save(setup, output, "setup-after");
        setup.Close();
        Console.WriteLine($"线上 API：安装了 {installed.Count} 个配置包，版本 {installed[0].Version}。");
    }

    private static T Wait<T>(Task<T> task) { Until(() => task.IsCompleted, 20); return task.Result; }

    private static void Until(Func<bool> done, int seconds)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); !done(); Thread.Sleep(20))
        {
            Dispatcher.UIThread.RunJobs();
            if (DateTime.UtcNow > end) throw new TimeoutException();
        }
    }

    private static void Save(Window window, string folder, string name)
    {
        Dispatcher.UIThread.RunJobs();
#pragma warning disable CS0618
        window.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png"));
#pragma warning restore CS0618
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("失败：" + what);
    }
}
