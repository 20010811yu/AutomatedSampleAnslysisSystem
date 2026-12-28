using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;
using SpectroscopicAnalysis.Host.DeviceInterface.Settings;
using SpectroscopicAnalysis.Host.Ui;
using static SpectroscopicAnalysis.Host.ViewModels.GnrInstrumentTexts;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 调试页·光谱仪调试面板（GNR OES 协议 v1.3 手动联调入口）。
/// 职责：GNR 连接配置（测试连接/保存热更新）+ 7 个协议命令（100/110/120/140/150/160/161）手动触发
/// 与响应 JSON 展示 + 100 命令固定周期轮询开关 + 全局心跳停止/恢复开关。所有设备交互经 IGnrOesClient/
/// IDeviceSettingsService/IConnectionTester/IGnrHeartbeatControl 接口，VM 不持有 WPF 类型（开发规范 3.3），
/// 异常统一写 LastError 展示不吞异常。
/// </summary>
public sealed partial class SpectrometerDebugViewModel : ObservableObject
{
    private readonly IGnrOesClient _gnrClient;
    private readonly IDeviceSettingsService _settingsService;
    private readonly IConnectionTester _connectionTester;
    private readonly GnrConnectionOptions _gnrOptions;
    private readonly IUiDispatcher _ui;
    private readonly IGnrHeartbeatControl _heartbeat;
    private CancellationTokenSource? _pollCts;

    public SpectrometerDebugViewModel(IGnrOesClient gnrClient, IDeviceSettingsService settingsService,
        IConnectionTester connectionTester, GnrConnectionOptions gnrOptions, IUiDispatcher ui,
        IGnrHeartbeatControl heartbeat)
    {
        _gnrClient = gnrClient;
        _settingsService = settingsService;
        _connectionTester = connectionTester;
        _gnrOptions = gnrOptions;
        _ui = ui;
        _heartbeat = heartbeat;
        _isHeartbeatPaused = heartbeat.IsPaused;
        ReloadFromOptions();
    }

    // ===== GNR 连接配置（appsettings.json "Gnr" 节字段，保存热更新） =====

    /// <summary>GNR OES 软件（TCP 服务器）地址。</summary>
    [ObservableProperty]
    private string _gnrHost = string.Empty;

    /// <summary>GNR OES 监听端口。</summary>
    [ObservableProperty]
    private int _gnrPort;

    /// <summary>建立 TCP 连接超时（毫秒）。</summary>
    [ObservableProperty]
    private int _gnrConnectTimeoutMs;

    /// <summary>单次命令请求-响应超时（毫秒）。</summary>
    [ObservableProperty]
    private int _gnrReadWriteTimeoutMs;

    /// <summary>通信失败重试上限。</summary>
    [ObservableProperty]
    private int _gnrRetryCount;

    /// <summary>连接中断后重连间隔（毫秒）。</summary>
    [ObservableProperty]
    private int _gnrReconnectIntervalMs;

    /// <summary>100 命令状态轮询周期（毫秒，同时是本页轮询开关与全局心跳的周期）。</summary>
    [ObservableProperty]
    private int _gnrPollIntervalMs;

    /// <summary>心跳连续失败次数阈值（全局心跳连续失败达本次数判定光谱仪离线）。</summary>
    [ObservableProperty]
    private int _gnrHeartbeatLostThreshold;

    /// <summary>GNR 测试连接结果文本（null 隐藏）。</summary>
    [ObservableProperty]
    private string? _gnrTestStatus;

    /// <summary>GNR 保存结果文本（成功时显示，null 隐藏）。</summary>
    [ObservableProperty]
    private string? _gnrSaveStatus;

    /// <summary>GNR 保存/命令失败红字提示（null 隐藏）。</summary>
    [ObservableProperty]
    private string? _lastError;

    /// <summary>任一操作执行中标志（测试/保存/命令按钮统一禁用，防重入）。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>IsBusy 反向绑定（按钮 IsEnabled 用）。</summary>
    public bool IsNotBusy => !IsBusy;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

