using Avalonia.Controls;
using Avalonia.Interactivity;
using RadarClient.Account;

namespace RadarClient.Views.Windows;

/// <summary>
/// 启动时的登录窗口：登录成功后才打开配置包页面（<see cref="ProfileSetupWindow"/>，仿 CRC New Profile），再进主窗口。
/// 账号校验走 <see cref="CanAccount"/>（服务器 API 未就绪，目前只做本地检查）。
/// CID 与“记住密码”和连接窗口共用（connection.json + 系统凭据库），连接时不用再填。
/// </summary>
public partial class LoginWindow : Window
{
    private bool _busy;

    /// <summary>登录成功。</summary>
    public event Action? SignedIn;

    public LoginWindow()
    {
        InitializeComponent();

        var prefs = ConnectPreferences.Load();
        CidField.Text = prefs.Cid;
        RememberPasswordBox.IsChecked = prefs.RememberPassword;
        if (prefs.RememberPassword)
        {
            // 同 can-pilot：读不到（没存过，或是别的电脑 / 别的用户存的，已作废）就取消勾选；凭据库不可用时提示重新输入
            try
            {
                if (CredentialStore.Read() is { } password) PasswordField.Text = password;
                else RememberPasswordBox.IsChecked = false;
            }
            catch (IOException)
            {
                RememberPasswordBox.IsChecked = false;
                ShowError("系统凭据库不可用，请重新输入密码。");
            }
        }

        CidField.TextChanged += (_, _) => UpdateState();
        PasswordField.TextChanged += (_, _) => UpdateState();
        LoginButton.Click += OnLogin;
        CancelButton.Click += (_, _) => Close();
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
        CidField.IsEnabled = PasswordField.IsEnabled = RememberPasswordBox.IsEnabled = !_busy;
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
        try { result = await CanAccount.SignInAsync(CidField.Text ?? "", PasswordField.Text ?? ""); }
        catch (Exception ex) { result = new SignInResult(false, Error: "登录失败：" + ex.Message); }
        LoginButton.Content = "登录";
        _busy = false;
        UpdateState();
        if (!result.Success)
        {
            ShowError(result.Error);
            return;
        }

        // 密码不进 connection.json 也不进日志：登记脱敏后，只在勾选“记住密码”时存进系统凭据库（同 can-pilot）
        string password = PasswordField.Text ?? "";
        Account.Privacy.Protect(result.Cid, password);
        bool remember = RememberPasswordBox.IsChecked == true;
        try { CredentialStore.Save(remember ? password : null); }
        catch (IOException)
        {
            remember = false; // 凭据库不可用：密码只留在本次会话，绝不改存明文
            vatsys.Errors.Add(new Exception("系统凭据库不可用，密码未保存，下次需要重新输入。"), "登录");
        }
        (ConnectPreferences.Load() with { Cid = result.Cid, RememberPassword = remember }).TrySave();
        PasswordField.Text = ""; // 不在界面里留着密码
        SignedIn?.Invoke();
    }

    private void ShowError(string? message)
    {
        ErrorLabel.Text = message;
        ErrorLabel.IsVisible = !string.IsNullOrEmpty(message);
    }
}
