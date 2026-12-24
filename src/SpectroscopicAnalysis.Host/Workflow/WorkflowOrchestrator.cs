using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.SctStrategy;

namespace SpectroscopicAnalysis.Host.Workflow;

/// <summary>
/// 流程编排器（编排设计文档）：从策略引擎出队任务 → 预检 → 经设备抽象推进状态机 → 回执并回喂引擎。
/// 设备访问全部经 DeviceInterface 抽象（Stub 实现）；超时/重试/轮询取 WorkflowOptions 集中配置。
/// </summary>
public sealed class WorkflowOrchestrator : IWorkflowOrchestrator
{
    private readonly ISctStrategyEngine _engine;
    private readonly ISendTask _send;
    private readonly IGetTaskStatus _deviceStatus;
    private readonly IGetSafetyStatus _safety;
    private readonly ISpectrometer _spectrometer;
    private readonly ISctOperationLogRepository _logs;
    private readonly ISctSampleRepository _samples;
    private readonly ISctPolicyStore? _policyStore;
    private readonly IProductionSampleRepository _production;
    private readonly IErrorCollector _errors;
    private readonly LoggingAlarm.ISystemLogCollector _systemLog;
    private readonly WorkflowOptions _options;
    private readonly Vision.IVisionService? _vision;
    private readonly IMillingMachine? _milling;
    private readonly Vision.ILaserMarkingService? _marking;
    private readonly SampleManager.ISctSampleArchiveService? _archive;
    private readonly IFlowSettingsStore? _flowSettings;
    private readonly IArchiveCounterStore? _counter;
    private readonly DeviceInterface.Gnr.IGnrSpectrometerStatus? _spectrometerStatus;

    private readonly object _gate = new();
    private readonly WorkflowLocks _locks = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private DateTime _lastEngineTick = DateTime.MinValue;

    /// <summary>最近一次类型标准化的合金类型（生产流程前置合金切换检测基准；系数有效性由类型标准化建立，生产本身不改变基准；null=尚无记录）。</summary>
    private string? _lastTypeStdAlloy;

    /// <summary>已入队前置类型标准化等待执行的目标合金（生产任务开始执行后清空；防同合金重复入队）。</summary>
    private string? _pendingPreStdAlloy;

    /// <summary>由号牌切换触发的前置类型标准化完成后待跟进执行控制检查的目标合金；
    /// 仅号牌切换置位，类型标准化到期/手动触发不置位——因此到期且下一生产样同牌号时不会追加控制检查。</summary>
    private string? _pendingPreControlAlloy;

    /// <summary>最近一次"无匹配控样"报警键（样品:合金；防主循环轮询重复报警）。</summary>
    private string? _alloySwitchAlarmKey;

    private SctTask? _current;
    private string _taskState = TaskState.Idle;

    /// <summary>当前任务开始时间（生产样=注册提交时刻/入队时间；SCT 样=指令下发时刻；主循环单任务串行，字段安全）。</summary>
    private DateTime? _currentTaskStartTime;

    /// <summary>当前任务执行开始时刻（UTC；生产流程补足 TaskDurationMs 的计时基准）。</summary>
    private DateTime _taskStartedUtc;
    private string? _sctSubState;
    private volatile bool _emergency;

    /// <summary>编排器事件上抛（UI 经 IUiDispatcher 切线程，本层不引 WPF 类型）。</summary>
    public event EventHandler<WorkflowStateChangedEventArgs>? StateChanged;

    public WorkflowOrchestrator(
        ISctStrategyEngine engine,
        ISendTask send,
        IGetTaskStatus deviceStatus,
        IGetSafetyStatus safety,
        ISpectrometer spectrometer,
        ISctOperationLogRepository logs,
        ISctSampleRepository samples,
        IProductionSampleRepository production,
        IErrorCollector errors,
        LoggingAlarm.ISystemLogCollector systemLog,
        SampleManager.ISampleDataChangeNotifier sampleDataChanged,
        WorkflowOptions? options = null,
        ISctPolicyStore? policyStore = null,
        Vision.IVisionService? vision = null,
        IMillingMachine? milling = null,
        Vision.ILaserMarkingService? marking = null,
        SampleManager.ISctSampleArchiveService? archive = null,
        IFlowSettingsStore? flowSettings = null,
        IArchiveCounterStore? counter = null,
        DeviceInterface.Gnr.IGnrSpectrometerStatus? spectrometerStatus = null)
    {
        _engine = engine;
        _send = send;
        _deviceStatus = deviceStatus;
        _safety = safety;
        _spectrometer = spectrometer;
        _logs = logs;
        _samples = samples;
        _production = production;
        _errors = errors;
        _systemLog = systemLog;
        _sampleDataChanged = sampleDataChanged;
        _options = options ?? new WorkflowOptions();
        _policyStore = policyStore;
        _vision = vision;
        _milling = milling;
        _marking = marking;
        _archive = archive;
        _flowSettings = flowSettings;
        _counter = counter;
        _spectrometerStatus = spectrometerStatus;
    }

    /// <summary>样品是否为检查样孪生（自身 TypeStd 且 PairSampleId 指向 Control 样）——与引擎 IsControlTwin 同规则。</summary>
    private bool IsControlTwin(string? sampleId)
    {
        if (string.IsNullOrEmpty(sampleId))
        {
            return false;
        }

        var sample = _samples.GetById(sampleId);
        if (sample is null || sample.SampleType != SampleType.TypeStd || string.IsNullOrEmpty(sample.PairSampleId))
        {
            return false;
        }

        var pair = _samples.GetById(sample.PairSampleId);
        return pair is not null && pair.SampleType == SampleType.Control;
    }

    /// <summary>样品数据变更通知（任务回喂引擎更新样品档案后发布，样品台账类页面即时重载）。</summary>
    private readonly SampleManager.ISampleDataChangeNotifier _sampleDataChanged;