    /// <summary>从 Options 单例快照填充配置表单（构造与保存成功后调用）。</summary>
    private void ReloadFromOptions()
    {
        var gnr = _settingsService.GetGnrOptions();
        GnrHost = gnr.Host;
        GnrPort = gnr.Port;
        GnrConnectTimeoutMs = gnr.ConnectTimeoutMs;
        GnrReadWriteTimeoutMs = gnr.ReadWriteTimeoutMs;
        GnrRetryCount = gnr.RetryCount;
        GnrReconnectIntervalMs = gnr.ReconnectIntervalMs;
        GnrPollIntervalMs = gnr.PollIntervalMs;
        GnrHeartbeatLostThreshold = gnr.HeartbeatLostThreshold;
    }

    /// <summary>收集配置表单为 Options 对象（交由设置服务校验与写回）。</summary>
    private GnrConnectionOptions CollectGnr() => new()
    {
        Host = GnrHost,
        Port = GnrPort,
        ConnectTimeoutMs = GnrConnectTimeoutMs,
        ReadWriteTimeoutMs = GnrReadWriteTimeoutMs,
        RetryCount = GnrRetryCount,
        ReconnectIntervalMs = GnrReconnectIntervalMs,
        PollIntervalMs = GnrPollIntervalMs,
        HeartbeatLostThreshold = GnrHeartbeatLostThreshold,
    };

    /// <summary>测试 GNR TCP 连通性（设备无关探测，不进报警错误链；结果写 GnrTestStatus）。</summary>
    [RelayCommand]
    private async Task TestGnrConnectionAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        GnrTestStatus = null;
        LastError = null;
        try
        {
            var result = await _connectionTester.TestTcpAsync(GnrHost, GnrPort, GnrConnectTimeoutMs, ct);
            GnrTestStatus = $"{result.Message}（{result.ElapsedMs} ms）";
        }
        catch (Exception ex)
        {
            LastError = $"测试连接失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>保存 GNR 连接配置（校验失败就地红字提示不落盘；成功后热更新并刷新表单）。</summary>
    [RelayCommand]
    private async Task SaveGnrAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        GnrSaveStatus = null;
        LastError = null;
        try
        {
            await _settingsService.SaveGnrAsync(CollectGnr(), ct);
            GnrSaveStatus = "已保存并生效（已建立连接需重启程序）";
            ReloadFromOptions();
        }
        catch (Exception ex)
        {
            LastError = $"保存失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ===== 仪器状态与轮询 =====

    /// <summary>是否已建立与 OES 的 TCP 连接。</summary>
    public bool IsConnected => _gnrClient.IsConnected;

    /// <summary>连接状态中文文本（与 IsConnected 同源；状态查询后刷新）。</summary>
    public string IsConnectedText => _gnrClient.IsConnected ? "已连接" : "未连接";

    /// <summary>轮询开关状态（开 = 循环 100 命令）。</summary>
    [ObservableProperty]
    private bool _isPolling;

    // ===== 全局心跳停止/恢复（随宿主启动的 GnrHeartbeatService，与本页轮询开关相互独立） =====

    /// <summary>全局心跳是否已手动暂停（按钮「停止心跳」/「恢复心跳」切换与状态展示用）。</summary>
    [ObservableProperty]
    private bool _isHeartbeatPaused;

    /// <summary>全局心跳运行状态文本（运行中 / 已暂停）。</summary>
    public string HeartbeatStateText => IsHeartbeatPaused ? "已暂停" : "运行中";

    partial void OnIsHeartbeatPausedChanged(bool value) => OnPropertyChanged(nameof(HeartbeatStateText));

    /// <summary>停止/恢复全局 100 命令心跳（经 IGnrHeartbeatControl 接口，VM 不直接操作通信）：
    /// 暂停在途 100 请求立即取消、光谱仪按离线处理（激发环节等待）；恢复后立即重发并重新上线。</summary>
    [RelayCommand]
    private void ToggleHeartbeat()
    {
        if (_heartbeat.IsPaused)
        {
            _heartbeat.Resume();
        }
        else
        {
            _heartbeat.Pause();
        }

        IsHeartbeatPaused = _heartbeat.IsPaused;
    }

    /// <summary>仪器状态中文描述（100 响应 ID_STATUS）。</summary>
    [ObservableProperty]
    private string _instrumentStatusText = "未查询";

    /// <summary>流程类型中文描述（100 响应 ID_CYCLE）。</summary>
    [ObservableProperty]
    private string _cycleTypeText = "未查询";

    /// <summary>错误信息中文描述（100 响应 ERROR_INFO）。</summary>
    [ObservableProperty]
    private string _errorInfoText = "未查询";

    /// <summary>当前样品编号（100 响应 SAMPLECODE）。</summary>
    [ObservableProperty]
    private string _currentSampleCode = string.Empty;

    /// <summary>激发进度（N_SPARK/TOT_SPARK）。</summary>
    [ObservableProperty]
    private string _sparkProgressText = "-/-";

    /// <summary>样品进度（N_SAMPLE/TOT_SAMPLES）。</summary>
    [ObservableProperty]
    private string _sampleProgressText = "-/-";

    /// <summary>最近一次响应 JSON 原文（Text.Mono 展示，联调核对报文用）。</summary>
    [ObservableProperty]
    private string _lastResponseJson = string.Empty;

    /// <summary>轮询开关：开 = 按 PollIntervalMs 固定周期发送 100 命令（协议建议轮询兼作心跳）。</summary>
    [RelayCommand]
    private void TogglePolling()
    {
        if (IsPolling)
        {
            StopPolling();
            return;
        }

        _pollCts = new CancellationTokenSource();
        IsPolling = true;
        _ = PollLoopAsync(_pollCts.Token);
    }

    /// <summary>停止轮询（释放 CTS；幂等，可重复调用）。</summary>
    private void StopPolling()
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _pollCts = null;
        IsPolling = false;
    }

    /// <summary>100 命令轮询循环（单次失败写 LastError 但不停轮询——联调时断线恢复后自动续接）。</summary>
    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var response = await _gnrClient.GetStatusAsync(ct);
                ApplyStatusResponse(response);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _ui.Invoke(() => LastError = $"轮询失败：{ex.Message}");
            }

