using Microsoft.Extensions.Hosting;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using System.IO;
using VM.Core;
using VM.PlatformSDKCS;
using VMControls.Interface;
using VMControls.WPF.Release;

namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>
/// 进程内视觉方案服务（2026-12-17 起替代 VmPanelBridgeService 面板子进程桥接）：
/// VisionMaster 4.4.0 SDK 在宿主进程（net48 x64）内直接运行，方案加载/流程执行在本服务完成，
/// 渲染由视觉页挂接的 <see cref="VmRenderControl"/> 原生显示（画面不再经 JPEG 压缩与管道回传）。
/// 所有 VM SDK 调用经 WPF Dispatcher 在 STA UI 线程串行执行（与面板进程一致的线程模型）。
/// </summary>
public sealed class VmInProcessSolutionService : IVisionSolutionService, IHostedService, IDisposable
{
    private readonly VisionOptions _options;
    private readonly IHikVisionLogger _visionLog;
    private readonly IErrorCollector _errors;

    private readonly object _stateLock = new();

    private bool _isLoaded;
    private bool _isContinuousRunning;
    private string? _continuousProcedureName;
    private string? _currentSolutionPath;
    private string? _boundProcedureName;
    private IReadOnlyList<string> _procedures = Array.Empty<string>();
    private IReadOnlyDictionary<string, string> _lastRunValues = new Dictionary<string, string>();

    /// <summary>视觉页挂接的渲染控件（未进入视觉页时为 null；SDK 调用仍可进行，仅无渲染显示）。</summary>
    private VmRenderControl? _render;

