using SpectroscopicAnalysis.Host.Compatibility;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.Ui;

using SpectroscopicAnalysis.Host.SctStrategy;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>任务队列行展示模型（生产监控「任务队列」模块，来源策略引擎队列快照）。</summary>
public sealed class QueueTaskItem
{
    /// <summary>任务编号（原始 int，置顶命令参数用）。</summary>
    public required int TaskId { get; init; }
    public required string TaskIdText { get; init; }
    public required string TaskTypeText { get; init; }
    /// <summary>该任务将执行的分析流程摘要（主控台流程设置；测高任务固定「测高」，判级/归档任务无流程显示 —）。</summary>
    public required string FlowText { get; init; }
    public required string SampleIdText { get; init; }
    /// <summary>样品名称（SCT/生产样档案查询；无档案时显示 —）。</summary>
    /// <summary>合金类型（SCT/生产样档案查询；无档案或未填时显示 —）。</summary>
    public required string AlloyTypeText { get; init; }
    public required string ReasonText { get; init; }
    public required string EnqueueTimeText { get; init; }
    /// <summary>是否执行中（视图切绿色徽章）。</summary>
    public bool IsRunning { get; init; }
    /// <summary>是否可手动置顶（排队中的生产任务；SCT 任务保持 P29 自动调度，执行中不可调整）。</summary>
    public bool CanMoveTop { get; init; }
    /// <summary>是否可删除（排队中任务均可；执行中/已终结不可；删除仅移出队列，不删样品档案与数据）。</summary>
    public bool CanRemove { get; init; }
    /// <summary>任务状态文本（排队中/执行中/已完成/失败）。</summary>
    public required string StatusText { get; init; }
}

/// <summary>归档计数格展示模型（生产监控「归档计数」卡，来源计数存储快照；数量/容量就地更新不重建，容量输入框 LostFocus 提交）。</summary>
public sealed partial class ArchiveCountItem : ObservableObject
{
    /// <summary>放置目标键（「归档盒N」/「废料滑槽」；清空命令与计数存储共用）。</summary>
    public required string Target { get; init; }

    /// <summary>显示名（同目标键）。</summary>
    public required string Name { get; init; }

    /// <summary>当前盒内数（放置 +1、人工取走后点「已清空」归 0）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFull))]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private int _count;

    /// <summary>满盒容量（0 = 不限；达到容量界面标红并进报警面板 1004，不阻止继续放置）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFull))]
    [NotifyPropertyChangedFor(nameof(CountText))]
    [NotifyPropertyChangedFor(nameof(HasCapacity))]
    private int _capacity;

    /// <summary>容量输入框文本（空 = 不限；LostFocus 提交，VM 解析写回计数存储）。</summary>
    [ObservableProperty]
    private string _capacityInput = string.Empty;

    /// <summary>容量编辑回调（VM 注入：解析文本写存储；快照刷新期间由 VM 屏蔽，防自激回写）。</summary>
    public Action<ArchiveCountItem, string>? CapacityEdited { get; set; }

    partial void OnCapacityInputChanged(string value) => CapacityEdited?.Invoke(this, value);

    /// <summary>是否已满（容量 &gt; 0 且计数 ≥ 容量；视图标红）。</summary>
    public bool IsFull => Capacity > 0 && Count >= Capacity;

    /// <summary>是否设置了容量（false = 不限，视图隐藏进度条）。</summary>
    public bool HasCapacity => Capacity > 0;

    /// <summary>计数显示文本：「n / 容量」或「n / 不限」。</summary>
    public string CountText => Capacity > 0 ? $"{Count} / {Capacity}" : $"{Count} / 不限";
}

/// <summary>
/// 生产监控 ViewModel：当前任务卡（占位）+ KPI 四卡 + 任务队列 + 样品注册。
/// 数据源为策略引擎队列快照与生产样/SCT 档案；I/O 在后台线程，结果经 IUiDispatcher 回 UI 线程（开发规范第 4 节）。
/// </summary>
public sealed partial class ProductionMonitorViewModel : ObservableObject, IPageLifecycle
{
    /// <summary>任务队列每页行数（超过后自动分页）。</summary>
    public const int QueuePageSize = 10;

    /// <summary>KPI 定时刷新周期（秒；倒计时/今日已完成等随时间自然变化的数据靠它保鲜）。</summary>
    private static readonly TimeSpan KpiRefreshInterval = TimeSpan.FromSeconds(30);

    private readonly ISctOperationLogRepository _logs;
    private readonly ISctSampleRepository _samples;
    private readonly IProductionSampleRepository _production;
    private readonly ISctStrategyEngine _engine;
    private readonly IWorkflowOrchestrator _orchestrator;
    private readonly IUiDispatcher _ui;
    private readonly IErrorCollector _errors;
    private readonly Ui.IDialogService _dialogs;
    private readonly SampleManager.ISampleRegistrationService _registration;
    private readonly SampleManager.ISampleDataChangeNotifier _sampleDataChanged;
    private readonly Workflow.IFlowSettingsStore? _flowSettings;
    private readonly Workflow.IArchiveCounterStore? _counter;

    // ==================== KPI 四卡 ====================

    /// <summary>「今日已完成」数（Status=Completed 的生产样；有结果的按最新结果时间=今日过滤，无结果也计入）。</summary>
    [ObservableProperty]
    private int _todayCompletedCount;

    /// <summary>「队列待分析」数（引擎当前排队任务数，不含执行中与历史）。</summary>
    [ObservableProperty]
    private int _queuePendingCount;

    /// <summary>「检查样插入倒计时」文本（ByCount：n / 阈值；ByTime：已过分钟 / 间隔 分钟）。</summary>
    [ObservableProperty]
    private string _controlCountdownText = "—";

    /// <summary>检查样插入 KPI 标题（随插入模式切换：按数量=计数，按时间=倒计时）。</summary>
    [ObservableProperty]
    private string _controlCountdownTitle = "检查样插入倒计时";