    /// <inheritdoc />
    public WorkflowSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new WorkflowSnapshot(
                    _current?.TaskId,
                    _current?.TaskType ?? string.Empty,
                    _current?.SampleId,
                    _taskState,
                    _sctSubState,
                    IsRunning: _loop is not null && !_loop.IsCompleted,
                    _locks.Occupancy);
            }
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken ct)
    {
        // 启动自检：状态机转移表写错立即暴露（编排设计文档 §4）
        TaskState.ValidateTransitions();
        _emergency = false;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _loop = Task.Run(() => MainLoopAsync(_cts.Token));
        _systemLog.Log("应用", "流程编排启动");   // 全流程日志：系统启停动作留痕
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken ct)
    {
        // CTS 可能已被 DisposeAsync 释放（宿主先 Stop 后 Dispose 的时序下 Cancel 不得再触达已释放实例）
        if (_cts is not null)
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 已释放 = 主循环已停止，直接走等待收尾
            }
        }

        if (_loop is not null)
        {
            try
            {
                await _loop;
            }
            catch (OperationCanceledException)
            {
                // 优雅停止的预期路径
            }
        }
        _systemLog.Log("应用", "流程编排停止");
    }

    /// <inheritdoc />
    public async Task EmergencyStopAsync(string reason)
    {
        _emergency = true;
        _cts?.Cancel();
        _engine.EmergencyReset();   // 清空队列（全部 Cancelled）+ 冻结闭环（引擎设计 §10）
        _errors.Collect(ErrorCodes.EmergencyStop, $"工作流急停：{reason}", _current?.SampleId);
        WriteTrace(_current?.SampleId, "EmergencyStop", $"急停：{reason}", "Fail");
        await StopAsync(CancellationToken.None);
        lock (_gate)
        {
            _current = null;
            _taskState = TaskState.Idle;
            _sctSubState = null;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // 先停主循环再释放 CTS（顺序不可倒置：StopAsync 内部要 Cancel）
        await StopAsync(CancellationToken.None);
        _cts?.Dispose();
        _cts = null;
    }

    // ==================== 主循环 ====================

    private async Task MainLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (_emergency)
            {
                return;     // 急停后主循环退出，恢复须人工复位后重新 StartAsync
            }

            // 策略引擎时钟节拍（定时/按时间触发判定）：无论队列是否空闲都照常判定入队，
            // 到期的定时标准化/检查样/类型标准化先进入任务队列（与其他任务同样排队可见）再依优先级执行
            var now = DateTime.UtcNow;
            if (now - _lastEngineTick >= TimeSpan.FromMilliseconds(_options.EngineTickIntervalMs))
            {
                _lastEngineTick = now;
                _engine.OnTick();
            }

            // 出队前合金切换检测：队首为生产任务且合金切换时，先入队前置类型标准化（P3 优先自动先执行）；
            // 本轮若跳过了队首生产任务（无匹配控样），重跑检测、禁止出队（防下一任务绕过合金检测）
            if (CheckAlloySwitchBeforeDequeue())
            {
                Thread.Sleep(1);    // 让出 CPU（跳过路径无 await，避免忙等空转）
                continue;
            }

            if (_engine.TryDequeue(out var task))
            {
                try
                {
                    await ExecuteTaskAsync(task, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // 单任务失败不拖垮主循环（引擎设计 §6.2：失败不自动重试，走错误链）
                    if (task.TaskType == SctTaskType.TypeStandardize)
                    {
                        _pendingPreStdAlloy = null;
                        _pendingPreControlAlloy = null;
                    }
                    _engine.CompleteTask(task.TaskId, success: false, ex.Message);
                    _errors.Collect(ErrorCodes.UnhandledException, $"SCT 任务 {task.TaskType} 编排失败", task.SampleId, ex);
                    WriteTrace(task.SampleId, task.TaskType, $"编排异常：{ex.Message}", "Fail");
                }
                finally
                {
                    lock (_gate)
                    {
                        _current = null;
                        _taskState = TaskState.Idle;
                        _sctSubState = null;
                    }
                    RaiseStateChanged();
                }

                continue;
            }

            await Task.Delay(_options.PollIntervalMs, ct);
        }
    }

    // ==================== 任务执行 ====================

    /// <summary>执行单任务：预检 → 按类型编排 → 回执（编排设计文档 §5/§6）。</summary>
    private async Task ExecuteTaskAsync(SctTask task, CancellationToken ct)
    {
        _taskStartedUtc = DateTime.UtcNow;   // 执行时长起点（生产流程补足 TaskDurationMs 用；与日志 StartTime 口径不同）
        // 开始时间采集：统一为任务实际开始执行时刻（生产样不再取入队时间，消除日志区间与 SCT 任务重叠的错觉）
        _currentTaskStartTime = DateTime.Now;
        lock (_gate)
        {
            _current = task;
            _taskState = TaskState.Registered;
        }
        RaiseStateChanged();
        // 流程设置快照：任务开始分析前读取主控台当时的勾选，执行期间不受中途修改影响（保存后对下一任务生效）
        var flow = _flowSettings?.Load() ?? new FlowSettings();
        var flowSummary = task.TaskType is SctTaskType.Production or SctTaskType.Standardize
            or SctTaskType.ControlCheck or SctTaskType.TypeStandardize
            ? SampleFlow.Describe(task.TaskType == SctTaskType.Production ? flow.ProductionSteps : flow.SctSteps)
            : string.Empty;
        // 全流程日志：任务开始（关键节点级，此前仅完成行有记录，执行期间主控台不可见）；分析类任务附流程摘要
        _systemLog.Log(LogCategoryOf(task.TaskType),
            string.IsNullOrEmpty(task.SampleId)
                ? $"任务开始：{TaskTypeNameOf(task.TaskType)}{(flowSummary.Length > 0 ? $"｜流程：{flowSummary}" : string.Empty)}"
                : $"任务开始（样品 {task.SampleId}）：{TaskTypeNameOf(task.TaskType)}{(flowSummary.Length > 0 ? $"｜流程：{flowSummary}" : string.Empty)}");

        // 预检（开发规范 11.3：SafetyOK/RobotReady/SparkStandReady/样品位置一致性，不可跳过）
        var safety = await _safety.GetSafetyStatusAsync(ct);
        if (!safety.AllPassed)
        {
            _errors.Collect(ErrorCodes.SctSampleMaintainFailed,
                $"预检未通过（Safety={safety.SafetyOk} Robot={safety.RobotReady} Spark={safety.SparkStandReady} 位置一致={safety.SamplePositionMatch}）",
                task.SampleId);
            if (task.TaskType == SctTaskType.TypeStandardize)
            {
                _pendingPreStdAlloy = null;
                _pendingPreControlAlloy = null;
            }
            WriteTrace(task.SampleId, task.TaskType, "预检未通过，任务失败", "Fail");
            _engine.CompleteTask(task.TaskId, success: false, "预检未通过");
            return;
        }
        // 全流程日志：预检通过（此前仅失败留痕，成功无记录）
        _systemLog.Log(LogCategoryOf(task.TaskType),
            string.IsNullOrEmpty(task.SampleId)
                ? "安全预检通过：SafetyOK/RobotReady/SparkStandReady/位置一致"
                : $"安全预检通过（样品 {task.SampleId}）：SafetyOK/RobotReady/SparkStandReady/位置一致");

        // 任务结果数据（并入完成日志行；仅控制检查/测高产生）
        bool? isPass = null;
        double? thicknessBefore = null;
        double? thicknessAfter = null;
        var heightBelowMin = false;

        // SCT 操作前置测高（需测高样兜底候选语义 + 流程勾选并存）：需测高样被选中或队列遗留时，执行原操作前必须先测高；
        // SCT 组勾选了测高的样同样在执行前测一次（同一任务内只测一次，不与强制前置叠加）——
        // 合格（引擎回喂恢复 Normal）继续原操作；不合格（引擎置 Disabled+报警）任务内换样继续，循环上限防换样链死循环
        if (task.TaskType is SctTaskType.Standardize or SctTaskType.ControlCheck or SctTaskType.TypeStandardize)
        {
            var measuredInTask = new HashSet<string>(StringComparer.Ordinal);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var sct = _samples.GetAll().FirstOrDefault(s =>
                    string.Equals(s.SampleId, task.SampleId, StringComparison.Ordinal));
                var mandatory = sct is not null && sct.Status == SampleStatus.NeedMeasure;
                var byFlow = sct is not null && flow.SctSteps.HasFlag(SampleFlowStep.HeightMeasure);
                if (sct is null || (!mandatory && !byFlow) || !measuredInTask.Add(sct.SampleId))
                {
                    break;   // 正常样（含前置测高后已恢复 Normal）且未勾选测高，或本任务内已测过 → 直接执行原操作
                }

                var measureReason = mandatory ? "执行前测高（需测高样强制前置）" : "执行前测高（流程勾选）";
                WriteTrace(task.SampleId, task.TaskType, measureReason, "Success");
                _systemLog.Log(LogCategoryOf(task.TaskType), mandatory
                    ? $"样品 {task.SampleId} 需测高，执行原操作前先测高"
                    : $"样品 {task.SampleId} 按流程勾选测高，执行原操作前先测高");
                (_, _, var preBelowMin) = await RunHeightMeasureAsync(task, ct, flow);
                if (!preBelowMin)
                {
                    break;   // 测高合格：状态已恢复 Normal，继续原 SCT 操作
                }

                // 不合格：引擎回喂已置 Disabled + 报警 → 任务内换样（被禁用样 IsActive=false，选样自然排除）
                var replacement = _engine.SelectSampleForTask(task.TaskType, sct.AlloyType);
                if (replacement is null)
                {
                    WriteTrace(task.SampleId, task.TaskType, "前置测高不合格禁用且无替代样品", "Fail");
                    _systemLog.Log(LogCategoryOf(task.TaskType), $"样品 {task.SampleId} 测高不合格禁用，无替代样品，任务失败", "Failed");
                    _errors.Collect(ErrorCodes.SctSettingSampleUnavailable,
                        $"样品 {task.SampleId} 前置测高不合格禁用，无替代样品，任务失败", task.SampleId);
                    _engine.CompleteTask(task.TaskId, success: false, "前置测高不合格禁用且无替代样品");
                    return;
                }

                _engine.ReplaceTaskSample(task.TaskId, replacement,
                    $"前置测高不合格禁用（{task.SampleId}），换样 {replacement}");
                _systemLog.Log(LogCategoryOf(task.TaskType),
                    $"样品 {task.SampleId} 测高不合格禁用，任务内换样 → {replacement}");
                WriteTrace(task.SampleId, task.TaskType, $"测高不合格禁用，换样 {replacement}", "Warning");
                // 取换样后的任务记录继续执行（SampleId 为 init-only，编排器本地引用需刷新）
                task = _engine.GetRecentTasks().First(t => t.TaskId == task.TaskId);
            }

            // 换样链耗尽仍为需测高（连续 3 个候选均测高不合格）：按失败收场，不再激发
            var stillNeedMeasure = _samples.GetAll().FirstOrDefault(s =>
                string.Equals(s.SampleId, task.SampleId, StringComparison.Ordinal));
            if (stillNeedMeasure is not null && stillNeedMeasure.Status == SampleStatus.NeedMeasure)
            {
                WriteTrace(task.SampleId, task.TaskType, "连续换样仍需测高，任务失败", "Fail");
                _systemLog.Log(LogCategoryOf(task.TaskType), $"任务连续换样后样品 {task.SampleId} 仍需测高，任务失败", "Failed");
                _engine.CompleteTask(task.TaskId, success: false, "连续换样仍需测高");
                return;
            }
        }

        switch (task.TaskType)
        {
            case SctTaskType.HeightMeasure:
                // 队列去重兜底：非人工触发的测高任务，样品已在别处闭环（内联前置测高/人工测高登记恢复 Normal，
                // 或已 Disabled）→ 跳过不重复测高；
                // 人工测高触发（SCT 管理页"测高"按钮）对 Normal 样有效：真正执行测高流程刷新厚度/测高时间
                var measureTarget = _samples.GetAll().FirstOrDefault(s =>
                    string.Equals(s.SampleId, task.SampleId, StringComparison.Ordinal));
                if (measureTarget is not null
                    && measureTarget.Status != SampleStatus.NeedMeasure
                    && !task.Reason.StartsWith(SctTaskType.ReasonManualHeightMeasure, StringComparison.Ordinal))
                {
                    WriteTrace(task.SampleId, SctTaskType.HeightMeasure, "样品已无需测高，跳过", "Success");
                    _systemLog.Log(LogCategoryOf(task.TaskType), $"样品 {task.SampleId} 已无需测高，任务跳过");
                    _engine.CompleteTask(task.TaskId, success: true, "样品已无需测高，跳过");
                    return;
                }

                (thicknessBefore, thicknessAfter, var belowMin) = await RunHeightMeasureAsync(task, ct, flow);
                if (belowMin)
                {
                    heightBelowMin = true;   // 低于最小厚度 → 置 Disabled，日志按失败留痕（引擎 §8 同语义）
                }

                break;
            case SctTaskType.Standardize:
            case SctTaskType.TypeStandardize:
                await RunSctAnalysisAsync(task, withCoeffUpdate: true, flow, ct);
                if (task.TaskType == SctTaskType.TypeStandardize && !string.IsNullOrWhiteSpace(task.SampleId))
                {
                    // 类型标准化完成：系数基准切至该合金（此后生产同合金免检，异合金仍触发前置标准化）
                    var stdAlloy = _samples.GetAll()
                        .FirstOrDefault(s => string.Equals(s.SampleId, task.SampleId, StringComparison.Ordinal))?.AlloyType;
                    _lastTypeStdAlloy = stdAlloy;

                    // 仅由「号牌切换」触发的前置类型标准化完成后，紧跟入队同牌号控制检查（P2 > P5 生产，确保顺序为：
                    // 类型标准化 → 控制检查 → 生产样分析）；若因期限届满/手动触发（_pendingPreControlAlloy 为空），
                    // 则不追加控制检查，下一同牌号生产样（控制检查未到期时）直接进入生产样分析。
                    if (!string.IsNullOrWhiteSpace(_pendingPreControlAlloy)
                        && !string.IsNullOrWhiteSpace(stdAlloy)
                        && Correction.CompositionStandards.IsAlloyScheduleMatch(stdAlloy, _pendingPreControlAlloy))
                    {
                        var targetAlloy = _pendingPreControlAlloy;
                        _pendingPreControlAlloy = null;
                        EnqueuePostTypeStdControlCheck(targetAlloy);
                    }
                }

                break;
            case SctTaskType.ControlCheck:
                isPass = await RunControlCheckAsync(task, flow, ct);
                break;
            case SctTaskType.Production:
                // 勾选测高时带回测得厚度（并入完成日志行留痕）
                thicknessAfter = await RunProductionAsync(task, flow, ct);
                break;
            case SctTaskType.Grading:
                await RunGradingAsync(task, ct);
                break;
            default:
                _engine.CompleteTask(task.TaskId, success: true, null);
                return;
        }

        // 模拟真实流程耗时：生产任务在 RunProductionAsync 内补足（见该处注释），其余类型步骤瞬时即回执

        _engine.CompleteTask(task.TaskId, success: true, null);
        // 一行一任务：触发原因携带任务下发原因（原入队行信息并入完成行，StartTime=入队/下发时刻）；
        // 控制检查/测高的结果数据（合格判定、厚度前后值）由编排层并入本行——引擎回喂不再单独写日志
        var resultStatus = heightBelowMin ? "Fail" : "Success";
        WriteTrace(task.SampleId, task.TaskType, task.Reason, resultStatus,
            _currentTaskStartTime?.ToString("yyyy-MM-dd HH:mm:ss"), isPass, thicknessBefore, thicknessAfter);
        // 任务执行链可能回喂引擎更新样品档案（使用次数/状态/厚度），通知台账类页面重载
        _sampleDataChanged.NotifySampleDataChanged();
    }

    /// <summary>模拟真实流程耗时：步骤瞬时（Stub）时等待补足整体执行时长，激发/归档/完成随之落在流程末尾。</summary>
    private async Task WaitTaskDurationAsync(CancellationToken ct)
    {
        var remain = TimeSpan.FromMilliseconds(_options.TaskDurationMs) - (DateTime.UtcNow - _taskStartedUtc);
        if (remain > TimeSpan.Zero)
        {
            await Task.Delay(remain, ct);
        }
    }

    /// <summary>
    /// 激发前等待光谱仪在线（100 命令心跳在线状态；需求：光谱仪离线不干预激发以外步骤，
    /// 激发环节暂停等待恢复后重新激发）。已在线或未注入状态源（单测/未注册）时立即返回；
    /// 按 <see cref="WorkflowOptions.PollIntervalMs"/> 轮询，急停/停止经取消令牌立即退出。
    /// </summary>
    private async Task WaitSpectrometerOnlineAsync(SctTask task, CancellationToken ct)
    {
        if (_spectrometerStatus is null || _spectrometerStatus.IsOnline)
        {
            return;
        }

        var sampleId = task.SampleId ?? "Unknown";
        _systemLog.Log(LogCategoryOf(task.TaskType), $"样品 {sampleId} 光谱仪离线，激发暂停，等待恢复在线…", "Warning");
        while (!_spectrometerStatus.IsOnline)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
        }
        _systemLog.Log(LogCategoryOf(task.TaskType), $"光谱仪恢复在线，样品 {sampleId} 继续激发");
    }

    /// <summary>
    /// 带在线守卫的激发（须在已获取 SparkStand 锁的上下文调用）：激发失败且此刻光谱仪已离线时，
    /// 暂停等待恢复在线后重新激发（覆盖断线导致的激发失败）；成功或与离线无关的失败
    /// （仍在线时的业务失败）保持原路径返回——失败不自动重试（激发失败人工处理后重新分析）。
    /// </summary>
    private async Task<SparkResult> SparkWithOnlineGuardAsync(SctTask task, CancellationToken ct)
    {
        var sampleId = task.SampleId ?? "Unknown";
        await WaitSpectrometerOnlineAsync(task, ct);
        while (true)
        {
            await _spectrometer.TriggerSparkAsync(sampleId, ct);
            var spark = await _spectrometer.ReadResultAsync(ct);
            if (spark.Success || _spectrometerStatus is null || _spectrometerStatus.IsOnline)
            {
                return spark;
            }

            _systemLog.Log(LogCategoryOf(task.TaskType),
                $"样品 {sampleId} 激发未完成且光谱仪离线，暂停等待恢复在线后重新激发", "Warning");
            while (!_spectrometerStatus.IsOnline)
            {
                await Task.Delay(_options.PollIntervalMs, ct);
            }
            _systemLog.Log(LogCategoryOf(task.TaskType), $"光谱仪恢复在线，样品 {sampleId} 重新激发");
        }
    }

    /// <summary>生产任务：Registered→…→Completed（编排设计文档 §5；激发结果回喂引擎）。
    /// 开始时记录本次合金作为后续合金切换检测的"上一个生产样"基准。
    /// 可选步骤（测高/铣削/打标/归档）按任务开始时的流程设置快照执行，未勾选的步骤连状态一起跨过；
    /// 返回测高厚度（勾选测高时，供完成日志行留痕），未勾选为 null。</summary>
    private async Task<double?> RunProductionAsync(SctTask task, FlowSettings flow, CancellationToken ct)
    {
        var sampleId = task.SampleId ?? "Unknown";
        var steps = flow.ProductionSteps;
        var currentAlloy = _production.GetAll().FirstOrDefault(p => p.SampleId == sampleId)?.AlloyType;
        _pendingPreStdAlloy = null;             // 本生产任务已开始执行，其前置标准化/控制检查等待结束
        _pendingPreControlAlloy = null;
        if (!string.IsNullOrWhiteSpace(currentAlloy))
        {
            _engine.UpdateCurrentAlloy(currentAlloy);   // 同步引擎当前合金（期限届满判定用）
        }

        await TransitionToAsync(TaskState.Preparing, ct);
        await _send.SendCycleStartAsync(idCycle: 1, sampleId, gripHeight: 0, ct);   // 抓取（含抓取高度，当前默认 0）

        double? measuredThickness = null;
        if (steps.HasFlag(SampleFlowStep.HeightMeasure))
        {
            // 生产样测高：任务状态仍在 Preparing（主状态机无测高节点），厚度随返回值并入完成日志行
            measuredThickness = await MeasureHeightCoreAsync(sampleId, ct);
            _systemLog.Log(LogCategoryOf(task.TaskType), $"样品 {sampleId} 测高完成：{measuredThickness:0.##} mm");
        }

        if (steps.HasFlag(SampleFlowStep.Milling))
        {
            await TransitionToAsync(TaskState.Milling, ct);
            await RunMillingAsync(sampleId, ct);
        }

        await TransitionToAsync(TaskState.Placing, ct);
        if (steps.HasFlag(SampleFlowStep.VisionSelect))
        {
            await RunVisionSelectionAsync(sampleId, ct);   // 视觉选点（默认勾选；未检测到样品按默认激发位继续）
        }

        // 激发（默认勾选；未勾选时跳过激发/时长补足与后续判级打标归档，样品保持待分析）
        SparkResult? spark = null;
        if (steps.HasFlag(SampleFlowStep.Spark))
        {
            // 模拟真实流程耗时：抓取/铣样/放置瞬时（Stub）时在此等待补足整体时长，
            // 使激发、归档、完成都落在流程末尾（分析进行中状态持续约 TaskDurationMs）
            await WaitTaskDurationAsync(ct);

            await TransitionToAsync(TaskState.Analyzing, ct);
            await WaitSpectrometerOnlineAsync(task, ct);   // 锁外等待在线（避免等待期间占用激发台锁）
            spark = await _locks.RunWithLockAsync(WorkflowLockName.SparkStand, _options.LockTimeoutMs,
                () => SparkWithOnlineGuardAsync(task, ct), ct);
        }
        else
        {
            _production.UpdateStatus(sampleId, ProductionStatus.Pending, "流程未勾选激发，跳过分析");
            _systemLog.Log(LogCategoryOf(task.TaskType), $"样品 {sampleId} 流程未勾选激发，跳过分析与打标/归档");
        }

        if (spark is { Success: true })
        {
            ArchiveSparkResult(sampleId, spark);   // 激发结果归档（Analysis_Result；生产样无 SCT 档案，无使用次数记录）
            // 生产样状态流转：分析完成置 Completed（ProductionSample 模型注释语义；此前无写入点导致 KPI「今日已完成」恒 0）
            _production.UpdateStatus(sampleId, ProductionStatus.Completed);

            // 判级（生产样专用：纯铝按 GB/T 1196 自动定级；铸造铝按 GB/T 1173 按合金代号判定）：
            // 勾选归档时在放置前就地判级（归档去向分流依据），不再另入判级任务；未勾选归档维持独立判级任务入队。
            // 浓度待 GNR 真实协议接入（Stub 为 null → 均不触发，判级链路接入后自动生效）
            IReadOnlyDictionary<string, double>? elementConcentrations = null;
            var alloy = _production.GetAll().FirstOrDefault(p => p.SampleId == sampleId)?.AlloyType;
            var isGradableCategory = (alloy ?? string.Empty).StartsWith(Correction.CompositionStandards.RawAluminumAlloyPrefix, StringComparison.Ordinal)
                || (alloy ?? string.Empty).StartsWith(Correction.CompositionStandards.CastingAlloyPrefix, StringComparison.Ordinal);
            if (elementConcentrations is not null && isGradableCategory)
            {
                if (steps.HasFlag(SampleFlowStep.Archive))
                {
                    TryRunGrading(sampleId, alloy, elementConcentrations);
                }
                else
                {
                    _engine.SubmitTask(SctTaskType.Grading, sampleId, SctTaskType.ReasonProductionGrading, elementConcentrations);
                    _systemLog.Log(LogCategoryOf(SctTaskType.Grading), $"样品 {sampleId} 分析完成，判级任务已自动入队");
                }
            }
        }
        else if (spark is not null)
        {
            // 激发失败：保持待分析并记失败原因（不进自动重试，人工处理后重新分析）
            _production.UpdateStatus(sampleId, ProductionStatus.Pending, "激发失败，待重新分析");
        }

        // 打标/归档（勾选任一才进入 Archiving；激发未执行或失败均无结果不放置，样品保持待重新分析）
        if (spark is { Success: true } && (steps.HasFlag(SampleFlowStep.Marking) || steps.HasFlag(SampleFlowStep.Archive)))
        {
            await TransitionToAsync(TaskState.Archiving, ct);
            if (steps.HasFlag(SampleFlowStep.Marking))
            {
                await RunMarkingAsync(sampleId, ct);
            }

            if (steps.HasFlag(SampleFlowStep.Archive))
            {
                // 归档去向按判定分流：判级数据未接入（无判定结果）时按合格处理，不把未知样送废料
                var qualified = GetLatestResultPass(sampleId) ?? true;
                var target = qualified ? flow.QualifiedTarget : flow.ProductionWasteTarget;
                _systemLog.Log(LogCategoryOf(task.TaskType),
                    $"样品 {sampleId} 判定{(qualified ? "合格" : "不合格")}，归档放置到{target}");
                await RunArchivePlacementAsync(target, ct);
                TryUpdateArchivePosition(sampleId, target);
            }
        }

        await TransitionToAsync(TaskState.Completed, ct);
        _engine.NotifyAnalysisCompleted(sampleId, task.TaskType);
        return measuredThickness;
    }

    /// <summary>
    /// 生产前合金切换检测（需求：相邻生产样合金不同时先做本次合金的类型标准化，且标准化须加入任务队列）：
    /// 主循环空闲出队前检查队首——若为生产任务且合金与最近一次类型标准化不同（或基准未知：无类型标准化历史/档案缺失/合金为空，
    /// 均视作需要类型标准化），则将匹配合金的类型标准化任务提交引擎队列（类型标准化 P3 优先于生产 P5，
    /// 自动先于生产出队执行，队列表同步可见）。
    /// 无匹配控样 → 5103 报警一次，该生产样跳过生产：移出任务队列、状态置待分析，主循环继续下一任务。
    /// 返回 true 表示本轮已发生跳过（队首已变更），调用方须 continue 重跑检测、禁止本轮出队——
    /// 否则移除队首后同一轮 TryDequeue 会取走下一任务而绕过其合金检测。
    /// </summary>
    private bool CheckAlloySwitchBeforeDequeue()
    {
        var next = _engine.GetQueuedTasks().FirstOrDefault();
        if (next is null || next.TaskType != SctTaskType.Production || string.IsNullOrEmpty(next.SampleId))
        {
            return false;     // 仅生产任务需要前置合金检测
        }

        var currentAlloy = _production.GetAll().FirstOrDefault(p => p.SampleId == next.SampleId)?.AlloyType;
        if (string.IsNullOrWhiteSpace(currentAlloy))
        {
            return false;     // 合金未知：无可比基准，直接生产
        }

        // 重启后首次检测：从运行日志恢复最近一次类型标准化的合金作为比对基准（跨重启延续检测）
        if (string.IsNullOrWhiteSpace(_lastTypeStdAlloy))
        {
            _lastTypeStdAlloy = GetLastTypeStdAlloyFromLog();
            if (!string.IsNullOrWhiteSpace(_lastTypeStdAlloy))
            {
                _systemLog.Log("策略引擎",
                    $"生产合金切换检测：从运行日志恢复最近一次类型标准化合金 {_lastTypeStdAlloy}（重启延续检测基准）", "Info");
            }
        }

        // 已为该合金（或同纯铝大类）入队前置标准化（P3 排在队首生产任务之前），等待其执行即可，避免重复入队
        if (Correction.CompositionStandards.IsAlloyScheduleMatch(_pendingPreStdAlloy, currentAlloy))
        {
            return false;
        }

        // 基准合金未知（日志无生产历史 / 上次生产样已删除或合金为空）同样需要前置类型标准化；
        // 纯铝按大类匹配（连续分析多块原铝不重复触发切换），铸造铝/变形铝按精确牌号匹配
        if (!string.IsNullOrWhiteSpace(_lastTypeStdAlloy) &&
            Correction.CompositionStandards.IsAlloyScheduleMatch(_lastTypeStdAlloy, currentAlloy))
        {
            return false;    // 同合金（或同纯铝大类）：直接生产
        }

        // 合金切换（或基准未知）：选本次匹配的控样（纯铝匹配任意可用纯铝控样，其余精确匹配牌号；使用次数最少优先）；
        // 混用勾选时同步纳入匹配检查样（次数并列 TypeStd 优先）；未混用时排除检查样孪生（类型互斥，与引擎选样/校验同规则）
        var mixed = _policyStore?.Load().ControlTypeStdMixed == true;
        var typeStd = _samples.GetAll()
            .Where(s => (s.SampleType == SampleType.TypeStd || (mixed && s.SampleType == SampleType.Control))
                        && s.Status == SampleStatus.Normal && s.IsActive)
            .Where(s => mixed || !IsControlTwin(s.SampleId))
            .Where(s => Correction.CompositionStandards.IsAlloyScheduleMatch(s.AlloyType, currentAlloy))
            .OrderBy(s => s.UsageCount)
            .ThenBy(s => s.SampleType == SampleType.TypeStd ? 0 : 1)
            .FirstOrDefault();

        if (typeStd is null)
        {
            // 无匹配控样：报警（5103）且该生产样不入生产流程——移出任务队列跳过本样品，
            // 状态保持/归位待分析，主循环继续取下一个任务；每个样品+合金组合只报一次防轮询刷屏
            var alarmKey = $"{next.SampleId}:{currentAlloy}";
            if (_alloySwitchAlarmKey != alarmKey)
            {
                _alloySwitchAlarmKey = alarmKey;
                _errors.Collect(ErrorCodes.SctTypeStdUnavailable,
                    $"合金 {currentAlloy} 无匹配的控样，跳过生产（样品 {next.SampleId} 置待分析）", next.SampleId);
                _systemLog.Log("策略引擎",
                    $"生产合金切换检测：{_lastTypeStdAlloy} → {currentAlloy}（样品 {next.SampleId}），无匹配控样，样品跳过生产置待分析", "Warning");
            }

            _engine.RemoveQueuedTasksBySample(next.SampleId);   // 跳过：该生产样不再进入生产流程
            try
            {
                _production.UpdateStatus(next.SampleId, ProductionStatus.Pending);   // 状态置待分析
            }
            catch (Exception ex)
            {
                // 状态回写失败不阻断跳过流程（样品已移出队列），异常走统一错误链留痕
                _errors.Collect(ErrorCodes.ProductionStatusUpdateFailed,
                    $"跳过生产的样品 {next.SampleId} 状态置待分析失败", next.SampleId, ex);
            }

            return true;    // 本轮已跳过队首生产任务：禁止本轮出队，重跑检测
        }

        // 前置类型标准化入队（P3 优先于 P5 生产，自动先出队执行；引擎同类型同目标去重兜底）
        var baselineText = string.IsNullOrWhiteSpace(_lastTypeStdAlloy) ? "未知" : _lastTypeStdAlloy;
        var reason = $"号牌切换（{baselineText}→{currentAlloy}）";
        _engine.SubmitTask(SctTaskType.TypeStandardize, typeStd.SampleId, reason);
        _systemLog.Log("策略引擎",
            $"生产合金切换检测：{baselineText} → {currentAlloy}（样品 {next.SampleId}），前置类型标准化（样品 {typeStd.SampleId}）已加入任务队列", "Warning");
        _pendingPreStdAlloy = currentAlloy.Trim();
        _pendingPreControlAlloy = currentAlloy.Trim();   // 号牌切换前置类型标准化完成后须紧跟同牌号控制检查再进入生产
        return false;
    }

    /// <summary>
    /// 号牌切换前置类型标准化完成后的控制检查衔接：按新牌号选取匹配检查样入队（P2 优先于 P5 生产）；
    /// 无匹配检查样时仅上报 5101 报警与系统日志，绝不向 SCT_OperationLog 写入无样品 ID/牌号的空失败行。
    /// </summary>
    private void EnqueuePostTypeStdControlCheck(string targetAlloy)
    {
        var controlSampleId = _engine.SelectSampleForTask(SctTaskType.ControlCheck, targetAlloy);
        if (string.IsNullOrWhiteSpace(controlSampleId))
        {
            _errors.Collect(ErrorCodes.SctSettingSampleUnavailable,
                $"牌号 {targetAlloy} 无匹配的检查样，跳过号牌切换控制检查", null);
            _systemLog.Log("策略引擎",
                $"号牌切换类型标准化完成（{targetAlloy}），无匹配检查样（5101），跳过前置控制检查", "Warning");
            return;
        }

        var reason = $"号牌切换控制检查（{targetAlloy}）";
        _engine.SubmitTask(SctTaskType.ControlCheck, controlSampleId, reason);
        _systemLog.Log("策略引擎",
            $"号牌切换类型标准化完成（{targetAlloy}），前置控制检查（样品 {controlSampleId}）已加入任务队列", "Info");
    }

    /// <summary>从运行日志恢复最近一次类型标准化的合金（最近一条成功 TypeStandardize 记录的样品 → 控样档案合金；无记录返回 null 视为基准未知）。</summary>
    private string? GetLastTypeStdAlloyFromLog()
    {
        try
        {
            var lastSampleId = _logs.GetAll()
                .Where(l => l.OperationType == SctTaskType.TypeStandardize &&
                            l.ResultStatus == "Success" &&
                            !string.IsNullOrEmpty(l.SampleId))
                .OrderByDescending(l => l.OperationTime)
                .FirstOrDefault()?.SampleId;
            if (lastSampleId is null)
            {
                return null;
            }

            return _samples.GetAll()
                .FirstOrDefault(s => string.Equals(s.SampleId, lastSampleId, StringComparison.Ordinal))?.AlloyType;
        }
        catch (Exception ex)
        {
            // 恢复失败不阻断合金切换检测（退化为"基准未知"，仍会对首个生产样做前置类型标准化），仅记错误链
            _errors.Collect(ErrorCodes.UnhandledException, "从运行日志恢复最近一次类型标准化合金失败", null, ex);
            return null;
        }
    }

    /// <summary>SCT 分析类任务（标准化/类型标准化）：SCT 子状态链 + 系数更新 + 引擎回喂（编排设计文档 §6）。
    /// 可选步骤按流程设置快照执行；SCT 样合格判定只看厚度，合格样照常回架位（不进归档盒）。
    /// 激发未勾选时跳过激发/系数/次数与全部引擎回喂（无物理激发，不污染计时/阈值/闭环），仅完成留痕。</summary>
    private async Task RunSctAnalysisAsync(SctTask task, bool withCoeffUpdate, FlowSettings flow, CancellationToken ct)
    {
        var sampleId = task.SampleId ?? "Unknown";
        await EnterSubStateAsync(SctSubState.Selecting, ct);

        await EnterSubStateAsync(SctSubState.Retrieving, ct);
        var idCycle = task.TaskType == SctTaskType.ControlCheck ? 3 : 2;
        await _locks.RunWithLockAsync(WorkflowLockName.Robot, _options.LockTimeoutMs, async () =>
        {
            await _send.SendCycleStartAsync(idCycle, sampleId, gripHeight: 0, ct);
            _currentTaskStartTime = DateTime.Now;   // 开始时间 = 激发指令下发时刻
            return true;
        }, ct);

        if (flow.SctSteps.HasFlag(SampleFlowStep.Milling))
        {
            await EnterSubStateAsync(SctSubState.Milling, ct);
            await RunMillingAsync(sampleId, ct);
        }

        if (flow.SctSteps.HasFlag(SampleFlowStep.VisionSelect))
        {
            await RunVisionSelectionAsync(sampleId, ct);   // 视觉选点（默认勾选；未检测到样品按默认激发位继续）
        }

        var sparkWanted = flow.SctSteps.HasFlag(SampleFlowStep.Spark);
        if (sparkWanted)
        {
            // 模拟真实流程耗时（与生产任务一致）：激发/系数更新/完成落在流程末尾
            await WaitTaskDurationAsync(ct);

            await EnterSubStateAsync(SctSubState.Analyzing, ct);
            await WaitSpectrometerOnlineAsync(task, ct);   // 锁外等待在线（避免等待期间占用激发台锁）
            var spark = await _locks.RunWithLockAsync(WorkflowLockName.SparkStand, _options.LockTimeoutMs,
                () => SparkWithOnlineGuardAsync(task, ct), ct);
            if (spark.Success)
            {
                PersistSparkUsage(sampleId);   // 激发成功：使用次数+1、上次使用时间落库（先于引擎回喂，阈值判定需最新次数）
                ArchiveSparkResult(sampleId, spark);   // 激发结果归档（Analysis_Result）
            }

            if (withCoeffUpdate)
            {
                // 标准化：新系数版本写入归 Correction 模块（编排设计文档 §2）；完成即回喂引擎推进闭环
                await EnterSubStateAsync(SctSubState.UpdatingCoeff, ct);
            }
        }
        else
        {
            _systemLog.Log(LogCategoryOf(task.TaskType), $"样品 {sampleId} 流程未勾选激发，跳过激发与系数/次数更新");
        }

        if (flow.SctSteps.HasFlag(SampleFlowStep.Marking))
        {
            await RunMarkingAsync(sampleId, ct);
        }

        await EnterSubStateAsync(SctSubState.Returning, ct);   // 合格样回架位
        if (sparkWanted)
        {
            _engine.NotifyAnalysisCompleted(sampleId, task.TaskType);
            if (withCoeffUpdate)
            {
                _engine.NotifyStandardizeCompleted(sampleId);
            }
        }
    }

    /// <summary>控制检查：分析后按激发结果回喂判定（Stub 阶段 passed=激发成功；Correction 落地后按 LimitType/LimitValue 精确判定）。
    /// 返回合格判定（并入完成日志行的 IsPass；引擎回喂不再单独写日志）；激发未勾选返回 null=未判定（不回喂闭环）。</summary>
    private async Task<bool?> RunControlCheckAsync(SctTask task, FlowSettings flow, CancellationToken ct)
    {
        var sampleId = task.SampleId ?? "Unknown";
        var sparkSuccess = await RunSctAnalysisWithResultAsync(task, flow, ct);
        if (sparkSuccess is null)
        {
            return null;   // 激发未勾选：无结果不判定，不推进超差闭环
        }

        _engine.NotifyControlResult(sampleId, sparkSuccess.Value);
        return sparkSuccess.Value;
    }

    /// <summary>带激发结果的 SCT 分析链（控制检查用；返回激发是否成功，激发未勾选返回 null）。可选步骤同 <see cref="RunSctAnalysisAsync"/>。</summary>
    private async Task<bool?> RunSctAnalysisWithResultAsync(SctTask task, FlowSettings flow, CancellationToken ct)
    {
        var sampleId = task.SampleId ?? "Unknown";
        await EnterSubStateAsync(SctSubState.Selecting, ct);

        await EnterSubStateAsync(SctSubState.Retrieving, ct);
        await _locks.RunWithLockAsync(WorkflowLockName.Robot, _options.LockTimeoutMs, async () =>
        {
            await _send.SendCycleStartAsync(idCycle: 3, sampleId, gripHeight: 0, ct);
            _currentTaskStartTime = DateTime.Now;   // 开始时间 = 激发指令下发时刻
            return true;
        }, ct);

        if (flow.SctSteps.HasFlag(SampleFlowStep.Milling))
        {
            await EnterSubStateAsync(SctSubState.Milling, ct);
            await RunMillingAsync(sampleId, ct);
        }

        if (flow.SctSteps.HasFlag(SampleFlowStep.VisionSelect))
        {
            await RunVisionSelectionAsync(sampleId, ct);   // 视觉选点（默认勾选）
        }

        if (!flow.SctSteps.HasFlag(SampleFlowStep.Spark))
        {
            _systemLog.Log(LogCategoryOf(task.TaskType), $"样品 {sampleId} 流程未勾选激发，跳过激发与判定");
            await EnterSubStateAsync(SctSubState.Returning, ct);
            return null;
        }

        // 模拟真实流程耗时（与生产任务一致）：激发/归档/完成落在流程末尾
        await WaitTaskDurationAsync(ct);

        await EnterSubStateAsync(SctSubState.Analyzing, ct);
        await WaitSpectrometerOnlineAsync(task, ct);   // 锁外等待在线（避免等待期间占用激发台锁）
        var spark = await _locks.RunWithLockAsync(WorkflowLockName.SparkStand, _options.LockTimeoutMs,
            () => SparkWithOnlineGuardAsync(task, ct), ct);
        if (spark.Success)
        {
            PersistSparkUsage(sampleId);   // 激发成功：使用次数+1、上次使用时间落库（先于引擎回喂）
            ArchiveSparkResult(sampleId, spark);   // 激发结果归档（Analysis_Result）
        }

        if (flow.SctSteps.HasFlag(SampleFlowStep.Marking))
        {
            await RunMarkingAsync(sampleId, ct);
        }

        await EnterSubStateAsync(SctSubState.Returning, ct);
        return spark.Success;
    }

    /// <summary>
    /// 激发成功后持久化使用记录（仓储事务：使用次数+1、上次使用时间；厚度/状态 Stub 阶段保持原值，
    /// 真实激发后厚度待激发结果计算落地后回填）。生产样无 SCT 档案，跳过。
    /// </summary>
    private void PersistSparkUsage(string sampleId)
    {
        try
        {
            var sample = _samples.GetById(sampleId);
            if (sample is null)
            {
                return;
            }

            _samples.UpdateAfterSpark(sampleId, sample.CurrentThickness, sample.Status, DateTime.Now);
            _systemLog.Log("设备操作", $"激发后样品档案已更新：使用次数+1（样品 {sampleId}）");   // 全流程日志：数据维护成功留痕
        }
        catch (Exception ex)
        {
            // 档案更新失败不阻断流程收尾，但必须进错误链（禁止吞异常）
            _errors.Collect(ErrorCodes.SctSampleMaintainFailed, "激发后样品档案更新失败", sampleId, ex);
        }
    }

    /// <summary>
    /// 激发结果归档（Analysis_Result，原始/校正双存缺口补齐）：原始强度按协议原文落库；
    /// 测定/校正浓度与系数版本待 GNR 真实协议的元素强度解析接入后回填（Stub 阶段为 null）。
    /// 仅生产样归档——表外键引用 Production_Sample（任务清单：生产样分析归档）；SCT 样审计在 SCT_OperationLog。
    /// 激发失败不归档（无结果数据）。归档失败进错误链，不阻断流程收尾。
    /// IsPass 默认 true 为"待判级"语义：纯铝样的成分判定由独立的 Grading 判级任务完成（RunGradingAsync）。
    /// </summary>
    private void ArchiveSparkResult(string sampleId, SparkResult spark)
    {
        if (!spark.Success || !_production.GetAll().Any(s => s.SampleId == sampleId))
        {
            return;
        }

        try
        {
            _production.InsertResult(new AnalysisResult
            {
                SampleId = sampleId,
                RawIntensity = spark.RawIntensity,
                IsPass = true,
                ResultStatus = AnalysisResultStatus.Success,
                OperationTime = DateTime.Now,
            });
            _systemLog.Log("设备操作", $"激发结果双存完成（样品 {sampleId}）");   // 全流程日志：原始数据落库成功留痕
        }
        catch (Exception ex)
        {
            _errors.Collect(ErrorCodes.SctSampleMaintainFailed, "激发结果归档失败", sampleId, ex);
        }
    }

    /// <summary>
    /// 判级任务（生产样专用，纯计算无 PLC 动作）：浓度缺失跳过不失败；失败不自动重试。
    /// 判定核心见 <see cref="TryRunGrading"/>（勾选归档的生产样就地判级与判级任务共用）。
    /// </summary>
    private Task RunGradingAsync(SctTask task, CancellationToken ct)
    {
        var sampleId = task.SampleId ?? "Unknown";
        var concentrations = task.ElementConcentrations;
        if (concentrations is null)
        {
            _systemLog.Log(LogCategoryOf(SctTaskType.Grading), $"样品 {sampleId} 判级数据未就绪（元素浓度缺失），跳过判定");
            return Task.CompletedTask;
        }

        var alloy = _production.GetAll().FirstOrDefault(p => p.SampleId == sampleId)?.AlloyType;
        TryRunGrading(sampleId, alloy, concentrations);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 判级核心（生产样专用，纯计算）：按 AlloyType 类别前缀分发——纯铝样按 GB/T 1196-2023 自动定级；
    /// 铸造铝样按 GB/T 1173 表3/表4 依合金代号判定（Fe 双档由分析结果自动分档）；更新该样最新一条
    /// Analysis_Result 的 IsPass/GradedAlloy，定级/超限明细写全流程日志。
    /// 返回合格判定；类别/代号无法识别返回 null（未判定、不回写，归档分流按合格处理）。
    /// </summary>
    private bool? TryRunGrading(string sampleId, string? alloy, IReadOnlyDictionary<string, double> concentrations)
    {
        if ((alloy ?? string.Empty).StartsWith(Correction.CompositionStandards.CastingAlloyPrefix, StringComparison.Ordinal))
        {
            if (!Correction.CompositionStandards.TryParseCastingAlloyCode(alloy, out var code))
            {
                _systemLog.Log(LogCategoryOf(SctTaskType.Grading),
                    $"样品 {sampleId} 铸造铝合金代号无法识别（AlloyType：{alloy}），跳过判定");
                return null;
            }

            var casting = Correction.CompositionStandardEvaluator.EvaluateCastingAlloy(code, concentrations);
            _production.UpdateLatestResultGrading(sampleId, casting.IsPass);
            _systemLog.Log(LogCategoryOf(SctTaskType.Grading), casting.IsPass
                ? $"铸造铝合金 {casting.AlloyCode} 判定合格（GB/T 1173"
                    + (casting.FeClass is not null ? $"，Fe {casting.FeClass} 档" : "")
                    + $"，样品 {sampleId}）"
                : $"铸造铝合金 {casting.AlloyCode} 判定不合格（GB/T 1173）：{string.Join("；", casting.FailedItems)}（样品 {sampleId}）");
            return casting.IsPass;
        }

        if (Correction.CompositionStandards.IsRawAluminumAlloy(alloy))
        {
            var evaluation = Correction.CompositionStandardEvaluator.EvaluateRawAluminum(concentrations);
            var gradedAlloy = evaluation.IsPass && !string.IsNullOrWhiteSpace(evaluation.Grade)
                ? $"{Correction.CompositionStandards.RawAluminumAlloyPrefix}-{evaluation.Grade}"
                : null;
            // 定级成功：同事务回写 Analysis_Result.IsPass/GradedAlloy 与 Production_Sample.AlloyType；
            // 全不达标：回写 IsPass=false，生产样保持 "纯铝" 待核查
            _production.UpdateLatestResultGrading(sampleId, evaluation.IsPass, gradedAlloy);
            _systemLog.Log(LogCategoryOf(SctTaskType.Grading), evaluation.IsPass
                ? $"纯铝自动定级：{evaluation.Grade}（已回写牌号 {gradedAlloy}，GB/T 1196-2023，样品 {sampleId}）"
                : $"纯铝判定不合格（GB/T 1196）：{string.Join("；", evaluation.FailedItems)}（样品 {sampleId}）");
            return evaluation.IsPass;
        }

        _systemLog.Log(LogCategoryOf(SctTaskType.Grading),
            $"样品 {sampleId} 类别暂不支持自动判级（AlloyType：{alloy ?? "未指定"}），跳过判定");
        return null;
    }

    /// <summary>
    /// 测高任务：不激发，回读厚度回填策略引擎（编排设计文档 §6 特殊流）。
    /// 返回（回填前厚度，回填后厚度，是否低于最小厚度）——并入完成日志行（引擎回喂不再单独写日志）。
    /// SCT 组勾选归档时，过薄不合格样在回喂引擎（置 Disabled+报警）之后按废料去向废弃（档案级联处置）。
    /// </summary>
    private async Task<(double? Before, double After, bool BelowMin)> RunHeightMeasureAsync(
        SctTask task, CancellationToken ct, FlowSettings? flow = null)
    {
        var sampleId = task.SampleId ?? "Unknown";
        await EnterSubStateAsync(SctSubState.Selecting, ct);

        await EnterSubStateAsync(SctSubState.Retrieving, ct);
        var thickness = await MeasureHeightCoreAsync(sampleId, ct);

        await EnterSubStateAsync(SctSubState.MeasuringHeight, ct);

        // 回填前厚度/最小厚度阈值比较（引擎 §8 厚度流转语义，供完成日志行留痕）
        var sample = _samples.GetById(sampleId);
        var before = sample?.CurrentThickness;
        var belowMin = sample is { } s && thickness < s.MinThickness;

        // 回喂引擎（过薄置 Disabled+报警，否则恢复 Normal）先于废弃处置——
        // 厚度流转依赖样品档案存在，档案删除必须在全部回喂之后
        _engine.NotifyHeightMeasured(sampleId, thickness);

        // 过薄不合格且 SCT 组勾选归档：按废料去向废弃（占位放置 + 档案级联处置），此后样品不再抓取
        if (belowMin && sample is not null
            && (flow?.SctSteps ?? SampleFlowStep.None).HasFlag(SampleFlowStep.Archive))
        {
            await DisposeThinSampleAsync(sample, flow!, ct);
        }

        await EnterSubStateAsync(SctSubState.Returning, ct);
        return (before, thickness, belowMin);
    }

    /// <summary>测高执行核心：RobotLock 内下发测高指令并回读厚度（未回读抛异常）；供 SCT 测高链与生产样流程测高共用。</summary>
    private async Task<double> MeasureHeightCoreAsync(string sampleId, CancellationToken ct)
    {
        await _locks.RunWithLockAsync(WorkflowLockName.Robot, _options.LockTimeoutMs, async () =>
        {
            await _send.MeasureHeightAsync(sampleId, ct);
            _currentTaskStartTime = DateTime.Now;   // 开始时间 = 测高指令下发时刻
            return true;
        }, ct);

        var status = await _deviceStatus.GetTaskStatusAsync(ct);
        return status.MeasuredThickness
            ?? throw new InvalidOperationException("测高任务未回读厚度");
    }

    /// <summary>过薄不合格 SCT 样废弃（SCT 组勾选归档时）：废料去向占位放置 + 归档处置服务级联删除档案
    /// （含孪生与标准值/控制限，操作日志保留）；未登记架位时仅留痕跳过处置（防御：SCT 样注册必填架位）。</summary>
    private async Task DisposeThinSampleAsync(SctSample sample, FlowSettings flow, CancellationToken ct)
    {
        var target = flow.SctWasteTarget;
        _systemLog.Log(LogCategoryOf(SctTaskType.HeightMeasure),
            $"样品 {sample.SampleId} 厚度低于最小厚度且已勾选归档，按废料放置到{target}");
        await RunArchivePlacementAsync(target, ct);

        if (string.IsNullOrWhiteSpace(sample.RackPosition) || _archive is null)
        {
            return;
        }

        try
        {
            await _archive.ArchivePlacedAsync(sample.RackPosition.Trim(), target);
        }
        catch (Exception ex)
        {
            // 服务内部已兜底常规写库失败；此处仅防参数类异常逃逸中断任务链（换样继续）
            _errors.Collect(ErrorCodes.UnhandledException, $"样品 {sample.SampleId} 过薄废弃处置异常", sample.SampleId, ex);
        }
    }

    /// <summary>铣削步骤（可选）：经 IMillingMachine 抽象下发——铣床未接入返回跳过，按预留流程继续（任务清单 §二.3）；
    /// 真实铣削失败/超时则抛出（任务失败，不自动重试，走统一错误链）。超时上限取 WorkflowOptions.StepTimeoutMs。</summary>
    private async Task RunMillingAsync(string sampleId, CancellationToken ct)
    {
        if (_milling is null)
        {
            _systemLog.Log("设备操作", $"铣床接口未注入，按预留流程跳过铣削（样品 {sampleId}）");
            return;
        }

        MillingResult result;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_options.StepTimeoutMs);
            result = await _milling.MillAsync(sampleId, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"铣削指令超时（{_options.StepTimeoutMs}ms，样品 {sampleId}）");
        }

        if (result.Skipped)
        {
            _systemLog.Log("设备操作", $"铣削跳过：{result.Detail}（样品 {sampleId}），直接进入视觉选点");
            return;
        }

        if (!result.Completed)
        {
            throw new InvalidOperationException($"铣削失败：{result.Detail}（样品 {sampleId}）");
        }

        _systemLog.Log("设备操作", $"铣削完成：{result.Detail}（样品 {sampleId}）");
    }

    /// <summary>视觉选点（必选步骤，编排设计 §5 第 4 步）：表面识别 + 激发点规划，结果留痕（坐标回传 PLC 待接线）。
    /// 未检测到样品 → 错误链 1002 后按默认激发位继续（不中断任务）；服务异常 → 4020、超时 → 4021，任务失败。</summary>
    private async Task RunVisionSelectionAsync(string sampleId, CancellationToken ct)
    {
        if (_vision is null)
        {
            _systemLog.Log("设备操作", $"视觉服务未注入，样品 {sampleId} 按默认激发位继续");
            return;
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_options.StepTimeoutMs);
            var surface = await _vision.RecognizeSurfaceAsync(timeoutCts.Token);
            if (!surface.SampleDetected)
            {
                _errors.Collect(ErrorCodes.SampleNotDetected,
                    $"视觉表面识别未检测到样品（样品 {sampleId}），按默认激发位继续", sampleId);
            }
            else
            {
                _systemLog.Log("设备操作",
                    $"视觉表面识别：{surface.SurfaceText}（置信度 {surface.Confidence:P0}，样品 {sampleId}）");
            }

            var plan = await _vision.PlanSparksAsync(timeoutCts.Token);
            var summary = string.Join("；", plan.Points.Select(p => $"#{p.Index}({p.X:F1},{p.Y:F1})"));
            _systemLog.Log("设备操作", $"视觉激发点规划完成（{plan.Points.Count} 点）：{summary}（样品 {sampleId}）");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _errors.Collect(ErrorCodes.VisionRequestTimeout,
                $"视觉选点超时（{_options.StepTimeoutMs}ms，样品 {sampleId}）", sampleId);
            throw new TimeoutException($"视觉选点超时（样品 {sampleId}）");
        }
        catch (Exception ex)
        {
            _errors.Collect(ErrorCodes.VisionConnectFailed, $"视觉选点失败（样品 {sampleId}）", sampleId, ex);
            throw;
        }
    }

    /// <summary>激光打标步骤（可选）：经 ILaserMarkingService.PrintAsync 下发——打印指令未接入前为占位（留痕跳过，不失败）。
    /// 打标内容口径当前为样品编号，真实指令接入后落实。</summary>
    private async Task RunMarkingAsync(string sampleId, CancellationToken ct)
    {
        if (_marking is null)
        {
            _systemLog.Log("激光打标", $"打标服务未注入，跳过打标（样品 {sampleId}）");
            return;
        }

        var reason = await _marking.PrintAsync(sampleId, ct);
        if (reason is not null)
        {
            _systemLog.Log("激光打标", $"打标步骤跳过：{reason}（样品 {sampleId}）");
        }
    }

    /// <summary>归档放置指令占位（归档信号未接入：SampleArchive 锁内固定等待，真实信号接入后改为按应答结束）。
    /// 放置完成即按目标计数 +1（各归档盒/废料滑槽当前盒内数；目标键非法时存储内部忽略并留痕）。</summary>
    private async Task RunArchivePlacementAsync(string target, CancellationToken ct)
    {
        await _locks.RunWithLockAsync(WorkflowLockName.SampleArchive, _options.LockTimeoutMs, async () =>
        {
            await Task.Delay(1, ct);    // Stub：归档放置指令占位
            return true;
        }, ct);
        _counter?.RecordPlacement(target);
        _systemLog.Log("设备操作", $"归档放置指令已下发（目标：{target}）");
    }

    /// <summary>该样最新一条分析结果的合格判定（无结果返回 null = 未判定，归档分流按合格处理）。</summary>
    private bool? GetLatestResultPass(string sampleId)
    {
        var results = _production.GetResults(sampleId);
        return results.Count > 0 ? results[0].IsPass : null;
    }

    /// <summary>归档位置回写（最新一条 Analysis_Result.ArchivePosition；失败进错误链，不阻断流程收尾）。</summary>
    private void TryUpdateArchivePosition(string sampleId, string target)
    {
        try
        {
            _production.UpdateLatestResultArchivePosition(sampleId, target);
        }
        catch (Exception ex)
        {
            _errors.Collect(ErrorCodes.ProductionStatusUpdateFailed,
                $"样品 {sampleId} 归档位置回写失败（目标 {target}）", sampleId, ex);
        }
    }

    // ==================== 状态机守卫与辅助 ====================

    /// <summary>任务状态转移（带守卫：非法跳跃拒绝并记录）。</summary>
    private async Task TransitionToAsync(string nextState, CancellationToken ct)
    {
        string current;
        lock (_gate)
        {
            current = _taskState;
            if (!TaskState.CanTransition(current, nextState))
            {
                _errors.Collect(ErrorCodes.UnhandledException, $"非法任务状态转移：{current} → {nextState}", _current?.SampleId);
                throw new InvalidOperationException($"非法任务状态转移：{current} → {nextState}");
            }

            _taskState = nextState;
        }

        RaiseStateChanged();
        await Task.Delay(1, ct);    // Stub：真实设备为状态轮询等待
    }

    /// <summary>SCT 子状态推进（沿链顺序，守卫链内顺序即合法）。</summary>
    private async Task EnterSubStateAsync(string subState, CancellationToken ct)
    {
        lock (_gate)
        {
            _sctSubState = subState;
        }

        RaiseStateChanged();
        await Task.Delay(1, ct);
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, new WorkflowStateChangedEventArgs(Snapshot));

    /// <summary>按任务类型取全流程日志类目（检查样/标准化；其余归设备操作）——轨迹审计与系统日志共用。</summary>
    private static string LogCategoryOf(string operationType) => operationType switch
    {
        SctTaskType.ControlCheck => "检查样",
        SctTaskType.Standardize or SctTaskType.TypeStandardize => "标准化",
        _ => "设备操作",
    };

    /// <summary>按任务类型取中文类型名（完成行与任务开始行共用）。</summary>
    private static string TaskTypeNameOf(string operationType) => operationType switch
    {
        SctTaskType.ControlCheck => "校正检查",
        SctTaskType.Standardize => "标准化",
        SctTaskType.TypeStandardize => "类型标准化",
        SctTaskType.HeightMeasure => "测高",
        SctTaskType.Production => "生产分析",
        SctTaskType.Grading => "判级",
        SctTaskType.Archive => "归档",
        _ => operationType,
    };

    /// <summary>轨迹审计（任务清单第 12 节：每步动作留痕）。</summary>
    /// <param name="startTime">开始时间（生产样=注册提交时刻；SCT 样=指令下发时刻；null=未采集/历史兼容）。</param>
    /// <param name="isPass">合格判定（控制检查；其余任务 null）。</param>
    /// <param name="thicknessBefore">测高前厚度（仅测高；其余 null）。</param>
    /// <param name="thicknessAfter">测高后厚度（仅测高；其余 null）。</param>
    private void WriteTrace(string? sampleId, string operationType, string reason, string resultStatus,
        string? startTime = null, bool? isPass = null, double? thicknessBefore = null, double? thicknessAfter = null)
    {
        // 全流程日志联动：按任务类型区分类目（检查样/标准化；其余归设备操作），主控台「运行日志」面板数据源之一
        var category = LogCategoryOf(operationType);
        // 消息正文用中文类型名（映射见 TaskTypeNameOf，与任务开始行共用）
        var typeText = TaskTypeNameOf(operationType);
        _systemLog.Log(category,
            string.IsNullOrEmpty(sampleId) ? $"{typeText}：{reason}" : $"{typeText}（样品 {sampleId}）：{reason}",
            resultStatus == "Fail" ? "Failed" : "Info");
        try
        {
            _logs.Insert(new SctOperationLog
            {
                SampleId = sampleId,
                OperationType = operationType switch
                {
                    SctTaskType.Standardize => "Standardization",
                    SctTaskType.ControlCheck => "ControlCheck",
                    SctTaskType.HeightMeasure => "HeightMeasure",
                    _ => operationType,
                },
                TriggerReason = reason,
                StartTime = startTime,
                IsPass = isPass,
                ThicknessBefore = thicknessBefore,
                ThicknessAfter = thicknessAfter,
                OperationTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),   // 完成时间：全部流程执行完成后记录
                ResultStatus = resultStatus,
            });
        }
        catch (Exception ex)
        {
            _errors.Collect(ErrorCodes.SctSampleMaintainFailed, "Workflow 写轨迹日志失败", sampleId, ex);
        }
    }
}
