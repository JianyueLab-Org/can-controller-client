using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.CompilerServices;
#if WINDOWS
using Microsoft.Win32;
#endif

[assembly: InternalsVisibleTo("LegacyPluginCheck")]

namespace vatsys.Plugin;

/// <summary>原版插件目录只作导入来源。插件运行、读取相邻资源及保存配置均使用 CAN 的副本。</summary>
internal static class LegacyPluginStore
{
    internal static string ActiveProfile { get; private set; }
    private static string Cache => Path.Combine(Environment.GetEnvironmentVariable("CAN_CLIENT_DATA") is { Length: > 0 } folder
        ? Path.GetFullPath(folder) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanRadarClient"), "LegacyPlugins");

    internal static List<string> Prepare(List<string> notes)
    {
        var result = new List<string>();
        void Add(string path, bool profile)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            try
            {
                var location = Import(path, Cache, profile, notes);
                if (profile) ActiveProfile = location;
                var dir = profile ? Path.Combine(location, "Plugins") : location;
                // Use the current source inventory. An old, privately edited file cannot resurrect a removed plugin.
                var source = profile ? Path.Combine(path, "Plugins") : path;
                if (!Directory.Exists(source)) return;
                foreach (var dll in Directory.EnumerateFiles(source, "*.dll", Walk).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    result.Add(Path.Combine(dir, Path.GetRelativePath(source, dll)));
                notes.Add($"已读取 {source}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                notes.Add($"无法导入 {path}：{ex.Message}");
                Errors.Add(new IOException($"无法导入旧插件目录 {path}：{ex.Message}", ex), "Plugins");
            }
        }
        Add(Profile.DatasetPath, true);
        if (Profile.Loaded && ActiveProfile == null) return result;
        var local = Helpers.GetPluginsFolder();
        Add(local, false); // 只用程序目录的 Plugins\，不读取已安装 vatSys 的 bin\Plugins。
        return result;
    }

    private static EnumerationOptions Walk => new() { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };

    internal static string Import(string source, string cache, bool profile, List<string> notes)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        cache = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cache));
        if (cache.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cache, source, StringComparison.OrdinalIgnoreCase))
            throw new IOException("旧插件源目录不能包含 CAN 私有目录。");
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToUpperInvariant())))[..24];
        string root = Path.Combine(cache, key);
        string target = profile ? Path.Combine(root, "Profiles", Path.GetFileName(source)) : Path.Combine(root, "Plugins");
        EnsurePrivatePath(cache, target);
        Directory.CreateDirectory(target);
        var indexPath = Path.Combine(root, "import.json");
        EnsurePrivatePath(root, indexPath);
        Dictionary<string, string> previous = new(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(indexPath))
        {
            try { previous = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(indexPath)) ?? previous; }
            catch (JsonException) { notes.Add($"已重新索引 {source}，保留已有的私有配置。"); }
        }
        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(source, "*", Walk))
        {
            string relative = Path.GetRelativePath(source, file);
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is ".x64" or ".pdb" or ".log" || relative.Split(Path.DirectorySeparatorChar).Contains(".git")) continue;
            string to = Path.Combine(target, relative);
            EnsurePrivatePath(target, to);
            bool assembly = ext == ".dll";
            // Normalize the PE flags before comparing bytes, without opening the original for writing.
            byte[] bytes = assembly ? ReadSharedBytes(file) : null;
            if (assembly && Environment.Is64BitProcess) Allow64BitIL(bytes);
            string digest = assembly ? Convert.ToHexString(SHA256.HashData(bytes)) : HashFile(file);
            current.Add(relative, digest);
            if (File.Exists(to))
            {
                if (!assembly && previous.TryGetValue(relative, out var recorded) && digest == recorded) continue;
                string localHash = HashFile(to);
                if (localHash == digest) continue;
                if (!assembly && (!previous.TryGetValue(relative, out var old) || localHash != old))
                {
                    notes.Add($"来源配置已更新，保留 CAN 的修改：{relative}");
                    continue;
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            WriteAtomically(to, tmp =>
            {
                if (assembly) File.WriteAllBytes(tmp, bytes);
                else
                {
                    using var input = ReadShared(file);
                    using var output = File.Create(tmp);
                    input.CopyTo(output);
                }
                File.SetAttributes(tmp, FileAttributes.Normal);
            });
        }
        // Only remove previous imported files whose relative paths are safe and contents still match their import.
        foreach (var entry in previous)
        {
            if (current.ContainsKey(entry.Key)) continue;
            string orphan = Path.GetFullPath(Path.Combine(target, entry.Key));
            if (!orphan.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            EnsurePrivatePath(target, orphan);
            if (File.Exists(orphan) && HashFile(orphan) == entry.Value) File.Delete(orphan);
        }
        WriteAtomically(indexPath, tmp => File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(current)));
        return target;
    }

    private static string HashFile(string path)
    {
        using var file = ReadShared(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static FileStream ReadShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static byte[] ReadSharedBytes(string path)
    {
        using var input = ReadShared(path);
        var bytes = new byte[checked((int)input.Length)];
        input.ReadExactly(bytes);
        return bytes;
    }

    // 私有目录里的连接点不能把后续导入或清理指回原版。
    private static void EnsurePrivatePath(string ancestor, string child)
    {
        for (string path = child; path != null; path = Path.GetDirectoryName(path))
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"私有插件目录中有重解析点：{path}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (string.Equals(path, ancestor, StringComparison.OrdinalIgnoreCase)) return;
        }
        throw new IOException("插件缓存路径超出私有目录。");
    }
    private static void Allow64BitIL(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var pe = new PEReader(stream);
            var cor = pe.PEHeaders.CorHeader;
            if (cor == null || !cor.Flags.HasFlag(CorFlags.Requires32Bit) || !cor.Flags.HasFlag(CorFlags.ILOnly)) return;
            var flags = cor.Flags & ~(CorFlags.Requires32Bit | CorFlags.Prefers32Bit);
            BitConverter.GetBytes((uint)flags).CopyTo(bytes, pe.PEHeaders.CorHeaderStartOffset + 16);
        }
        catch (BadImageFormatException) { } // A native dependency stays byte-identical.
    }

    private static void WriteAtomically(string path, Action<string> write)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            write(temporary);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

