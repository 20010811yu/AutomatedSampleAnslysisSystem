using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.SctStrategy;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 主控台 ViewModel：报警面板 + 全流程运行日志 + 货架示意 + 激光打标面板（只读）+ GNR 光谱仪（静态占位）。
/// 数据源：ErrorCollector 内存报警表 / SystemLogCollector 全流程日志 / SCT 样档案架位（货架A+货架B）；
/// 刷新走 30 秒 PeriodicTimer（模式同生产监控 KPI），I/O 在后台线程、结果经 IUiDispatcher 回 UI（开发规范第 4 节）。
/// </summary>
public sealed partial class ConsoleViewModel : ObservableObject, IPageLifecycle
{
    /// <summary>面板定时刷新周期（报警/日志/货架共用一轮）。</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

    /// <summary>货架A 示意规格（5 行 × 5 列；行标识 1–5，架位码 A01–A25 行优先连续编号）。</summary>
    public const int RackRowsCount = 5;
    public const int RackColumnsCount = 5;
    private static readonly string[] RackRowLabels = { "1", "2", "3", "4", "5" };

    /// <summary>货架B 示意规格（8 行 × 4 列；行标识 1–8，架位码 B01–B32 行优先连续编号）。</summary>
    public const int RackBRowsCount = 8;
    public const int RackBColumnsCount = 4;
    /// <summary>货架B 行标签（行首架位序号 1–8）。</summary>
    private static readonly string[] RackBRowLabels = { "1", "2", "3", "4", "5", "6", "7", "8" };

    private readonly IErrorCollector _errors;
    private readonly ISystemLogCollector _systemLog;
    private readonly ISctSampleRepository _samples;
    private readonly IProductionSampleRepository _production;
    private readonly ISctPolicyStore _policyStore;
    private readonly IUiDispatcher _ui;
    private readonly ISampleDataChangeNotifier _sampleDataChanged;
    private readonly LaserMarkingViewModel _laserMarking;
    private readonly RobotAnimationViewModel _robotAnimation;

    private PeriodicTimer? _refreshTimer;

    public ConsoleViewModel(IErrorCollector errors, ISystemLogCollector systemLog,
        ISctSampleRepository samples, IProductionSampleRepository production,
        ISctPolicyStore policyStore, IUiDispatcher ui, LaserMarkingViewModel laserMarking,
        RobotAnimationViewModel robotAnimation,
        IWorkflowOrchestrator orchestrator, ISampleDataChangeNotifier sampleDataChanged)
    {
        _errors = errors;
        _systemLog = systemLog;
        _samples = samples;
        _production = production;
        _policyStore = policyStore;
        _ui = ui;
        _sampleDataChanged = sampleDataChanged;
        _laserMarking = laserMarking;
        _robotAnimation = robotAnimation;
        Laser = laserMarking;
        Robot = robotAnimation;
        // 日志写入即时刷新（事件驱动；Log 可能在任意线程，经 IUiDispatcher 切回 UI 线程）
        systemLog.EntryLogged += () => _ui.Invoke(RefreshSystemLogs);
        // 报警产生即时刷新报警面板（掉线等报警不再滞后 30 秒定时刷新；Collect 可能在任意线程）
        errors.AlarmRaised += () => _ui.Invoke(RefreshAlarms);
        // 当前任务卡与任务队列执行中任务绑定：编排器状态变化（出队/阶段推进/完成）即时刷新
        orchestrator.StateChanged += (_, e) => _ui.Invoke(() => RefreshCurrentTask(e.Snapshot));
        // 样品档案变更（含 SCT 页人工启停用）即时刷新货架，不再等 30 秒定时兜底（事件可能在任意线程）
        sampleDataChanged.SampleDataChanged += () => _ = Task.Run(RefreshRack);
        RefreshCurrentTask(orchestrator.Snapshot);
    }

    // ==================== 当前任务卡（与任务队列执行中任务绑定，标题用样品编号） ====================

    /// <summary>当前任务卡标题（执行中：样品编号+任务类型；空闲：空闲文案）。</summary>
    [ObservableProperty]
    private string _currentTaskTitle = "当前任务：空闲";