    public VmInProcessSolutionService(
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

    /// <summary>最近一次单次执行的流程输出值快照（键=输出名，值=格式化文本；激发点规划坐标展示用）。</summary>
    public IReadOnlyDictionary<string, string> LastRunValues
    {
        get { lock (_stateLock) return _lastRunValues; }
    }

    public event Action? StateChanged;

    /// <inheritdoc />
    public void AttachRenderControl(object renderControl)
    {
        if (renderControl is not VmRenderControl render)
        {
            throw new ArgumentException("渲染控件类型不正确（期望 VmRenderControl）", nameof(renderControl));
        }

        _render = render;
        // 视觉页晚于方案加载进入时，补绑当前流程渲染源（渲染源必须在挂接后设置才可见）
        RunOnUi(() => ApplyBind(_boundProcedureName));
    }

    /// <inheritdoc />
    public void DetachRenderControl()
    {
        var render = _render;
        _render = null;
        if (render is not null)
        {
            RunOnUi(() =>
            {
                render.ModuleSource = null;
                render.ClearDisplayView();
            });
        }
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.AutoLoadOnStartup || string.IsNullOrWhiteSpace(_options.SolutionPath))
        {
            _visionLog.Log(HikVisionLogLevel.Info, "未配置自动加载方案，可在「视觉」页面手动选择 .sol 方案加载");
            return;
        }

        var loadResult = await LoadSolutionAsync(_options.SolutionPath, _options.SolutionPassword, cancellationToken).ConfigureAwait(false);
        if (!loadResult.Success)
        {
            _visionLog.Log(HikVisionLogLevel.Warn, $"视觉方案自动加载失败：{loadResult.Message}");
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await CloseSolutionAsync(cancellationToken).ConfigureAwait(false);
        _visionLog.Log(HikVisionLogLevel.Info, "视觉方案服务已停止");
    }

    /// <inheritdoc />
    public async Task<VisionOperationResult> LoadSolutionAsync(string solutionPath, string? password = null, CancellationToken cancellationToken = default)
    {
        var path = solutionPath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            var notFound = "视觉方案文件不存在：" + path;
            _errors.Collect(ErrorCodes.VisionSolutionLoadFailed, notFound);
            return new VisionOperationResult(false, notFound);
        }

        try
        {
            var names = await RunOnUiAsync(() =>
            {
                // 与官方示例一致：STA UI 线程直接调用；重复加载前先关闭旧方案
                if (_isLoaded)
                {
                    StopContinuousCore();
                    VmSolution.Instance.CloseSolution();
                    _isLoaded = false;
                }

                VmSolution.Load(path, password ?? string.Empty);

                var list = new List<string>();
                var procedureList = VmSolution.Instance.GetAllProcedureList();
                for (var i = 0; i < procedureList.nNum; i++)
                {
                    var name = procedureList.astProcessInfo[i].strProcessName;
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        list.Add(name);
                    }
                }

                VmSolution.Instance.DisableModulesCallback();
                return list;
            }).ConfigureAwait(false);

            lock (_stateLock)
            {
                _isLoaded = true;
                _isContinuousRunning = false;
                _continuousProcedureName = null;
                _currentSolutionPath = path;
                _procedures = names;
            }

            // 加载成功即自动绑定默认流程渲染源（显式绑定名 → 配置默认名 → 首个流程）
            var bindName = _boundProcedureName;
            if (string.IsNullOrWhiteSpace(bindName))
            {
                bindName = !string.IsNullOrWhiteSpace(_options.DefaultProcedureName) && names.Contains(_options.DefaultProcedureName)
                    ? _options.DefaultProcedureName
                    : names.FirstOrDefault();
            }

            await BindProcedureAsync(bindName, cancellationToken).ConfigureAwait(false);

            RaiseStateChanged();
            _visionLog.Log(HikVisionLogLevel.Info, $"视觉方案加载成功：{path}");
            return new VisionOperationResult(true, "方案加载成功");
        }
        catch (Exception ex)
        {
            lock (_stateLock)
            {
                _isLoaded = false;
                _currentSolutionPath = null;
                _procedures = Array.Empty<string>();
            }

            var message = DescribeException(ex);
            _errors.Collect(ErrorCodes.VisionSolutionLoadFailed, "视觉方案加载失败：" + message, exception: ex);
            RaiseStateChanged();
            return new VisionOperationResult(false, message);
        }
    }

    /// <inheritdoc />
    public async Task<VisionOperationResult> CloseSolutionAsync(CancellationToken cancellationToken = default)
    {
        if (!IsLoaded)
        {
            return new VisionOperationResult(true, "当前未加载视觉方案");
        }

        try
        {
            await RunOnUiAsync(() =>
            {
                StopContinuousCore();
                if (_render is not null)
                {
                    _render.ModuleSource = null;
                    _render.ClearDisplayView();
                }

                VmSolution.Instance.CloseSolution();
            }).ConfigureAwait(false);

            lock (_stateLock)
            {
                _isLoaded = false;
                _isContinuousRunning = false;
                _continuousProcedureName = null;
                _currentSolutionPath = null;
                _procedures = Array.Empty<string>();
                _lastRunValues = new Dictionary<string, string>();
            }

            RaiseStateChanged();
            return new VisionOperationResult(true, "方案已关闭");
        }
        catch (Exception ex)
        {
            var message = DescribeException(ex);
            _errors.Collect(ErrorCodes.VisionSolutionLoadFailed, "视觉方案关闭失败：" + message, exception: ex);
            return new VisionOperationResult(false, message);
        }
    }

    /// <inheritdoc />
    public async Task<VisionOperationResult> BindProcedureAsync(string? procedureName, CancellationToken cancellationToken = default)
    {
        lock (_stateLock)
        {
            _boundProcedureName = string.IsNullOrWhiteSpace(procedureName) ? null : procedureName;
        }

        if (!IsLoaded)
        {
            return new VisionOperationResult(true, "方案未加载，渲染绑定将在加载后自动补绑");
        }

        var applied = await RunOnUiAsync(() => ApplyBind(_boundProcedureName)).ConfigureAwait(false);
        if (applied is null)
        {
            return new VisionOperationResult(true, "已清除流程绑定");
        }

        return applied.Value
            ? new VisionOperationResult(true, "流程绑定成功：" + procedureName)
            : new VisionOperationResult(false, "方案中未找到流程：" + procedureName);
    }

    /// <inheritdoc />
    public async Task<VisionOperationResult> RunOnceAsync(string procedureName, CancellationToken cancellationToken = default)
    {
        if (!IsLoaded)
        {
            return new VisionOperationResult(false, "请先加载视觉方案");
        }

        try
        {
            var values = await RunOnUiAsync(() =>
            {
                if (VmSolution.Instance[procedureName] is not VmProcedure proc)
                {
                    return null;
                }

                proc.EnableResultCallback();
                proc.Run();
                return ReadOutputValues(proc);
            }).ConfigureAwait(false);

            if (values is null)
            {
                return new VisionOperationResult(false, $"未找到流程「{procedureName}」");
            }

            lock (_stateLock)
            {
                _lastRunValues = values;
            }

            RaiseStateChanged();
            return new VisionOperationResult(true, $"流程「{procedureName}」单次执行完成");
        }
        catch (Exception ex)
        {
            var message = DescribeException(ex);
            _errors.Collect(ErrorCodes.VisionResultParseFailed, $"流程「{procedureName}」执行失败：{message}", exception: ex);
            return new VisionOperationResult(false, message);
        }
    }

    /// <inheritdoc />
    public async Task<VisionOperationResult> StartContinuousAsync(string procedureName, CancellationToken cancellationToken = default)
    {
        if (!IsLoaded)
        {
            return new VisionOperationResult(false, "请先加载视觉方案");
        }

        try
        {
            var started = await RunOnUiAsync(() =>
            {
                StopContinuousCore();
                if (VmSolution.Instance[procedureName] is not VmProcedure proc)
                {
                    return false;
                }

                proc.EnableResultCallback();
                proc.ContinuousRunEnable = true;
                lock (_stateLock)
                {
                    _isContinuousRunning = true;
                    _continuousProcedureName = procedureName;
                }

                return true;
            }).ConfigureAwait(false);

            if (!started)
            {
                return new VisionOperationResult(false, $"未找到流程「{procedureName}」");
            }

            RaiseStateChanged();
            return new VisionOperationResult(true, "连续采图已启动");
        }
        catch (Exception ex)
        {
            var message = DescribeException(ex);
            _errors.Collect(ErrorCodes.VisionConnectFailed, "连续采图启动失败：" + message, exception: ex);
            return new VisionOperationResult(false, message);
        }
    }

    /// <inheritdoc />
    public async Task<VisionOperationResult> StopContinuousAsync(CancellationToken cancellationToken = default)
    {
        if (!IsContinuousRunning)
        {
            return new VisionOperationResult(true, "当前未处于连续运行状态");
        }

        await RunOnUiAsync(StopContinuousCore).ConfigureAwait(false);
        RaiseStateChanged();
        return new VisionOperationResult(true, "连续采图已停止");
    }

    /// <inheritdoc />
    public string DescribeException(Exception exception)
    {
        if (exception is VmException vmEx)
        {
            return $"VM 错误码 0x{vmEx.errorCode:X8}（{vmEx.Message}）";
        }

        try
        {
            var unwrapped = VmSolution.GetVmException(exception);
            if (unwrapped is not null)
            {
                return $"VM 错误码 0x{unwrapped.errorCode:X8}（{unwrapped.Message}）";
            }
        }
        catch
        {
            // VM.Core 不可用时退回原始异常信息
        }

        return exception.InnerException is not null
            ? $"{exception.Message}（{exception.InnerException.Message}）"
            : exception.Message;
    }

    /// <summary>在 STA UI 线程同步执行 VM SDK 调用（WPF 应用主线程，与面板进程一致的线程模型）。</summary>
    private static void RunOnUi(Action action) =>
        System.Windows.Application.Current.Dispatcher.Invoke(action);

    /// <summary>在 STA UI 线程异步执行 VM SDK 调用（无返回值重载）。
    /// 用 Dispatcher.Invoke 而非 InvokeAsync：退出路径（OnExit）在 UI 线程阻塞等 StopAsync，
    /// InvokeAsync 派回同一被阻塞线程会永久排队（超时强退、僵尸进程），Invoke 在 UI 线程上调用时原地内联执行不死锁。</summary>
    private static Task RunOnUiAsync(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return Task.CompletedTask;
        }

        dispatcher.Invoke(action);
        return Task.CompletedTask;
    }

    /// <summary>在 STA UI 线程执行 VM SDK 调用并取返回值（Invoke：UI 线程调用时原地内联，同上注释）。</summary>
    private static Task<T> RunOnUiAsync<T>(Func<T> func)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return Task.FromResult(func());
        }

        return Task.FromResult(dispatcher.Invoke(func));
    }

    /// <summary>把指定流程绑定到挂接的渲染控件（须在 UI 线程执行）。
    /// 返回 null=清除绑定；true=绑定成功；false=流程不存在。</summary>
    private bool? ApplyBind(string? procedureName)
    {
        if (_render is null)
        {
            return true; // 渲染控件未挂接：仅记录绑定目标，挂接时补绑
        }

        if (string.IsNullOrWhiteSpace(procedureName))
        {
            _render.ModuleSource = null;
            _render.ClearDisplayView();
            return null;
        }

        if (!_isLoaded || VmSolution.Instance[procedureName] is not IVmModule module)
        {
            return false;
        }

        _render.ModuleSource = module;
        _render.InitViewSize();
        return true;
    }

    /// <summary>停止连续运行（须在 UI 线程执行；方案可能已关闭，失败不阻塞）。</summary>
    private void StopContinuousCore()
    {
        string? procedureName;
        lock (_stateLock)
        {
            procedureName = _continuousProcedureName;
            _isContinuousRunning = false;
            _continuousProcedureName = null;
        }

        if (string.IsNullOrWhiteSpace(procedureName) || !_isLoaded)
        {
            return;
        }

        try
        {
            if (VmSolution.Instance[procedureName] is VmProcedure proc)
            {
                proc.ContinuousRunEnable = false;
            }
        }
        catch (Exception)
        {
            // 停止连续运行失败不阻塞后续操作（方案可能已关闭）
        }
    }

    /// <summary>按配置键名单逐个尝试取流程输出值（键值对均为文本；单键失败不影响其余键）。
    /// SDK 无输出枚举 API，方案未配置该输出属正常。</summary>
    private Dictionary<string, string> ReadOutputValues(VmProcedure proc)
    {
        var values = new Dictionary<string, string>();
        foreach (var key in _options.IgnitionOutputKeys)
        {
            if (string.IsNullOrWhiteSpace(key) || proc.ModuResult is null)
            {
                continue;
            }

            try
            {
                var text = TryGetOutputValueText(proc.ModuResult, key);
                if (!string.IsNullOrEmpty(text))
                {
                    values[key] = text;
                }
            }
            catch (Exception keyEx)
            {
                _visionLog.Log(HikVisionLogLevel.Warn, $"视觉输出值[{key}] 读取跳过：{DescribeException(keyEx)}");
            }
        }

        return values;
    }

    /// <summary>按 float→int→string 顺序尝试读取流程输出值并格式化为文本（均失败返回空串；
    /// ModuResult 为 ProcedureResult，SDK 无统一 object 取值 API，只能按类型逐个尝试）。</summary>
    private static string TryGetOutputValueText(ProcedureResult moduResult, string key)
    {
        try
        {
            var f = moduResult.GetOutputFloat(key);
            return Convert.ToString(f, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }
        catch
        {
            // 该键不是浮点输出，继续尝试其他类型
        }

        try
        {
            var i = moduResult.GetOutputInt(key);
            return Convert.ToString(i, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }
        catch
        {
            // 该键不是整数输出，继续尝试字符串
        }

        try
        {
            // GetOutputString 返回 StringDataArray（SDK 自定义字符串结构），其 ToString 即文本内容
            return moduResult.GetOutputString(key).ToString() ?? string.Empty;
        }
        catch
        {
            return string.Empty; // 三类取值均失败：方案未配置该输出键
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();

    public void Dispose()
    {
        try
        {
            if (_isLoaded && System.Windows.Application.Current is not null)
            {
                RunOnUi(() =>
                {
                    StopContinuousCore();
                    VmSolution.Instance?.CloseSolution();
                });
            }
        }
        catch (Exception)
        {
            // 退出清理阶段忽略底层释放异常
        }
        finally
        {
            lock (_stateLock)
            {
                _isLoaded = false;
                _render = null;
            }
        }
    }
}
