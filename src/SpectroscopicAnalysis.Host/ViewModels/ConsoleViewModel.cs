using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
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

/// <summary>归档计数格展示模型（主控台「归档计数」子卡，来源计数存储快照；数量/容量就地更新不重建，容量输入框 LostFocus 提交）。</summary>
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
/// 主控台 ViewModel：机器人三维监控卡（货架A/B 示意 + GNR 光谱仪占位 + 激光打标 + 归档计数）+ 报警面板 + 全流程运行日志。
/// 数据源：ErrorCollector 内存报警表 / SystemLogCollector 全流程日志 / SCT 样档案架位 / ArchiveCounterStore 计数存储；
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
    private readonly Workflow.IFlowSettingsStore? _flowSettings;
    private readonly Ui.IDialogService? _dialogs;
    private readonly Workflow.IArchiveCounterStore? _archiveCounter;

    private PeriodicTimer? _refreshTimer;

    public ConsoleViewModel(IErrorCollector errors, ISystemLogCollector systemLog,
        ISctSampleRepository samples, IProductionSampleRepository production,
        ISctPolicyStore policyStore, IUiDispatcher ui, LaserMarkingViewModel laserMarking,
        RobotAnimationViewModel robotAnimation,
        IWorkflowOrchestrator orchestrator, ISampleDataChangeNotifier sampleDataChanged,
        Workflow.IFlowSettingsStore? flowSettings = null, Ui.IDialogService? dialogs = null,
        Workflow.IArchiveCounterStore? archiveCounter = null,
        DeviceInterface.Gnr.IGnrSpectrometerStatus? spectrometerStatus = null)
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
        _flowSettings = flowSettings;
        _dialogs = dialogs;
        _archiveCounter = archiveCounter;
        Laser = laserMarking;
        Robot = robotAnimation;
        // 日志写入即时刷新（事件驱动；Log 可能在任意线程，经 IUiDispatcher 切回 UI 线程）
        systemLog.EntryLogged += () => _ui.Invoke(RefreshSystemLogs);
        // 报警产生即时刷新报警面板（掉线等报警不再滞后 30 秒定时刷新；Collect 可能在任意线程）
        errors.AlarmRaised += () => _ui.Invoke(RefreshAlarms);
        // 当前任务卡与任务队列执行中任务绑定：编排器状态变化（出队/阶段推进/完成）即时刷新
        orchestrator.StateChanged += (_, e) => _ui.Invoke(() => RefreshCurrentTask(e.Snapshot));
        // GNR 光谱仪状态（三维监控卡右栏 GNR 卡）：初始取心跳最近应答；
        // 翻转/应答事件在心跳后台线程触发，经 IUiDispatcher 切回 UI 线程
        if (spectrometerStatus is not null)
        {
            SpectrometerOnline = spectrometerStatus.IsOnline;
            ApplyGnrStatus(spectrometerStatus.LastStatus);
            spectrometerStatus.OnlineStateChanged += (_, e) => _ui.Invoke(() => SpectrometerOnline = e.IsOnline);
            spectrometerStatus.StatusReceived += (_, e) => _ui.Invoke(() => ApplyGnrStatus(e.Response));
        }
        // 样品档案变更（含 SCT 页人工启停用）即时刷新货架，不再等 30 秒定时兜底（事件可能在任意线程）
        sampleDataChanged.SampleDataChanged += () => _ = Task.Run(RefreshRack);
        RefreshCurrentTask(orchestrator.Snapshot);
        LoadFlowSettings();

        // 归档计数格（6 盒 + 废料滑槽；原生产监控模块并入）：条目固定就地更新（不清空集合，防容量输入框失焦），
        // 放置/清空/改容量经 Changed 事件即时刷新（可能在非 UI 线程，经 IUiDispatcher 切回）
        foreach (var number in Enumerable.Range(1, Workflow.FlowSettings.ArchiveBoxCount))
        {
            var target = $"{Workflow.ArchiveCounterStore.ArchiveBoxTargetPrefix}{number}";
            ArchiveCounts.Add(new ArchiveCountItem { Target = target, Name = target, CapacityEdited = OnArchiveCapacityEdited });
        }

        var wasteChute = new ArchiveCountItem
        {
            Target = Workflow.ArchiveCounterStore.WasteChuteTarget,
            Name = Workflow.ArchiveCounterStore.WasteChuteTarget,
            CapacityEdited = OnArchiveCapacityEdited,
        };
        ArchiveCounts.Add(wasteChute);
        ArchiveBoxes = ArchiveCounts.Take(Workflow.FlowSettings.ArchiveBoxCount).ToList();
        WasteChute = wasteChute;
        if (_archiveCounter is not null)
        {
            _archiveCounter.Changed += () => _ui.Invoke(RefreshArchiveCounts);
        }

        RefreshArchiveCounts();
    }

    /// <summary>将最近一次 100 命令应答应用到 GNR 卡展示区（null = 尚无应答，保持 — 占位）。</summary>
    private void ApplyGnrStatus(DeviceInterface.Gnr.GnrStatusResponse? response)
    {
        if (response is null)
        {
            return;
        }

        SpectrometerWorkStatus = GnrInstrumentTexts.DescribeStatus(response.Status);
        SpectrometerSampleCode = string.IsNullOrEmpty(response.SampleCode) ? "—" : response.SampleCode;
        SpectrometerSparkProgress = $"{response.SparkCount}/{response.TotalSparks}";
    }

    // ==================== GNR 光谱仪状态（三维监控卡右栏 GNR 卡：100 命令心跳实时联动） ====================

    /// <summary>GNR 光谱仪在线状态（徽标在线/离线数据源；100 命令心跳连续失败达阈值判离线）。</summary>
    [ObservableProperty]
    private bool _spectrometerOnline;

    /// <summary>GNR 仪器工作状态中文描述（最近一次 100 应答 ID_STATUS；尚无应答时 —）。</summary>
    [ObservableProperty]
    private string _spectrometerWorkStatus = "—";

    /// <summary>GNR 当前样品编号（最近一次 100 应答 SAMPLECODE；尚无应答或为空时 —）。</summary>
    [ObservableProperty]
    private string _spectrometerSampleCode = "—";

    /// <summary>GNR 激发进度（最近一次 100 应答 N_SPARK/TOT_SPARK；尚无应答时 —）。</summary>
    [ObservableProperty]
    private string _spectrometerSparkProgress = "—";

    // ==================== 分析流程设置（主控台勾选：保存后对下一个开始分析的任务生效） ====================

    /// <summary>归档盒下拉选项前缀（与 RobotArchivePlanner.Boxes 的「归档盒N」口径一致）。</summary>
    private const string BoxOptionPrefix = "归档盒";

    /// <summary>废料位下拉选项（固定废料滑槽去向）。</summary>
    private const string WasteChuteOption = "废料位";

    /// <summary>加载标记（回填设置时不触发「有未保存的修改」提示）。</summary>
    private bool _loadingFlowSettings;

    /// <summary>生产样流程勾选：测高（任务执行前测一次厚度）。</summary>
    [ObservableProperty]
    private bool _productionFlowHeight;

    /// <summary>生产样流程勾选：铣削（铣床未接入时按预留流程跳过）。</summary>
    [ObservableProperty]
    private bool _productionFlowMilling;

    /// <summary>生产样流程勾选：视觉选点（默认勾选；取消后跳过视觉直接用默认激发位）。</summary>
    [ObservableProperty]
    private bool _productionFlowVision = true;

    /// <summary>生产样流程勾选：激发（默认勾选；取消后不分析，样品保持待分析）。</summary>
    [ObservableProperty]
    private bool _productionFlowSpark = true;

    /// <summary>生产样流程勾选：激光打标（打印指令未接入时占位留痕）。</summary>
    [ObservableProperty]
    private bool _productionFlowMarking;

    /// <summary>生产样流程勾选：归档（分析完成后按判定分流放置）。</summary>
    [ObservableProperty]
    private bool _productionFlowArchive;

    /// <summary>SCT 样流程勾选：测高（与需测高强制前置并存，同一任务只测一次）。</summary>
    [ObservableProperty]
    private bool _sctFlowHeight;

    /// <summary>SCT 样流程勾选：铣削。</summary>
    [ObservableProperty]
    private bool _sctFlowMilling;

    /// <summary>SCT 样流程勾选：视觉选点（默认勾选；取消后跳过视觉直接用默认激发位）。</summary>
    [ObservableProperty]
    private bool _sctFlowVision = true;

    /// <summary>SCT 样流程勾选：激发（默认勾选；取消后跳过激发与系数/次数更新）。</summary>
    [ObservableProperty]
    private bool _sctFlowSpark = true;

    /// <summary>SCT 样流程勾选：激光打标。</summary>
    [ObservableProperty]
    private bool _sctFlowMarking;

    /// <summary>SCT 样流程勾选：归档（仅对厚度低于最小厚度的不合格样生效：废弃并删除档案）。</summary>
    [ObservableProperty]
    private bool _sctFlowArchive;

    /// <summary>合格料归档盒选项（排除两个废料去向占用的归档盒）。</summary>
    public IReadOnlyList<string> QualifiedBoxOptions { get; private set; } = Array.Empty<string>();

    /// <summary>合格料归档盒选中项（「归档盒N」）。</summary>
    [ObservableProperty]
    private string _selectedQualifiedBox = string.Empty;

    /// <summary>生产样废料去向选项（废料位 + 归档盒，排除合格料盒与 SCT 废料盒）。</summary>
    public IReadOnlyList<string> ProductionWasteOptions { get; private set; } = Array.Empty<string>();

    /// <summary>生产样废料去向选中项（「废料位」或「归档盒N」）。</summary>
    [ObservableProperty]
    private string _selectedProductionWasteOption = WasteChuteOption;

    /// <summary>SCT 样废料去向选项（废料位 + 归档盒，排除合格料盒与生产废料盒）。</summary>
    public IReadOnlyList<string> SctWasteOptions { get; private set; } = Array.Empty<string>();

    /// <summary>SCT 样废料去向选中项（「废料位」或「归档盒N」）。</summary>
    [ObservableProperty]
    private string _selectedSctWasteOption = WasteChuteOption;

    /// <summary>流程设置提示（未保存/已保存/错误，就地展示）。</summary>
    [ObservableProperty]
    private string _flowSettingsHint = string.Empty;

    /// <summary>提示类别（None/Dirty/Saved/Error；视图按类别切换提示色）。</summary>
    [ObservableProperty]
    private string _flowSettingsHintKind = "None";

    /// <summary>已保存提示自动隐藏计时（再次保存时重置）。</summary>
    private CancellationTokenSource? _flowHintCts;

    /// <summary>回填保存的流程设置到界面（构造时调用；不触发脏标记）。</summary>
    private void LoadFlowSettings()
    {
        var settings = _flowSettings?.Load() ?? new Workflow.FlowSettings();
        _loadingFlowSettings = true;
        try
        {
            ProductionFlowHeight = settings.ProductionSteps.HasFlag(SampleFlowStep.HeightMeasure);
            ProductionFlowMilling = settings.ProductionSteps.HasFlag(SampleFlowStep.Milling);
            ProductionFlowVision = settings.ProductionSteps.HasFlag(SampleFlowStep.VisionSelect);
            ProductionFlowSpark = settings.ProductionSteps.HasFlag(SampleFlowStep.Spark);
            ProductionFlowMarking = settings.ProductionSteps.HasFlag(SampleFlowStep.Marking);
            ProductionFlowArchive = settings.ProductionSteps.HasFlag(SampleFlowStep.Archive);
            SctFlowHeight = settings.SctSteps.HasFlag(SampleFlowStep.HeightMeasure);
            SctFlowMilling = settings.SctSteps.HasFlag(SampleFlowStep.Milling);
            SctFlowVision = settings.SctSteps.HasFlag(SampleFlowStep.VisionSelect);
            SctFlowSpark = settings.SctSteps.HasFlag(SampleFlowStep.Spark);
            SctFlowMarking = settings.SctSteps.HasFlag(SampleFlowStep.Marking);
            SctFlowArchive = settings.SctSteps.HasFlag(SampleFlowStep.Archive);
            SelectedProductionWasteOption = settings.ProductionWastePlacement == 0
                ? WasteChuteOption
                : $"{BoxOptionPrefix}{settings.ProductionWastePlacement}";
            SelectedSctWasteOption = settings.SctWastePlacement == 0
                ? WasteChuteOption
                : $"{BoxOptionPrefix}{settings.SctWastePlacement}";
            // 三个下拉全部回填后再重建选项（加载期间处理器跳过，须手动重建；合格料先回填防止按空串排除）
            SelectedQualifiedBox = $"{BoxOptionPrefix}{settings.QualifiedArchiveBox}";
            RebuildPlacementOptions();
            // Normalize 已保证三盒互不相同；防御兜底：仍被排除时调到首个可选盒
            if (!QualifiedBoxOptions.Contains(SelectedQualifiedBox))
            {
                SelectedQualifiedBox = QualifiedBoxOptions[0];
            }
        }
        finally
        {
            _loadingFlowSettings = false;
        }
    }

    /// <summary>重建三个去向下拉选项：合格料盒排除两个废料盒、各废料去向排除合格料盒与另一废料盒
    /// （三者互不相同；选废料位不占盒、无冲突）。手动通知（非源生成属性）。</summary>
    private void RebuildPlacementOptions()
    {
        var qualified = ParseBoxNumber(SelectedQualifiedBox);
        var productionWaste = ParseBoxNumber(SelectedProductionWasteOption);
        var sctWaste = ParseBoxNumber(SelectedSctWasteOption);
        QualifiedBoxOptions = BoxOptionsExcept(productionWaste, sctWaste);
        ProductionWasteOptions = WasteOptionsExcept(qualified, sctWaste);
        SctWasteOptions = WasteOptionsExcept(qualified, productionWaste);
        OnPropertyChanged(nameof(QualifiedBoxOptions));
        OnPropertyChanged(nameof(ProductionWasteOptions));
        OnPropertyChanged(nameof(SctWasteOptions));
    }

    /// <summary>归档盒选项（排除占用盒；occupied 中 0=废料位不占盒）。</summary>
    private static IReadOnlyList<string> BoxOptionsExcept(params int[] occupiedBoxes)
    {
        var used = occupiedBoxes.Where(n => n != 0).ToHashSet();
        return Enumerable.Range(1, Workflow.FlowSettings.ArchiveBoxCount)
            .Where(n => !used.Contains(n))
            .Select(n => $"{BoxOptionPrefix}{n}")
            .ToList();
    }

    /// <summary>废料去向选项（废料位 + 排除占用盒后的归档盒）。</summary>
    private static IReadOnlyList<string> WasteOptionsExcept(params int[] occupiedBoxes) =>
        new[] { WasteChuteOption }.Concat(BoxOptionsExcept(occupiedBoxes)).ToList();

    /// <summary>下拉选项 → 归档盒序号（「归档盒N」→N；其他（含废料位）→0）。</summary>
    private static int ParseBoxNumber(string? option) =>
        option is not null
        && option.StartsWith(BoxOptionPrefix, StringComparison.Ordinal)
        && int.TryParse(option[BoxOptionPrefix.Length..], out var number) ? number : 0;

    /// <summary>任何勾选/下拉改动 → 提示有未保存的修改（加载回填不触发）。</summary>
    private void MarkFlowDirty()
    {
        if (!_loadingFlowSettings)
        {
            SetFlowHint("Dirty", "有未保存的修改");
        }
    }

    partial void OnProductionFlowHeightChanged(bool value) => MarkFlowDirty();
    partial void OnProductionFlowMillingChanged(bool value) => MarkFlowDirty();
    partial void OnProductionFlowVisionChanged(bool value) => MarkFlowDirty();
    partial void OnProductionFlowSparkChanged(bool value) => MarkFlowDirty();
    partial void OnProductionFlowMarkingChanged(bool value) => MarkFlowDirty();
    partial void OnProductionFlowArchiveChanged(bool value) => MarkFlowDirty();
    partial void OnSctFlowHeightChanged(bool value) => MarkFlowDirty();
    partial void OnSctFlowMillingChanged(bool value) => MarkFlowDirty();
    partial void OnSctFlowVisionChanged(bool value) => MarkFlowDirty();
    partial void OnSctFlowSparkChanged(bool value) => MarkFlowDirty();
    partial void OnSctFlowMarkingChanged(bool value) => MarkFlowDirty();
    partial void OnSctFlowArchiveChanged(bool value) => MarkFlowDirty();

    partial void OnSelectedQualifiedBoxChanged(string value) => OnPlacementSelectionChanged();
    partial void OnSelectedProductionWasteOptionChanged(string value) => OnPlacementSelectionChanged();
    partial void OnSelectedSctWasteOptionChanged(string value) => OnPlacementSelectionChanged();

    /// <summary>去向下拉变化：重建三组选项并归位被排除的当前选中（三盒互斥联动）。
    /// 嵌套触发（归位赋值再进本方法）时已无冲突，收敛后由外层落最终提示。</summary>
    private void OnPlacementSelectionChanged()
    {
        if (_loadingFlowSettings)
        {
            return;
        }

        RebuildPlacementOptions();
        var adjusted = new List<string>();
        if (!QualifiedBoxOptions.Contains(SelectedQualifiedBox))
        {
            SelectedQualifiedBox = QualifiedBoxOptions[0];
            adjusted.Add("合格料归档盒已自动调整（原选中被废料去向占用）");
        }

        if (!ProductionWasteOptions.Contains(SelectedProductionWasteOption))
        {
            SelectedProductionWasteOption = WasteChuteOption;
            adjusted.Add("生产废料去向已调整为废料位（原归档盒被占用）");
        }

        if (!SctWasteOptions.Contains(SelectedSctWasteOption))
        {
            SelectedSctWasteOption = WasteChuteOption;
            adjusted.Add("SCT 废料去向已调整为废料位（原归档盒被占用）");
        }

        SetFlowHint("Dirty", adjusted.Count > 0 ? string.Join("；", adjusted) : "有未保存的修改");
    }

    /// <summary>保存分析流程设置（勾选改动不立即生效——保存后对下一个开始分析的任务生效）。</summary>
    [RelayCommand]
    private void SaveFlowSettings()
    {
        if (_flowSettings is null)
        {
            SetFlowHint("Error", "流程设置存储未注入，无法保存");
            return;
        }

        var productionWaste = ParseBoxNumber(SelectedProductionWasteOption);
        var sctWaste = ParseBoxNumber(SelectedSctWasteOption);
        if (!SelectedQualifiedBox.StartsWith(BoxOptionPrefix, StringComparison.Ordinal)
            || !int.TryParse(SelectedQualifiedBox[BoxOptionPrefix.Length..], out var qualifiedBox)
            || qualifiedBox < 1 || qualifiedBox > Workflow.FlowSettings.ArchiveBoxCount)
        {
            SetFlowHint("Error", "合格料归档盒无效，请重新选择");
            return;
        }

        // 三盒互斥兜底（下拉联动已排除，此处防异常态）：任两非零盒相同即拦截
        if ((productionWaste != 0 && productionWaste == qualifiedBox)
            || (sctWaste != 0 && sctWaste == qualifiedBox)
            || (productionWaste != 0 && productionWaste == sctWaste))
        {
            SetFlowHint("Error", "合格料、生产废料、SCT 废料的归档盒不能相同");
            return;
        }

        var old = _flowSettings.Load();
        var updated = new Workflow.FlowSettings
        {
            ProductionSteps = BuildSteps(ProductionFlowHeight, ProductionFlowMilling, ProductionFlowVision, ProductionFlowSpark, ProductionFlowMarking, ProductionFlowArchive),
            SctSteps = BuildSteps(SctFlowHeight, SctFlowMilling, SctFlowVision, SctFlowSpark, SctFlowMarking, SctFlowArchive),
            QualifiedArchiveBox = qualifiedBox,
            ProductionWastePlacement = productionWaste,
            SctWastePlacement = sctWaste,
        };

        // 危险变更二次确认（界面规范 §11：确认框文案说明后果）
        if (_dialogs is not null)
        {
            if (!old.SctSteps.HasFlag(SampleFlowStep.Archive) && updated.SctSteps.HasFlag(SampleFlowStep.Archive)
                && !_dialogs.Confirm("开启 SCT 样归档",
                    "勾选后：厚度低于最小厚度的 SCT 样将被自动放入 SCT 废料去向（废料位或废料归档盒）并删除样品档案（含级联的标准值/控制限，操作日志保留）。确认开启？"))
            {
                return;
            }

            foreach (var (name, oldBox, newBox) in new[]
            {
                ("生产废料去向", old.ProductionWastePlacement, productionWaste),
                ("SCT 废料去向", old.SctWastePlacement, sctWaste),
            })
            {
                if (oldBox > 0 && oldBox != newBox
                    && !_dialogs.Confirm("更换废料归档盒",
                        $"{name}原归档盒{oldBox} 将恢复可选，请确认该盒已清空。确认更换？"))
                {
                    return;
                }
            }
        }

        try
        {
            _flowSettings.Save(updated);
        }
        catch (IOException ex)
        {
            _errors.Collect(ErrorCodes.SctSampleMaintainFailed, "分析流程设置保存失败", null, ex);
            SetFlowHint("Error", $"保存失败：{ex.Message}");
            return;
        }

        var changeText = DescribeFlowChanges(old, updated);
        if (changeText != "内容无变化")
        {
            _systemLog.Log("UI操作", $"分析流程设置已保存（{changeText}）");
        }

        SetFlowHint("Saved", "✓ 已保存，对下一个开始分析的任务生效");
        ScheduleFlowHintHide();
    }

    /// <summary>勾选状态 → 步骤位标志（六个步骤按勾选置位）。</summary>
    private static SampleFlowStep BuildSteps(bool height, bool milling, bool vision, bool spark, bool marking, bool archive)
    {
        var steps = SampleFlowStep.None;
        if (height)
        {
            steps |= SampleFlowStep.HeightMeasure;
        }

        if (milling)
        {
            steps |= SampleFlowStep.Milling;
        }

        if (vision)
        {
            steps |= SampleFlowStep.VisionSelect;
        }

        if (spark)
        {
            steps |= SampleFlowStep.Spark;
        }

        if (marking)
        {
            steps |= SampleFlowStep.Marking;
        }

        if (archive)
        {
            steps |= SampleFlowStep.Archive;
        }

        return steps;
    }

    /// <summary>生成流程设置变更描述（旧→新；无变化返回「内容无变化」）。全流程日志留痕用。</summary>
    private static string DescribeFlowChanges(Workflow.FlowSettings oldSettings, Workflow.FlowSettings newSettings)
    {
        var changes = new List<string>();
        if (oldSettings.ProductionSteps != newSettings.ProductionSteps)
        {
            changes.Add($"生产样流程 {DescribeOrEmpty(oldSettings.ProductionSteps)} → {DescribeOrEmpty(newSettings.ProductionSteps)}");
        }

        if (oldSettings.SctSteps != newSettings.SctSteps)
        {
            changes.Add($"SCT样流程 {DescribeOrEmpty(oldSettings.SctSteps)} → {DescribeOrEmpty(newSettings.SctSteps)}");
        }

        if (oldSettings.QualifiedArchiveBox != newSettings.QualifiedArchiveBox)
        {
            changes.Add($"合格料盒 {oldSettings.QualifiedArchiveBox} → {newSettings.QualifiedArchiveBox}");
        }

        if (oldSettings.ProductionWastePlacement != newSettings.ProductionWastePlacement)
        {
            changes.Add($"生产废料去向 {oldSettings.ProductionWasteTarget} → {newSettings.ProductionWasteTarget}");
        }

        if (oldSettings.SctWastePlacement != newSettings.SctWastePlacement)
        {
            changes.Add($"SCT废料去向 {oldSettings.SctWasteTarget} → {newSettings.SctWasteTarget}");
        }

        return changes.Count > 0 ? string.Join("；", changes) : "内容无变化";

        // 全不勾选的流程描述显示为「无」（避免变更留痕出现空段）
        static string DescribeOrEmpty(SampleFlowStep steps)
        {
            var text = SampleFlow.Describe(steps);
            return text.Length == 0 ? "无" : text;
        }
    }

    /// <summary>设置提示（类别 + 文本；视图按类别配色）。</summary>
    private void SetFlowHint(string kind, string text)
    {
        FlowSettingsHintKind = kind;
        FlowSettingsHint = text;
    }

    /// <summary>已保存提示 5 秒后自动隐藏（再次保存时重置计时）。</summary>
    private void ScheduleFlowHintHide()
    {
        _flowHintCts?.Cancel();
        _flowHintCts?.Dispose();
        _flowHintCts = new CancellationTokenSource();
        var token = _flowHintCts.Token;
        var message = FlowSettingsHint;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;   // 计时被新一次提示重置，不做任何处理
            }

            _ui.Invoke(() =>
            {
                if (FlowSettingsHint == message)
                {
                    SetFlowHint("None", string.Empty);
                }
            });
        }, CancellationToken.None);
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

    // ==================== 归档计数（各归档盒 / 废料滑槽当前盒内数；原生产监控模块并入） ====================

    /// <summary>归档计数格全集（6 个归档盒 + 废料滑槽；数量随放置/清空刷新，满盒标红）。</summary>
    public ObservableCollection<ArchiveCountItem> ArchiveCounts { get; } = new();

    /// <summary>归档盒格（6 个；子卡三行两列展示）。</summary>
    public IReadOnlyList<ArchiveCountItem> ArchiveBoxes { get; private set; } = Array.Empty<ArchiveCountItem>();

    /// <summary>废料滑槽格（子卡底部整行展示）。</summary>
    public ArchiveCountItem WasteChute { get; private set; }

    /// <summary>快照刷新期间屏蔽容量输入回调（程序化回填 CapacityInput 不触发写存储，防自激循环）。</summary>
    private bool _suppressCapacityCallback;

    /// <summary>按计数存储快照就地刷新各格数量/容量（Changed 事件与导航进入时调用，须 UI 线程）。</summary>
    private void RefreshArchiveCounts()
    {
        var state = _archiveCounter?.Load();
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
        if (_archiveCounter is null || _dialogs is null || _suppressCapacityCallback)
        {
            return;
        }

        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            _archiveCounter.SetCapacity(item.Target, 0);
            return;
        }

        if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var capacity))
        {
            _dialogs.Alert("容量无效", $"{item.Name} 的容量须为非负整数（留空 = 不限），当前输入「{trimmed}」无效。");
            return;
        }

        _archiveCounter.SetCapacity(item.Target, capacity);
    }

    /// <summary>清空某个归档盒/废料位的计数（人工取走盒内样品后点击；确认后归 0，不可恢复）。</summary>
    [RelayCommand]
    private void ClearArchiveCount(string? target)
    {
        if (_archiveCounter is null || _dialogs is null
            || string.IsNullOrWhiteSpace(target) || !Workflow.ArchiveCounterStore.IsValidTarget(target))
        {
            return;
        }

        var name = ArchiveCounts.FirstOrDefault(i => i.Target == target)?.Name ?? target;
        if (!_dialogs.Confirm("已清空确认", $"确认{name}内的样品已全部取走？\n确认后计数归 0（不可恢复）。"))
        {
            return;
        }

        _archiveCounter.Clear(target);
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
        RefreshArchiveCounts();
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
