using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.SctStrategy;

/// <summary>
/// SCT 策略引擎实现（引擎设计文档）：消费 SctPolicyOptions 做触发判断与样品选择，
/// 维护 P29 优先级任务队列与超差闭环状态；厚度流转与审计写库经仓储接口。
/// 纯决策不含设备 I/O——设备调用由 Workflow 编排（Workflow 编排设计文档 §6）。
/// </summary>
public sealed class SctStrategyEngine : ISctStrategyEngine
{
    // ---- P29 固定优先级档位（引擎设计 §6.1；数值小者先执行，急停恢复由 Workflow 直接处理不入队） ----
    /// <summary>优先级 1：超差/人工触发的标准化（高于生产分析，任务清单第 5 节⑥）。</summary>
    public const int PriorityStandardize = 1;

    /// <summary>优先级 2：检查样检查。</summary>
    public const int PriorityControlCheck = 2;

    /// <summary>优先级 3：类型标准化。</summary>
    public const int PriorityTypeStandardize = 3;

    /// <summary>优先级 4：测高（标样可用的前置条件，优先于生产）。</summary>
    public const int PriorityHeightMeasure = 4;

    /// <summary>优先级 5：生产样品分析。</summary>
    public const int PriorityProduction = 5;

    /// <summary>优先级 6：判级（生产样专用，分析归档之后、归档任务之前；纯计算）。</summary>
    public const int PriorityGrading = 6;

    /// <summary>优先级 7：归档。</summary>
    public const int PriorityArchive = 7;

    private readonly ISctPolicyStore _policyStore;
    private readonly ISctSampleRepository _samples;
    private readonly ISctOperationLogRepository _logs;
    private readonly IErrorCollector _errors;
    private readonly LoggingAlarm.ISystemLogCollector _systemLog;
    private readonly TimeProvider _time;

    private readonly object _gate = new();
    private readonly List<SctTask> _queue = [];

    /// <summary>已终结任务历史（Completed/Failed/Cancelled，最新在前，上限 50 条）——队列面板展示用。</summary>
    private readonly List<SctTask> _history = [];
    private SctTask? _running;
    private int _nextTaskId;

    // ---- 触发状态（内存态；进程重启后由执行记录/档案数据自然续接，不持久化） ----
    private DateTime? _lastControlCheckTime;
    private DateTime? _lastStandardizeTime;
    private DateTime? _lastTypeStdTime;
    private int _productionSinceControl;

    /// <summary>当前匹配的合金类型（NotifyAlloySwitched 更新；检查样合金匹配/类型标准化目标）。</summary>
    private string? _currentAlloy;

    /// <summary>超差闭环状态（null = 闭环未激活；引擎设计 §7）。</summary>
    private RecheckLoopState? _recheckLoop;

    /// <summary>是否切入过自动模式（NotifyModeChanged 边沿判定用）。</summary>
    private bool _isAutoMode;

    private sealed class RecheckLoopState
    {
        public required string ControlSampleId { get; init; }
        public int RecheckCount;
    }

    public SctStrategyEngine(
        ISctPolicyStore policyStore,
        ISctSampleRepository samples,
        ISctOperationLogRepository logs,
        IErrorCollector errors,
        TimeProvider? timeProvider = null,
        LoggingAlarm.ISystemLogCollector? systemLog = null)
    {
        _policyStore = policyStore;
        _samples = samples;
        _logs = logs;
        _errors = errors;
        _time = timeProvider ?? TimeProvider.System;
        _systemLog = systemLog ?? new LoggingAlarm.NullSystemLogCollector();
    }

    // ==================== 队列 ====================

    /// <inheritdoc />
    public int SubmitTask(string taskType, string? sampleId, string reason) =>
        SubmitTaskCore(taskType, sampleId, reason, isRecheck: false, elementConcentrations: null);

    /// <inheritdoc />
    public int SubmitTask(string taskType, string? sampleId, string reason, IReadOnlyDictionary<string, double>? elementConcentrations) =>
        SubmitTaskCore(taskType, sampleId, reason, isRecheck: false, elementConcentrations);

    /// <summary>入队核心（isRecheck：超差闭环验证重测标记；elementConcentrations：判级数据，供执行编排与记录区分）。</summary>
    private int SubmitTaskCore(string taskType, string? sampleId, string reason, bool isRecheck,
        IReadOnlyDictionary<string, double>? elementConcentrations = null)
    {
        lock (_gate)
        {
            // 去重合并：同类型同目标的未完成任务只保留一个（引擎设计 §6.2）
            var existing = _queue.FirstOrDefault(t => t.TaskType == taskType && t.SampleId == sampleId);
            if (existing is not null)
            {
                return existing.TaskId;
            }

            // 任务类型 ↔ 样品类型互斥校验（混用未勾选时）：ControlCheck 须 Control 样、TypeStandardize 须 TypeStd 样；
            // 勾选混用或档案查不到（生产样/Stub 目标）时放行现状逻辑。拒绝属配置性错误，走统一错误链（5105）
            if (!IsTaskSampleTypeAllowed(taskType, sampleId))
            {
                _errors.Collect(ErrorCodes.SctTaskSampleTypeMismatch,
                    $"任务类型与样品类型不匹配，拒绝入队：{TaskTypeText(taskType)}（样品 {sampleId}）", sampleId);
                _systemLog.Log("策略引擎",
                    $"任务入队被拒：{TaskTypeText(taskType)}（样品 {sampleId}），原因：未启用检查样与控样混用");
                return 0;
            }

            var task = new SctTask
            {
                TaskId = ++_nextTaskId,
                TaskType = taskType,
                SampleId = sampleId,
                Reason = reason,
                EnqueueTime = _time.GetLocalNow().DateTime,
                Priority = GetPriority(taskType),
                IsRecheck = isRecheck,
                ElementConcentrations = elementConcentrations,
            };
            _queue.Add(task);
            // 全流程日志：任务入队（系统自动动作留痕；此前入队不记，执行期间主控台不可见）
            _systemLog.Log("策略引擎",
                string.IsNullOrEmpty(sampleId)
                    ? $"任务入队：{TaskTypeText(taskType)}，原因：{reason}"
                    : $"任务入队：{TaskTypeText(taskType)}（样品 {sampleId}），原因：{reason}");
            return task.TaskId;
        }
    }

