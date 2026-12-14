using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>
/// 视觉面板桥接服务：管理 VmVisionPanel（net48 子进程，VisionMaster 4.4.0 SDK 仅支持 Framework 进程内运行）
/// 的生命周期与命名管道 JSON 通信，向上实现 <see cref="IVisionSolutionService"/>。
/// 面板进程不可用时所有操作返回失败结果（视觉功能降级，不阻塞主程序其他功能）。
/// </summary>
public sealed class VmPanelBridgeService : IVisionSolutionService, IHostedService, IDisposable
{
    private const string PipePrefix = "VmVisionPanel-";

    private readonly VisionOptions _options;
    private readonly IHikVisionLogger _visionLog;
    private readonly IErrorCollector _errors;

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _opLock = new(1, 1);
    private readonly object _stateLock = new();

    private Process? _panelProcess;
    private StreamWriter? _writer;
    private CancellationTokenSource? _linkCts;

    private bool _isLoaded;
    private bool _isContinuousRunning;
    private string? _continuousProcedureName;
    private string? _currentSolutionPath;
    private IReadOnlyList<string> _procedures = Array.Empty<string>();
    private long _panelWindowHandle;

    /// <summary>各命令的挂起应答（同一时刻每类命令至多一个在途请求，由 _opLock 串行保证）。</summary>
    private readonly Dictionary<string, TaskCompletionSource<VisionOperationResult>> _pending = new();

    public VmPanelBridgeService(
        VisionOptions options,
        IHikVisionLogger visionLog,
        IErrorCollector errors)
    {
        _options = options;
        _visionLog = visionLog;
        _errors = errors;
    }

    public bool IsLoaded
    {
        get { lock (_stateLock) return _isLoaded; }
    }

    public bool IsContinuousRunning
    {
        get { lock (_stateLock) return _isContinuousRunning; }
    }

    public string? ContinuousProcedureName
    {
        get { lock (_stateLock) return _continuousProcedureName; }
    }

    public string? CurrentSolutionPath
    {
        get { lock (_stateLock) return _currentSolutionPath; }
    }

    public IReadOnlyList<string> Procedures
    {
        get { lock (_stateLock) return _procedures; }
    }

    public long PanelWindowHandle
    {
        get { lock (_stateLock) return _panelWindowHandle; }
    }

    public event Action? StateChanged;

    /// <inheritdoc />
    public event Action<byte[]>? FrameArrived;

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var started = await EnsurePanelStartedAsync(cancellationToken).ConfigureAwait(false);
        if (!started.Success)
        {
            _visionLog.Log(HikVisionLogLevel.Warn, $"视觉面板进程未启动：{started.Message}");
            return;
        }

        if (_options.AutoLoadOnStartup && !string.IsNullOrWhiteSpace(_options.SolutionPath))
        {
            // 启动期同步等待加载完成（托管服务串行启动：注册在后的 PLC 客户端等本方法返回后才启动，
            // 从而保证"方案加载完成后才连接 PLC"的设备启动时序）；加载失败只告警不阻塞宿主启动
            var loadResult = await LoadSolutionAsync(_options.SolutionPath, _options.SolutionPassword, CancellationToken.None).ConfigureAwait(false);
            if (!loadResult.Success)
            {
                _visionLog.Log(HikVisionLogLevel.Warn, $"视觉方案自动加载失败：{loadResult.Message}");
            }
        }
        else
        {
            _visionLog.Log(HikVisionLogLevel.Info, "视觉面板已就绪（未配置自动加载方案，可在「视觉」页面手动选择 .sol 方案加载）");
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await SendCommandAsync(new Dictionary<string, object?> { ["cmd"] = "exit" }, evKey: string.Empty, timeoutMs: 3000, waitReply: false).ConfigureAwait(false);
        _linkCts?.Cancel();

        var panel = _panelProcess;
        if (panel is not null && !panel.HasExited)
        {
            try
            {
                if (!panel.WaitForExitAsync(cancellationToken).Wait(TimeSpan.FromSeconds(3)))
                {
                    panel.Kill(entireProcessTree: true);
                }
            }
            catch (Exception)
            {
                // 面板进程退出清理失败不阻塞宿主关闭
            }
        }

        CleanupLink();
        _visionLog.Log(HikVisionLogLevel.Info, "视觉面板进程已退出");
    }

