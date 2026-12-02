using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using RadarClient.Extensions;

var root = Directory.CreateTempSubdirectory("can-python-plugin-").FullName;
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var token = timeout.Token;
var log = new ConcurrentQueue<string>();
var menu = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var text = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
var hung = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var stopped = new ConcurrentBag<string>();
const string sample = "can.python.example";
try
{
    var plugin = Directory.CreateDirectory(Path.Combine(root, "sample")).FullName;
    foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "example")))
        File.Copy(file, Path.Combine(plugin, Path.GetFileName(file)));
    await File.WriteAllTextAsync(Path.Combine(root, "unrelated.py"), "raise Exception('不应执行')");
    var other = Directory.CreateDirectory(Path.Combine(root, "dotnet")).FullName;
    await File.WriteAllTextAsync(Path.Combine(other, "plugin.json"), """{"runtime":"dotnet"}""");
    var bad = Directory.CreateDirectory(Path.Combine(root, "invalid")).FullName;
    await File.WriteAllTextAsync(Path.Combine(bad, "plugin.json"), """{"id":"bad","apiVersion":1,"entry":"../unrelated.py"}""");
    var slow = Directory.CreateDirectory(Path.Combine(root, "slow")).FullName;
    await File.WriteAllTextAsync(Path.Combine(slow, "plugin.json"), """{"id":"slow","apiVersion":1,"entry":"main.py"}""");
    await File.WriteAllTextAsync(Path.Combine(slow, "main.py"), """
        import time
        from canradar import Plugin
        app = Plugin()
        @app.on('check')
        def check(data):
            try:
                app.call('bad')
            except RuntimeError as ex:
                app.call('handled', message=str(ex))
            time.sleep(60)
        @app.on('ready')
        def ready(data):
            app.call('started')
        app.run()
        """);
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var host = new CanPluginHost((id, method, args, ct) =>
    {
        object? result = null;
        switch (method)
        {
            case "ui.menu" when id == sample: menu.TrySetResult(); break;
            case "ui.window": result = new { id = "window", content = "content" }; break;
            case "traffic.list": result = new[] { new { callsign = "DEMO1" } }; break;
            case "ui.create": text.TrySetResult(args.GetProperty("properties").GetProperty("text").GetString()!); break;
            case "started" when id == "slow": started.TrySetResult(); break;
            case "bad": throw new InvalidOperationException("测试错误");
            case "handled" when args.GetProperty("message").GetString() == "测试错误": hung.TrySetResult(); break;
            default: throw new InvalidOperationException("未知调用");
        }
        return Task.FromResult(result);
    }, (id, msg) => log.Enqueue(id + " " + msg), root, Path.Combine(AppContext.BaseDirectory, "canradar.py"));
    host.PluginStopped += stopped.Add;
    await host.StartAsync();
    await Task.WhenAll(menu.Task, started.Task).WaitAsync(token);
    host.Publish("check", new { });
    await hung.Task.WaitAsync(token);
    host.PublishTo(sample, "ui.action", new { action = "show-traffic" });
    if (await text.Task.WaitAsync(token) != "当前共有 1 架航班") throw new Exception("插件调用及回包验证失败。");
    var clock = Stopwatch.StartNew();
    await host.DisposeAsync().AsTask().WaitAsync(token);
    if (clock.Elapsed.TotalSeconds > 8 || !stopped.Contains(sample) || !stopped.Contains("slow")) throw new Exception("未能清理插件进程。");
    if (!log.Any(m => m.StartsWith("bad ")) || log.Any(m => !m.StartsWith("bad ")))
        throw new Exception("插件日志异常：" + string.Join("\n", log));
    Console.WriteLine("Python 插件进程、订阅、调用、异常及关闭验证通过。");
}
catch
{
    foreach (var entry in log) Console.Error.WriteLine(entry);
    throw;
}
finally { Directory.Delete(root, recursive: true); }