            try
            {
                await Task.Delay(_gnrOptions.PollIntervalMs, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>将 100 响应应用到状态展示区（经 UI 调度器回线程）。</summary>
    private void ApplyStatusResponse(GnrStatusResponse response)
    {
        _ui.Invoke(() =>
        {
            LastResponseJson = JsonSerializer.Serialize(response, GnrJsonOptions.Serializer);
            CurrentSampleCode = response.SampleCode;
            InstrumentStatusText = DescribeStatus(response.Status);
            CycleTypeText = DescribeCycleType(response.CycleType);
            ErrorInfoText = DescribeErrorInfo(response.ErrorInfo);
            SparkProgressText = $"{response.SparkCount}/{response.TotalSparks}";
            SampleProgressText = $"{response.SampleIndex}/{response.TotalSamples}";
            OnPropertyChanged(nameof(IsConnected));
            OnPropertyChanged(nameof(IsConnectedText));
        });
    }

    /// <summary>手动发送一次 100 状态查询。</summary>
    [RelayCommand]
    private async Task QueryStatusAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastError = null;
        try
        {
            var response = await _gnrClient.GetStatusAsync(ct);
            ApplyStatusResponse(response);
        }
        catch (Exception ex)
        {
            LastError = $"状态查询失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ===== 命令触发（110/120/140/150/160/161） =====

    /// <summary>110 命令·样品编号输入（协议字段 SAMPLECODE）。</summary>
    [ObservableProperty]
    private string _sampleCode = string.Empty;

    /// <summary>110 命令·方法 ID（数字；可由 150 响应下拉快捷填充）。</summary>
    [ObservableProperty]
    private int _methodId;

    /// <summary>110 命令·偏移/类型标样 ID（可由 150 响应下拉快捷填充）。</summary>
    [ObservableProperty]
    private int _offsetTypeId = 1;

    /// <summary>110 命令·流程类型选项（1 分析 / 2 标准化 / 3 控样检查）。</summary>
    [ObservableProperty]
    private GnrCycleType _selectedCycleType = GnrCycleType.Analysis;

    /// <summary>流程类型下拉数据源（中文标签，绑定 SelectedValue 取枚举值）。</summary>
    public IReadOnlyList<GnrCycleTypeOption> CycleTypeOptions { get; } =
    [
        new(GnrCycleType.Analysis, "分析（生产样品）"),
        new(GnrCycleType.Standardization, "标准化"),
        new(GnrCycleType.ControlCheck, "控样检查"),
    ];

    /// <summary>120 命令·当前火花激发序号。</summary>
    [ObservableProperty]
    private int _sparkIndex = 1;

    /// <summary>150 响应·可用方法摘要列表（下拉快捷填充 110 入参用）。</summary>
    public ObservableCollection<GnrMethodOption> MethodOptions { get; } = [];

    /// <summary>当前选中的方法摘要（选中即回填 MethodId/OffsetTypeId）。</summary>
    [ObservableProperty]
    private GnrMethodOption? _selectedMethod;

    partial void OnSelectedMethodChanged(GnrMethodOption? value)
    {
        if (value is null)
        {
            return;
        }
        MethodId = value.MethodId;
        OffsetTypeId = value.OffsetTypeId;
    }

    /// <summary>发送 110 启动流程命令（流程类型/方法随命令下发）。</summary>
    [RelayCommand]
    private async Task StartCycleAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastError = null;
        try
        {
            var response = await _gnrClient.StartCycleAsync(new GnrCycleStartRequest
            {
                SampleCode = SampleCode,
                MethodId = MethodId,
                OffsetTypeId = OffsetTypeId,
                CycleType = SelectedCycleType,
            }, ct);
            LastResponseJson = JsonSerializer.Serialize(response, GnrJsonOptions.Serializer);
        }
        catch (Exception ex)
        {
            LastError = $"启动流程失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>发送 120 样品就位通知（仪器开始火花激发）。</summary>
    [RelayCommand]
    private async Task NotifyPositionedAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastError = null;
        try
        {
            var response = await _gnrClient.NotifySamplePositionedAsync(new GnrSamplePositionedRequest
            {
                SampleCode = SampleCode,
                SparkIndex = SparkIndex,
            }, ct);
            LastResponseJson = JsonSerializer.Serialize(response, GnrJsonOptions.Serializer);
        }
        catch (Exception ex)
        {
            LastError = $"样品就位通知失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>发送 140 复位命令（中止当前流程）。</summary>
    [RelayCommand]
    private async Task HomeAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastError = null;
        try
        {
            var response = await _gnrClient.HomeAsync(ct);
            LastResponseJson = JsonSerializer.Serialize(response, GnrJsonOptions.Serializer);
        }
        catch (Exception ex)
        {
            LastError = $"复位失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>发送 150 方法信息命令（刷新方法下拉，供 110 入参快捷选择）。</summary>
    [RelayCommand]
    private async Task GetMethodInfoAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastError = null;
        try
        {
            var response = await _gnrClient.GetMethodInfoAsync(ct);
            LastResponseJson = JsonSerializer.Serialize(response, GnrJsonOptions.Serializer);
            MethodOptions.Clear();
            foreach (var method in response.AvailableMethods)
            {
                var firstStd = method.OffsetTypeStds.Count > 0 ? method.OffsetTypeStds[0].Id : 0;
                MethodOptions.Add(new GnrMethodOption(method.MethodId, method.MethodName, firstStd));
            }
        }
        catch (Exception ex)
        {
            LastError = $"方法信息获取失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>发送 160 详细分析数据命令。</summary>
    [RelayCommand]
    private async Task GetAnalysisDataAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastError = null;
        try
        {
            var response = await _gnrClient.GetAnalysisResultAsync(SampleCode, ct);
            LastResponseJson = JsonSerializer.Serialize(response, GnrJsonOptions.Serializer);
        }
        catch (Exception ex)
        {
            LastError = $"分析数据获取失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>发送 161 详细标准化数据命令。</summary>
    [RelayCommand]
    private async Task GetStdDataAsync(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastError = null;
        try
        {
            var response = await _gnrClient.GetStdResultAsync(SampleCode, ct);
            LastResponseJson = JsonSerializer.Serialize(response, GnrJsonOptions.Serializer);
        }
        catch (Exception ex)
        {
            LastError = $"标准化数据获取失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ===== 流程调试（标准化 / 类型标准化 / 控样检查 全自动时序） =====

    /// <summary>等待放置样品超时（毫秒；人工放样动作预留 5 分钟）。</summary>
    private const int SampleWaitTimeoutMs = 300_000;

    /// <summary>单次激发完成等待超时（毫秒）。</summary>
    private const int SparkTimeoutMs = 120_000;

    /// <summary>流程运行中标志（停止按钮可用性绑定；流程期间其余命令按钮经 IsBusy 一并禁用）。</summary>
    [ObservableProperty]
    private bool _isFlowRunning;

    /// <summary>流程执行状态文本（当前步骤/进度提示）。</summary>
    [ObservableProperty]
    private string _flowStatusText = "未启动";

    /// <summary>流程运行取消源（停止流程/页面级取消用）。</summary>
    private CancellationTokenSource? _flowCts;

    /// <summary>启动生产分析流程（ID_CYCLE=1；结束时自动取 160 详细分析数据，含各火花点原始数据供离群点检测）。</summary>
    [RelayCommand]
    private Task RunProductionFlowAsync(CancellationToken ct) =>
        RunFlowAsync(GnrCycleType.Analysis, "生产分析流程", ct);

    /// <summary>启动标准化流程（ID_CYCLE=2；常规标准化与类型标准化共用同一协议流程）。</summary>
    [RelayCommand]
    private Task RunStandardizationFlowAsync(CancellationToken ct) =>
        RunFlowAsync(GnrCycleType.Standardization, "标准化流程", ct);

    /// <summary>启动类型标准化流程（协议同为 ID_CYCLE=2；方法 ID 请按类型标样合金在上方选择）。</summary>
    [RelayCommand]
    private Task RunTypeStdFlowAsync(CancellationToken ct) =>
        RunFlowAsync(GnrCycleType.Standardization, "类型标准化流程", ct);

    /// <summary>启动控样检查流程（ID_CYCLE=3；结束时自动取 160 分析数据做通过性判定依据）。</summary>
    [RelayCommand]
    private Task RunControlCheckFlowAsync(CancellationToken ct) =>
        RunFlowAsync(GnrCycleType.ControlCheck, "控样检查流程", ct);

    /// <summary>停止流程（流程运行中可随时取消；等待中的轮询立即退出）。</summary>
    [RelayCommand]
    private void StopFlow() => _flowCts?.Cancel();

    /// <summary>
    /// 全自动流程时序：100 确认就绪 → 110 启动（携带流程类型与方法/标样入参）→ 按 TOT_SPARKS 循环
    /// 【100 轮询等待"就绪等待放置样品" → 120 样品就位（需人工放样）→ 100 轮询等待本次激发完成】
    /// → 标准化取 161 / 分析与控样检查取 160。任一步失败写 LastError 并终止流程。
    /// </summary>
    private async Task RunFlowAsync(GnrCycleType cycleType, string label, CancellationToken ct)
    {
        if (IsBusy || IsFlowRunning)
        {
            return;
        }

        IsBusy = true;
        IsFlowRunning = true;
        LastError = null;
        _flowCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await RunFlowCoreAsync(cycleType, label, _flowCts.Token);
        }
        catch (OperationCanceledException)
        {
            SetFlow($"{label}：已停止");
        }
        catch (Exception ex)
        {
            LastError = $"{label}失败：{ex.Message}";
            SetFlow($"{label}：失败");
        }
        finally
        {
            _flowCts.Dispose();
            _flowCts = null;
            IsFlowRunning = false;
            IsBusy = false;
        }
    }

    /// <summary>流程主体（异常/取消直接向上传播，由 RunFlowAsync 统一收尾）。</summary>
    private async Task RunFlowCoreAsync(GnrCycleType cycleType, string label, CancellationToken ct)
    {
        SetFlow($"{label}：查询仪器状态（100）…");
        var initial = await _gnrClient.GetStatusAsync(ct);
        if (initial.Status != GnrInstrumentStatus.ReadyNewCycle)
        {
            throw new InvalidOperationException(
                $"仪器未就绪（当前：{DescribeStatus(initial.Status)}），不能开始新流程");
        }

        SetFlow($"{label}：发送启动流程命令（110）…");
        var start = await _gnrClient.StartCycleAsync(new GnrCycleStartRequest
        {
            SampleCode = SampleCode,
            MethodId = MethodId,
            OffsetTypeId = OffsetTypeId,
            CycleType = cycleType,
        }, ct);
        SetFlow($"{label}：流程已接受，共需激发 {start.TotalSparks} 次");

        for (var i = 1; i <= start.TotalSparks; i++)
        {
            // ① 等待仪器进入"就绪（等待放置样品）"——此时人工放样
            SetFlow($"{label}：第 {i}/{start.TotalSparks} 次激发——等待放置样品（请将样品放到激发位）…");
            await WaitStatusAsync(
                status => status == GnrInstrumentStatus.ReadyWaitingSample,
                SampleWaitTimeoutMs, ct);

            // ② 放置就绪 → 通知仪器开始激发
            SetFlow($"{label}：第 {i}/{start.TotalSparks} 次激发——发送样品就位通知（120）…");
            await _gnrClient.NotifySamplePositionedAsync(new GnrSamplePositionedRequest
            {
                SampleCode = SampleCode,
                SparkIndex = i,
            }, ct);

            // ③ 等待本次激发完成（状态回到等待放置样品且激发计数已达 i；ERROR_INFO 异常即失败）
            SetFlow($"{label}：第 {i}/{start.TotalSparks} 次激发——等待激发完成…");
            await WaitSparkCompletedAsync(i, ct);
        }

        SetFlow($"{label}：激发全部完成，获取结果数据…");
        if (cycleType == GnrCycleType.Standardization)
        {
            // 标准化/类型标准化：161 详细标准化数据（对照证书值校验 RSD 和偏倚的原始依据）
            var std = await _gnrClient.GetStdResultAsync(SampleCode, ct);
            LastResponseJson = JsonSerializer.Serialize(std, GnrJsonOptions.Serializer);
        }
        else
        {
            // 生产分析与控样检查：160 详细分析数据（上位机负责离群点检测；控样另对照证书值/限值判定通过性）
            var analysis = await _gnrClient.GetAnalysisResultAsync(SampleCode, ct);
            LastResponseJson = JsonSerializer.Serialize(analysis, GnrJsonOptions.Serializer);
        }
        SetFlow($"{label}：完成");
    }

    /// <summary>轮询等待仪器状态满足条件（每周期同步更新状态展示区；火花异常即抛出；超时抛出）。</summary>
    private async Task WaitStatusAsync(Func<GnrInstrumentStatus, bool> predicate, int timeoutMs, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            var response = await _gnrClient.GetStatusAsync(ct);
            ApplyStatusResponse(response);
            if (response.ErrorInfo is GnrSparkErrorInfo.SparkInterrupted or GnrSparkErrorInfo.SparkAbnormal)
            {
                throw new InvalidOperationException($"仪器报告火花异常：{DescribeErrorInfo(response.ErrorInfo)}");
            }
            if (predicate(response.Status))
            {
                return;
            }
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"等待仪器状态超时（{timeoutMs / 1000} s，当前：{DescribeStatus(response.Status)}）");
            }
            await Task.Delay(_gnrOptions.PollIntervalMs, ct);
        }
    }

    /// <summary>等待单次激发完成：状态回到"等待放置样品"且激发计数达到本次序号（超时/火花异常即抛出）。</summary>
    private async Task WaitSparkCompletedAsync(int sparkIndex, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(SparkTimeoutMs);
        while (true)
        {
            var response = await _gnrClient.GetStatusAsync(ct);
            ApplyStatusResponse(response);
            if (response.ErrorInfo is GnrSparkErrorInfo.SparkInterrupted or GnrSparkErrorInfo.SparkAbnormal)
            {
                throw new InvalidOperationException($"仪器报告火花异常：{DescribeErrorInfo(response.ErrorInfo)}");
            }
            if (response.Status == GnrInstrumentStatus.ReadyWaitingSample && response.SparkCount >= sparkIndex)
            {
                return;
            }
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"等待激发完成超时（{SparkTimeoutMs / 1000} s，当前：{DescribeStatus(response.Status)}）");
            }
            await Task.Delay(_gnrOptions.PollIntervalMs, ct);
        }
    }

    /// <summary>流程状态文本更新（经 UI 调度器）。</summary>
    private void SetFlow(string text) => _ui.Invoke(() => FlowStatusText = text);

    // 枚举中文描述（协议表 1-1/1-2/1-3）：提取至 GnrInstrumentTexts（与主控台三维监控 GNR 卡共用），using static 引入
}

/// <summary>150 响应的方法摘要（110 命令入参快捷选择用；VM 不返回 WPF 类型，纯数据记录）。MethodId 为真机数字方法 ID。</summary>
public sealed record GnrMethodOption(int MethodId, string MethodName, int OffsetTypeId)
{
    /// <summary>下拉显示文本（方法 ID + 名称）。</summary>
    public string Display => $"{MethodId}（{MethodName}）";
}

/// <summary>流程类型下拉选项（枚举值 + 中文标签，纯数据记录）。</summary>
public sealed record GnrCycleTypeOption(GnrCycleType Value, string Label);