    /// <summary>拉起视觉面板进程并等待其经管道上报窗口句柄（幂等：已就绪直接返回）。</summary>
    private async Task<VisionOperationResult> EnsurePanelStartedAsync(CancellationToken cancellationToken)
    {
        lock (_stateLock)
        {
            if (_panelWindowHandle != 0 && _panelProcess is { HasExited: false })
            {
                return new VisionOperationResult(true, "视觉面板已就绪");
            }
        }

        var exePath = Path.IsPathRooted(_options.PanelExecutablePath)
            ? _options.PanelExecutablePath
            : Path.Combine(AppContext.BaseDirectory, _options.PanelExecutablePath);
        if (!File.Exists(exePath))
        {
            var msg = $"视觉面板可执行文件不存在：{exePath}（请先构建 tools/VmVisionPanel 工程）";
            _errors.Collect(ErrorCodes.VisionConnectFailed, msg);
            return new VisionOperationResult(false, msg);
        }

        await _opLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateLock)
            {
                if (_panelWindowHandle != 0 && _panelProcess is { HasExited: false })
                {
                    return new VisionOperationResult(true, "视觉面板已就绪");
                }
            }

            CleanupLink();

            var pipeName = PipePrefix + Guid.NewGuid().ToString("N");
            var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            _linkCts = new CancellationTokenSource();

