using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace vatsys;

/// <summary>
/// 数据目录（vatSys Helpers）。vatSys 需要的东西统一放在程序目录，不读取 vatSys 自己的目录：
/// Files\Profiles、Files\NavData（vatSys：文档\vatSys Files）、Files\Default*.xml（vatSys：ProgramData\Sawbe.com\vatSys）、
/// Plugins\（vatSys：bin\Plugins）、wav\。从已安装的 vatSys 复制一次用 tools/import-legacy-files.ps1。
/// </summary>
public static partial class Helpers
{
    /// <summary>Profiles、NavData 所在目录：程序目录\Files（环境变量 CAN_DATA_FILES 可改到别处，测试用）。</summary>
    public static string GetFilesFolder() => (Environment.GetEnvironmentVariable("CAN_DATA_FILES") is { Length: > 0 } files
        ? Path.GetFullPath(files) : Path.Combine(GetProgramFolder(), "Files")) + Path.DirectorySeparatorChar;


    public static string GetClientDataFolder() => Environment.GetEnvironmentVariable("CAN_CLIENT_DATA") is { Length: > 0 } folder
        ? Path.GetFullPath(folder) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CanRadarClient");

    /// <summary>DefaultColours.xml、DefaultStrips.xml、DefaultTracks.xml（vatSys 放在 ProgramData\Sawbe.com\vatSys），这里与 Profiles 同在 Files\。</summary>
    public static string GetCommonDataFolder() => GetFilesFolder();

    public static string GetProgramFolder() => AppContext.BaseDirectory;

    public static string GetProfilesFolder() => Path.Combine(GetFilesFolder(), "Profiles");

    public static string GetNavDataFolder() => Path.Combine(GetFilesFolder(), "NavData");

    public static string GetPluginsFolder() => Path.Combine(GetProgramFolder(), "Plugins");

    public static string GetAudioFolder() => Path.Combine(GetProgramFolder(), "wav");

    /// <summary>含 Profile.xml 的配置包目录（与 vatSys ProfileSelectWindow 的判断一致）。</summary>
    public static IEnumerable<string> FindProfiles() =>
        Directory.Exists(GetProfilesFolder())
            ? Directory.EnumerateDirectories(GetProfilesFolder())
                .Where(d => File.Exists(Path.Combine(d, "Profile.xml")))
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            : Enumerable.Empty<string>();
}

/// <summary>
/// 当前配置包（vatSys Profile）。与 vatSys 一样一次运行只加载一个配置包，切换配置包要重启程序。
/// 加载顺序同 vatSys：航路数据 → 颜色 → 地图 → 扇区 → 席位；插件随后在 GUI 线程加载（Plugin.Plugins.Load）。
/// </summary>
public static partial class Profile
{
    private static string name = "";
    private static bool loaded;
    // vatSys 的私有字段（Profile.xml 的 Name，即 Profiles 下的目录名）。CPDLC 等插件用反射读它来拼配置包目录。
    private static string shortName = "";

    public static string Name => name;
    public static bool Loaded => loaded;

    /// <summary>配置包目录（vatSys Settings.Default.DatasetPath）。</summary>
    public static string DatasetPath { get; private set; } = "";

    public static void Load(string datasetPath)
    {
        if (loaded) throw new InvalidOperationException("配置包已加载，切换配置包需要重启程序。");
        DatasetPath = datasetPath;
        name = shortName = Path.GetFileName(datasetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        Airspace2.LoadNavData();
        Colours.LoadColours();
        DisplayMaps.LoadMaps();
        SectorsVolumes.LoadSectorsAndVolumes();
        LogicalPositions.Load();
        SquawkAssignment.LoadCodes();
        RestrictedAreas.Load();
        loaded = true;
    }
}
