using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace RadarClient.Extensions;

/// <summary>每个显式安装的 Python 插件独享一个进程和消息队列。宿主 API 自行调度到 UI 线程。</summary>
public sealed class CanPluginHost : IAsyncDisposable
{
    private readonly Func<string, string, JsonElement, CancellationToken, Task<object?>> invoke;
    private readonly Action<string, string> error;
    private readonly string root;
    private readonly string sdk;
    private readonly ConcurrentDictionary<string, Peer> peers = new(StringComparer.OrdinalIgnoreCase);
    private readonly object lifecycle = new();
    private Task? startup;
    private Task? shutdown;
    public event Action<string>? PluginStopped;
    public IReadOnlyList<string> RunningIds => peers.Where(p => p.Value.Running)
        .Select(p => p.Key).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public CanPluginHost(Func<string, string, JsonElement, CancellationToken, Task<object?>> invoke, Action<string, string> error)
        : this(invoke, error, Path.Combine(AppContext.BaseDirectory, "CanPlugins"),
              Path.Combine(AppContext.BaseDirectory, "PluginSdk", "python", "canradar.py")) { }

    internal CanPluginHost(Func<string, string, JsonElement, CancellationToken, Task<object?>> invoke,
        Action<string, string> error, string root, string sdk)
    {
        this.invoke = invoke;
        this.error = error;
        this.root = root;
        this.sdk = sdk;
    }

    public Task StartAsync()
    {
        lock (lifecycle)
        {
            ObjectDisposedException.ThrowIf(shutdown != null, this);
            return startup ??= Task.Run(Discover);
        }
    }

