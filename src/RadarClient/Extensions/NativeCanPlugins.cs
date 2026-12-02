using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using RadarClient.Views;

namespace RadarClient.Extensions;

/// <summary>可信 .NET 插件入口，在 Avalonia 界面线程上初始化和释放。</summary>
public interface ICanPlugin : IDisposable
{
    void Initialize(MainWindow mainWindow, string pluginDirectory);
}

internal sealed class NativeCanPlugins : IDisposable
{
    private readonly List<(string Id, ICanPlugin Instance, PluginContext Context)> _loaded = [];
    public IEnumerable<string> Ids => _loaded.Select(p => p.Id);

    public void Load(MainWindow window, string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.GetDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
        {
            var manifest = Path.Combine(dir, "plugin.json");
            if (!File.Exists(manifest)) continue;
            PluginContext? context = null;
            ICanPlugin? instance = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
                var json = doc.RootElement;
                if (!json.TryGetProperty("runtime", out var runtime) || runtime.GetString() != "dotnet") continue;
                string id = json.GetProperty("id").GetString() ?? "";
                if (id.Length == 0 || _loaded.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("插件标识为空或重复。");
                if (json.GetProperty("apiVersion").GetInt32() != 1) throw new InvalidDataException("不支持此插件 API 版本。");
                string entry = json.GetProperty("entry").GetString() ?? "";
                string dll = Path.GetFullPath(entry, dir);
                if (Path.IsPathRooted(entry) || !dll.StartsWith(dir + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ?
                    StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || !string.Equals(Path.GetExtension(dll), ".dll", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("入口须为插件目录内的 DLL。");
                context = new PluginContext(dll);
                var assembly = context.LoadFromAssemblyPath(dll);
                var entryType = json.TryGetProperty("type", out var typeName)
                    ? assembly.GetType(typeName.GetString()!, throwOnError: true)!
                    : assembly.GetExportedTypes().Single(t => t.IsClass && !t.IsAbstract && typeof(ICanPlugin).IsAssignableFrom(t));
                instance = (ICanPlugin)Activator.CreateInstance(entryType)!;
                instance.Initialize(window, dir);
                _loaded.Add((id, instance, context));
            }
            catch (Exception ex)
            {
                Report(dir, ex);
                try { instance?.Dispose(); } catch (Exception releaseError) { Report(dir, releaseError); }
                context?.Unload();
            }
        }
    }

    public void Dispose()
    {
        foreach (var p in _loaded.AsEnumerable().Reverse())
        {
            try { p.Instance.Dispose(); } catch (Exception ex) { Report(p.Id, ex); }
            p.Context.Unload();
        }
        _loaded.Clear();
    }

    private static void Report(string id, Exception ex) =>
        vatsys.Errors.Add(new Exception($"{Path.GetFileName(id)}：{ex.GetBaseException().Message}"), "CAN 插件");

    private sealed class PluginContext(string entry) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(entry);
        protected override Assembly? Load(AssemblyName name)
        {
            // 插件和宿主必须引用同一套 Avalonia、CAN 及 vatSys 类型。
            if (name.Name is "RadarClient" or "vatSys" or "VATSYSControls" || name.Name?.StartsWith("Avalonia", StringComparison.Ordinal) == true)
                return Default.LoadFromAssemblyName(name);
            var file = _resolver.ResolveAssemblyToPath(name);
            if (file == null && name.Name is { } simple)
            {
                var sibling = Path.Combine(Path.GetDirectoryName(entry)!, simple + ".dll");
                if (File.Exists(sibling)) file = sibling;
            }
            return file == null ? null : LoadFromAssemblyPath(file);
        }
        protected override IntPtr LoadUnmanagedDll(string name) =>
            _resolver.ResolveUnmanagedDllToPath(name) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }
}
