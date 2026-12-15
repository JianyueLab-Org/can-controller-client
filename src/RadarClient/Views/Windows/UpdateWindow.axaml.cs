using System.Diagnostics;
using System.Net.Http;
using Avalonia.Controls;
using RadarClient.Extensions;

namespace RadarClient.Views.Windows;

/// <summary>
/// 检查更新（设置 → 检查更新，启动时也在后台查一次，有新版才弹出）。
/// 同 can-pilot：只提醒和下载，不自动替换程序；下载的文件经 SHA-256 校验后放在程序目录的 Updates 文件夹。
/// </summary>
public partial class UpdateWindow : Window
{
    private UpdateInfo? _info;
    private CancellationTokenSource? _download;

    public UpdateWindow()
    {
        InitializeComponent();
        CurrentLabel.Text = UpdateChecker.CurrentVersion;
        DownloadButton.Click += async (_, _) => await DownloadAsync();
        FolderButton.Click += (_, _) => OpenFolder(UpdateChecker.DownloadFolder);
        CloseButton.Click += (_, _) => Close();
    }

    /// <summary>手动检查：查询并显示结果（已是最新 / 失败也告诉用户）。</summary>
    public async Task CheckAsync()
    {
        MessageLabel.Text = "正在检查更新…";
        var info = await UpdateChecker.CheckAsync();
        if (info is null)
        {
            MessageLabel.Text = $"当前版本 {UpdateChecker.CurrentVersion} 已是最新，或暂时无法连接更新服务器。";
            return;
        }
        ShowUpdate(info);
    }

    /// <summary>显示已查到的新版本。</summary>
    internal void ShowUpdate(UpdateInfo info)
    {
        _info = info;
        MessageLabel.Text = "有新版本可以下载。";
        LatestLabel.Text = info.Version;
        SizeLabel.Text = info.Size is { } size ? $"{size / 1048576.0:0.0} MB" : "未知";
        VersionGrid.IsVisible = DownloadButton.IsVisible = true;
    }

    private async Task DownloadAsync()
    {
        if (_info is null) return;
        _download = new CancellationTokenSource();
        DownloadButton.IsEnabled = false;
        Progress.IsVisible = true;
        Progress.IsIndeterminate = _info.Size is null;
        Progress.Value = 0;
        SetStatus("正在下载…");
        try
        {
            var path = await UpdateChecker.DownloadAsync(_info, new Progress<double>(p => Progress.Value = p), _download.Token);
            Progress.Value = 1;
            SetStatus($"已下载并校验：{Path.GetFileName(path)}。请退出程序后用它更新。");
            FolderButton.IsVisible = true;
        }
        catch (OperationCanceledException) { SetStatus("下载已取消。"); DownloadButton.IsEnabled = true; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            SetStatus("下载失败：" + ex.Message);
            DownloadButton.IsEnabled = true;
        }
        finally { Progress.IsIndeterminate = false; }
    }

    private void SetStatus(string text)
    {
        StatusLabel.Text = text;
        StatusLabel.IsVisible = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _download?.Cancel();
        base.OnClosed(e);
    }

    private static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var opener = OperatingSystem.IsWindows() ? "explorer.exe" : OperatingSystem.IsMacOS() ? "open" : "xdg-open";
            Process.Start(new ProcessStartInfo(opener) { ArgumentList = { folder }, UseShellExecute = false });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
    }
}
