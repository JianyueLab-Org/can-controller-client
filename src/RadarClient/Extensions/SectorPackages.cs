using System.IO.Compression;
using System.Text.Json;
using vatsys;

namespace RadarClient.Extensions;

/// <summary>配置包管理页的一行。Version 为 null 表示不是由本程序安装的；Present 为 false 表示装过又卸载了。</summary>
internal sealed record SectorProfile(string Name, string? Version, bool Present);

/// <summary>
/// 扇区包（JianyueLab-Org/can-sector 的发行包，接口 ID can-sector-data）：一个 zip，里面是 Profiles/&lt;配置包&gt;/…，所有配置包同一个版本号。
/// 装到 Files\Profiles；装了哪些文件记在 Files\can-sector.json，更新时删掉新版不再有的旧文件，用户自己放进去的文件保留。
/// 卸载的配置包仍留着记录，更新时不会又装回来。每个配置包先在 Files\SectorUpdate 里准备好再整体替换，失败时恢复原样。
/// </summary>
internal static class SectorPackages
{
    public const string ClientId = "can-sector-data";
    private const long MaxExtracted = 1L << 30;

    internal sealed record Installed(string Version, List<string> Files);

    private static string StateFile => Path.Combine(Helpers.GetFilesFolder(), "can-sector.json");
    private static string WorkFolder => Path.Combine(Helpers.GetFilesFolder(), "SectorUpdate");
    private static string ProfileFolder(string name) => Path.Combine(Helpers.GetProfilesFolder(), name);

    /// <summary>服务器上最新的扇区包；取不到为 null。</summary>
    public static Task<UpdateInfo?> LatestAsync(CancellationToken cancellation = default) =>
        UpdateChecker.CheckAsync(ClientId, "0", cancellation);