#if WINDOWS
    internal static IEnumerable<string> InstalledPluginFolders()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 便携安装没有卸载注册表项，允许直接指定含 bin\vatSys.exe 的程序目录。
        var portable = Environment.GetEnvironmentVariable("CAN_VATSYS_INSTALL");
        if (!string.IsNullOrWhiteSpace(portable) && Path.IsPathFullyQualified(portable) &&
            File.Exists(Path.Combine(portable, "bin", "vatSys.exe")))
            paths.Add(Path.Combine(portable, "bin", "Plugins"));
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            try
            {
                using var key = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = key.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall == null) continue;
                foreach (string name in uninstall.GetSubKeyNames())
                {
                    using var app = uninstall.OpenSubKey(name);
                    if (!string.Equals(app?.GetValue("DisplayName") as string, "vatSys", StringComparison.OrdinalIgnoreCase)) continue;
                    if (app.GetValue("InstallLocation") is not string location || !Path.IsPathFullyQualified(location)) continue;
                    string bin = Path.Combine(location, "bin");
                    if (File.Exists(Path.Combine(bin, "vatSys.exe"))) paths.Add(Path.Combine(bin, "Plugins"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return paths;
    }
#endif

    internal static string Conflict(string name) => name.ToUpperInvariant() switch
    {
        "REMOTEVSCSPLUGIN" => "原版固定监听 7673 和 7674，插件没有独立端口设置",
        "VSCSSTREAMDECKBRIDGE" => "原版 Stream Deck 固定监听 18084",
        "VATSYSEXTERNALWINDOWS" => "原版外部窗口服务固定监听 5300",
        "VATSYSWINDOWMANAGER" => "启动时会移动原版布局文件并删除旧布局目录",
        "GROUNDDISPLAYROTATIONPLUGIN" => "固定写入原版 Documents 下的 rotations.json",
        "RADARSWITCHER" => "固定写入原版 RadarSwitcherPresets，并依赖原版内部窗口方法",
        "VCH" => "固定写入原版 VCH 的状态、设置与日志",
        "BETTERGROUNDWINDOW" => "固定写入原版地面窗口的设置与历史记录",
        "ALIASPLUGIN" => "固定向原版 vatSys Files 目录写入日志",
        "DISCORD-RP" => "会更新同一 Discord 在线状态并写入原版日志",
        _ => null
    };
}
