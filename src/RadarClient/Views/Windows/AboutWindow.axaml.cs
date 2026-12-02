using System.Reflection;
using Avalonia.Controls;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>仿 vatSys AboutWindow：版本、构建、配置包、导航数据、已加载插件。</summary>
public partial class AboutWindow : Window, IHostWindow
{
    public AboutWindow() => InitializeComponent();

    public void Load(MainWindow owner)
    {
        var asm = Assembly.GetExecutingAssembly();
        versionLabel.Text = asm.GetName().Version?.ToString(3) ?? "—";
        buildLabel.Text = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "—";
        profileLabel.Text = Profile.Name;
        naviLabel.Text = Airspace2.Cycle is { Length: > 0 } cycle
            ? $"周期 {cycle}，有效期 {Airspace2.ValidFrom:yyyy-MM-dd} - {Airspace2.ValidTo:yyyy-MM-dd}"
            : "—";
        if (vatsys.Plugin.Plugins.LoadedPlugins.Count > 0)
            pluginsLabel.Text = string.Join(", ", vatsys.Plugin.Plugins.LoadedPlugins.Select(p => p.Name));
        genericButton1.Click += (_, _) => Close();
    }
}