    public static List<SectorProfile> List()
    {
        var state = LoadState();
        var local = Helpers.FindProfiles().Select(Path.GetFileName).OfType<string>().ToList();
        return local.Select(n => new SectorProfile(n, state.GetValueOrDefault(n)?.Version, true))
            .Concat(state.Where(s => !Directory.Exists(ProfileFolder(s.Key))).Select(s => new SectorProfile(s.Key, s.Value.Version, false)))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>已安装的配置包里有没有比 version 旧的。</summary>
    public static bool HasOlderThan(string version) =>
        List().Any(p => p is { Present: true, Version: { } v } && UpdateChecker.IsNewer(version, v));

    /// <summary>安装时会被覆盖、但不是由本程序安装的配置包（用户手动解压的）。</summary>
    public static List<string> Unmanaged(string zip, string? only)
    {
        using var archive = ZipFile.OpenRead(zip);
        var state = LoadState();
        return Targets(Read(archive), state, only).Where(n => !state.ContainsKey(n) && Directory.Exists(ProfileFolder(n))).ToList();
    }

    /// <summary>安装或更新。only 为 null 时装包里的全部配置包（卸载过的除外；一个都不剩时全装）。</summary>
    public static void Install(string zip, string version, string? only = null)
    {
        Recover();
        using var archive = ZipFile.OpenRead(zip);
        var package = Read(archive);
        var state = LoadState();
        var targets = Targets(package, state, only);
        if (targets.Count == 0) throw new InvalidDataException(only is null ? "扇区包里没有配置包。" : $"新版扇区包里没有 {only}。");
        Directory.CreateDirectory(Helpers.GetProfilesFolder());
        try
        {
            foreach (var name in targets)
            {
                var files = package[name];
                var staged = Path.Combine(WorkFolder, "new", name);
                foreach (var (path, entry) in files)
                {
                    var target = Path.Combine(staged, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                }
                KeepUserFiles(ProfileFolder(name), staged, state.GetValueOrDefault(name));
                Replace(name, staged);
                state[name] = new Installed(version, files.Keys.ToList());
                SaveState(state);
            }
        }
        finally { DeleteQuietly(WorkFolder); }
    }

    /// <summary>删除由本程序安装的配置包，保留记录（更新时不再装回来）。</summary>
    public static void Uninstall(string name)
    {
        if (!LoadState().ContainsKey(name)) throw new InvalidOperationException("只能卸载从服务器安装的配置包。");
        // 先整体移走再删：有文件被占用时移动失败，不会留下删了一半的配置包
        Recover();
        var trash = Path.Combine(WorkFolder, "trash");
        Directory.CreateDirectory(trash);
        if (Directory.Exists(ProfileFolder(name))) Directory.Move(ProfileFolder(name), Path.Combine(trash, name));
        DeleteQuietly(WorkFolder);
    }

    private static List<string> Targets(Dictionary<string, Dictionary<string, ZipArchiveEntry>> package, Dictionary<string, Installed> state, string? only)
    {
        if (only is not null) return package.Keys.Where(n => n.Equals(only, StringComparison.OrdinalIgnoreCase)).ToList();
        var wanted = package.Keys.Where(n => !state.ContainsKey(n) || Directory.Exists(ProfileFolder(n))).ToList();
        return package.Keys.Any(n => Directory.Exists(ProfileFolder(n))) ? wanted : package.Keys.ToList();
    }

    /// <summary>包里的配置包 → 相对路径 → 文件。路径不正常的包整个拒绝。</summary>
    private static Dictionary<string, Dictionary<string, ZipArchiveEntry>> Read(ZipArchive archive)
    {
        var result = new Dictionary<string, Dictionary<string, ZipArchiveEntry>>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            var parts = entry.FullName.Replace('\\', '/').Split('/');
            if (parts[^1].Length == 0) continue; // 文件夹
            if (parts.Any(p => p.Length == 0 || p.Trim('.', ' ').Length == 0 || p.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0))
                throw new InvalidDataException("扇区包里有不正常的路径。");
            if ((total += entry.Length) > MaxExtracted) throw new InvalidDataException("扇区包解压后过大。");
            if (parts.Length < 3 || parts[0] != "Profiles") continue;
            if (!result.TryGetValue(parts[1], out var files))
                result[parts[1]] = files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            files[string.Join('/', parts[2..])] = entry;
        }
        foreach (var name in result.Where(p => !p.Value.ContainsKey("Profile.xml")).Select(p => p.Key).ToList()) result.Remove(name);
        return result;
    }

    // 旧目录里不属于旧版扇区包的文件带到新目录。手动解压的配置包没有文件记录，CanPlugins 按发行说明整个换掉。
    private static void KeepUserFiles(string old, string staged, Installed? installed)
    {
        if (!Directory.Exists(old)) return;
        var owned = installed?.Files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(old, "*", SearchOption.AllDirectories))
        {
            var path = Path.GetRelativePath(old, file).Replace('\\', '/');
            if (owned?.Contains(path) ?? path.StartsWith("CanPlugins/", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(staged, path);
            if (File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static void Replace(string name, string staged)
    {
        var current = ProfileFolder(name);
        var old = Path.Combine(WorkFolder, "old", name);
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        bool moved = Directory.Exists(current);
        if (moved) Directory.Move(current, old);
        try { Directory.Move(staged, current); }
        catch when (moved)
        {
            Directory.Move(old, current);
            throw;
        }
    }

    /// <summary>上次替换到一半程序退出了：把移走的旧配置包放回去，再清掉工作目录。</summary>
    internal static void Recover()
    {
        var old = Path.Combine(WorkFolder, "old");
        if (Directory.Exists(old))
            foreach (var folder in Directory.GetDirectories(old))
                if (ProfileFolder(Path.GetFileName(folder)) is var target && !Directory.Exists(target)) Directory.Move(folder, target);
        if (Directory.Exists(WorkFolder)) Directory.Delete(WorkFolder, true);
    }

    private static void DeleteQuietly(string folder)
    {
        // old 里还有没放回去的配置包时不能删，留给 Recover
        var old = Path.Combine(folder, "old");
        try
        {
            if (Directory.Exists(old) && Directory.GetDirectories(old).Any(d => !Directory.Exists(ProfileFolder(Path.GetFileName(d))))) return;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, Installed> LoadState()
    {
        try
        {
            if (File.Exists(StateFile) && JsonSerializer.Deserialize<Dictionary<string, Installed>>(File.ReadAllText(StateFile)) is { } state)
                return new Dictionary<string, Installed>(state.Where(s => s.Value is { Version: not null, Files: not null }), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new Dictionary<string, Installed>(StringComparer.OrdinalIgnoreCase);
    }

    private static void SaveState(Dictionary<string, Installed> state)
    {
        var temp = StateFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state));
        File.Move(temp, StateFile, overwrite: true);
    }
}
