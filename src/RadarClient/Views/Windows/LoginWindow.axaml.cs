using Avalonia.Controls;
using Avalonia.Interactivity;
using RadarClient.Account;

namespace RadarClient.Views.Windows;

/// <summary>
/// 启动时的登录窗口：登录成功后才打开配置包页面（<see cref="ProfileSetupWindow"/>，仿 CRC New Profile），再进主窗口。
/// 账号校验走 <see cref="CanAccount"/>（向 CAN 账号服务器验证；服务器连不上时放行，由 FSD 在连线时验证）。
/// CID 记在 connection.json；密码只留在本次运行的内存里，连接时直接用，不再填写，重启后重新输入。
/// 连接窗口的“重新登录…”也用这个窗口（密码输错或换账号）。
/// </summary>
public partial class LoginWindow : Window
{
    private readonly CancellationTokenSource _closed = new();
    private bool _busy;

    /// <summary>登录成功。</summary>
    public event Action? SignedIn;

    public LoginWindow()
    {
        InitializeComponent();

        CidField.Text = CanAccount.Password != null ? CanAccount.CurrentCid : ConnectPreferences.Load().Cid;
        if (CanAccount.IsSignedIn) CancelButton.Content = "取消"; // 从连接窗口打开的“重新登录”
        ConnectPreferences.ForgetOldPassword();

        CidField.TextChanged += (_, _) => UpdateState();
        PasswordField.TextChanged += (_, _) => UpdateState();
        LoginButton.Click += OnLogin;
        // 按钮上写的是要换成的语言
        LanguageButton.Content = Lang.English ? "中文" : "English";
        LanguageButton.Click += (_, _) =>
        {
            Lang.Set(!Lang.English);
            LanguageButton.Content = Lang.English ? "中文" : "English";
        };
        CancelButton.Click += (_, _) => Close();
        // 多开：本机已有客户端连线时可以不登录，载入配置包后自动加入它的连接
        var starting = !CanAccount.IsSignedIn;
        JoinButton.Click += (_, _) => { CanAccount.SkipSignIn(); SignedIn?.Invoke(); };
        Activated += (_, _) => JoinButton.IsVisible = starting && vatsys.CanFsd.LocalAvailable;
        UpdateState();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (string.IsNullOrEmpty(CidField.Text)) CidField.Focus();
        else PasswordField.Focus();
    }

    private void UpdateState()
    {
        CidField.IsEnabled = PasswordField.IsEnabled = !_busy;
        JoinButton.IsEnabled = !_busy;
        LoginButton.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(CidField.Text) && !string.IsNullOrEmpty(PasswordField.Text);
    }

    private async void OnLogin(object? sender, RoutedEventArgs e)
    {
        if (!LoginButton.IsEnabled) return;
        _busy = true;
        UpdateState();
        ShowError(null);
        LoginButton.Content = "正在登录…";
        SignInResult result;
        try { result = await CanAccount.SignInAsync(CidField.Text ?? "", PasswordField.Text ?? "", _closed.Token); }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { return; } // 登录途中关了窗口
        catch (Exception ex) { result = new SignInResult(false, Error: "登录失败：" + ex.Message); }
        LoginButton.Content = "登录";
        _busy = false;
        UpdateState();
        if (!result.Success)
        {
            ShowError(result.Error);
            return;
        }

        // 密码由 CanAccount 留在内存里，这里只记住 CID
        (ConnectPreferences.Load() with { Cid = result.Cid }).TrySave();
        PasswordField.Text = ""; // 不在界面里留着密码
        SignedIn?.Invoke();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed.Cancel();
        base.OnClosed(e);
    }

    private void ShowError(string? message)
    {
        ErrorLabel.Text = message;
        ErrorLabel.IsVisible = !string.IsNullOrEmpty(message);
    }
}
