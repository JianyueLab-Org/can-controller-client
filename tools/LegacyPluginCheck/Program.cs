using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Net;
using System.Net.Sockets;
using vatsys.Plugin;

internal static class Program
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        string root = Directory.CreateTempSubdirectory("CAN-legacy-check-").FullName;
        try { Run(root, args); }
        finally
        {
            // 已由当前进程映射的旧 DLL 在部分 Windows 版本上会保持锁定到进程退出。
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { Console.WriteLine("测试副本保留在 " + root); }
            catch (UnauthorizedAccessException) { Console.WriteLine("测试副本保留在 " + root); }
        }
    }

    private static void Run(string root, string[] args)
    {
        string source = Path.Combine(root, "source");
        string cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(Path.Combine(source, "Plugins"));
        string ini = Path.Combine(source, "Plugins", "settings.ini");
        File.WriteAllText(ini, "初始");
        File.WriteAllText(ini + ".x64", "历史缓存");
        var report = new List<string>();
        string copy = LegacyPluginStore.Import(source, cache, true, report);
        string local = Path.Combine(copy, "Plugins", "settings.ini");
        Check(File.ReadAllText(local) == "初始" && !File.Exists(local + ".x64"), "首次导入应保留目录结构并跳过旧缓存");
        File.WriteAllText(ini, "更新");
        LegacyPluginStore.Import(source, cache, true, report);
        Check(File.ReadAllText(local) == "更新", "未修改的插件配置应随来源更新");
        File.WriteAllText(local, "CAN 修改");
        File.WriteAllText(ini, "vatSys 修改");
        LegacyPluginStore.Import(source, cache, true, report);
        Check(File.ReadAllText(local) == "CAN 修改" && File.ReadAllText(ini) == "vatSys 修改", "独立修改必须分别保留");
        Check(LegacyPluginStore.Conflict("RemoteVSCSPlugin") != null && LegacyPluginStore.Conflict("SRC-System") == null, "固定端口判断");
        if (args.Length > 0) CheckInstalled(Path.GetFullPath(args[0]), cache, report, args.Skip(1).Contains("--check-ports"));
        Console.WriteLine("旧插件导入、资源更新和私有配置隔离通过。");
    }

    private static void CheckInstalled(string profile, string cache, List<string> report, bool checkPorts)
    {
        string source = Path.Combine(profile, "Plugins");
        var original = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
        string copy = LegacyPluginStore.Import(profile, cache, true, report);
        var privateFiles = Directory.GetFiles(Path.Combine(copy, "Plugins"), "*.dll", SearchOption.AllDirectories);
        string[] verify = ["SRC-System", "RouteUtil", "AirportSurveillanceRadar", "RemoteVSCSPlugin",
            "VscsStreamdeckBridge", "VatSysExternalWindows", "vatSysWindowManager"];
        var chosen = privateFiles.Where(f => verify.Contains(AssemblyName.GetAssemblyName(f).Name)).ToList();
        Check(chosen.Count == verify.Length, "缺少北京配置包样例插件");
        string conflict = chosen.First(f => AssemblyName.GetAssemblyName(f).Name == "RemoteVSCSPlugin");
        string renamed = Path.Combine(Path.GetDirectoryName(conflict)!, "renamed-test.dll");
        File.Copy(conflict, renamed);
        chosen[chosen.IndexOf(conflict)] = renamed;
        var globalNames = new List<string>();
        foreach (string path in LegacyPluginStore.InstalledPluginFolders().Where(Directory.Exists))
        {
            Console.WriteLine("发现原版插件目录 " + path);
            string imported = LegacyPluginStore.Import(path, cache, false, report);
            foreach (string dll in Directory.GetFiles(imported, "*.dll", SearchOption.AllDirectories))
            {
                string name = AssemblyName.GetAssemblyName(dll).Name!;
                if (name is "vatSys.DragAndZoom" or "vatSys.RDFPlugin")
                {
                    globalNames.Add(name);
                    chosen.Add(dll);
                }
                else if (LegacyPluginStore.Conflict(name) != null) chosen.Add(dll);
            }
        }
        // 用真实插件的四个固定 TCP 端口模拟原版已启动。回环监听不接收或发送任何数据。
        using (checkPorts ? new OriginalPorts() : null) _ = new Plugins(chosen, report);
        if (checkPorts)
        {
            using var after = new OriginalPorts();
            Console.WriteLine("原版监听先启动、CAN 兼容层先启动两种顺序，四个端口均可用。");
        }
        foreach (string name in new[] { "SRC-System", "AirportSurveillanceRadar" })
        {
            Check(report.Any(line => line.StartsWith("已加载 " + name + "（")), string.Join(Environment.NewLine, report));
            var dll = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == name);
            Check(dll.Location.StartsWith(copy + Path.DirectorySeparatorChar), "插件应运行在私有目录");
            using var pe = new PEReader(File.OpenRead(dll.Location));
            Check(!pe.PEHeaders.CorHeader!.Flags.HasFlag(CorFlags.Requires32Bit), "私有 DLL 应能由 x64 宿主读取");
        }
        foreach (var name in globalNames)
            Check(report.Any(line => line.StartsWith("已加载 " + name + "（")), string.Join(Environment.NewLine, report));
        foreach (string name in verify.Where(n => LegacyPluginStore.Conflict(n) != null))
        {
            Check(report.Any(line => line.StartsWith("已跳过 " + name + "：")), name + " 应在激活前报告");
            Check(!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == name), name + " 不应载入进程");
        }
        Check(File.Exists(Path.Combine(copy, "Airspace.xml")) && File.Exists(Path.Combine(copy, "Plugins", "SRC-System", "Routes.xml")), "相对数据路径应可读");
        Check(original.Count == Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Count() &&
            original.All(kv => kv.Value == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(kv.Key)))), "原版插件及配置不得被修改");
        Console.WriteLine("真实旧插件组合、固定端口隔离、原件哈希均通过。");
    }

    private sealed class OriginalPorts : IDisposable
    {
        private readonly List<TcpListener> ports = new();
        public OriginalPorts()
        {
            try
            {
                foreach (int port in new[] { 5300, 7673, 7674, 18084 })
                {
                    var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
                    ports.Add(listener);
                    listener.Start(1);
                }
            }
            catch { Dispose(); throw; }
        }
        public void Dispose() { foreach (var port in ports) port.Stop(); }
    }
}
