using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace RadarClient.Voice;

/// <summary>
/// 语音引擎进程（JianyueLab-Org/can-audio 的 controller/bridge.py）：标准输入输出上的 JSON Lines，
/// 协议见 can-audio 的 controller/README.md。凭据只经 stdin 传，不进命令行。照 can-audio-client 的 VoiceBridge。
/// <list type="bullet">
/// <item>发行包：程序目录 <c>Voice/can-voice(.exe)</c>（PyInstaller 单文件，CI 从 can-audio main 打包）。</item>
/// <item>从源码运行：<c>CAN_AUDIO_DIR</c> 指向 can-audio 检出；没有时向上找同级的 <c>can-audio/</c>
/// （<c>tools/sync-voice.ps1</c> 拉到仓库里的 <c>can-audio/</c>）。Python 取 <c>CAN_PYTHON</c>，否则 can-audio 的 .venv。</item>
/// </list>
/// </summary>
public sealed class VoiceBridge : IAsyncDisposable
{
    private Process? _process;
    private readonly SemaphoreSlim _write = new(1);
    private readonly object _lifecycle = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private int _sequence;
    private bool _stopping;

    /// <summary>引擎的事件（ready / state / connection / rx / tx / line / calibration / fatal），在后台线程触发。</summary>
    public event Action<JsonElement>? Message;

    public static string EngineName { get; } = OperatingSystem.IsWindows() ? "can-voice.exe" : "can-voice";

    /// <summary>发行包里的引擎；没有时为 null。</summary>
    public static string? BundledEngine
    {
        get
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Voice", EngineName);
            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>can-audio 检出目录（含 controller/bridge.py）；没有时为 null。每次启动时重新读环境变量。</summary>
    public static string? VoiceRepo
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("CAN_AUDIO_DIR");
            if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
            foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
                for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                    if (File.Exists(Path.Combine(dir.FullName, "can-audio", "controller", "bridge.py")))
                        return Path.Combine(dir.FullName, "can-audio");
            return null;
        }
    }

    /// <summary>找得到引擎（发行包或源码）。找不到时语音功能不可用，界面据此提示。</summary>
    public static bool Available => Environment.GetEnvironmentVariable("CAN_PYTHON") is null && BundledEngine is not null
                                    || VoiceRepo is { } repo && File.Exists(Path.Combine(repo, "controller", "bridge.py"));

    private Process StartProcess()
    {
        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            StartCore();
            return _process!;
        }
    }

    private void StartCore()
    {
        if (_process is { HasExited: false }) return;
        if (_process is not null) FailPending(new IOException("语音引擎已退出。"));
        var configured = Environment.GetEnvironmentVariable("CAN_PYTHON");
        var bundled = configured is null ? BundledEngine : null;
        var repo = VoiceRepo;
        var bridge = repo is null ? null : Path.Combine(repo, "controller", "bridge.py");
        if (bundled is null && (bridge is null || !File.Exists(bridge)))
            throw new FileNotFoundException($"找不到语音引擎：程序目录缺少 Voice/{EngineName}；从源码运行请先执行 tools/sync-voice.ps1，或设置 CAN_AUDIO_DIR。");
        var venvPython = OperatingSystem.IsWindows() ? Path.Combine(".venv", "Scripts", "python.exe") : Path.Combine(".venv", "bin", "python");
        var python = configured ?? (repo is not null && File.Exists(Path.Combine(repo, venvPython)) ? Path.Combine(repo, venvPython)
            : OperatingSystem.IsWindows() ? "python" : "python3");
        var info = new ProcessStartInfo(bundled ?? python)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = bundled is not null ? Path.GetDirectoryName(bundled)! : Path.GetDirectoryName(bridge)!
        };
        if (bundled is null)
        {
            info.ArgumentList.Add("-u");
            info.ArgumentList.Add(bridge!);
        }
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        _stopping = false;
        _process = Process.Start(info) ?? throw new IOException("无法启动语音引擎");
        VoiceLog.Info($"语音引擎启动（{(bundled is not null ? "发行包" : "源码 " + bridge)}），PID {_process.Id}");
        var process = _process;
        _ = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is { } line) VoiceLog.Engine(line);
        });
        _ = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                {
                    JsonElement msg;
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        msg = doc.RootElement.Clone();
                    }
                    catch (JsonException) { VoiceLog.Info("引擎输出不是 JSON：" + line); continue; }
                    if (msg.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && _pending.TryRemove(id.GetInt32(), out var completion))
                    {
                        if (msg.TryGetProperty("error", out var error)) completion.TrySetException(new IOException(error.GetString()));
                        else completion.TrySetResult(msg.TryGetProperty("result", out var result) ? result.Clone() : default);
                    }
                    else Message?.Invoke(msg);
                }
            }
            catch (Exception ex) { VoiceLog.Error("读取语音引擎输出失败", ex); }
            finally
            {
                VoiceLog.Info("语音引擎输出已关闭");
                lock (_lifecycle)
                {
                    if (ReferenceEquals(_process, process))
                    {
                        FailPending(new IOException("语音引擎已退出。"));
                        if (!_stopping) Message?.Invoke(JsonSerializer.SerializeToElement(new { @event = "fatal", message = "语音引擎已退出，请查看 voice.log。" }));
                    }
                }
            }
        });
    }

    private void FailPending(Exception error)
    {
        foreach (var pair in _pending)
            if (_pending.TryRemove(pair.Key, out var completion)) completion.TrySetException(error);
    }

    /// <param name="boundWrite">
    /// true：超时也覆盖写入，写不进去就结束引擎（半条 JSON 留在管道里会让之后每条命令都读错）。
    /// false：写入只在关闭时取消，给可以晚到、但不能为它丢掉整条语音连接的命令用（距离静音策略）。
    /// </param>
    public async Task<JsonElement> SendAsync(string command, object? data = null, TimeSpan? timeout = null, bool boundWrite = true)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(90));
        var writeToken = boundWrite ? deadline.Token : _shutdown.Token;
        var process = StartProcess();
        var id = Interlocked.Increment(ref _sequence);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            await _write.WaitAsync(writeToken);
            try
            {
                writeToken.ThrowIfCancellationRequested();
                var write = process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { id, command, data }));
                try { await write.WaitAsync(writeToken); }
                catch
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    try { await write; } catch { }
                    throw;
                }
            }
            finally { _write.Release(); }
            return await completion.Task.WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (!_shutdown.IsCancellationRequested)
        {
            throw new TimeoutException($"语音命令超时：{command}");
        }
        finally { _pending.TryRemove(id, out _); }
    }

    public async ValueTask DisposeAsync()
    {
        Process? process;
        lock (_lifecycle)
        {
            if (_stopping) return;
            _stopping = true;
            process = _process;
        }
        _shutdown.Cancel();
        await _write.WaitAsync();
        try
        {
            if (process is { HasExited: false })
            {
                try { process.StandardInput.Close(); }
                catch (IOException) { }
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            }
        }
        finally { _write.Release(); }
    }
}