    /// <summary>当前任务状态徽章文本（执行中=阶段中文名；空闲=空闲）。</summary>
    [ObservableProperty]
    private string _currentTaskBadgeText = "● 空闲";

    /// <summary>是否执行中（驱动徽章绿/灰配色切换）。</summary>
    [ObservableProperty]
    private bool _currentTaskRunning;

    /// <summary>当前任务详情（样品名称/合金 + 阶段；空闲时提示文案）。</summary>
    [ObservableProperty]
    private string _currentTaskDesc = "暂无执行中的任务，等待任务队列出队";

    /// <summary>按编排器快照刷新当前任务卡（快照即任务队列中唯一 Status=Running 的任务）。</summary>
    private void RefreshCurrentTask(WorkflowSnapshot snapshot)
    {
        if (!snapshot.IsRunning || snapshot.CurrentSampleId is null)
        {
            CurrentTaskTitle = "当前任务：空闲";
            CurrentTaskBadgeText = "● 空闲";
            CurrentTaskRunning = false;
            CurrentTaskDesc = "暂无执行中的任务，等待任务队列出队";
            return;
        }

        var typeText = snapshot.CurrentTaskType switch
        {
            SctTaskType.Standardize => "标准化",
            SctTaskType.ControlCheck => "控制检查",
            SctTaskType.TypeStandardize => "类型标准化",
            SctTaskType.HeightMeasure => "测高",
            SctTaskType.Production => "生产样分析",
            SctTaskType.Archive => "归档",
            var t => t,
        };
        var stateText = TaskStateText(snapshot.TaskState);

        // 标题用样品编号（不用队列任务序号）；样品档案补合金（生产样优先，SCT 样兜底）
        var sampleId = snapshot.CurrentSampleId;
        var p = _production.GetAll().FirstOrDefault(x => x.SampleId == sampleId);
        var s = p is null ? _samples.GetAll().FirstOrDefault(x => x.SampleId == sampleId) : null;
        var alloy = p?.AlloyType ?? s?.AlloyType;

        CurrentTaskTitle = $"当前任务 {sampleId} {typeText}";
        CurrentTaskBadgeText = $"● {stateText}";
        CurrentTaskRunning = true;
        var desc = $"样品编号 {sampleId}";
        if (!string.IsNullOrWhiteSpace(alloy))
        {
            desc += $"（合金 {alloy}）";
        }

        CurrentTaskDesc = $"{desc}｜阶段：{stateText}";
    }

    /// <summary>任务阶段中文名（WorkflowStates.TaskState 常量映射；未知值原样返回）。</summary>
    private static string TaskStateText(string state) => state switch
    {
        TaskState.Idle => "空闲",
        TaskState.Registered => "已下发",
        TaskState.Preparing => "准备中",
        TaskState.Milling => "铣削中",
        TaskState.Placing => "放置中",
        TaskState.Analyzing => "激发分析中",
        TaskState.Archiving => "归档中",
        TaskState.Completed => "已完成",
        TaskState.Failed => "失败",
        var s => s,
    };

    // ==================== 报警面板 ====================

    /// <summary>未确认报警数（标题右侧实时计数）。</summary>
    public int UnackAlarmCount => _errors.UnacknowledgedCount;

    [ObservableProperty]
    private ObservableCollection<AlarmRowItem> _alarmRows = new();

    /// <summary>是否存在报警（控制占位说明与列表的可见性）。</summary>
    public bool HasAlarms => AlarmRows.Count > 0;

    /// <summary>是否存在日志记录（控制占位说明与列表的可见性）。</summary>
    public bool HasSystemLogs => SystemLogRows.Count > 0;

    /// <summary>确认单条报警（刷新列表与计数）。参数类型须与绑定源 AlarmId（long）一致——
    /// string 参数会在绑定激活时收到 Int64 抛 ArgumentException（UI 线程未处理异常即崩溃）。</summary>
    [RelayCommand]
    private void AckAlarm(long alarmId)
    {
        _errors.Acknowledge(alarmId);
        RefreshAlarms();
    }

