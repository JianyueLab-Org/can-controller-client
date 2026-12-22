namespace vatsys.Properties;

/// <summary>许多旧插件通过反射读取 vatSys 的 Settings.Default.DatasetPath。</summary>
public sealed class Settings
{
    public static Settings Default { get; } = new();
    public string DatasetPath => Plugin.LegacyPluginStore.ActiveProfile ?? Profile.DatasetPath;
}