    /// <inheritdoc />
    public bool TryDequeue(out SctTask task)
    {
        lock (_gate)
        {
        task = null!;
        while (_running is null && _queue.Count > 0)
        {
            var candidate = _queue
                .OrderBy(t => t.Priority)               // P29 优先级序
                .ThenBy(QueuedSortKey)                  // 同优先级：手动置顶优先，其余 FIFO
                .First();
            _queue.Remove(candidate);

            // 出队兜底复检（混用策略可能在入队后被关闭）：队列遗留的跨类型任务此刻拦截，
            // 跳过被拦任务继续取下一个合规任务，避免一个遗留任务卡死整条队列
            if (!IsTaskSampleTypeAllowed(candidate.TaskType, candidate.SampleId))
            {
                candidate.Status = SctTaskStatus.Cancelled;
                _errors.Collect(ErrorCodes.SctTaskSampleTypeMismatch,
                    $"任务类型与样品类型不匹配，出队拦截：{TaskTypeText(candidate.TaskType)}（样品 {candidate.SampleId}）", candidate.SampleId);
                _systemLog.Log("策略引擎",
                    $"任务出队被拦：{TaskTypeText(candidate.TaskType)}（样品 {candidate.SampleId}），原因：未启用检查样与控样混用");
                continue;
            }

            candidate.Status = SctTaskStatus.Running;
            _running = candidate;
            task = candidate;
            return true;
        }

        return false;   // 同一时刻仅一个任务 Running（互斥）；队列空或全部被拦
        }
    }

    /// <summary>排队任务同档排序键：手动置顶键优先，未调整的按入队时间 FIFO。</summary>
    private static DateTime QueuedSortKey(SctTask t) => t.ManualSortKey ?? t.EnqueueTime;