    /// <summary>KPI 定时刷新（导航后启动一次；页面为单例常驻，随宿主退出结束）。</summary>
    private PeriodicTimer? _kpiTimer;

    /// <summary>倒计时逐秒节拍（导航后启动一次；轻量：仅按缓存的到期时刻重算文本，不做任何 I/O）。</summary>
    private PeriodicTimer? _countdownTimer;

    /// <summary>倒计时缓存快照：ByTime 到期时刻（null = 无记录已到期 / ByCount 模式）。</summary>
    private DateTime? _controlDueTime;

    /// <summary>倒计时缓存快照：当前插入模式（ControlInsertMode 常量键）。</summary>
    private string _countdownMode = ControlInsertMode.ByCount;

    /// <summary>倒计时缓存快照：按数量计数值与阈值（ByCount 文本逐秒重算时复用）。</summary>
    private int _productionSinceControl;
    private int _controlInsertCount;

    /// <summary>「定期标准化倒计时」文本（未启用/到期待执行/剩余时间）。</summary>
    [ObservableProperty]
    private string _standardizeCountdownText = "—";

    /// <summary>「类型标准化期限倒计时」文本（未启用/到期待执行/剩余时间）。</summary>
    [ObservableProperty]
    private string _typeStdCountdownText = "—";

    /// <summary>标准化期限缓存快照：开关与到期时刻（null = 未启用或无记录已到期）。</summary>
    private bool _stdEnabled;
    private DateTime? _stdDueTime;
    private bool _typeStdEnabled;
    private DateTime? _typeStdDueTime;

    /// <summary>剩余时间文本：未启用→"未启用"；到期/无记录→"到期待执行"；未到期→"剩余 hh:mm:ss"（超 24h 带"X天"）。</summary>
    private static string FormatCountdown(bool enabled, DateTime? dueTime)
    {
        if (!enabled)
        {
            return "未启用";
        }

        if (dueTime is not { } due || due <= DateTime.Now)
        {
            return "到期待执行";
        }

        var remain = due - DateTime.Now;
        return remain.TotalDays >= 1
            ? $"剩余 {remain.Days}天 {remain.Hours:00}:{remain.Minutes:00}:{remain.Seconds:00}"
            : $"剩余 {remain:hh\\:mm\\:ss}";
    }

    /// <summary>启动 KPI 定时刷新循环（重复导航防重启；取消/异常静默收尾——宿主关闭路径）。</summary>
    private void StartKpiTimer()
    {
        if (_kpiTimer is not null)
        {
            return;
        }

        _kpiTimer = new PeriodicTimer(KpiRefreshInterval);
        _ = RunKpiTimerAsync(_kpiTimer);
        // 倒计时逐秒节拍：仅重算显示文本（秒级精度），数据快照仍由 30 秒 KPI 刷新维护
        _countdownTimer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        _ = RunCountdownTimerAsync(_countdownTimer);
    }

    /// <summary>倒计时逐秒循环体：每秒在 UI 线程重算剩余时间文本。</summary>
    private async Task RunCountdownTimerAsync(PeriodicTimer timer)
    {
        try
        {
            while (await timer.WaitForNextTickAsync())
            {
                UpdateCountdownText();
            }
        }
        catch (OperationCanceledException)
        {
            // 宿主关闭取消定时器，属正常退出路径
        }
    }

    /// <summary>按缓存快照重算倒计时文本（须在 UI 线程；纯内存计算，秒级精度）。</summary>
    private void UpdateCountdownText()
    {
        // 标准化期限倒计时（两种插入模式下都需逐秒刷新，先于检查样分支重算）
        StandardizeCountdownText = FormatCountdown(_stdEnabled, _stdDueTime);
        TypeStdCountdownText = FormatCountdown(_typeStdEnabled, _typeStdDueTime);

        if (_countdownMode != ControlInsertMode.ByTime)
        {
            ControlCountdownText = $"{_productionSinceControl} / {_controlInsertCount}";
            return;
        }

        // ByTime：剩余 = 到期时刻 - 现在（hh:mm:ss，秒级精度）；无到期时刻（无上次记录）或已到期 → 到期待插入
        ControlCountdownText = _controlDueTime is { } due && due > DateTime.Now
            ? $"剩余 {due - DateTime.Now:hh\\:mm\\:ss}"
            : "到期待插入";
    }

    /// <summary>KPI 定时刷新循环体。</summary>
    private async Task RunKpiTimerAsync(PeriodicTimer timer)
    {
        try
        {
            while (await timer.WaitForNextTickAsync())
            {
                RefreshKpis();
            }
        }
        catch (OperationCanceledException)
        {
            // 宿主关闭取消定时器，属正常退出路径
        }
    }

    /// <summary>
    /// 刷新 KPI 三卡：今日已完成（Status=Completed 生产样，无结果也计入）/ 队列待分析 / 检查样倒计时。
    /// I/O 在后台线程，结果经 IUiDispatcher 回 UI 线程（开发规范第 4 节）。
    /// </summary>
    private void RefreshKpis()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                // 今日已完成：Production_Sample 中 Status=Completed 的样品；
                // 有分析结果的按最新结果时间=今日过滤，无结果记录的完成样品也计入（表无完成时间字段）
                var today = DateTime.Today;
                var latestResultTime = _production.GetAllResults()
                    .GroupBy(r => r.SampleId)
                    .ToDictionary(g => g.Key, g => g.Max(r => r.OperationTime));
                var completed = _production.GetAll()
                    .Count(p => p.Status == ProductionStatus.Completed &&
                        (!latestResultTime.TryGetValue(p.SampleId, out var t) || t?.Date == today));
                var countdown = _engine.GetControlCountdown();
                var stdCountdown = _engine.GetStandardizeCountdown();

