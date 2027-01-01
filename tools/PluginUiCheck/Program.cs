using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RadarClient.Extensions;
using RadarClient.ViewModels;
using RadarClient.Views;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var dir = new ScratchDirectory();
        var data = Path.Combine(dir.Path, "data");
        Directory.CreateDirectory(data);
        var profiles = Path.Combine(dir.Path, "vatSys Files");
        Directory.CreateDirectory(Path.Combine(profiles, "Profiles"));
        Environment.SetEnvironmentVariable("CAN_CLIENT_DATA", data);
        Environment.SetEnvironmentVariable("CAN_DATA_FILES", profiles);
        // CAN_LIVE_API=<截图目录>：只对线上 API 走一遍
        if (Environment.GetEnvironmentVariable("CAN_LIVE_API") is { Length: > 0 } live)
        {
            AppBuilder.Configure<RadarClient.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            LiveApiScenarios.Run(live);
            return;
        }
        // CAN_WEATHER_CHECK=<配置包目录>：只测机场天气（要载入真实配置包）
        if (Environment.GetEnvironmentVariable("CAN_WEATHER_CHECK") is { Length: > 0 } weather)
        {
            AppBuilder.Configure<RadarClient.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            WeatherScenarios.Run(weather);
            return;
        }
        // CAN_SHOT_PROFILE=<配置包目录>：用真实配置包画雷达显示工具并截图到 CAN_SHOT_DIR
        if (Environment.GetEnvironmentVariable("CAN_SHOT_PROFILE") is { Length: > 0 } profile)
        {
            var copy = Path.Combine(profiles, "Profiles", Path.GetFileName(profile.TrimEnd('/', '\\')));
            foreach (var file in Directory.EnumerateFiles(profile, "*", SearchOption.AllDirectories))
            {
                // 不带配置包自己的插件，只看客户端本身
                if (Path.GetRelativePath(profile, file).Split(Path.DirectorySeparatorChar)[0] is "Plugins" or "CanPlugins") continue;
                var target = Path.Combine(copy, Path.GetRelativePath(profile, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            // 航迹符号等默认文件与 Profiles 在同一目录
            foreach (var file in Directory.EnumerateFiles(Path.GetFullPath(Path.Combine(profile, "..", "..")), "Default*.xml")) File.Copy(file, Path.Combine(profiles, Path.GetFileName(file)));
            AppBuilder.Configure<RadarClient.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            DisplayToolScenarios.RunWithProfile(Environment.GetEnvironmentVariable("CAN_SHOT_DIR") ?? Path.Combine(Path.GetTempPath(), "can-shots"));
            return;
        }
        AppBuilder.Configure<RadarClient.App>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
        var main = new MainWindow { DataContext = new MainWindowViewModel() };
        main.Show();
        try
        {
            SectorPackageScenarios.Run();
            KeyBindingScenarios.Run(main);
            DisplayToolScenarios.Run(main);
#if WINDOWS
            LegacyMenuScenarios.Run(main);
#endif
            var pluginRoot = Directory.CreateDirectory(Path.Combine(dir.Path, "CanPlugins")).FullName;
            CheckNative(main, pluginRoot);
            // 可传已发布的 win-x64 目录，使用发布包本身随附的 SDK 和示例。
            string distribution = args.Length == 0 ? AppContext.BaseDirectory : Path.GetFullPath(args.Single());
            if (args.Length != 0) Assert(File.Exists(Path.Combine(distribution, "RadarClient.exe")), "发布包入口");
            CheckPython(main, pluginRoot, distribution);
        }
        finally { main.Close(); }
        Console.WriteLine("真实 Avalonia 控件、.NET 插件加载/卸载及 Python SDK 集成验证通过。");
    }

    private static void CheckNative(MainWindow main, string root)
    {
        var path = Directory.CreateDirectory(Path.Combine(root, "dotnet")).FullName;
        File.Copy(typeof(ProbePlugin).Assembly.Location, Path.Combine(path, "test.dll"));
        File.WriteAllText(Path.Combine(path, "plugin.json"), """
            {"apiVersion":1,"id":"probe","entry":"test.dll","runtime":"dotnet","type":"ProbePlugin"}
            """);
        // 生产加载器保持 internal，测试调用相同的 Load/Dispose 方法。
        var type = typeof(ICanPlugin).Assembly.GetType("RadarClient.Extensions.NativeCanPlugins", true)!;
        using var loader = (IDisposable)Activator.CreateInstance(type, true)!;
        var menu = main.FindControl<MenuItem>("ToolsMenu")!;
        var title = main.Title;
        type.GetMethod("Load")!.Invoke(loader, [main, root]);
        Assert(main.Title == "原生插件已启动" && menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "原生测试")), ".NET 插件修改真实窗口和菜单");
        Assert(((IEnumerable<string>)type.GetProperty("Ids")!.GetValue(loader)!).Contains("probe"), ".NET 清单身份");
        loader.Dispose();
        Assert(main.Title == title && !menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "原生测试")), ".NET 插件卸载恢复控件");
    }

    private static void CheckPython(MainWindow main, string root, string distribution)
    {
        var source = Path.Combine(distribution, "PluginExamples", "python-sample");
        string sdk = Path.Combine(distribution, "PluginSdk", "python", "canradar.py");
        Assert(File.Exists(sdk) && File.Exists(Path.Combine(source, "plugin.json")), "SDK/示例发布位置");
        var sample = Directory.CreateDirectory(Path.Combine(root, "sample")).FullName;
        foreach (var name in new[] { "plugin.json", "plugin.py" })
            File.Copy(Path.Combine(source, name), Path.Combine(sample, name));
        using var api = new CanPluginApi(main);
        var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var host = (CanPluginHost)Activator.CreateInstance(typeof(CanPluginHost), BindingFlags.Instance | BindingFlags.NonPublic,
            null, new object[] { (Func<string,string,JsonElement,CancellationToken,Task<object?>>)api.InvokeAsync,
                (Action<string,string>)((id,msg) => errors.Enqueue(id + " " + msg)), root, sdk }, null)!;
        api.Publish = host.Publish;
        api.PublishTo = host.PublishTo;
        host.PluginStopped += id => Dispatcher.UIThread.Post(() => api.Release(id));
        const string id = "can.python.example";
        var menu = main.FindControl<MenuItem>("ToolsMenu")!;
        try
        {
            Pump(host.StartAsync());
            MenuItem? item = null;
            Until(() => (item = menu.Items.OfType<MenuItem>().FirstOrDefault(i => Equals(i.Header, "Python 航班统计"))) != null, errors);
            Assert(host.RunningIds.Contains(id), "Python 已握手");
            item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Window? own = null;
            Until(() => (own = main.OwnedWindows.FirstOrDefault(w => w.Title == "航班统计")) != null, errors);
            JsonElement Call(string method, object args) =>
                JsonSerializer.SerializeToElement(Pump(api.InvokeAsync(id, method, JsonSerializer.SerializeToElement(args), CancellationToken.None)));
            JsonElement label = default;
            Until(() =>
            {
                foreach (var c in Call("ui.tree", new { }).EnumerateArray().Where(c => c.GetProperty("type").GetString() == "TextBlock"))
                {
                    var v = Call("ui.get", new { id = c.GetProperty("id").GetString() });
                    if (v.GetProperty("text").GetString()?.Contains("架航班") != true) continue;
                    label = v; return true;
                }
                return false;
            }, errors);
            string handle = label.GetProperty("id").GetString()!;
            Call("ui.set", new { id = handle, properties = new { text = "已更新", opacity = 0.75 } });
            Assert(Call("ui.get", new { id = handle }).GetProperty("text").GetString() == "已更新", "读回实际窗口控件状态");
            Assert(errors.IsEmpty, "示例插件运行日志：" + string.Join("\n", errors));
        }
        finally { Pump(host.DisposeAsync().AsTask()); Dispatcher.UIThread.RunJobs(); }
        Assert(!menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "Python 航班统计")) &&
            main.OwnedWindows.All(w => w.Title != "航班统计"), "释放插件窗口及菜单");
    }

    private static void Pump(Task task) { Until(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static T Pump<T>(Task<T> task) { Pump((Task)task); return task.Result; }
    private static void Until(Func<bool> done, IEnumerable<string>? errors = null)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > 15) throw new TimeoutException("等待界面超时。" + string.Join("\n", errors ?? []));
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
    }
    private static void Assert(bool condition, string check)
    { if (!condition) throw new InvalidOperationException(check); }

    private sealed class ScratchDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("can-plugin-ui-").FullName;
        public void Dispose()
        {
            // 可回收 ALC 交给 GC 释放映射后，Windows 才允许删除刚测试的 DLL。
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Directory.Delete(Path, recursive: true);
        }
    }
}

// 同一测试程序集也是独立加载到插件上下文的真实 .NET 插件。
public sealed class ProbePlugin : ICanPlugin
{
    private MainWindow? main;
    private string? title;
    private MenuItem? parent, item;
    public void Initialize(MainWindow mainWindow, string pluginDirectory)
    {
        main = mainWindow;
        title = main.Title;
        parent = main.FindControl<MenuItem>("ToolsMenu")!;
        parent.Items.Add(item = new MenuItem { Header = "原生测试" });
        main.Title = "原生插件已启动";
    }
    public void Dispose()
    {
        if (main != null) main.Title = title;
        parent?.Items.Remove(item);
    }
}