    /// <summary>确认全部报警。</summary>
    [RelayCommand]
    private void AckAllAlarms()
    {
        _errors.AcknowledgeAll();
        RefreshAlarms();
    }

    /// <summary>激光打标掉线（9004）条目「重新加载」：一键重新拉起 EzCad2；
    /// 成功后自动确认该条掉线报警（故障已消除，无需人工再确认），失败保留报警由用户处理。参数类型同 AckAlarm（long）。</summary>
    [RelayCommand]
    private async Task ReloadLaserAsync(long alarmId)
    {
        if (_isReloadingLaser)
        {
            return;   // 防重入：重新拉起耗时数秒，期间忽略重复点击
        }

        _isReloadingLaser = true;
        try
        {
            var error = await Laser.RelaunchAsync();
            if (error is null)
            {
                _errors.Acknowledge(alarmId);
            }

            RefreshAlarms();
        }
        finally
        {
            _isReloadingLaser = false;
        }
    }

    /// <summary>激光打标重新加载执行中标志（防重入）。</summary>
    private bool _isReloadingLaser;

    /// <summary>刷新报警列表（调用方须已在 UI 线程；数据源为内存快照，直接同步映射）。</summary>
    private void RefreshAlarms()
    {
        AlarmRows = new ObservableCollection<AlarmRowItem>(_errors.GetAlarms()
            .Select(a => new AlarmRowItem
            {
                AlarmId = a.AlarmId,
                TimeText = a.Time.ToString("yyyy-MM-dd HH:mm:ss"),
                ErrorCodeText = a.ErrorCode.ToString(),
                MessageText = a.Message,
                SampleIdText = string.IsNullOrEmpty(a.SampleId) ? "—" : a.SampleId,
                // 整行文案在 VM 拼接：无样品上下文的报警（如打标机掉线）不追加「（样品 …）」空占位
                DisplayText = $"✖ {a.Time:yyyy-MM-dd HH:mm:ss}  错误码 {a.ErrorCode}  " +
                              (string.IsNullOrEmpty(a.SampleId) ? a.Message : $"{a.Message}（样品 {a.SampleId}）"),
                IsAcknowledged = a.IsAcknowledged,
            }));
        OnPropertyChanged(nameof(HasAlarms));
        OnPropertyChanged(nameof(UnackAlarmCount));
    }

    // ==================== 全流程运行日志 ====================

    [ObservableProperty]
    private ObservableCollection<SystemLogRowItem> _systemLogRows = new();

    /// <summary>刷新全流程日志列表（内存快照，直接同步映射）。</summary>
    private void RefreshSystemLogs()
    {
        SystemLogRows = new ObservableCollection<SystemLogRowItem>(_systemLog.GetEntries()
            .Select(e => new SystemLogRowItem
            {
                TimeText = e.Time.ToString("yyyy-MM-dd HH:mm:ss"),
                CategoryText = e.Category,
                MessageText = e.Message,
                Level = e.Level,
            }));
        OnPropertyChanged(nameof(HasSystemLogs));
    }

    // ==================== 货架示意（5×5） ====================

    /// <summary>货架A 架位总数（示意范围内）。</summary>
    public int RackTotalCount => RackRowsCount * RackColumnsCount;

    /// <summary>超出示意范围的架位占用数（如迁移前遗留的旧编号 C03 等）。</summary>
    public int RackOutOfRangeCount { get; private set; }

    /// <summary>SCT 货架占用数（示意范围内）。</summary>
    public int RackOccupiedCount => RackRows.Sum(r => r.Slots.Count(s => s.IsOccupied));

    [ObservableProperty]
    private ObservableCollection<RackRowItem> _rackRows = new();

    /// <summary>货架B 行（SCT 样在货架B 的占用；与货架A 分卡展示）。</summary>
    [ObservableProperty]
    private ObservableCollection<RackRowItem> _rackBRows = new();

    /// <summary>货架B 占用数（示意范围内）。</summary>
    public int RackBOccupiedCount => RackBRows.Sum(r => r.Slots.Count(s => s.IsOccupied));

