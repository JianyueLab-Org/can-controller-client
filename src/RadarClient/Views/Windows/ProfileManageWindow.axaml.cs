using System.Net.Http;
using Avalonia.Controls;
using Avalonia.Layout;
using RadarClient.Account;
using RadarClient.Extensions;

namespace RadarClient.Views.Windows;

/// <summary>
/// 配置包管理（对应 CRC 的 Manage Installed ARTCCs）：从服务器安装、更新、卸载扇区包里的配置包（<see cref="SectorPackages"/>）。
/// 不是从服务器安装的配置包只列出来，不提供卸载。只在进入主窗口之前打开，这时没有配置包在使用中。
/// </summary>
public partial class ProfileManageWindow : Window
{
    private readonly CancellationTokenSource _closed = new();
    private UpdateInfo? _latest;
    private bool _busy, _installing;

    public ProfileManageWindow()
    {
        InitializeComponent();
        InstallButton.Click += async (_, _) => await InstallAsync(null);
        Refresh();
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (!CanAccount.IsSignedIn) { Close(); return; } // 只有登录后才能管理配置包
        _latest = await SectorPackages.LatestAsync(_closed.Token);
        if (_closed.IsCancellationRequested) return;
        Refresh();
        ShowServerStatus();
    }

    private void ShowServerStatus() => StatusLabel.Text = _latest is null
        ? "暂时无法连接服务器，只能管理本机的配置包。"
        : $"服务器版本 {_latest.Version}" + (_latest.Size is { } size ? $"（{size / 1048576.0:0.0} MB）" : "");

    private void Refresh()
    {
        var profiles = SectorPackages.List();
        ProfileRows.Children.Clear();
        foreach (var p in profiles) ProfileRows.Children.Add(Row(p));
        if (profiles.Count == 0)
            ProfileRows.Children.Add(new TextBlock { Classes = { "muted" }, Margin = new(0, 6), Text = "本机没有配置包。" });

        bool installed = profiles.Any(p => p is { Present: true, Version: not null });
        bool older = _latest is not null && SectorPackages.HasOlderThan(_latest.Version);
        InstallButton.Content = !installed ? "全部安装" : older || _latest is null ? "全部更新" : "已是最新";
        InstallButton.IsEnabled = !_busy && _latest is not null && (!installed || older);
    }

    // CRC ArtccStatusView：两行（名称、状态），右侧 85 宽的按钮
    private Control Row(SectorProfile p)
    {
        var grid = new Grid { Margin = new(0, 6), ColumnDefinitions = new("*,85"), RowDefinitions = new("Auto,Auto") };
        grid.Children.Add(new TextBlock { Text = p.Name, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        var state = new TextBlock
        {
            Classes = { "caption" },
            Text = !p.Present ? "未安装" : p.Version is null ? "手动安装"
                : _latest is not null && UpdateChecker.IsNewer(_latest.Version, p.Version) ? $"已安装 {p.Version}，有新版" : $"已安装 {p.Version}",
        };
        Grid.SetRow(state, 1);
        grid.Children.Add(state);
        if (p.Present && p.Version is null) return grid;

        var button = new Button
        {
            Classes = { "wbutton" }, Content = p.Present ? "卸载" : "安装", Height = 22,
            IsEnabled = !_busy && (p.Present || _latest is not null),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
        };
        button.Click += async (_, _) => await (p.Present ? UninstallAsync(p.Name) : InstallAsync(p.Name));
        Grid.SetColumn(button, 1);
        Grid.SetRowSpan(button, 2);
        grid.Children.Add(button);
        return grid;
    }

    private async Task InstallAsync(string? only)
    {
        if (_busy || _latest is not { } latest) return;
        SetBusy(true);
        string? zip = null;
        try
        {
            StatusLabel.Text = "正在下载…";
            Progress.Value = 0;
            Progress.IsVisible = true;
            zip = await UpdateChecker.DownloadAsync(latest, new Progress<double>(v => Progress.Value = v), _closed.Token);
            var overwrite = await Task.Run(() => SectorPackages.Unmanaged(zip, only));
            if (overwrite.Count > 0 && !await GenericConfirmationWindow.Show(this, "覆盖配置包",
                    $"{string.Join("、", overwrite)} 是手动安装的，会换成服务器版本。改过的原有文件会被覆盖，CanPlugins 整个替换，另外添加的文件保留。继续吗？"))
            {
                ShowServerStatus();
                return;
            }
            if (_closed.IsCancellationRequested) return;
            StatusLabel.Text = "正在安装…";
            _installing = true;
            await Task.Run(() => SectorPackages.Install(zip, latest.Version, only));
            StatusLabel.Text = $"已安装 {latest.Version}。";
        }
        catch (OperationCanceledException) { StatusLabel.Text = "下载已中断，请重试。"; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            StatusLabel.Text = "安装失败：" + ex.Message;
        }
        finally
        {
            _installing = false;
            if (zip is not null)
                try { File.Delete(zip); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Progress.IsVisible = false;
            SetBusy(false);
        }
    }

    private async Task UninstallAsync(string name)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            if (!await GenericConfirmationWindow.Show(this, "卸载配置包", $"删除 {name} 和你放在它文件夹里的文件，以后更新也不再安装它。确定吗？")) return;
            _installing = true;
            await Task.Run(() => SectorPackages.Uninstall(name));
            StatusLabel.Text = $"已卸载 {name}。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusLabel.Text = "卸载失败：" + ex.Message;
        }
        finally
        {
            _installing = false;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Refresh();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_installing) e.Cancel = true; // 替换文件只要几秒，等它做完
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed.Cancel();
        base.OnClosed(e);
    }
}