    /// <inheritdoc />
    public bool MoveToTop(int taskId)
    {
        lock (_gate)
        {
            var task = _queue.FirstOrDefault(t => t.TaskId == taskId && t.Status == SctTaskStatus.Queued);
            if (task is null)
            {
                return false;   // 不在排队中（不存在/执行中/已终结）不可调整
            }

            // 同档位内取最小排序键再前移 1 秒：多次置顶按点击逆序，且不越过更高优先级档位
            var tierMinKey = _queue
                .Where(t => t.Priority == task.Priority)
                .Select(QueuedSortKey)
                .DefaultIfEmpty(task.EnqueueTime)
                .Min();
            task.ManualSortKey = tierMinKey - TimeSpan.FromSeconds(1);

            _systemLog.Log("策略引擎",
                $"任务置顶：#{task.TaskId}（样品 {task.SampleId ?? "—"}），人工调整优先级（同档内置顶）");
            return true;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SctTask> GetQueuedTasks() =>
        _queue
            .OrderBy(t => t.Priority)
            .ThenBy(QueuedSortKey)
            .ToList();

    /// <inheritdoc />
    public bool RemoveQueuedTask(int taskId)
    {
        lock (_gate)
        {
            var task = _queue.FirstOrDefault(t => t.TaskId == taskId && t.Status == SctTaskStatus.Queued);
            if (task is null)
            {
                return false;   // 不在排队中（不存在/执行中/已终结）不可删除
            }

            RemoveCore(task);
            return true;
        }
    }

    /// <inheritdoc />
    public int RemoveQueuedTasksBySample(string sampleId)
    {
        lock (_gate)
        {
            // 仅移除仍在排队的任务；执行中/已终结的不受影响
            var targets = _queue.Where(t => t.Status == SctTaskStatus.Queued &&
                                           string.Equals(t.SampleId, sampleId, StringComparison.Ordinal)).ToList();
            foreach (var task in targets)
            {
                RemoveCore(task);
            }

            return targets.Count;
        }
    }

    /// <summary>删除核心：置 Cancelled 并移入历史留痕（任务不凭空消失），出队并写系统日志。须在 _gate 内调用。</summary>
    private void RemoveCore(SctTask task)
    {
        task.Status = SctTaskStatus.Cancelled;
        _queue.Remove(task);
        _history.Insert(0, task);
        if (_history.Count > 50)
        {
            _history.RemoveAt(_history.Count - 1);
        }

        _systemLog.Log("策略引擎",
            $"任务删除：#{task.TaskId}（样品 {task.SampleId ?? "—"}，{task.TaskType}），人工从队列移除（不删除样品档案与数据）");
    }

    /// <inheritdoc />
    public IReadOnlyList<SctTask> GetRecentTasks()
    {
        var running = _running is not null ? new[] { _running } : Array.Empty<SctTask>();
        return running.Concat(_queue
                .OrderBy(t => t.Priority)
                .ThenBy(QueuedSortKey))
            .Concat(_history)
            .ToList();
    }

    /// <inheritdoc />
    public void CompleteTask(int taskId, bool success, string? error)
    {
        lock (_gate)
        {
            if (_running?.TaskId != taskId)
            {
                return;
            }

            _running.Status = success ? SctTaskStatus.Completed : SctTaskStatus.Failed;
            _history.Insert(0, _running);
            if (_history.Count > 50)
            {
                _history.RemoveAt(_history.Count - 1);
            }
            _running = null;

            // 失败不自动重试（引擎设计 §6.2），错误经统一错误链上报
            if (!success)
            {
                _errors.Collect(ErrorCodes.UnhandledException, $"SCT 任务 {taskId} 执行失败：{error}", null);
            }
        }
    }

    /// <inheritdoc />
    public string? SelectSampleForTask(string taskType, string? alloyType)
    {
        var policy = _policyStore.Load();
        return taskType switch
        {
            SctTaskType.Standardize => SelectStandardSample(policy.SettingSampleSelectionMode)?.SampleId,
            // 检查样按牌号匹配调度：未指定牌号时回退当前合金（可能为 null，按全局轮换兜底）
            SctTaskType.ControlCheck => SelectControlSample(alloyType ?? _currentAlloy, policy)?.SampleId,
            SctTaskType.TypeStandardize => SelectTypeStdSample(alloyType, policy)?.SampleId,
            _ => null,    // 测高/生产/归档任务无 SCT 选样语义
        };
    }

    /// <inheritdoc />
    public bool ReplaceTaskSample(int taskId, string newSampleId, string reason)
    {
        lock (_gate)
        {
            // 运行中任务换样（编排器前置测高不合格禁用后的任务内换样）：SampleId 为 init-only，重建记录；
            // _history 持有同一引用，CompleteTask 归档时自然带上新样品编号
            if (_running?.TaskId == taskId)
            {
                _running = CloneWithSample(_running, newSampleId, reason);
                return true;
            }

            var idx = _queue.FindIndex(t => t.TaskId == taskId);
            if (idx >= 0)
            {
                _queue[idx] = CloneWithSample(_queue[idx], newSampleId, reason);
                return true;
            }
        }
        return false;
    }

    /// <summary>重建任务记录并替换目标样品编号（原触发原因后追加换样原因留痕）。</summary>
    private static SctTask CloneWithSample(SctTask task, string newSampleId, string reason) => new()
    {
        TaskId = task.TaskId,
        TaskType = task.TaskType,
        SampleId = newSampleId,
        Reason = $"{task.Reason}；{reason}",
        EnqueueTime = task.EnqueueTime,
        Priority = task.Priority,
        ManualSortKey = task.ManualSortKey,
        Status = task.Status,
        IsRecheck = task.IsRecheck,
    };

    /// <inheritdoc />
    public void EmergencyReset()
    {
        int cancelledCount;
        lock (_gate)
        {
            foreach (var t in _queue)
            {
                t.Status = SctTaskStatus.Cancelled;
            }

            cancelledCount = _queue.Count;
            _queue.Clear();
            _recheckLoop = null;    // 冻结闭环状态，恢复后由人工重新触发
        }
        _systemLog.Log("策略引擎", $"急停复位：任务队列清空（{cancelledCount} 条取消），校正闭环冻结", "Warning");   // 全流程日志：系统急停动作留痕
    }

    /// <inheritdoc />
    public SctControlCountdown GetControlCountdown()
    {
        lock (_gate)
        {
            var policy = _policyStore.Load();
            // ByTime 无上次检查记录时按"已满间隔"返回（到期待触发），避免显示负值/NaN
            var minutesSince = _lastControlCheckTime is null
                ? policy.ControlInsertMinutes
                : (_time.GetLocalNow().DateTime - _lastControlCheckTime.Value).TotalMinutes;
            // 到期时刻：上次检查时间 + 间隔（null = 无记录，已到期待触发）；UI 据此逐秒推算剩余时间
            DateTime? dueTime = _lastControlCheckTime is null
                ? null
                : _lastControlCheckTime.Value.AddMinutes(policy.ControlInsertMinutes);
            return new SctControlCountdown
            {
                Mode = policy.ControlInsertMode,
                ProductionSinceControl = _productionSinceControl,
                ControlInsertCount = policy.ControlInsertCount,
                MinutesSinceControl = minutesSince,
                ControlInsertMinutes = policy.ControlInsertMinutes,
                ControlDueTime = dueTime,
            };
        }
    }

    /// <inheritdoc />
    public SctStandardizeCountdown GetStandardizeCountdown()
    {
        // 首次查询（OnTick 尚未运行）也先从日志恢复计时起点，避免重启后误显示"到期待执行"
        EnsurePeriodStateRestored();
        lock (_gate)
        {
            var policy = _policyStore.Load();
            // 到期时刻 = 上次完成时间 + 期限（null = 未启用或无记录已到期）；UI 据此逐秒推算剩余时间
            var stdDue = policy.PeriodicStandardizeEnabled && _lastStandardizeTime is not null
                ? (DateTime?)_lastStandardizeTime.Value.AddHours(policy.PeriodicStandardizeHours)
                : null;
            var typeStdDue = policy.TypeStandardizePeriodEnabled && _lastTypeStdTime is not null
                ? (DateTime?)_lastTypeStdTime.Value.AddDays(policy.TypeStandardizePeriodDays)
                : null;
            return new SctStandardizeCountdown(
                policy.PeriodicStandardizeEnabled, stdDue,
                policy.TypeStandardizePeriodEnabled, typeStdDue);
        }
    }

    // ==================== 事件入口 ====================

    /// <inheritdoc />
    public void NotifyAnalysisCompleted(string sampleId, string? taskType = null)
    {
        // 注意：生产样档案在 Production_Sample 表（SCT 仓储查不到返回 null），null 不代表事件无效——
        // 必须先做按数量插入计数再判空返回（此前 null 提前 return 导致 ByCount 计数恒 0、KPI 不更新）
        var sample = _samples.GetById(sampleId!);
        var policy = _policyStore.Load();
        var now = _time.GetLocalNow().DateTime;

        lock (_gate)
        {
            // 生产样完成：按数量插入检查样（引擎设计 §5）
            if (sample is null || sample.SampleType == SampleType.Production)
            {
                if (policy.ControlInsertMode == ControlInsertMode.ByCount)
                {
                    _productionSinceControl++;
                    if (_productionSinceControl >= policy.ControlInsertCount)
                    {
                        _productionSinceControl = 0;
                        // 按当前牌号匹配检查样（生产样档案未入 SCT 表时回退引擎记录的当前合金）
                        EnqueueWithSelection(SctTaskType.ControlCheck, "按分析数量插入", sample?.AlloyType ?? _currentAlloy);
                    }
                }

                if (sample is null)
                {
                    return;     // 生产样无 SCT 档案，后续时间戳/使用阈值逻辑不适用
                }
            }

            // 计时归属按任务用途（混用场景下样品档案类型 ≠ 实际任务用途）；taskType 未知时回退按样品类型
            if (taskType == SctTaskType.ControlCheck)
            {
                _lastControlCheckTime = now;    // 判定结果另行经 NotifyControlResult 回喂
            }
            else if (taskType == SctTaskType.TypeStandardize)
            {
                _lastTypeStdTime = now;
            }
            else if (sample.SampleType == SampleType.Control)
            {
                _lastControlCheckTime = now;    // 判定结果另行经 NotifyControlResult 回喂
                // 不提前返回：检查样激发同样磨损物理样品，使用次数阈值联动（含孪生同步）须照常执行
            }
            else if (sample.SampleType == SampleType.SettingUp)
            {
                _lastStandardizeTime = now;
            }
            else if (sample.SampleType == SampleType.TypeStd)
            {
                _lastTypeStdTime = now;
            }

            CheckUsageThreshold(sample);
        }
    }

    /// <inheritdoc />
    public void NotifyControlResult(string sampleId, bool passed)
    {
        var policy = _policyStore.Load();
        // 结果留痕由编排层完成行承载（一行一任务：IsPass 并入轨迹日志），引擎不再单独写日志

        lock (_gate)
        {
            if (passed)
            {
                // 通过：闭环结束（若激活），恢复生产（引擎设计 §7）
                _recheckLoop = null;
                _productionSinceControl = 0;
                _lastControlCheckTime = _time.GetLocalNow().DateTime;
                return;
            }

            // 超差：按配置走闭环或直接报警（引擎设计 §7）
            if (!policy.AutoStandardizeOnControlFail)
            {
                _errors.Collect(ErrorCodes.SctRecheckExhausted,
                    "检查样超差且未启用自动标准化，需人工处理", sampleId);
                return;
            }

            if (_recheckLoop is null)
            {
                // 首次超差：激活闭环 → 标准化（优先级 1）→ 重测同一检查样验证
                _recheckLoop = new RecheckLoopState { ControlSampleId = sampleId, RecheckCount = 0 };
                EnqueueStandardize("检查样超差");
                return;
            }

            // 验证重测仍超差：重测次数 < ControlRecheckMaxCount → 再标准化循环；耗尽 → 报警暂停自动模式（引擎设计 §7）
            _recheckLoop.RecheckCount++;
            if (_recheckLoop.RecheckCount >= policy.ControlRecheckMaxCount)
            {
                _errors.Collect(ErrorCodes.SctRecheckExhausted,
                    $"检查样 {sampleId} 超差闭环重测 {_recheckLoop.RecheckCount} 次仍超差，暂停自动模式", sampleId);
                _recheckLoop = null;
                return;
            }

            EnqueueStandardize("检查样超差");
        }
    }

    /// <inheritdoc />
    public void NotifyStandardizeCompleted(string sampleId)
    {
        lock (_gate)
        {
            // 仅标准样（SettingUp）标准化完成才刷新定期标准化计时；
            // 类型标准化（TypeStd）同样经本回喂（withCoeffUpdate=true），完成只应刷新类型标准化期限（见 NotifyAnalysisCompleted），
            // 不应顺带重置定期标准化倒计时（此前无条件赋值导致类型标准化完成后定期倒计时被误重置）
            var sample = _samples.GetById(sampleId!);
            if (sample is null || sample.SampleType == SampleType.SettingUp)
            {
                _lastStandardizeTime = _time.GetLocalNow().DateTime;
            }

            // 闭环推进：标准化完成 → 重测同一检查样验证（引擎设计 §7）
            if (_recheckLoop is not null)
            {
                SubmitTaskCore(SctTaskType.ControlCheck, _recheckLoop.ControlSampleId, "超差验证重测", isRecheck: true);
            }
        }
    }

    /// <inheritdoc />
    public void NotifyHeightMeasured(string sampleId, double thickness)
    {
        var sample = _samples.GetById(sampleId!);
        if (sample is null)
        {
            return;
        }

        var now = _time.GetLocalNow().DateTime;

        // 厚度流转（与测高登记同一状态机，引擎设计 §8）；IsActive 随状态联动（需测高/过薄→停用，恢复→启用）
        if (thickness < sample.MinThickness)
        {
            sample.CurrentThickness = thickness;
            sample.Status = SampleStatus.Disabled;
            sample.IsActive = false;            // 过薄禁用 → 同步停用（不可被标准化/类型标准化/控制检查选中）
            _samples.Update(sample);
            // 留痕由编排层完成行承载（厚度前后值/失败状态并入轨迹日志），引擎不再单独写日志
            // 报警附货架号：报废更换需到架取样（架位未登记时明确提示）
            var rack = string.IsNullOrWhiteSpace(sample.RackPosition) ? "未登记" : sample.RackPosition!.Trim();
            _errors.Collect(ErrorCodes.SctThicknessBelowMinimum,
                $"标样 {sampleId} 测高后厚度 {thickness:0.##} 低于最小厚度 {sample.MinThickness:0.##}，请更换（货架 {rack}）", sampleId);
            return;
        }

        // 首次测高回填：初始厚度未知（注册未填，存 0 哨兵）时，第一次测得的高度同时作为初始厚度与当前厚度
        if (sample.InitialThickness <= 0)
        {
            sample.InitialThickness = thickness;
        }

        sample.CurrentThickness = thickness;
        sample.Status = SampleStatus.Normal;    // 清 NeedMeasure
        sample.IsActive = true;                 // 测高合格恢复 → 同步恢复启用
        sample.LastHeightCheckTime = now;
        _samples.Update(sample);
        // 留痕由编排层完成行承载（厚度前后值并入轨迹日志），引擎不再单独写日志
    }

    /// <inheritdoc />
    public void NotifyModeChanged(bool autoMode)
    {
        lock (_gate)
        {
            var wasAuto = _isAutoMode;
            _isAutoMode = autoMode;
            if (!autoMode || wasAuto)
            {
                return;     // 仅"切入自动模式"边沿触发
            }
        }

        var policy = _policyStore.Load();
        if (policy.StandardizeOnAutoMode)
        {
            lock (_gate)
            {
                EnqueueStandardize("切换自动模式");
            }
        }
    }

    /// <inheritdoc />
    public void NotifyAlloySwitched(string alloyType)
    {
        var previousAlloy = _currentAlloy;   // 捕获切换前合金（触发原因展示 原牌号→新牌号）
        _currentAlloy = alloyType;
        var policy = _policyStore.Load();
        if (policy.TypeStandardizeOnAlloySwitch)
        {
            lock (_gate)
            {
                var baselineText = string.IsNullOrWhiteSpace(previousAlloy) ? "未知" : previousAlloy;
                EnqueueWithSelection(SctTaskType.TypeStandardize, $"号牌切换（{baselineText}→{alloyType}）", alloyType);
            }
        }
    }

    /// <inheritdoc />
    public void UpdateCurrentAlloy(string alloyType)
    {
        lock (_gate)
        {
            _currentAlloy = alloyType;   // 仅同步（Workflow 生产前合金切换检测已自行编排前置类型标准化，不再重复入队）
        }
    }

    /// <inheritdoc />
    public void OnTick()
    {
        var policy = _policyStore.Load();
        var now = _time.GetLocalNow().DateTime;

        // 内存计时器/计数为空（程序重启后首次判定）时，从 SCT 运行日志恢复（周期跨重启延续计算）
        EnsurePeriodStateRestored();

        lock (_gate)
        {
            // 定时标准化（引擎设计 §5；上次时间未知视为已到期）
            if (policy.PeriodicStandardizeEnabled &&
                (_lastStandardizeTime is null || now - _lastStandardizeTime >= TimeSpan.FromHours(policy.PeriodicStandardizeHours)))
            {
                EnqueueStandardize("定时标准化");
            }

            // 按时间间隔插入检查样（按当前牌号匹配）
            if (policy.ControlInsertMode == ControlInsertMode.ByTime &&
                (_lastControlCheckTime is null || now - _lastControlCheckTime >= TimeSpan.FromMinutes(policy.ControlInsertMinutes)))
            {
                EnqueueWithSelection(SctTaskType.ControlCheck, "按时间间隔插入", _currentAlloy);
            }

            // 类型标准化期限届满（当前合金未知——首个生产任务尚未确定牌号——时顺延不触发：
            // 期限仍保持到期状态，待生产任务经 UpdateCurrentAlloy 确定牌号后的下一节拍再执行选样入队）
            if (policy.TypeStandardizePeriodEnabled && _currentAlloy is not null &&
                (_lastTypeStdTime is null || now - _lastTypeStdTime >= TimeSpan.FromDays(policy.TypeStandardizePeriodDays)))
            {
                EnqueueWithSelection(SctTaskType.TypeStandardize, "类型标准化期限届满", _currentAlloy);
            }
        }
    }

    // ==================== 选样与闭环内部逻辑 ====================

    /// <summary>控制样计数恢复标记（重启后首个节拍从日志恢复一次，之后由完成回喂正常累加）。</summary>
    private bool _controlCountRestored;

    /// <summary>
    /// 程序重启后从 SCT 运行日志恢复定时判定状态（幂等，仅恢复一次）：
    /// 三个期限计时起点 + 按数量插入的生产计数（恢复值已达阈值时立即插入控制检查并清零）。
    /// </summary>
    private void EnsurePeriodStateRestored()
    {
        _lastStandardizeTime ??= GetLastCompletedTimeFromLog("Standardization");
        _lastControlCheckTime ??= GetLastCompletedTimeFromLog("ControlCheck");
        _lastTypeStdTime ??= GetLastCompletedTimeFromLog("TypeStandardize");

        if (_controlCountRestored)
        {
            return;
        }

        _controlCountRestored = true;
        var (restored, reached) = CountProductionSinceLastControlFromLog(_policyStore.Load().ControlInsertCount);
        if (reached)
        {
            _productionSinceControl = 0;
            EnqueueWithSelection(SctTaskType.ControlCheck, "按分析数量插入", _currentAlloy);
        }
        else
        {
            _productionSinceControl = restored;
        }
    }

    /// <summary>
    /// 从 SCT 运行日志统计"最近一次成功检查样之后已完成的生产样个数"（按数量插入计数跨重启恢复用）。
    /// 无检查样历史时统计全部历史生产样。计数达到阈值即提前返回 Reached=true（不再继续查找），
    /// 未达阈值返回实际数量供继续累加。失败走错误链返回 (0, false)，不阻断节拍。
    /// </summary>
    private (int Count, bool Reached) CountProductionSinceLastControlFromLog(int threshold)
    {
        try
        {
            var logs = _logs.GetAll();
            var lastControlTime = logs
                .Where(l => l.OperationType == "ControlCheck" &&
                            l.ResultStatus == "Success" &&
                            DateTime.TryParse(l.OperationTime, out _))
                .Select(l => DateTime.Parse(l.OperationTime!))
                .DefaultIfEmpty(DateTime.MinValue)
                .Max();

            var count = 0;
            foreach (var l in logs)
            {
                if (l.OperationType == "Production" && l.ResultStatus == "Success" &&
                    DateTime.TryParse(l.OperationTime, out var t) && t > lastControlTime)
                {
                    count++;
                    if (count >= threshold)
                    {
                        return (count, true);   // 已达阈值：立即触发控制检查，不再继续统计
                    }
                }
            }

            return (count, false);
        }
        catch (Exception ex)
        {
            _errors.Collect(ErrorCodes.UnhandledException, "从运行日志恢复按数量插入检查样的生产计数失败", null, ex);
            return (0, false);
        }
    }

    /// <summary>从 SCT 运行日志取指定操作类型最近一条成功记录的完成时刻（重启后周期计时起点恢复用；无记录返回 null 视为从未做过）。</summary>
    private DateTime? GetLastCompletedTimeFromLog(string operationType)
    {
        try
        {
            return _logs.GetAll()
                .Where(l => l.OperationType == operationType &&
                            l.ResultStatus == "Success" &&
                            DateTime.TryParse(l.OperationTime, out _))
                .Select(l => DateTime.Parse(l.OperationTime!))
                .DefaultIfEmpty(DateTime.MinValue)
                .Max() is { } t && t != DateTime.MinValue ? t : null;
        }
        catch (Exception ex)
        {
            // 恢复失败不阻断节拍判定，仅记错误链（此时回退为"从未做过"语义，由各期限开关决定是否触发）
            _errors.Collect(ErrorCodes.UnhandledException, $"从运行日志恢复 {operationType} 计时起点失败", null, ex);
            return null;
        }
    }

    /// <summary>入队标准化任务：选样失败（无可用标准样）→ 5101 报警不入队（任务清单第 5 节②）。</summary>
    private void EnqueueStandardize(string reason)
    {
        var policy = _policyStore.Load();
        var candidate = SelectStandardSample(policy.SettingSampleSelectionMode);
        if (candidate is null)
        {
            _errors.Collect(ErrorCodes.SctSettingSampleUnavailable, "无可用标准样（须 SettingUp/Normal/启用），暂停分析", null);
            WriteLog(SctTaskType.Standardize, null, reason, resultStatus: "Fail", isPass: null);
            return;
        }

        SubmitTask(SctTaskType.Standardize, candidate.SampleId, reason);
    }

    /// <summary>入队控制检查/类型标准化任务：带牌号匹配与无可用报警（检查样 5101 / 控样 5103）。</summary>
    private void EnqueueWithSelection(string taskType, string reason, string? alloyType = null)
    {
        if (taskType == SctTaskType.ControlCheck)
        {
            var controlPolicy = _policyStore.Load();
            var control = SelectControlSample(alloyType, controlPolicy);
            if (control is null)
            {
                _errors.Collect(ErrorCodes.SctSettingSampleUnavailable,
                    alloyType is null
                        ? "无可用检查样（须 Control/Normal/启用），暂停分析"
                        : $"牌号 {alloyType} 无匹配的检查样（须 Control/Normal/启用），暂停分析",
                    null);
                // 无匹配检查样时不向 SCT_OperationLog 写入无样品ID/无牌号的空失败行（避免污染生产日志与 SCT 执行记录），仅走 5101 报警链
                return;
            }

            SubmitTask(taskType, control.SampleId, reason);
            return;
        }

        // 类型标准化：AlloyType 精确匹配目标合金（任务清单第 5 节⑤）
        var policy = _policyStore.Load();
        var typeStd = SelectTypeStdSample(alloyType, policy);
        if (typeStd is null)
        {
            _errors.Collect(ErrorCodes.SctTypeStdUnavailable,
                $"合金 {alloyType ?? "未知"} 无匹配的控样", null);
            WriteLog(taskType, null, reason, resultStatus: "Fail", isPass: null);
            return;
        }

        SubmitTask(taskType, typeStd.SampleId, reason);
    }

    /// <summary>
    /// 标准样选择（任务清单第 5 节②）：SettingUp/Normal/IsActive；
    /// LeastUsed=使用次数最少；RoundRobin=上次使用时间最早（未用过的优先，实现轮询）。
    /// </summary>
    private SctSample? SelectStandardSample(string mode)
    {
        // 需测高（NeedMeasure）样兜底候选：可被选中承担 SCT 操作，执行前由编排器强制前置测高
        // （合格恢复 Normal 继续；不合格禁用并换样）。Disabled/人工停用（Normal+IsActive=false）仍排除。
        var candidates = _samples.GetAll()
            .Where(s => s.SampleType == SampleType.SettingUp)
            .Where(s => (s.Status == SampleStatus.Normal && s.IsActive) || s.Status == SampleStatus.NeedMeasure)
            .OrderBy(s => s.Status == SampleStatus.Normal ? 0 : 1)   // Normal 优先，NeedMeasure 兜底
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        return mode == SettingSampleSelectionMode.RoundRobin
            ? candidates.OrderBy(s => s.Status == SampleStatus.Normal ? 0 : 1)
                .ThenBy(s => s.LastUseTime ?? DateTime.MinValue).First()
            : candidates.OrderBy(s => s.Status == SampleStatus.Normal ? 0 : 1)
                .ThenBy(s => s.UsageCount).First();
    }

    /// <summary>
    /// 检查样选择（任务清单第 5 节③）：Control/Normal/IsActive 且牌号精确匹配（牌号未知时全局轮换兜底）；
    /// 轮换 = 上次使用时间最早（未用过的优先）。混用勾选（ControlTypeStdMixed）时并入同牌号 TypeStd 候选：
    /// 使用次数最少优先，次数并列时本类型（Control）优先。
    /// </summary>
    private SctSample? SelectControlSample(string? alloyType, SctPolicyOptions policy)
    {
        // 需测高样兜底候选语义同 SelectStandardSample（执行前由编排器强制前置测高）
        IEnumerable<SctSample> candidates = _samples.GetAll()
            .Where(s => (s.Status == SampleStatus.Normal && s.IsActive) || s.Status == SampleStatus.NeedMeasure)
            .Where(s => s.SampleType == SampleType.Control
                        || (policy.ControlTypeStdMixed && s.SampleType == SampleType.TypeStd));
        // 牌号匹配：纯铝按大类匹配任意可用纯铝检查样（无需精确到具体纯铝牌号）；其余合金精确匹配；牌号未知按全局轮换兜底
        if (!string.IsNullOrWhiteSpace(alloyType))
        {
            var target = alloyType!.Trim();
            candidates = candidates.Where(s => Correction.CompositionStandards.IsAlloyScheduleMatch(s.AlloyType, target));
        }

        var list = candidates.ToList();
        if (list.Count == 0)
        {
            return null;
        }

        // Normal 优先、NeedMeasure 兜底；混用：使用次数最少优先，次数并列本类型（Control）优先，再按轮换；非混用保持轮换语义
        IOrderedEnumerable<SctSample> ordered = policy.ControlTypeStdMixed
            ? list
                .OrderBy(s => s.Status == SampleStatus.Normal ? 0 : 1)
                .ThenBy(s => s.UsageCount)
                .ThenBy(s => s.SampleType == SampleType.Control ? 0 : 1)
                .ThenBy(s => s.LastUseTime ?? DateTime.MinValue)
            : list
                .OrderBy(s => s.Status == SampleStatus.Normal ? 0 : 1)
                .ThenBy(s => s.LastUseTime ?? DateTime.MinValue);
        return ordered.First();
    }

    /// <summary>控样选择（任务清单第 5 节⑤）：TypeStd/Normal/IsActive 且牌号精确匹配；
    /// 混用勾选时并入同牌号 Control 样回退（按使用次数最少、次数并列本类型优先参与选取）。
    /// 未混用时排除检查样孪生（兼任类型标准化的检查样孪生档案按控制样对待，类型互斥）。</summary>
    private SctSample? SelectTypeStdSample(string? alloyType, SctPolicyOptions policy)
    {
        // 需测高样兜底候选语义同 SelectStandardSample（执行前由编排器强制前置测高）
        var target = string.IsNullOrWhiteSpace(alloyType) ? null : alloyType!.Trim();
        return _samples.GetAll()
            .Where(s => (s.Status == SampleStatus.Normal && s.IsActive) || s.Status == SampleStatus.NeedMeasure)
            .Where(s => s.SampleType == SampleType.TypeStd
                        || (policy.ControlTypeStdMixed && s.SampleType == SampleType.Control))
            // 控样与混用并入的检查样：纯铝按大类匹配（无需精确到具体纯铝牌号），其余合金精确匹配；牌号未知时放行兜底
            .Where(s => target is null || Correction.CompositionStandards.IsAlloyScheduleMatch(s.AlloyType, target))
            .Where(s => policy.ControlTypeStdMixed || s.SampleType != SampleType.TypeStd || !IsControlTwin(s.SampleId))
            .OrderBy(s => s.Status == SampleStatus.Normal ? 0 : 1)      // Normal 优先，NeedMeasure 兜底
            .ThenBy(s => s.UsageCount)
            .ThenBy(s => s.SampleType == SampleType.TypeStd ? 0 : 1)    // 次数并列优先本类型
            .FirstOrDefault();
    }

    /// <summary>样品是否为检查样孪生（兼任类型标准化的检查样孪生档案：自身 TypeStd 且 PairSampleId 指向 Control 样）。
    /// 未混用（类型互斥）时按控制样对待——不得承担类型标准化任务。</summary>
    private bool IsControlTwin(string? sampleId)
    {
        if (string.IsNullOrEmpty(sampleId))
        {
            return false;
        }

        var sample = _samples.GetById(sampleId!);
        if (sample is null || sample.SampleType != SampleType.TypeStd || string.IsNullOrEmpty(sample.PairSampleId))
        {
            return false;
        }

        var pair = _samples.GetById(sample.PairSampleId!);
        return pair is not null && pair.SampleType == SampleType.Control;
    }

    /// <summary>任务类型 ↔ 样品类型互斥校验：混用未勾选时 ControlCheck 须 Control 样、TypeStandardize 须 TypeStd 样
    /// （检查样孪生虽档案为 TypeStd，未混用时按控制样对待，不得承担类型标准化）；
    /// 勾选混用或样品档案查不到（生产样任务/自动选样的空目标）时放行。</summary>
    private bool IsTaskSampleTypeAllowed(string taskType, string? sampleId)
    {
        if (taskType != SctTaskType.ControlCheck && taskType != SctTaskType.TypeStandardize)
        {
            return true;
        }
        if (string.IsNullOrEmpty(sampleId))
        {
            return true;    // 空目标=入队后自动选样，选样阶段自会按类型过滤
        }
        var sample = _samples.GetById(sampleId!);
        if (sample is null || sample.SampleType == SampleType.Production)
        {
            return true;    // 生产样无 SCT 档案（档案恒查不到），不属两类 SCT 任务类型校验范畴
        }
        var policy = _policyStore.Load();
        if (policy.ControlTypeStdMixed)
        {
            return true;
        }
        return taskType == SctTaskType.ControlCheck
            ? sample.SampleType == SampleType.Control
            : sample.SampleType == SampleType.TypeStd && !IsControlTwin(sampleId);   // 未混用时检查样孪生按控制样对待
    }

    /// <summary>
    /// 使用次数阈值联动（引擎设计 §8）：激发后 UsageCount ≥ MaxUsageCount → 置 NeedMeasure，
    /// 并自动入队 HeightMeasure 任务（同类型同目标去重兜底；编排器内联前置测高保留为队列遗留兜底）；
    /// 兼任孪生档案（PairSampleId）同步联动——同一物理样品磨损共享，孪生同样置 NeedMeasure 并入队测高，
    /// 两条档案经 NotifyHeightMeasured 各自闭环（避免孪生以 Normal 状态被选样策略继续选中）。
    /// 由 Workflow 在激发落库（UpdateAfterSpark，孪生次数已拉平）后调用本方法前保证档案已更新。
    /// </summary>
    private void CheckUsageThreshold(SctSample sample)
    {
        if (sample.Status == SampleStatus.Normal && sample.UsageCount >= sample.MaxUsageCount)
        {
            sample.Status = SampleStatus.NeedMeasure;
            sample.IsActive = false;            // 需测高 → 同步停用（IsActive 随状态联动）
            _samples.Update(sample);
            WriteLog(SctTaskType.HeightMeasure, sample.SampleId, "使用次数达到上限",
                resultStatus: "Warning", isPass: null);
            SubmitTask(SctTaskType.HeightMeasure, sample.SampleId, "使用次数达到上限，自动插入测高任务");
        }

        // 兼任孪生联动：孪生仅做状态置位与测高闭环，不重复计数（次数已由仓储 UpdateAfterSpark 拉平）
        if (string.IsNullOrWhiteSpace(sample.PairSampleId))
        {
            return;
        }
        var twin = _samples.GetById(sample.PairSampleId);
        if (twin is not null && twin.Status == SampleStatus.Normal && twin.UsageCount >= twin.MaxUsageCount)
        {
            twin.Status = SampleStatus.NeedMeasure;
            twin.IsActive = false;              // 需测高 → 同步停用（IsActive 随状态联动）
            _samples.Update(twin);
            WriteLog(SctTaskType.HeightMeasure, twin.SampleId, "兼任孪生同步：使用次数达到上限",
                resultStatus: "Warning", isPass: null);
            SubmitTask(SctTaskType.HeightMeasure, twin.SampleId, "兼任孪生同步：使用次数达到上限，自动插入测高任务");
        }
    }

    /// <summary>P29 固定优先级映射（引擎设计 §6.1；手动标准化视同超差档，保证高于生产分析）。</summary>
    private static int GetPriority(string taskType) => taskType switch
    {
        SctTaskType.Standardize => PriorityStandardize,
        SctTaskType.ControlCheck => PriorityControlCheck,
        SctTaskType.TypeStandardize => PriorityTypeStandardize,
        SctTaskType.HeightMeasure => PriorityHeightMeasure,
        SctTaskType.Production => PriorityProduction,
        SctTaskType.Grading => PriorityGrading,
        SctTaskType.Archive => PriorityArchive,
        _ => PriorityProduction,
    };

    /// <summary>写执行记录（审计留痕；任务清单第 12 节）。</summary>
    /// <param name="startTime">开始时间（入队日志=任务入队时刻，即生产样注册提交时刻；其余回喂点未知下发时刻为 null）。</param>
    private void WriteLog(string operationType, string? sampleId, string reason,
        string resultStatus, bool? isPass, double? thicknessBefore = null, double? thicknessAfter = null, string? startTime = null)
    {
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
                IsPass = isPass,
                ThicknessBefore = thicknessBefore,
                ThicknessAfter = thicknessAfter,
                StartTime = startTime,
                OperationTime = _time.GetLocalNow().DateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                ResultStatus = resultStatus,
            });
        }
        catch (Exception ex)
        {
            // 日志写库失败不阻断决策主流程，但必须进错误链（禁止吞异常）
            _errors.Collect(ErrorCodes.SctSampleMaintainFailed, "SCT 策略引擎写执行记录失败", sampleId, ex);
        }
    }

    /// <summary>任务类型中文名（入队系统日志用，与编排层完成行文案一致）。</summary>
    private static string TaskTypeText(string operationType) => operationType switch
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
}