    /// <summary>货架B 超出示意范围的架位占用数。</summary>
    public int RackBOutOfRangeCount { get; private set; }

    /// <summary>刷新货架占用（档案查询在后台线程，避免 UI 卡顿；公开供测试确定性刷新）。
        /// SCT 样按架位码分流：A01–A25 画货架A，B01–B32 画货架B，其余旧编号计入货架A 范围外。</summary>
    public void RefreshRack()
    {
        // SCT 样占用：SampleID → (样品号, 库位状态)。
        // Status 优先：过薄禁用=红、需测高=黄，均不受人工停用影响；仅 Status 正常样人工停用才展示橙色。
        var rackAOccupancy = new Dictionary<string, (string SampleId, string State, string StateText)>();
        var rackBOccupancy = new Dictionary<string, (string SampleId, string State, string StateText)>();
        var rackACodes = new HashSet<string>(SampleManager.RackDirectory.RackAPositions);
        var rackBCodes = new HashSet<string>(SampleManager.RackDirectory.RackBPositions);
        foreach (var s in _samples.GetAll())
        {
            if (string.IsNullOrEmpty(s.RackPosition))
            {
                continue;
            }

            var (state, text) = RackSlotItem.StateFor(s);
            var target = rackBCodes.Contains(s.RackPosition) ? rackBOccupancy : rackAOccupancy;
            target.TryAdd(s.RackPosition, (s.SampleId, state, text));
        }

        var sctRows = BuildRackRows(rackAOccupancy, RackRowLabels, RackColumnsCount, (label, col) => $"A{((int.Parse(label) - 1) * RackColumnsCount + col):00}", out var sctOutOfRange);
        var rackBRows = BuildRackRows(rackBOccupancy, RackBRowLabels, RackBColumnsCount, (label, col) => $"B{((int.Parse(label) - 1) * RackBColumnsCount + col):00}", out var rackBOutOfRange);

        _ui.Invoke(() =>
        {
            RackRows = new ObservableCollection<RackRowItem>(sctRows);
            RackOutOfRangeCount = sctOutOfRange;
            RackBRows = new ObservableCollection<RackRowItem>(rackBRows);
            RackBOutOfRangeCount = rackBOutOfRange;
            OnPropertyChanged(nameof(RackOccupiedCount));
            OnPropertyChanged(nameof(RackTotalCount));
            OnPropertyChanged(nameof(RackOutOfRangeCount));
            OnPropertyChanged(nameof(RackBOccupiedCount));
            OnPropertyChanged(nameof(RackBOutOfRangeCount));
        });
    }

    /// <summary>按行标签+列数生成货架行（占用表剩余条目即示意范围外架位数）。
    /// rowLabels 为行标签（数字行号 1 起始）；codeOf 由行标签+列号生成架位码
    /// （货架A A01–A25，货架B B01–B32，均行优先连续编号，互不占用）。</summary>
    private List<RackRowItem> BuildRackRows(
        Dictionary<string, (string SampleId, string State, string StateText)> occupancy,
        string[] rowLabels,
        int columnCount,
        Func<string, int, string> codeOf,
        out int outOfRangeCount)
    {
        var rows = new List<RackRowItem>();
        foreach (var rowLabel in rowLabels)
        {
            var slots = new List<RackSlotItem>();
            for (var col = 1; col <= columnCount; col++)
            {
                var code = codeOf(rowLabel, col);
                slots.Add(occupancy.Remove(code, out var slot)
                    ? new RackSlotItem
                    {
                        PositionCode = code,
                        SampleIdText = slot.SampleId,
                        IsOccupied = true,
                        SlotState = slot.State,
                        StateText = slot.StateText,
                        ToolTipText = $"{slot.SampleId}（{slot.StateText}）",
                    }
                    : new RackSlotItem { PositionCode = code, SampleIdText = string.Empty, IsOccupied = false, SlotState = RackSlotItem.StateEmpty, StateText = "空位" });
            }
            rows.Add(new RackRowItem { RowLabel = rowLabel, Slots = slots });
        }
        outOfRangeCount = occupancy.Count;   // 剩余即示意范围外的架位
        return rows;
    }

