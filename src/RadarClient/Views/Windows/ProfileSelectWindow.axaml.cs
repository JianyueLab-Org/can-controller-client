using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys ProfileSelectWindow：列出 Files\Profiles 下的配置包（含 Profile.xml），双击或“载入”切换；
/// “浏览”选择其他目录里的配置包。与 vatSys 一样，切换配置包会重启程序。
/// </summary>
public partial class ProfileSelectWindow : Window, IHostWindow
{
    private MainWindow? _host;
    private readonly List<string> _paths = Helpers.FindProfiles().ToList();

    public ProfileSelectWindow()
    {
        InitializeComponent();
        foreach (var path in _paths) listView1.Items.Add(Path.GetFileName(path));
        int current = _paths.FindIndex(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(Profile.DatasetPath.Length > 0 ? Profile.DatasetPath : "."), StringComparison.OrdinalIgnoreCase));
        if (current >= 0) listView1.SelectedIndex = current;
        button1.IsEnabled = listView1.SelectedIndex >= 0;
        listView1.SelectionChanged += (_, _) => button1.IsEnabled = listView1.SelectedIndex >= 0;
        listView1.DoubleTapped += (_, _) => LoadSelected();
        listView1.KeyUp += (_, e) => { if (e.Key == Key.Enter) LoadSelected(); };
        button1.Click += (_, _) => LoadSelected();
        browseButton.Click += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Lang.T("选择配置包目录（含 Profile.xml）") });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            if (!File.Exists(Path.Combine(path, "Profile.xml"))) { Errors.Add(new Exception("所选目录里没有 Profile.xml：" + path), "配置包"); return; }
            await Select(path);
        };
    }

    public void Load(MainWindow owner) => _host = owner;

    private async void LoadSelected()
    {
        if (listView1.SelectedIndex is var i and >= 0 && i < _paths.Count) await Select(_paths[i]);
    }

    private async Task Select(string path)
    {
        if (_host?.DataContext is ViewModels.MainWindowViewModel vm) await vm.SelectProfileAsync(path);
        Close();
    }
}