            var info = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--pipe {pipeName} --ppid {Environment.ProcessId}",
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
            };
            _panelProcess = Process.Start(info);
            if (_panelProcess is null)
            {
                var failMsg = "视觉面板进程启动失败";
                _errors.Collect(ErrorCodes.VisionConnectFailed, failMsg);
                return new VisionOperationResult(false, failMsg);
            }

            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(_options.PanelConnectTimeoutMs);
            await server.WaitForConnectionAsync(connectCts.Token).ConfigureAwait(false);

            _writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
            _ = Task.Run(() => ReadLoopAsync(server, _linkCts.Token));

            // 等待面板上报 ready（含窗口句柄）
            using var readyCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readyCts.CancelAfter(_options.PanelConnectTimeoutMs);
            while (_panelWindowHandle == 0 && !readyCts.Token.IsCancellationRequested)
            {
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
            }

            if (_panelWindowHandle == 0)
            {
                var timeoutMsg = $"等待视觉面板就绪超时（{_options.PanelConnectTimeoutMs}ms），请确认 VisionMaster 安装环境与加密狗正常";
                _errors.Collect(ErrorCodes.VisionConnectFailed, timeoutMsg);
                return new VisionOperationResult(false, timeoutMsg);
            }

            _visionLog.Log(HikVisionLogLevel.Info, $"视觉面板进程已就绪（PID {_panelProcess.Id}，窗口句柄 0x{_panelWindowHandle:X}）");
            RaiseStateChanged();
            return new VisionOperationResult(true, "视觉面板已就绪");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var msg = $"视觉面板启动异常：{DescribeException(ex)}";
            _errors.Collect(ErrorCodes.VisionConnectFailed, msg, exception: ex);
            return new VisionOperationResult(false, msg);
        }
        finally
        {
            _opLock.Release();
        }
    }

    /// <summary>管道读取循环：解析面板事件行并更新状态/完成挂起请求。</summary>
    private async Task ReadLoopAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        var buffer = new StringBuilder();
        var buf = new char[4096];
        try
        {
            using var reader = new StreamReader(server, Encoding.UTF8);
            while (!ct.IsCancellationRequested)
            {
                var n = await reader.ReadAsync(buf, ct).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }

                buffer.Append(buf, 0, n);
                while (true)
                {
                    var text = buffer.ToString();
                    var idx = text.IndexOf('\n');
                    if (idx < 0)
                    {
                        break;
                    }

                    var line = text[..idx].TrimEnd('\r');
                    buffer.Clear();
                    buffer.Append(text[(idx + 1)..]);
                    if (line.Length > 0)
                    {
                        HandleEvent(line);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常关闭路径
        }
        catch (Exception ex)
        {
            _visionLog.Log(HikVisionLogLevel.Warn, $"视觉面板管道读取中断：{DescribeException(ex)}");
        }
        finally
        {
            // 面板断开：重置状态（保留进程对象供退出回收）
            ResetSolutionState();
            lock (_stateLock)
            {
                _panelWindowHandle = 0;
            }

            RaiseStateChanged();
        }
    }

    /// <summary>处理面板事件行。</summary>
    private void HandleEvent(string line)
    {
        Dictionary<string, JsonElement> map;
        try
        {
            map = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(line) ?? new();
        }
        catch (JsonException)
        {
            return;
        }

        static string? S(Dictionary<string, JsonElement> m, string k) =>
            m.TryGetValue(k, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
        static bool B(Dictionary<string, JsonElement> m, string k) =>
            m.TryGetValue(k, out var el) && el.ValueKind == JsonValueKind.True;

        var ev = S(map, "ev");
        switch (ev)
        {
            case "ready":
                lock (_stateLock)
                {
                    _panelWindowHandle = map.TryGetValue("hwnd", out var h) && h.TryGetInt64(out var v) ? v : 0;
                }

                RaiseStateChanged();
                break;

            case "loaded":
                var procedures = ParseProcedureList(map);
                lock (_stateLock)
                {
                    _isLoaded = true;
                    _isContinuousRunning = false;
                    _continuousProcedureName = null;
                    _currentSolutionPath = S(map, "path");
                    _procedures = procedures;
                }

                CompletePending("loadResult", true, S(map, "message") ?? "方案加载成功");
                RaiseStateChanged();
                break;

            case "loadResult":
                if (!B(map, "ok"))
                {
                    ResetSolutionState();
                }

                CompletePending("loadResult", B(map, "ok"), S(map, "message") ?? (B(map, "ok") ? "方案加载成功" : "方案加载失败"));
                RaiseStateChanged();
                break;

            case "closeResult":
                if (B(map, "ok"))
                {
                    ResetSolutionState();
                }

                CompletePending("closeResult", B(map, "ok"), S(map, "message") ?? "方案已关闭");
                RaiseStateChanged();
                break;

            case "runOnceResult":
                CompletePending("runOnceResult", B(map, "ok"), S(map, "message") ?? "流程执行完成");
                break;

            case "bindResult":
                // 绑定回执不触发 StateChanged：绑定本身不改变方案/流程/运行状态，
                // 触发会与 SyncFromService 的"补绑定"逻辑形成回环（bind→changed→再bind）
                CompletePending("bindResult", B(map, "ok"), S(map, "message") ?? (B(map, "ok") ? "流程绑定成功" : "流程绑定失败"));
                break;

            case "viewResult":
                CompletePending("viewResult", B(map, "ok"), S(map, "message") ?? "视图操作完成");
                break;

            case "frame":
                // 自绘显示：面板回传的最新帧（JPEG base64）。解码转交订阅方（视觉页），失败仅记日志
                if (S(map, "data") is { } data && data.Length > 0)
                {
                    try
                    {
                        var jpeg = Convert.FromBase64String(data);
                        FrameArrived?.Invoke(jpeg);
                    }
                    catch (FormatException ex)
                    {
                        _visionLog.Log(HikVisionLogLevel.Warn, $"视觉帧数据无效：{ex.Message}");
                    }
                }

                break;

            case "continuousState":
                lock (_stateLock)
                {
                    _isContinuousRunning = B(map, "running");
                    _continuousProcedureName = S(map, "procedure");
                }

                CompletePending(B(map, "running") ? "startContinuousResult" : "stopContinuousResult",
                    true, S(map, "message") ?? (B(map, "running") ? "连续采图已启动" : "连续采图已停止"));
                RaiseStateChanged();
                break;

            case "error":
                var errMsg = S(map, "message") ?? "视觉面板未知错误";
                _visionLog.Log(HikVisionLogLevel.Error, errMsg);
                _errors.Collect(ErrorCodes.VisionResultParseFailed, errMsg);
                CompletePending("viewResult", false, errMsg);
                break;
        }
    }

    /// <summary>解析 loaded 事件中的流程名称列表（JSON 数组字段 procedures）。</summary>
    private static IReadOnlyList<string> ParseProcedureList(Dictionary<string, JsonElement> map)
    {
        var names = new List<string>();
        if (map.TryGetValue("procedures", out var el) && el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } name && name.Length > 0)
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    /// <summary>完成一类挂起请求。</summary>
    private void CompletePending(string evKey, bool ok, string message)
    {
        TaskCompletionSource<VisionOperationResult>? tcs;
        lock (_pending)
        {
            if (_pending.TryGetValue(evKey, out tcs))
            {
                _pending.Remove(evKey);
            }
        }

        tcs?.TrySetResult(new VisionOperationResult(ok, message));
    }

    /// <summary>发送命令并等待面板应答（evKey 指定应答事件名）。</summary>
    private async Task<VisionOperationResult> SendCommandAsync(
        Dictionary<string, object?> payload,
        string evKey,
        int timeoutMs,
        bool waitReply = true)
    {
        var ready = await EnsurePanelStartedAsync(CancellationToken.None).ConfigureAwait(false);
        if (!ready.Success)
        {
            return ready;
        }

        var writer = _writer;
        if (writer is null)
        {
            return new VisionOperationResult(false, "视觉面板链路未建立");
        }

        TaskCompletionSource<VisionOperationResult>? tcs = null;
        if (waitReply)
        {
            tcs = new TaskCompletionSource<VisionOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_pending)
            {
                _pending[evKey] = tcs;
            }
        }

        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(payload)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_pending)
            {
                _pending.Remove(evKey);
            }

            return new VisionOperationResult(false, $"发送视觉命令失败：{DescribeException(ex)}");
        }
        finally
        {
            _sendLock.Release();
        }

        if (!waitReply || tcs is null)
        {
            return new VisionOperationResult(true, "命令已发送");
        }

        try
        {
            return await tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lock (_pending)
            {
                _pending.Remove(evKey);
            }

            return new VisionOperationResult(false, $"等待视觉面板应答超时（{timeoutMs}ms）");
        }
    }

    private async Task<VisionOperationResult> RunIfLoadedAsync(Func<Task<VisionOperationResult>> action)
    {
        if (!IsLoaded)
        {
            return new VisionOperationResult(false, "请先加载视觉方案");
        }

        // 注意：此处不可再获取 _opLock——内部 RunOpAsync 自己会取锁，SemaphoreSlim 不可重入，
        // 双重取锁会自死锁（表现为"采图中"永远不结束、命令发不出去）
        return await action().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<VisionOperationResult> LoadSolutionAsync(string solutionPath, string? password = null, CancellationToken cancellationToken = default)
        => RunOpAsync("loadResult", 60000, new Dictionary<string, object?>
        {
            ["cmd"] = "load",
            ["path"] = solutionPath?.Trim() ?? string.Empty,
            ["password"] = password ?? string.Empty,
        }, precheck: null);

    /// <inheritdoc />
    public Task<VisionOperationResult> CloseSolutionAsync(CancellationToken cancellationToken = default)
        => RunOpAsync("closeResult", 15000, new Dictionary<string, object?> { ["cmd"] = "closeSolution" }, precheck: () => IsLoaded
            ? null
            : new VisionOperationResult(true, "当前未加载视觉方案"));

    /// <inheritdoc />
    public Task<VisionOperationResult> BindProcedureAsync(string? procedureName, CancellationToken cancellationToken = default)
        => RunOpAsync("bindResult", 10000, new Dictionary<string, object?>
        {
            ["cmd"] = "bind",
            ["procedure"] = procedureName ?? string.Empty,
        }, precheck: () => IsLoaded ? null : new VisionOperationResult(true, "方案未加载，跳过渲染绑定"));

    /// <inheritdoc />
    public Task<VisionOperationResult> RunOnceAsync(string procedureName, CancellationToken cancellationToken = default)
        => RunIfLoadedAsync(() => RunOpAsync("runOnceResult", 60000, new Dictionary<string, object?>
        {
            ["cmd"] = "runOnce",
            ["procedure"] = procedureName,
        }, precheck: null));

    /// <inheritdoc />
    public Task<VisionOperationResult> StartContinuousAsync(string procedureName, CancellationToken cancellationToken = default)
        => RunIfLoadedAsync(() => RunOpAsync("startContinuousResult", 15000, new Dictionary<string, object?>
        {
            ["cmd"] = "startContinuous",
            ["procedure"] = procedureName,
        }, precheck: null));

    /// <inheritdoc />
    public Task<VisionOperationResult> StopContinuousAsync(CancellationToken cancellationToken = default)
        => RunOpAsync("stopContinuousResult", 15000, new Dictionary<string, object?> { ["cmd"] = "stopContinuous" },
            precheck: () => IsContinuousRunning
                ? null
                : new VisionOperationResult(true, "当前未处于连续运行状态"));

    /// <inheritdoc />
    public Task<VisionOperationResult> ZoomInViewAsync(CancellationToken cancellationToken = default)
        => SendViewCommand("zoomIn");

    /// <inheritdoc />
    public Task<VisionOperationResult> ZoomOutViewAsync(CancellationToken cancellationToken = default)
        => SendViewCommand("zoomOut");

    /// <inheritdoc />
    public Task<VisionOperationResult> ResetViewAsync(CancellationToken cancellationToken = default)
        => SendViewCommand("resetView");

    /// <inheritdoc />
    public Task<VisionOperationResult> ClearDisplayViewAsync(CancellationToken cancellationToken = default)
        => SendViewCommand("clearDisplay");

    private Task<VisionOperationResult> SendViewCommand(string cmd)
        => RunOpAsync("viewResult", 10000, new Dictionary<string, object?> { ["cmd"] = cmd }, precheck: null);

    /// <summary>统一操作入口：可选前置校验 + 面板就绪 + 发送命令。</summary>
    private async Task<VisionOperationResult> RunOpAsync(
        string evKey,
        int timeoutMs,
        Dictionary<string, object?> payload,
        Func<VisionOperationResult?>? precheck)
    {
        if (precheck?.Invoke() is { } skipped)
        {
            return skipped;
        }

        await _opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await SendCommandAsync(payload, evKey, timeoutMs).ConfigureAwait(false);
        }
        finally
        {
            _opLock.Release();
        }
    }

    private void ResetSolutionState()
    {
        lock (_stateLock)
        {
            _isLoaded = false;
            _isContinuousRunning = false;
            _continuousProcedureName = null;
            _currentSolutionPath = null;
            _procedures = Array.Empty<string>();
        }
    }

    private void CleanupLink()
    {
        _linkCts?.Cancel();
        _linkCts?.Dispose();
        _linkCts = null;
        _writer?.Dispose();
        _writer = null;
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();

    /// <inheritdoc />
    public string DescribeException(Exception exception) =>
        exception.InnerException is not null
            ? $"{exception.Message}（{exception.InnerException.Message}）"
            : exception.Message;

    public void Dispose()
    {
        _sendLock.Dispose();
        _opLock.Dispose();
        _linkCts?.Dispose();
        _panelProcess?.Dispose();
    }
}
