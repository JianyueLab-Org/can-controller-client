using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using RadarClient.Account;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 设置 → Navigraph（vatSys 的 Link Navigraph Account / Check for Updates 两个菜单项合在这个窗口里）：
/// 关联 / 取消关联账号、检查导航数据更新、下载并重启。启动时静默检查查到新数据，也用它询问用户。
/// </summary>
public partial class NavigraphWindow : Window
{
    private CancellationTokenSource? _work;
    private NavigraphDeviceCode? _code;
    private NavigraphCheck? _check;

    /// <summary>新数据装好后由宿主重启程序（在线时要先确认、断开），返回是否已重启。</summary>
    public Func<Task<bool>>? RestartRequested { get; set; }

    public NavigraphWindow()
    {
        InitializeComponent();
        Navigraph.StateChanged += OnStateChanged;
        LinkButton.Click += async (_, _) => await (Navigraph.SignedIn ? UnlinkAsync() : LinkAsync());
        CheckButton.Click += async (_, _) => await CheckAsync(quiet: false);
        InstallButton.Click += async (_, _) => await InstallAsync();
        BrowserButton.Click += async (_, _) => await OpenBrowserAsync();
        CopyButton.Click += async (_, _) =>
        {
            if (_code is not null && TopLevel.GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(_code.UserCode);
        };
        CloseButton.Click += (_, _) => Close();
        UpdateLabels();
    }

    private void OnStateChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(UpdateLabels);

    private void UpdateLabels()
    {
        AccountLabel.Text = !Navigraph.IsConfigured ? "本版本未配置 Navigraph 客户端"
            : Navigraph.SigningIn ? "正在登录…"
            : Navigraph.SignedIn ? (Navigraph.SignedInAs.Length > 0 ? "已关联：" + Navigraph.SignedInAs : "已关联")
            : "未关联";
        InstalledLabel.Text = Airspace2.Cycle.Length == 0 ? "无"
            : Airspace2.ValidTo > DateTime.MinValue ? $"{Airspace2.Description}（{Airspace2.ValidFrom:yyyy-MM-dd} ~ {Airspace2.ValidTo:yyyy-MM-dd}）"
            : Airspace2.Description;
        LinkButton.Content = Navigraph.SignedIn ? "取消关联" : "关联账号";
        LinkButton.IsEnabled = Navigraph.IsConfigured && !Navigraph.SigningIn && _work is null;
        CheckButton.IsEnabled = Navigraph.SignedIn && _work is null;
        InstallButton.IsVisible = _check is { UpdateAvailable: true };
        InstallButton.IsEnabled = _work is null;
    }

    /// <summary>vatSys：提示“浏览器将打开，请登录 Navigraph”，登录成功后提示已关联，并静默检查一次更新。</summary>
    public async Task LinkAsync()
    {
        if (!Navigraph.IsConfigured)
        {
            SetStatus("本版本没有配置 Navigraph 客户端 ID，不能关联账号。");
            return;
        }
        using var work = Begin();
        try
        {
            SetStatus("正在向 Navigraph 申请登录码…");
            _code = await Navigraph.BeginSignInAsync(work.Token);
            CodeHint.Text = $"浏览器将打开 {_code.VerificationUri.Host}{_code.VerificationUri.AbsolutePath}。登录 Navigraph 后输入下面的代码并允许访问：";
            CodeLabel.Text = _code.UserCode;
            CodePanel.IsVisible = true;
            SetStatus("等待在浏览器中完成登录…");
            await OpenBrowserAsync();
            await Navigraph.CompleteSignInAsync(_code, work.Token);
            SetStatus("Navigraph 账号已关联。");
        }
        catch (OperationCanceledException) { SetStatus("已取消关联。"); return; }
        catch (Exception ex) when (Navigraph.IsNetworkError(ex) || ex is InvalidOperationException)
        {
            SetStatus("关联失败：" + ex.Message);
            return;
        }
        finally
        {
            CodePanel.IsVisible = false;
            _code = null;
            End(work);
        }
        await CheckAsync(quiet: true);
    }

    private async Task UnlinkAsync()
    {
        if (!await GenericConfirmationWindow.Show(this, "Navigraph", "取消关联 Navigraph 账号？已下载的导航数据会保留。")) return;
        Navigraph.SignOut();
        _check = null;
        LatestCaption.IsVisible = LatestLabel.IsVisible = false;
        SetStatus("已取消关联。");
        UpdateLabels();
    }

    /// <summary>检查更新；quiet 为 true 时已是最新不提示（vatSys silentNoNewData）。返回是否有新数据。</summary>
    public async Task<bool> CheckAsync(bool quiet)
    {
        using var work = Begin();
        try
        {
            if (!quiet) SetStatus("正在检查导航数据…");
            _check = await Navigraph.CheckAsync(work.Token);
            if (_check is null)
            {
                SetStatus("未关联 Navigraph 账号。");
                return false;
            }
            ShowCheck(_check, quiet);
            return _check.UpdateAvailable;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) when (Navigraph.IsNetworkError(ex))
        {
            SetStatus("检查失败：" + ex.Message);
            return false;
        }
        finally { End(work); }
    }

    /// <summary>显示检查结果（启动时后台查到新数据，宿主用它打开窗口）。</summary>
    internal void ShowCheck(NavigraphCheck check, bool quiet = false)
    {
        _check = check;
        LatestLabel.Text = check.ValidFrom is { } from && check.ValidTo is { } to
            ? $"{check.Latest.Name}（{from:yyyy-MM-dd} ~ {to:yyyy-MM-dd}）" : check.Latest.Name;
        LatestCaption.IsVisible = LatestLabel.IsVisible = true;
        if (check.UpdateAvailable)
            SetStatus($"有新的导航数据：{check.Latest.Name}。下载后程序会重启以载入新数据。");
        else if (!quiet)
            SetStatus($"已装的周期 {Airspace2.Description} 已是最新。");
        UpdateLabels();
    }

    /// <summary>下载并安装已查到的新数据，装好后请宿主重启。</summary>
    internal async Task InstallAsync()
    {
        if (_check is not { UpdateAvailable: true } check) return;
        using var work = Begin();
        Progress.IsVisible = true;
        Progress.Value = 0;
        SetStatus($"正在下载 {check.Latest.Name}…");
        try
        {
            await Navigraph.InstallAsync(check.Latest, new Progress<double>(p => Progress.Value = p), work.Token);
        }
        catch (OperationCanceledException) { SetStatus("下载已取消，导航数据未改变。"); return; }
        catch (Exception ex) when (Navigraph.IsNetworkError(ex) || ex is UnauthorizedAccessException)
        {
            SetStatus("下载失败，导航数据未改变：" + ex.Message);
            return;
        }
        finally { End(work); }

        _check = null;
        UpdateLabels();
        SetStatus($"已安装 {check.Latest.Name}，重启后生效。");
        if (RestartRequested is { } restart) await restart();
    }

    private async Task OpenBrowserAsync()
    {
        if (_code is null) return;
        var uri = _code.VerificationUriComplete ?? _code.VerificationUri;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher && await launcher.LaunchUriAsync(uri)) return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        SetStatus("无法打开浏览器，请手动打开 " + uri);
    }

    private CancellationTokenSource Begin()
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();
        UpdateLabels();
        return _work;
    }

    private void End(CancellationTokenSource work)
    {
        if (_work == work) _work = null;
        Progress.IsVisible = false;
        UpdateLabels();
    }

    private void SetStatus(string text)
    {
        StatusLabel.Text = text;
        StatusLabel.IsVisible = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        Navigraph.StateChanged -= OnStateChanged;
        _work?.Cancel();
        base.OnClosed(e);
    }
}