    private void Discover()
    {
        if (!Directory.Exists(root)) return;
        string? python = null;
        try
        {
            foreach (var dir in Directory.GetDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
            {
                string id = Path.GetFileName(dir);
                try
                {
                    string manifest = Path.Combine(dir, "plugin.json");
                    if (!File.Exists(manifest) || IsLink(dir) || IsLink(manifest)) continue;
                    if (new FileInfo(manifest).Length > 64 * 1024) throw new InvalidDataException("插件清单过大。");
                    using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
                    var m = document.RootElement;
                    if (m.TryGetProperty("runtime", out var kind) && kind.GetString() != "python") continue;
                    id = m.GetProperty("id").GetString() ?? "";
                    if (!Regex.IsMatch(id, @"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}\z")) throw new InvalidDataException("插件 ID 无效。");
                    if (m.GetProperty("apiVersion").GetInt32() != 1) throw new InvalidDataException("不支持此插件 API 版本。");
                    string entry = m.GetProperty("entry").GetString() ?? "";
                    if (Path.IsPathRooted(entry) || !entry.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("入口须为插件目录中的 Python 文件。");
                    var script = Path.GetFullPath(entry, dir);
                    var relative = Path.GetRelativePath(dir, script);
                    if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                        Path.IsPathRooted(relative) || !File.Exists(script))
                        throw new InvalidDataException("找不到插件目录内的入口文件。");
                    var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    for (var p = script; !string.Equals(p, dir, pathComparison); p = Path.GetDirectoryName(p)!)
                        if (IsLink(p)) throw new InvalidDataException("插件入口须位于实际安装目录中。");
                    python ??= FindPython();
                    if (python == null) throw new InvalidDataException("未找到 Python 3，请安装解释器或设置 CAN_PLUGIN_PYTHON。");
                    if (!File.Exists(sdk)) throw new InvalidDataException("缺少 Python 插件 SDK。");
                    var peer = new Peer(this, id);
                    if (!peers.TryAdd(id, peer)) throw new InvalidDataException("插件 ID 重复。");
                    try { peer.Start(python, sdk, script, dir); }
                    catch { peers.TryRemove(id, out _); throw; }
                }
                catch (Exception ex) { error(id, "加载 Python 插件失败：" + ex.Message); }
            }
        }
        catch (Exception ex) { error("Python", "读取插件目录失败：" + ex.Message); }
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static string? FindPython()
    {
        var configured = Environment.GetEnvironmentVariable("CAN_PLUGIN_PYTHON");
        if (!string.IsNullOrEmpty(configured))
            return Path.IsPathFullyQualified(configured) && File.Exists(configured) ? configured : null;
        string[] names = OperatingSystem.IsWindows() ? ["python.exe", "python3.exe"] : ["python3", "python"];
        foreach (var name in names)
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                string folder = dir.Trim('"');
                if (!Path.IsPathFullyQualified(folder)) continue;
                if (OperatingSystem.IsWindows() && folder.EndsWith(@"\Microsoft\WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
                var path = Path.Combine(folder, name);
                if (File.Exists(path)) return path;
            }
        return null;
    }

    public void Publish(string eventName, object? data)
    {
        foreach (var peer in peers.Values)
            if (peer.Listens(eventName)) peer.Post(new { type = "event", name = eventName, data });
    }

    public void PublishTo(string pluginId, string eventName, object? data)
    {
        if (peers.TryGetValue(pluginId, out var peer) && peer.Listens(eventName))
            peer.Post(new { type = "event", name = eventName, data });
    }

    public ValueTask DisposeAsync()
    {
        lock (lifecycle) return new ValueTask(shutdown ??= StopAllAsync());
    }

    private async Task StopAllAsync()
    {
        if (startup != null) await startup.ConfigureAwait(false);
        await Task.WhenAll(peers.Values.Select(p => p.StopAsync())).ConfigureAwait(false);
    }

    private sealed class Peer(CanPluginHost host, string id)
    {
        private const int MaxFrame = 1024 * 1024;
        private readonly Channel<object> output = Channel.CreateBounded<object>(256);
        private readonly CancellationTokenSource lifetime = new();
        private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Process process = null!;
        private HashSet<string> subscriptions = new(StringComparer.Ordinal);
        private int closing;
        private bool ready;

        public bool Running => Volatile.Read(ref ready) && Volatile.Read(ref closing) == 0;
        public bool Listens(string name) => Volatile.Read(ref subscriptions).Contains(name);

        public void Start(string python, string sdk, string entry, string dir)
        {
            var options = new ProcessStartInfo(python)
            {
                WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var arg in new[] { "-I", "-B", "-u", "-X", "utf8", sdk, entry }) options.ArgumentList.Add(arg);
            process = Process.Start(options) ?? throw new IOException("无法启动 Python。");
            _ = Task.Run(RunAsync);
        }

        public void Post(object packet)
        {
            if (Volatile.Read(ref closing) != 0 || output.Writer.TryWrite(packet)) return;
            Abort("消息队列已满，插件未能及时处理事件。");
        }

        private void Abort(string reason)
        {
            if (Interlocked.Exchange(ref closing, 1) != 0) return;
            // Publish 可能运行在雷达绘制线程。终止进程树和写日志放到后台。
            _ = Task.Run(() => { lifetime.Cancel(); host.error(id, reason); });
        }

        public async Task StopAsync()
        {
            if (Interlocked.Exchange(ref closing, 1) == 0)
            {
                if (output.Writer.TryWrite(new { type = "shutdown" }))
                {
                    try { await stopped.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                    catch (TimeoutException) { lifetime.Cancel(); }
                }
                else lifetime.Cancel();
            }
            await stopped.Task.ConfigureAwait(false);
        }

        private async Task RunAsync()
        {
            var token = lifetime.Token;
            // 启动卡住的解释器可能一直占着匿名管道；先结束进程才能保证阻塞读取退出。
            using var stopProcess = token.Register(KillProcess);
            var write = WriteAsync(token);
            var errors = ReadErrorsAsync(token);
            try
            {
                lifetime.CancelAfter(TimeSpan.FromSeconds(10));
                await foreach (var line in Lines(process.StandardOutput, MaxFrame, token).ConfigureAwait(false))
                {
                    using var doc = JsonDocument.Parse(line);
                    var packet = doc.RootElement;
                    switch (packet.GetProperty("type").GetString())
                    {
                        case "subscribe":
                            var names = packet.GetProperty("events").EnumerateArray().Select(n => n.GetString() ?? "").ToHashSet(StringComparer.Ordinal);
                            if (names.Count > 256 || names.Any(n => n.Length is 0 or > 128)) throw new InvalidDataException("订阅的事件无效。");
                            Volatile.Write(ref subscriptions, names);
                            if (!ready && Volatile.Read(ref closing) == 0)
                            {
                                Volatile.Write(ref ready, true);
                                lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
                                Post(new { type = "event", name = "ready", data = new { pluginId = id, apiVersion = 1 } });
                            }
                            break;
                        case "call" when ready:
                            await DispatchAsync(packet, token).ConfigureAwait(false);
                            break;
                        default: throw new InvalidDataException("未知的 Python 插件消息。");
                    }
                }
                if (Volatile.Read(ref closing) == 0) host.error(id, "Python 插件进程已退出。");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (Volatile.Read(ref closing) == 0 && !ready) host.error(id, "Python 插件启动超时。");
            }
            catch (Exception ex) { if (Volatile.Read(ref closing) == 0) host.error(id, "Python 插件已停止：" + ex.Message); }
            finally
            {
                Interlocked.Exchange(ref closing, 1);
                lifetime.Cancel();
                output.Writer.TryComplete();
                await Task.WhenAll(write, errors).ConfigureAwait(false);
                // Kill 在 Windows 上发起终止后便返回；进程退出才真正释放工作目录。
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                catch (TimeoutException) { host.error(id, "插件进程未能在期限内退出。"); }
                process.Dispose();
                host.peers.TryRemove(id, out _);
                try { host.PluginStopped?.Invoke(id); }
                finally { stopped.TrySetResult(); }
            }
        }

        private void KillProcess()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception ex) { host.error(id, "无法结束插件：" + ex.Message); }
        }

        private async Task DispatchAsync(JsonElement packet, CancellationToken token)
        {
            int request = packet.GetProperty("id").GetInt32();
            string method = packet.GetProperty("method").GetString() ?? "";
            var args = packet.GetProperty("args");
            if (method.Length is 0 or > 128 || args.ValueKind != JsonValueKind.Object) throw new InvalidDataException("插件调用格式无效。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var result = await host.invoke(id, method, args.Clone(), timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                Post(new { type = "result", id = request, result });
            }
            catch (OperationCanceledException) { Post(new { type = "result", id = request, error = "宿主调用超时或已取消。" }); }
            catch (Exception ex) { Post(new { type = "result", id = request, error = ex.Message }); }
        }

        private async Task WriteAsync(CancellationToken token)
        {
            try
            {
                await foreach (var packet in output.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    var json = JsonSerializer.Serialize(packet);
                    if (json.Length > MaxFrame) throw new InvalidDataException("发送给插件的消息过大。");
                    await process.StandardInput.WriteLineAsync(json.AsMemory(), token).ConfigureAwait(false);
                    await process.StandardInput.FlushAsync(token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) { if (!token.IsCancellationRequested) Abort("发送插件消息失败：" + ex.Message); }
        }

        private async Task ReadErrorsAsync(CancellationToken token)
        {
            try
            {
                await foreach (var line in Lines(process.StandardError, 16384, token).ConfigureAwait(false))
                    host.error(id, line);
            }
            catch (Exception ex) { if (!token.IsCancellationRequested) Abort("读取插件日志失败：" + ex.Message); }
        }

        private static async IAsyncEnumerable<string> Lines(StreamReader reader, int limit,
            [EnumeratorCancellation] CancellationToken token)
        {
            var buffer = new char[4096];
            var line = new StringBuilder();
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (buffer[i] == '\n')
                    {
                        yield return line.ToString().TrimEnd('\r');
                        line.Clear();
                    }
                    else
                    {
                        if (line.Length == limit) throw new InvalidDataException("插件消息超过长度限制。");
                        line.Append(buffer[i]);
                    }
                }
            }
            if (line.Length > 0) yield return line.ToString();
        }
    }
}
