using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.ComponentModel.Composition.Hosting;
using System.Reflection.Metadata;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Threading.Tasks;

namespace vatsys.Plugin;

/// <summary>
/// 插件加载，移植自 vatSys Plugins：
/// 按配置包、CAN 程序目录、原版安装目录顺序发现插件，从私有副本组合 MEF 导出。
/// </summary>
public class Plugins
{
    private static Plugins instance;

    private readonly List<CompositionContainer> containers = new();
    private readonly List<string> notes;
    private Plugin[] plugins = Array.Empty<Plugin>();
    private AssemblyName[] pluginAssemblyNames = Array.Empty<AssemblyName>();
    public static IList<Plugin> LoadedPlugins => instance?.plugins ?? Array.Empty<Plugin>();
    public static IEnumerable<AssemblyName> LoadedPluginDlls => instance?.pluginAssemblyNames ?? Array.Empty<AssemblyName>();
    public static IReadOnlyList<string> LoadNotes => instance?.notes.AsReadOnly() ?? (IReadOnlyList<string>)Array.Empty<string>();

    internal Plugins(IEnumerable<string> files, List<string> notes)
    {
        this.notes = notes;
        probe.Clear();
        var candidates = new List<(string File, string Name)>();
        foreach (var file in files)
        {
            try
            {
                // Read the assembly identity before loading any code. A renamed conflict still cannot bind its original ports.
                using var stream = File.OpenRead(file);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata) continue;
                var md = pe.GetMetadataReader();
                if (!md.IsAssembly) continue;
                string name = md.GetString(md.GetAssemblyDefinition().Name);
                if (LegacyPluginStore.Conflict(name) is { } reason)
                {
                    notes.Add($"已跳过 {name}：{reason}。");
                    continue;
                }
                if (!probe.TryAdd(name, file))
                {
                    if (ReferencesVatSys(md)) notes.Add($"已跳过重复项 {name}，优先使用先发现的版本。");
                    continue;
                }
                if (ReferencesVatSys(md)) candidates.Add((file, name));
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
            {
                Failure(file, ex);
            }
        }
        AssemblyLoadContext.Default.Resolving -= ResolveFromPlugins;
        AssemblyLoadContext.Default.Resolving += ResolveFromPlugins;
        var list = new List<Plugin>();
        var assemblies = new List<AssemblyName>();
        foreach (var (file, name) in candidates)
        {
            try
            {
                var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
                var catalog = new AssemblyCatalog(assembly);
                var container = new CompositionContainer(catalog);
                try
                {
                    var exports = container.GetExportedValues<IPlugin>().Select(p => new Plugin(p)).ToArray();
                    if (exports.Length == 0) { container.Dispose(); catalog.Dispose(); continue; }
                    list.AddRange(exports);
                    containers.Add(container); // Keep disposable MEF parts alive for the full session.
                    assemblies.Add(assembly.GetName());
                    string extra = assembly.GetReferencedAssemblies().Any(r => r.Name == "0Harmony")
                        ? "；依赖原版内部方法的功能可能不可用" : "";
                    notes.Add($"已加载 {name}（{string.Join("、", exports.Select(p => p.Name))}）{extra}");
                }
                catch { container.Dispose(); catalog.Dispose(); throw; }
            }
            catch (Exception ex) { Failure(file, ex); }
        }
        plugins = list.ToArray();
        pluginAssemblyNames = assemblies.ToArray();
    }

    private static bool ReferencesVatSys(MetadataReader md) => md.AssemblyReferences.Any(h =>
        string.Equals(md.GetString(md.GetAssemblyReference(h).Name), "vatSys", StringComparison.OrdinalIgnoreCase));

    private void Failure(string file, Exception ex)
    {
        var causes = ex is CompositionException ce ? ce.RootCauses.DefaultIfEmpty(ex) : new[] { ex };
        foreach (var cause in causes)
        {
            string message = $"无法加载 {Path.GetFileName(file)}：{Describe(cause)}";
            notes.Add(message);
            Errors.Add(new Exception(message, cause), "Plugins");
        }
    }