    // ==================== 激光打标面板（完整功能：方式切换/内容编辑/重新加载，原独立页面能力并入） ====================

    /// <summary>激光打标 ViewModel（DI 单例；面板直接绑定其属性与命令，编辑/切换即时生效）。</summary>
    public LaserMarkingViewModel Laser { get; }

    /// <summary>机器人三维监控 ViewModel（DI 单例；三维卡绑定关节角/动作文案/点位按钮命令）。</summary>
    public RobotAnimationViewModel Robot { get; }

    /// <summary>点击货架示意图库位：有样品时驱动三维监控机器人夹爪前往该库位取出样品（已持有该样品时为放回；空位不响应）。</summary>
    [RelayCommand]
    private async Task GraspSlot(RackSlotItem? slot)
    {
        if (slot is null || !slot.IsOccupied)
        {
            return;
        }

        await _robotAnimation.GraspSlotAsync(slot.PositionCode, slot.SampleIdText);
    }

    // ==================== 生命周期与定时刷新 ====================

    /// <summary>启动定时刷新循环（重复导航防重启；取消/异常静默收尾——宿主关闭路径）。</summary>
    private void StartRefreshTimer()
    {
        if (_refreshTimer is not null)
        {
            return;
        }

        _refreshTimer = new PeriodicTimer(RefreshInterval);
        _ = RunRefreshTimerAsync(_refreshTimer);
    }

    private async Task RunRefreshTimerAsync(PeriodicTimer timer)
    {
        try
        {
            while (await timer.WaitForNextTickAsync())
            {
                RefreshAll();
            }
        }
        catch (OperationCanceledException)
        {
            // 宿主关闭取消定时器，属正常关闭路径
        }
    }

    /// <summary>刷新全部面板数据（须在 UI 线程调用：内存快照同步映射 + 货架后台查询）。</summary>
    private void RefreshAll()
    {
        RefreshAlarms();
        RefreshSystemLogs();
        RefreshPolicySummary();
        _ = Task.Run(RefreshRack);
    }

    /// <summary>导航进入时刷新一轮并启动定时器（打标内容随导航重载，保持与文件一致）。</summary>
    public void OnNavigatedTo()
    {
        RefreshAll();
        _laserMarking.OnNavigatedTo();
        _robotAnimation.OnNavigatedTo();
        StartRefreshTimer();
    }

    // ==================== SCT 当前策略摘要（当前任务卡底部展示） ====================

    /// <summary>检查样选择规则文案（最少使用优先/轮询，含多块轮换开关）。</summary>
    [ObservableProperty]
    private string _settingRuleText = string.Empty;

    /// <summary>检查样插入模式文案（按数量/按时间，带具体间隔值）。</summary>
    [ObservableProperty]
    private string _controlInsertText = string.Empty;

    /// <summary>超差重测上限文案。</summary>
    [ObservableProperty]
    private string _recheckLimitText = string.Empty;

    /// <summary>
    /// 刷新 SCT 当前策略摘要（JSON 配置 Load 同步读取，文件小、直接在 UI 线程执行）。
    /// 定时刷新兜底：SCT 管理页保存策略后主控台 30 秒内自动更新。
    /// </summary>
    private void RefreshPolicySummary()
    {
        var policy = _policyStore.Load();
        // 选样规则（SettingSampleSelectionMode 常量键 → 中文；轮换启用时追加说明）
        var rule = policy.SettingSampleSelectionMode == SettingSampleSelectionMode.RoundRobin
            ? "轮询"
            : "最少使用优先";
        SettingRuleText = policy.ControlRotationEnabled
            ? $"选样规则：{rule} · 多块轮换"
            : $"选样规则：{rule}";
        // 插入模式（带具体间隔值）
        ControlInsertText = policy.ControlInsertMode == ControlInsertMode.ByTime
            ? $"检查样插入：每 {policy.ControlInsertMinutes} 分钟 1 次"
            : $"检查样插入：每 {policy.ControlInsertCount} 个生产样 1 次";
        RecheckLimitText = $"超差重测：上限 {policy.ControlRecheckMaxCount} 次";
    }
}