                _ui.Invoke(() =>
                {
                    TodayCompletedCount = completed;
                    QueuePendingCount = _engine.GetQueuedTasks().Count;
                    // 标题随插入模式切换：按数量=计数语义，按时间=倒计时语义（此前标题写死「倒计时」，ByCount 下语义不符）
                    ControlCountdownTitle = countdown.Mode == ControlInsertMode.ByTime
                        ? "检查样插入倒计时"
                        : "检查样插入计数";
                    // 缓存倒计时快照：到期时刻/模式/计数值供 1 秒轻量节拍逐秒重算（重型查询仍 30 秒一轮）
                    _countdownMode = countdown.Mode;
                    _controlDueTime = countdown.ControlDueTime;
                    _productionSinceControl = countdown.ProductionSinceControl;
                    _controlInsertCount = countdown.ControlInsertCount;
                    _stdEnabled = stdCountdown.PeriodicEnabled;
                    _stdDueTime = stdCountdown.StandardizeDueTime;
                    _typeStdEnabled = stdCountdown.TypeStdEnabled;
                    _typeStdDueTime = stdCountdown.TypeStdDueTime;
                    UpdateCountdownText();      // 按最新快照立即重算文本（后续由 1 秒节拍维持秒级精度）
                });
            }
            catch (Exception ex)
            {
                // KPI 刷新失败经统一错误链上报（未捕获异常兜底码），不静默吞掉
                _errors.Collect(ErrorCodes.UnhandledException, "生产监控 KPI 刷新失败", null, ex);
            }
        });
    }

    // ==================== 任务队列 ====================

    /// <summary>队列全量快照（分页数据源；QueueItems 仅存当前页切片）。</summary>
    private List<QueueTaskItem> _allQueueItems = new();

    [ObservableProperty]
    private ObservableCollection<QueueTaskItem> _queueItems = new();

    /// <summary>队列是否有任务（控制空态说明与表格的可见性）。</summary>
    public bool HasQueueItems => _allQueueItems.Count > 0;

    /// <summary>队列是否多页（超过一页时显示分页脚）。</summary>
    public bool HasQueueMultiPage => QueueTotalPages > 1;

    /// <summary>队列当前页码（从 1 起）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueuePageDisplay))]
    [NotifyPropertyChangedFor(nameof(HasQueuePrevPage))]
    [NotifyPropertyChangedFor(nameof(HasQueueNextPage))]
    [NotifyCanExecuteChangedFor(nameof(FirstQueuePageCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrevQueuePageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextQueuePageCommand))]
    private int _queuePage = 1;

    /// <summary>队列总页数（至少 1 页）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueuePageDisplay))]
    [NotifyPropertyChangedFor(nameof(HasQueueMultiPage))]
    [NotifyPropertyChangedFor(nameof(HasQueueNextPage))]
    [NotifyCanExecuteChangedFor(nameof(NextQueuePageCommand))]
    private int _queueTotalPages = 1;

    /// <summary>队列总条数（标题"排队 N 个任务"）。</summary>
    [ObservableProperty]
    private int _queueTotalCount;

    /// <summary>队列分页栏显示文本。</summary>
    public string QueuePageDisplay => $"第 {QueuePage} / {QueueTotalPages} 页";

    public bool HasQueuePrevPage => QueuePage > 1;

    public bool HasQueueNextPage => QueuePage < QueueTotalPages;

    /// <summary>队列分页脚跳页输入框。</summary>
    [ObservableProperty]
    private string _queuePageJumpInput = string.Empty;

    /// <summary>页码变化时重切当前页切片。</summary>
    partial void OnQueuePageChanged(int value) => ShowQueuePage(value);

    /// <summary>刷新任务队列快照：仅等待（排队中）与进行中（执行中）任务，入队时间正序；StateChanged/导航时同步。</summary>
    private void RefreshQueue()
    {
        string TypeText(string taskType) => taskType switch
        {
            SctTaskType.Standardize => "标准化",
            SctTaskType.ControlCheck => "控制检查",
            SctTaskType.TypeStandardize => "类型标准化",
            SctTaskType.HeightMeasure => "测高",
            SctTaskType.Production => "生产样分析",
            SctTaskType.Archive => "归档",
            _ => taskType,
        };

        // 任务将执行的流程摘要：分析类任务按主控台当时的勾选（生产任务读生产样组，SCT 任务读 SCT 组）；
        // 全不勾选显示 —；测高任务本身即测高；判级/归档等非流程任务显示 —
        string FlowTextOf(string taskType, Workflow.FlowSettings flow)
        {
            var text = taskType switch
            {
                SctTaskType.Production => Workflow.SampleFlow.Describe(flow.ProductionSteps),
                SctTaskType.Standardize or SctTaskType.ControlCheck or SctTaskType.TypeStandardize
                    => Workflow.SampleFlow.Describe(flow.SctSteps),
                SctTaskType.HeightMeasure => "测高",
                _ => "—",
            };
            return text.Length == 0 ? "—" : text;
        }

        // SampleID → 合金类型映射（生产样必填合金；SCT 样仅控样有值；队列行展示用）
        var alloyMap = new Dictionary<string, string?>();
        foreach (var s in _samples.GetAll())
        {
            alloyMap[s.SampleId] = s.AlloyType;
        }

        foreach (var p in _production.GetAll())
        {
            alloyMap[p.SampleId] = p.AlloyType;
        }

        // 只显示等待（排队中）与进行中（执行中）的任务，已完成/失败/已取消不进队列（历史看板归日志页）；
        // 执行中任务恒置顶显示（其已出队不受置顶影响，混排会误导为"置顶插到执行中前面"）；
        // 其余排序与引擎出队一致：优先级档位 → 手动置顶键/入队时间（手动调整只影响同档位次序）
        var flow = _flowSettings?.Load() ?? new Workflow.FlowSettings();
        var items = _engine.GetRecentTasks()
            .Where(t => t.Status is SctTaskStatus.Queued or SctTaskStatus.Running)
            .OrderByDescending(t => t.Status == SctTaskStatus.Running)
            .ThenBy(t => t.Priority)
            .ThenBy(t => t.ManualSortKey ?? t.EnqueueTime)
            .Select(t => new QueueTaskItem
        {
            TaskId = t.TaskId,
            TaskIdText = $"#{t.TaskId}",
            TaskTypeText = TypeText(t.TaskType),
            FlowText = FlowTextOf(t.TaskType, flow),
            SampleIdText = t.SampleId ?? "—",
            AlloyTypeText = t.SampleId is not null && alloyMap.TryGetValue(t.SampleId, out var alloy) && !string.IsNullOrWhiteSpace(alloy) ? alloy : "—",
            ReasonText = t.Reason ?? "—",
            EnqueueTimeText = t.Status == SctTaskStatus.Running ? string.Empty : t.EnqueueTime.ToString("yyyy-MM-dd HH:mm:ss"),
            IsRunning = t.Status == SctTaskStatus.Running,
            CanMoveTop = t.Status == SctTaskStatus.Queued && t.TaskType == SctTaskType.Production,
            CanRemove = t.Status == SctTaskStatus.Queued,
            StatusText = t.Status switch
            {
                SctTaskStatus.Queued => "排队中",
                SctTaskStatus.Running => "执行中",
                SctTaskStatus.Completed => "已完成",
                SctTaskStatus.Failed => "失败",
                SctTaskStatus.Cancelled => "已取消",
                _ => t.Status.ToString(),
            },
        }).ToList();

        _ui.Invoke(() =>
        {
            _allQueueItems = items;
            QueueTotalCount = items.Count;
            QueueTotalPages = Math.Max(1, (int)Math.Ceiling(items.Count / (double)QueuePageSize));
            // 越界收敛（总数变少时当前页可能超出末页；页码变化经 OnQueuePageChanged 自动重切）
            if (QueuePage > QueueTotalPages)
            {
                QueuePage = QueueTotalPages;
            }

            ShowQueuePage(QueuePage);
            OnPropertyChanged(nameof(HasQueueItems));
        });
    }

    /// <summary>内存切片显示队列指定页（快照已按优先级序）。</summary>
    private void ShowQueuePage(int page)
    {
        QueueItems = new ObservableCollection<QueueTaskItem>(
            _allQueueItems.Skip((page - 1) * QueuePageSize).Take(QueuePageSize));
    }

    /// <summary>队列回到首页（已在第 1 页时禁用）。</summary>
    [RelayCommand(CanExecute = nameof(HasQueuePrevPage))]
    private void FirstQueuePage() => QueuePage = 1;

    /// <summary>队列上一页（第 1 页时禁用）。</summary>
    [RelayCommand(CanExecute = nameof(HasQueuePrevPage))]
    private void PrevQueuePage() => QueuePage--;

    /// <summary>队列下一页（末页时禁用）。</summary>
    [RelayCommand(CanExecute = nameof(HasQueueNextPage))]
    private void NextQueuePage() => QueuePage++;

    /// <summary>队列分页脚「跳转」（解析失败忽略不清空，便于修正）。</summary>
    [RelayCommand]
    private void JumpToQueuePage()
    {
        if (!int.TryParse(QueuePageJumpInput?.Trim(), out var page))
        {
            return;
        }

        QueuePageJumpInput = string.Empty;
        QueuePage = CompatMath.Clamp(page, 1, QueueTotalPages);
    }

    /// <summary>手动调整任务优先级：把等待中的生产任务在队列内置顶（引擎同档生效，留痕全流程日志），成功后即时刷新队列。
    /// 参数为行对象而非 TaskId（int）：DataGrid 单元格内命令挂接早于行参数绑定解析，RelayCommand&lt;int&gt;.CanExecute(null)
    /// 为 false 会把按钮永久禁用（MVVM Toolkit 8.x 不再自动重新查询）；行对象为引用类型，挂接时参数为空亦可执行。</summary>
    [RelayCommand]
    private void MoveTaskTop(QueueTaskItem? row)
    {
        if (row is null || !_engine.MoveToTop(row.TaskId))
        {
            return; // 非排队中任务（已执行/已终结）：引擎拒绝，界面刷新后按钮随 CanMoveTop 隐藏
        }

        RefreshQueue();
    }

    /// <summary>删除排队任务：二次确认后仅从队列移除（置已取消留痕，不删除样品档案与数据），成功后即时刷新队列（参数为行对象，原因见 MoveTaskTop）。</summary>
    [RelayCommand]
    private void RemoveQueuedTask(QueueTaskItem? row)
    {
        if (row is null)
        {
            return;
        }

        if (!_dialogs.Confirm("删除排队任务",
                $"确认将任务 {row.TaskIdText}（样品 {row.SampleIdText}）从队列移除？\n仅移除排队任务，不删除样品档案与数据。"))
        {
            return;
        }

        if (!_engine.RemoveQueuedTask(row.TaskId))
        {
            return; // 非排队中任务（已执行/已终结）：引擎拒绝，刷新后按钮随 CanRemove 隐藏
        }

        RefreshQueue();
    }

    // ==================== 样品注册（弹窗） ====================

    /// <summary>打开样品注册弹窗：构建表单 VM（提交委托=注册服务）→ 模态弹窗；注册成功后刷新队列与 KPI。</summary>
    [RelayCommand]
    private void OpenSampleRegister()
    {
        // 提交委托：表单 → 注册表单数据 → 注册服务（校验/查重/入库/自动入队）
        var form = new SampleRegisterFormViewModel(async vm =>
        {
            try
            {
                return await _registration.RegisterAsync(vm.ToForm());
            }
            catch (Exception ex)
            {
                // 注册服务未捕获异常兜底（统一错误链，不静默吞掉）
                _errors.Collect(ErrorCodes.UnhandledException, "样品注册失败", vm.SampleId, ex);
                return "注册失败，请稍后重试";
            }
        });

        // 注册前加载 SCT 样当前可用（空闲）架位 A01–A25 + B01–B32（生产样不绑定架位，编号由系统自动生成）
        form.SctRackPositions = SampleManager.RackDirectory.AvailablePositions(_samples.GetAll());

        if (_dialogs.ShowSampleRegister(form))
        {
            // 注册成功：入库与入队已完成，刷新队列卡与 KPI（StateChanged 亦会触发，此处即时同步）
            RefreshQueue();
            RefreshKpis();
            // 注册即写日志（入队审计），生产日志表同步重载，无需切页才更新
            LoadCommand.Execute(null);

            // 广播样品数据变更：主控台货架示意图与三维货架的库位占用靠此即时同步（示意图另有 30s 定时刷新兜底，三维货架只依赖本事件）
            _sampleDataChanged.NotifySampleDataChanged();
        }
    }

    // ==================== 生产日志跳转样品档案 ====================

    /// <summary>跳转样品档案请求（MainViewModel 订阅后导航到样品档案页；参数=样品编号 + 日志完成时间）。</summary>
    public event Action<string, DateTime>? SampleLocateRequested;

    /// <summary>双击生产日志行：跳转样品档案定位对应样品（编号过滤选中 + 时间就近匹配高亮）。</summary>
    [RelayCommand]
    private void OpenLogSample(OperationLogRowItem? row)
    {
        if (row is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(row.RawSampleId))
        {
            _dialogs.Alert("无法跳转", "该日志行未关联样品编号，无法在样品档案中定位。");
            return;
        }

        if (!DateTime.TryParse(row.RawOperationTime, out var time))
        {
            _dialogs.Alert("无法跳转", "该日志行缺少有效完成时间，无法进行时间匹配。");
            return;
        }

        SampleLocateRequested?.Invoke(row.RawSampleId, time);
    }

    public ProductionMonitorViewModel(ISctOperationLogRepository logs, ISctSampleRepository samples,
        IProductionSampleRepository production, ISctStrategyEngine engine, IWorkflowOrchestrator orchestrator,
        IUiDispatcher ui, IErrorCollector errors, Ui.IDialogService dialogs,
        SampleManager.ISampleRegistrationService registration,
        SampleManager.ISampleDataChangeNotifier sampleDataChanged,
        Workflow.IFlowSettingsStore? flowSettings = null,
        Workflow.IArchiveCounterStore? counter = null)
    {
        _logs = logs;
        _samples = samples;
        _production = production;
        _engine = engine;
        _orchestrator = orchestrator;
        _ui = ui;
        _errors = errors;
        _dialogs = dialogs;
        _registration = registration;
        _sampleDataChanged = sampleDataChanged;
        _flowSettings = flowSettings;
        _counter = counter;
        // 编排器取走任务/状态变化时同步刷新队列卡与 KPI（否则注册后任务瞬间被主循环出队，面板看似"没刷新"）
        _orchestrator.StateChanged += (_, _) =>
        {
            RefreshQueue();
            RefreshKpis();
        };
        // 任务执行链回喂（结果归档/档案更新/检查样插入完成等）→ 生产日志表即时重载（IsLoading 防重入）。
        // 此前本页漏订阅该通知，日志表只在导航进入时加载一次，检查样到期插入完成后不更新
        _sampleDataChanged.SampleDataChanged += () => _ = LoadCommand.ExecuteAsync(null);

        // 归档计数格（6 盒 + 废料滑槽）：条目固定就地更新（不清空集合，防容量输入框失焦）；放置/清空/改容量即时刷新
        foreach (var number in Enumerable.Range(1, Workflow.FlowSettings.ArchiveBoxCount))
        {
            var target = $"{Workflow.ArchiveCounterStore.ArchiveBoxTargetPrefix}{number}";
            ArchiveCounts.Add(new ArchiveCountItem { Target = target, Name = target, CapacityEdited = OnArchiveCapacityEdited });
        }

        ArchiveCounts.Add(new ArchiveCountItem
        {
            Target = Workflow.ArchiveCounterStore.WasteChuteTarget,
            Name = "废料滑槽",
            CapacityEdited = OnArchiveCapacityEdited,
        });
        if (_counter is not null)
        {
            _counter.Changed += () => _ui.Invoke(RefreshArchiveCounts);
        }

        RefreshArchiveCounts();
    }

    // ==================== 归档计数（各归档盒 / 废料滑槽当前盒内数） ====================

    /// <summary>归档计数格（6 个归档盒 + 废料滑槽；数量随放置/清空刷新，满盒标红）。</summary>
    public ObservableCollection<ArchiveCountItem> ArchiveCounts { get; } = new();

    /// <summary>快照刷新期间屏蔽容量输入回调（程序化回填 CapacityInput 不触发写存储，防自激循环）。</summary>
    private bool _suppressCapacityCallback;

    /// <summary>按计数存储快照就地刷新各格数量/容量（Changed 事件与导航进入时调用，须 UI 线程）。</summary>
    private void RefreshArchiveCounts()
    {
        var state = _counter?.Load();
        _suppressCapacityCallback = true;
        foreach (var item in ArchiveCounts)
        {
            var count = 0;
            var capacity = 0;
            if (state is not null)
            {
                state.Counts.TryGetValue(item.Target, out count);
                state.Capacities.TryGetValue(item.Target, out capacity);
            }

            item.Count = count;
            item.Capacity = capacity;
            item.CapacityInput = capacity == 0
                ? string.Empty
                : capacity.ToString(CultureInfo.InvariantCulture);
        }

        _suppressCapacityCallback = false;
    }

    /// <summary>容量输入提交（LostFocus）：空 = 不限；非负整数写回存储；非法值提示并留待下次快照回退。</summary>
    private void OnArchiveCapacityEdited(ArchiveCountItem item, string? text)
    {
        if (_counter is null || _suppressCapacityCallback)
        {
            return;
        }

        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            _counter.SetCapacity(item.Target, 0);
            return;
        }

        if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var capacity))
        {
            _dialogs.Alert("容量无效", $"{item.Name} 的容量须为非负整数（留空 = 不限），当前输入「{trimmed}」无效。");
            return;
        }

        _counter.SetCapacity(item.Target, capacity);
    }

    /// <summary>清空某个归档盒/废料位的计数（人工取走盒内样品后点击；确认后归 0，不可恢复）。</summary>
    [RelayCommand]
    private void ClearArchiveCount(string? target)
    {
        if (_counter is null || string.IsNullOrWhiteSpace(target) || !Workflow.ArchiveCounterStore.IsValidTarget(target))
        {
            return;
        }

        var name = ArchiveCounts.FirstOrDefault(i => i.Target == target)?.Name ?? target;
        if (!_dialogs.Confirm("已清空确认", $"确认{name}内的样品已全部取走？\n确认后计数归 0（不可恢复）。"))
        {
            return;
        }

        _counter.Clear(target);
    }

    /// <summary>导航进入时加载（导航路径为 fire-and-forget；测试可 await LoadCommand.ExecuteAsync 保证确定性）。</summary>
    public void OnNavigatedTo()
    {
        RefreshQueue();
        RefreshKpis();
        RefreshArchiveCounts();
        LoadCommand.Execute(null);
        StartKpiTimer();
    }
    /// <summary>分页大小（运行日志表每页行数）。</summary>
    public const int PageSize = 10;

    /// <summary>日志分表键：生产样分析日志（默认）。</summary>
    public const string LogTabProduction = "Production";

    /// <summary>日志分表键：SCT 操作日志（独立表格，不与生产样混合）。</summary>
    public const string LogTabSct = "Sct";

    /// <summary>生产样判定筛选键：全部 / 合格 / 不合格。</summary>
    public const string GradingFilterAll = "All";
    public const string GradingFilterPass = OperationLogRowItem.GradingPass;
    public const string GradingFilterFail = OperationLogRowItem.GradingFail;

    /// <summary>SampleID → 样品类型键映射（类型筛选与分表归类用；SCT 三类取自 SCT_Sample，生产样取自 Production_Sample）。</summary>
    private Dictionary<string, string> _sampleTypeMap = new();

    /// <summary>全量日志（已按操作时间倒序；分表切换、筛选与翻页均做内存切片）。</summary>
    private List<OperationLogRowItem> _allLogs = new();

    /// <summary>当前激活的日志分表（Production=生产样日志；Sct=SCT 操作日志）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProductionLogTab))]
    [NotifyPropertyChangedFor(nameof(IsSctLogTab))]
    [NotifyPropertyChangedFor(nameof(EmptyLogHint))]
    private string _activeLogTab = LogTabProduction;

    public bool IsProductionLogTab => ActiveLogTab == LogTabProduction;

    public bool IsSctLogTab => ActiveLogTab == LogTabSct;

    /// <summary>当前分表无数据时的空态说明。</summary>
    public string EmptyLogHint => IsProductionLogTab
        ? "所选日期暂无生产样分析日志记录"
        : "所选日期暂无 SCT 操作日志记录";

    /// <summary>所选日期内生产样日志总条数（展示于分表切换按钮）。</summary>
    [ObservableProperty]
    private int _productionLogCount;

    /// <summary>所选日期内 SCT 操作日志总条数（展示于分表切换按钮）。</summary>
    [ObservableProperty]
    private int _sctLogCount;

    /// <summary>筛选日期（默认今天；变化后回到第 1 页重切）。</summary>
    [ObservableProperty]
    private DateTime? _selectedDate = DateTime.Today;

    /// <summary>当前页码（从 1 起）。变化由翻页命令驱动。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageDisplay))]
    [NotifyPropertyChangedFor(nameof(HasPrevPage))]
    [NotifyPropertyChangedFor(nameof(HasNextPage))]
    [NotifyCanExecuteChangedFor(nameof(FirstPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrevPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _currentPage = 1;

    /// <summary>筛选后总页数（至少 1 页）。变化时刷新翻页命令的 CanExecute。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageDisplay))]
    [NotifyPropertyChangedFor(nameof(HasPrevPage))]
    [NotifyPropertyChangedFor(nameof(HasNextPage))]
    [NotifyCanExecuteChangedFor(nameof(FirstPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrevPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _totalPages = 1;

    /// <summary>筛选后总条数（分页栏"共 N 条"）。</summary>
    [ObservableProperty]
    private int _totalCount;

    /// <summary>分页栏显示文本："第 X / Y 页"。</summary>
    public string PageDisplay => $"第 {CurrentPage} / {TotalPages} 页";

    public bool HasPrevPage => CurrentPage > 1;

    public bool HasNextPage => CurrentPage < TotalPages;

    [ObservableProperty]
    private ObservableCollection<OperationLogRowItem> _logRows = new();

    /// <summary>是否存在日志记录（控制占位说明与表格的可见性）。</summary>
    [ObservableProperty]
    private bool _hasLogs;

    /// <summary>正在加载标记（防重复加载）。</summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>SCT 操作日志表的样品类型筛选键（All/SettingUp/Control/TypeStd；变化后回第 1 页重切）。</summary>
    [ObservableProperty]
    private string _filterKey = "All";

    /// <summary>生产样日志表的判定结果筛选键（All/Pass/Fail；变化后回第 1 页重切）。</summary>
    [ObservableProperty]
    private string _gradingFilterKey = GradingFilterAll;

    /// <summary>切换日志分表（生产样日志 / SCT 操作日志）。</summary>
    [RelayCommand]
    private void SetLogTab(string? tab)
    {
        ActiveLogTab = tab == LogTabSct ? LogTabSct : LogTabProduction;
    }

    /// <summary>切换生产样日志的判定结果筛选（全部 / 合格 / 不合格）。</summary>
    [RelayCommand]
    private void SetGradingFilter(string? key)
    {
        GradingFilterKey = key ?? GradingFilterAll;
    }

    /// <summary>SCT 日志类型筛选按钮命令（参数为类型键）。</summary>
    [RelayCommand]
    private void SetFilter(string key)
    {
        FilterKey = key;
    }

    /// <summary>分表切换：回第 1 页重切（内存过滤，不重查库）。</summary>
    partial void OnActiveLogTabChanged(string value) => RefreshLogView(resetPage: true);

    /// <summary>日期变化：回第 1 页重切（内存过滤，同步更新两表当日计数）。</summary>
    partial void OnSelectedDateChanged(DateTime? value) => RefreshLogView(resetPage: true);

    /// <summary>SCT 类型筛选变化：回第 1 页重切。</summary>
    partial void OnFilterKeyChanged(string value) => RefreshLogView(resetPage: true);

    /// <summary>生产样判定筛选变化：回第 1 页重切。</summary>
    partial void OnGradingFilterKeyChanged(string value) => RefreshLogView(resetPage: true);

    /// <summary>加载全量日志、关联生产样分析结果与超标元素并按当前分表与页码切片（I/O 在后台线程）。</summary>
    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        try
        {
            var (rows, sampleTypeMap) = await Task.Run(() =>
            {
                var samples = _samples.GetAll();
                var productions = _production.GetAll();
                var allResults = _production.GetAllResults();
                var rawLogs = _logs.GetAll();

                var alloyMap = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                var typeMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var s in samples)
                {
                    typeMap[s.SampleId] = s.SampleType;
                    alloyMap[s.SampleId] = s.AlloyType;
                }

                foreach (var p in productions)
                {
                    typeMap[p.SampleId] = SampleType.Production;
                    alloyMap[p.SampleId] = p.AlloyType;
                }

                var resultsBySample = new Dictionary<string, List<AnalysisResult>>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in allResults)
                {
                    if (!resultsBySample.TryGetValue(r.SampleId, out var list))
                    {
                        list = new List<AnalysisResult>();
                        resultsBySample[r.SampleId] = list;
                    }
                    list.Add(r);
                }

                // 仅对不合格生产样结果计算超标元素并按 ResultId 缓存，避免数万条 SCT 历史日志产生额外计算开销
                var exceededCache = new Dictionary<long, IReadOnlyList<Correction.StandardGradeLookup.ExceededElementDetail>>();
                var mapped = rawLogs
                    .Select(l => MapLogRow(l, alloyMap, typeMap, resultsBySample, exceededCache))
                    .ToList();
                return (mapped, typeMap);
            });

            _allLogs = rows;
            _sampleTypeMap = sampleTypeMap;

            _ui.Invoke(() => RefreshLogView(resetPage: false));
        }
        catch (Exception ex)
        {
            // 加载失败经统一错误链上报（未捕获异常兜底码），不静默吞掉
            _errors.Collect(ErrorCodes.UnhandledException, "运行日志加载失败", null, ex);
        }
        finally
        {
            _ui.Invoke(() => IsLoading = false);
        }
    }

    /// <summary>按日期统计两分表当日条数，并刷新当前激活分表的分页切片。</summary>
    private void RefreshLogView(bool resetPage)
    {
        var dateLogs = LogsBySelectedDate();
        ProductionLogCount = dateLogs.Count(l => l.IsProductionLog);
        SctLogCount = dateLogs.Count(l => !l.IsProductionLog);

        var filtered = FilteredLogs(dateLogs);
        TotalCount = filtered.Count;
        TotalPages = Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));
        if (resetPage)
        {
            CurrentPage = 1;
        }
        else if (CurrentPage > TotalPages)
        {
            CurrentPage = TotalPages;
        }

        ShowPage(CurrentPage, filtered);
        HasLogs = TotalCount > 0;
    }

    /// <summary>按所选日期过滤全量日志（SelectedDate 为空时不过滤日期）。</summary>
    private List<OperationLogRowItem> LogsBySelectedDate()
    {
        var date = SelectedDate?.Date;
        if (date is null)
        {
            return _allLogs;
        }

        return _allLogs
            .Where(l => DateTime.TryParse(l.RawOperationTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                        && t.Date == date.Value)
            .ToList();
    }

    /// <summary>按当前激活分表（生产样 / SCT）与专属筛选条件过滤当日日志。</summary>
    private List<OperationLogRowItem> FilteredLogs(IReadOnlyList<OperationLogRowItem>? dateLogs = null)
    {
        var source = dateLogs ?? LogsBySelectedDate();
        if (IsProductionLogTab)
        {
            var prodRows = source.Where(l => l.IsProductionLog);
            if (GradingFilterKey != GradingFilterAll)
            {
                prodRows = prodRows.Where(l => l.GradingStatus == GradingFilterKey);
            }
            return prodRows.ToList();
        }

        var sctRows = source.Where(l => !l.IsProductionLog);
        if (FilterKey != "All")
        {
            sctRows = sctRows.Where(l => _sampleTypeMap.TryGetValue(l.RawSampleId, out var type) && type == FilterKey);
        }
        return sctRows.ToList();
    }

    /// <summary>内存切片显示指定页（FilteredLogs 已时间倒序）。</summary>
    private void ShowPage(int page, List<OperationLogRowItem>? prefiltered = null)
    {
        var rows = (prefiltered ?? FilteredLogs())
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToList();
        LogRows = new ObservableCollection<OperationLogRowItem>(rows);
    }

    /// <summary>回首页（已在第 1 页时禁用）。</summary>
    [RelayCommand(CanExecute = nameof(HasPrevPage))]
    private async Task FirstPage()
    {
        await GoToPageAsync(1);
    }

    /// <summary>上一页（第 1 页时禁用）。</summary>
    [RelayCommand(CanExecute = nameof(HasPrevPage))]
    private async Task PrevPage()
    {
        await GoToPageAsync(CurrentPage - 1);
    }

    /// <summary>下一页（末页时禁用）。</summary>
    [RelayCommand(CanExecute = nameof(HasNextPage))]
    private async Task NextPage()
    {
        await GoToPageAsync(CurrentPage + 1);
    }

    private async Task GoToPageAsync(int page)
    {
        CurrentPage = CompatMath.Clamp(page, 1, TotalPages);
        ShowPage(CurrentPage);
        await Task.CompletedTask;
    }

    /// <summary>分页脚页码输入框（跳页用；解析失败忽略不清空，便于修正）。</summary>
    [ObservableProperty]
    private string _pageJumpInput = string.Empty;

    /// <summary>页脚「跳转」：内存切片分页可直接定位任意页。</summary>
    [RelayCommand]
    private async Task JumpToPageAsync()
    {
        if (!int.TryParse(PageJumpInput?.Trim(), out var page))
        {
            return;
        }

        PageJumpInput = string.Empty;
        await GoToPageAsync(CompatMath.Clamp(page, 1, TotalPages));
    }

    /// <summary>日志行映射（分表归类、操作类型/结果状态中文映射，以及生产样分析判定与超标元素组装）。</summary>
    private static OperationLogRowItem MapLogRow(
        SctOperationLog l,
        IReadOnlyDictionary<string, string?> alloyMap,
        IReadOnlyDictionary<string, string> sampleTypeMap,
        IReadOnlyDictionary<string, List<AnalysisResult>> resultsBySample,
        Dictionary<long, IReadOnlyList<Correction.StandardGradeLookup.ExceededElementDetail>> exceededCache)
    {
        var time = DateTime.TryParse(l.OperationTime, out var t) ? t : DateTime.MinValue;
        var alloy = l.SampleId is not null && alloyMap.TryGetValue(l.SampleId, out var a) ? a : null;
        var isProductionSample = l.SampleId is not null
            && sampleTypeMap.TryGetValue(l.SampleId, out var sampleType)
            && sampleType == SampleType.Production;
        var isProductionLog = isProductionSample
            || l.OperationType is SctTaskType.Production or SctTaskType.Grading;

        var gradingStatus = OperationLogRowItem.GradingNone;
        var gradingText = "—";
        string? exceededText = null;
        string? gradingToolTip = null;

        if (isProductionLog
            && l.ResultStatus != AnalysisResultStatus.Fail
            && l.SampleId is not null
            && resultsBySample.TryGetValue(l.SampleId, out var candidates)
            && candidates.Count > 0)
        {
            var matched = MatchAnalysisResult(candidates, time);
            var effectiveAlloy = string.IsNullOrWhiteSpace(matched.GradedAlloy) ? alloy : matched.GradedAlloy;
            if (matched.IsPass)
            {
                gradingStatus = OperationLogRowItem.GradingPass;
                if (!string.IsNullOrWhiteSpace(matched.GradedAlloy))
                {
                    var shortGrade = matched.GradedAlloy.StartsWith($"{Correction.CompositionStandards.RawAluminumAlloyPrefix}-", StringComparison.Ordinal)
                        ? matched.GradedAlloy[(Correction.CompositionStandards.RawAluminumAlloyPrefix.Length + 1)..]
                        : matched.GradedAlloy;
                    gradingText = $"✓ {shortGrade}";
                    gradingToolTip = $"纯铝自动定级为 {shortGrade}（GB/T 1196-2023）";
                }
                else
                {
                    gradingText = "✓ 合格";
                    gradingToolTip = "全部检测元素符合牌号标准限值";
                }
            }
            else
            {
                gradingStatus = OperationLogRowItem.GradingFail;
                gradingText = "✖ 不合格";
                if (!exceededCache.TryGetValue(matched.ResultId, out var exceeded))
                {
                    exceeded = Correction.StandardGradeLookup.EvaluateExceededElements(matched, effectiveAlloy);
                    exceededCache[matched.ResultId] = exceeded;
                }

                if (exceeded.Count > 0)
                {
                    exceededText = string.Join("、", exceeded.Select(e => e.Element));
                    gradingToolTip = "超标元素明细：\n" + string.Join("\n", exceeded.Select(e => $"• {e.Summary}"));
                }
                else
                {
                    gradingToolTip = "判定不合格（详见样品档案分析结果）";
                }
            }
        }

        return new OperationLogRowItem
        {
            LogId = l.LogId,
            SampleIdText = l.SampleId ?? "—",
            RawSampleId = l.SampleId ?? string.Empty,
            OperationTypeText = l.OperationType switch
            {
                "Standardization" => "标准化",
                "ControlCheck" => "控制检查",
                "HeightMeasure" => "测高",
                "TypeStandardize" => "类型标准化",
                SctTaskType.Production => "生产分析",
                SctTaskType.Grading => "自动判级",
                SctTaskType.Archive => "归档",
                _ => l.OperationType,
            },
            AlloyTypeText = !string.IsNullOrWhiteSpace(alloy) ? alloy : "—",
            TriggerReasonText = l.TriggerReason ?? "—",
            StartTimeText = DateTime.TryParse(l.StartTime, out var st) ? st.ToString("yyyy-MM-dd HH:mm:ss") : "—",
            OperationTimeText = time.ToString("yyyy-MM-dd HH:mm:ss"),
            ResultStatusText = l.ResultStatus switch
            {
                AnalysisResultStatus.Success => "● 成功",
                AnalysisResultStatus.Warning => "▲ 预警",
                AnalysisResultStatus.Fail => "✖ 失败",
                _ => l.ResultStatus,
            },
            RawResultStatus = l.ResultStatus,
            RawOperationTime = l.OperationTime,
            IsProductionLog = isProductionLog,
            GradingStatus = gradingStatus,
            GradingText = gradingText,
            ExceededElementsText = exceededText,
            GradingToolTipText = gradingToolTip,
        };
    }

    /// <summary>同一样品存在多次分析结果时，按与日志完成时间最接近匹配（默认最新一条）。</summary>
    private static AnalysisResult MatchAnalysisResult(List<AnalysisResult> candidates, DateTime logTime)
    {
        if (candidates.Count == 1 || logTime == DateTime.MinValue)
        {
            return candidates[0];
        }

        var best = candidates[0];
        var bestDiff = long.MaxValue;
        foreach (var r in candidates)
        {
            if (r.OperationTime is not { } rt)
            {
                continue;
            }

            var diff = Math.Abs((rt - logTime).Ticks);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = r;
            }
        }
        return best;
    }

}