    /// <summary>取最内层原因（插件构造函数里抛出的异常常被 MEF 包好几层）。</summary>
    private static string Describe(Exception ex)
    {
        while (ex.InnerException != null) ex = ex.InnerException;
        if (ex is ReflectionTypeLoadException rtle && rtle.LoaderExceptions.FirstOrDefault(e => e != null) is { } first) ex = first;
        string detail = ex.Message;
        if (string.IsNullOrWhiteSpace(detail)) detail = ex switch
        {
            FileNotFoundException missing => missing.FileName,
            FileLoadException failed => failed.FileName,
            TypeLoadException type => type.TypeName,
            _ => null
        };
        return string.IsNullOrWhiteSpace(detail) ? $"{ex.GetType().Name} (0x{ex.HResult:X8})" : $"{ex.GetType().Name}: {detail}";
    }

    private static readonly Dictionary<string, string> probe = new(StringComparer.OrdinalIgnoreCase);

    private static Assembly ResolveFromPlugins(AssemblyLoadContext context, AssemblyName name)
    {
        if (name.Name == null || !probe.TryGetValue(name.Name, out var file)) return null;
        try { return context.LoadFromAssemblyPath(file); }
        catch (Exception ex)
        {
            Errors.Add(new Exception($"无法加载插件依赖 {name.Name}：{ex.Message}", ex), "Plugins");
            return null;
        }
    }

    /// <summary>
    /// 加载插件。MEF 组合时会创建插件实例（运行插件构造函数），插件可能在构造函数里建 WinForms 控件，
    /// 所以宿主应在 GUI 线程调用（Profile.Load 之后单独调用，而不是在后台加载线程里）。
    /// </summary>
    public static void Load()
    {
        if (instance != null) return;
        var notes = new List<string>();
        instance = new Plugins(LegacyPluginStore.Prepare(notes), notes);
    }

    private static Plugin[] hostPlugins = Array.Empty<Plugin>();

    /// <summary>
    /// CAN 插件（ICanPlugin，进程内 .NET）登记的 vatSys 插件接口实现，用来提供自定义标牌 / 进程单项和航迹颜色。
    /// 优先于配置包里的 vatSys 插件。插件卸载时调用 <see cref="UnregisterHost"/>。
    /// </summary>
    public static void RegisterHost(IPlugin plugin)
    {
        if (plugin == null) return;
        hostPlugins = hostPlugins.Where(p => p.Instance != plugin).Append(new Plugin(plugin)).ToArray();
    }

    public static void UnregisterHost(IPlugin plugin) => hostPlugins = hostPlugins.Where(p => p.Instance != plugin).ToArray();

    private static IEnumerable<Plugin> All => hostPlugins.Concat(LoadedPlugins);
    private static bool Any => hostPlugins.Length > 0 || LoadedPlugins.Count > 0;

    private static void ForEach(Action<Plugin> action, string what)
    {
        foreach (var plugin in All)
        {
            try { action(plugin); }
            catch (Exception ex) { Errors.Add(new Exception($"插件 {plugin.Name} {what} 出错：{ex.Message}", ex), "Plugins"); }
        }
    }

    public static void OnUpdateFDR(FDP2.FDR fdr)
    {
        if (!Any) return;
        Task.Run(() => ForEach(p => p.OnFDRUpdate(fdr), "OnFDRUpdate"));
    }

    public static void OnRadarTrackUpdate(RDP.RadarTrack rt)
    {
        if (!Any) return;
        Task.Run(() => ForEach(p => p.OnRadarTrackUpdate(rt), "OnRadarTrackUpdate"));
    }

    public static CustomLabelItem GetCustomLabelItem(string labelItem, Track track, FDP2.FDR fdr, RDP.RadarTrack rt)
    {
        CustomLabelItem result = null;
        ForEach(p => result ??= p.GetCustomLabelItem(labelItem, track, fdr, rt), "GetCustomLabelItem");
        return result;
    }

    public static CustomStripItem GetCustomStripItem(string labelItem, Track track, FDP2.FDR fdr, RDP.RadarTrack rt)
    {
        CustomStripItem result = null;
        ForEach(p => result ??= p.GetCustomStripItem(labelItem, track, fdr, rt), "GetCustomStripItem");
        return result;
    }

    public static CustomColour GetCustomTrackColour(bool asd, Track track)
    {
        CustomColour result = null;
        ForEach(p => result ??= asd ? p.SelectASDTrackColour(track) : p.SelectGroundTrackColour(track), "SelectTrackColour");
        return result;
    }
}

/// <summary>
/// 一个已加载的插件（vatSys Plugin）：区分 ILabelPlugin / IStripPlugin，
/// 旧插件没实现 ILabelPlugin 但有同名方法的，按 vatSys 的兼容做法用反射绑定。
/// </summary>
public class Plugin
{
    private delegate CustomLabelItem OldGetCustomLabelItem(string itemType, Track track, FDP2.FDR fdr, RDP.RadarTrack rt);
    private delegate CustomColour OldSelectTrackColour(Track track);

    private readonly IPlugin plugin;
    private readonly ILabelPlugin labelPlugin;
    private readonly IStripPlugin stripPlugin;
    private readonly OldGetCustomLabelItem oldGetCustomLabelItem;
    private readonly OldSelectTrackColour oldSelectASDTrackColour;
    private readonly OldSelectTrackColour oldSelectGroundTrackColour;

    public string Name => plugin.Name;

    internal IPlugin Instance => plugin;

    public Plugin(IPlugin pluginbase)
    {
        plugin = pluginbase ?? throw new ArgumentNullException(nameof(pluginbase));
        stripPlugin = plugin as IStripPlugin;
        labelPlugin = plugin as ILabelPlugin;
        if (labelPlugin != null) return;

        var type = plugin.GetType();
        var m = type.GetMethod("SelectGroundTrackColour", new[] { typeof(Track) });
        if (m != null && m.ReturnType == typeof(CustomColour))
            oldSelectGroundTrackColour = (OldSelectTrackColour)Delegate.CreateDelegate(typeof(OldSelectTrackColour), pluginbase, m);
        m = type.GetMethod("SelectASDTrackColour", new[] { typeof(Track) });
        if (m != null && m.ReturnType == typeof(CustomColour))
            oldSelectASDTrackColour = (OldSelectTrackColour)Delegate.CreateDelegate(typeof(OldSelectTrackColour), pluginbase, m);
        m = type.GetMethod("GetCustomLabelItem", new[] { typeof(string), typeof(Track), typeof(FDP2.FDR), typeof(RDP.RadarTrack) });
        if (m != null && m.ReturnType == typeof(CustomLabelItem))
            oldGetCustomLabelItem = (OldGetCustomLabelItem)Delegate.CreateDelegate(typeof(OldGetCustomLabelItem), pluginbase, m);
    }

    public CustomLabelItem GetCustomLabelItem(string itemType, Track track, FDP2.FDR fdr, RDP.RadarTrack rt) =>
        labelPlugin != null ? labelPlugin.GetCustomLabelItem(itemType, track, fdr, rt) : oldGetCustomLabelItem?.Invoke(itemType, track, fdr, rt);

    public CustomStripItem GetCustomStripItem(string itemType, Track track, FDP2.FDR fdr, RDP.RadarTrack rt) =>
        stripPlugin?.GetCustomStripItem(itemType, track, fdr, rt);

    public void OnFDRUpdate(FDP2.FDR updated) => plugin.OnFDRUpdate(updated);

    public void OnRadarTrackUpdate(RDP.RadarTrack updated) => plugin.OnRadarTrackUpdate(updated);

    public CustomColour SelectASDTrackColour(Track track) =>
        labelPlugin != null ? labelPlugin.SelectASDTrackColour(track) : oldSelectASDTrackColour?.Invoke(track);

    public CustomColour SelectGroundTrackColour(Track track) =>
        labelPlugin != null ? labelPlugin.SelectGroundTrackColour(track) : oldSelectGroundTrackColour?.Invoke(track);
}
