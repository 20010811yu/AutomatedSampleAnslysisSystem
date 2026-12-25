using SpectroscopicAnalysis.Host.Compatibility;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.SctStrategy;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.Ui;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 台账行展示模型：领域数据 → 展示文本映射（开发规范 3.3：VM 负责映射为展示模型）。
/// SampleTypeKey 为类型键（筛选用，非绑定字段）；Status 为原始枚举串（视图 DataTrigger 切换徽章颜色）。
/// </summary>
public sealed partial class SampleRowItem : ObservableObject
{
    public required string SampleId { get; init; }
    public required string SampleTypeKey { get; init; }
    public required string TypeDisplay { get; init; }
    public string? AlloyType { get; init; }
    /// <summary>兼任孪生提示（PairSampleId 非空时显示孪生编号，空为 "—"）。</summary>
    public required string PairText { get; init; }
    /// <summary>兼任孪生编号原始值（非空时用于详情面板标准值共享回退查询）。</summary>
    public string? PairSampleId { get; init; }
    /// <summary>启停用标志（详情面板"启用状态"展示；false=SCT 管理页人工停用，不参与选样）。</summary>
    public required bool IsActive { get; init; }
    public string? RackPosition { get; init; }
    public required string AssociatedMethodText { get; init; }
    public required string ThicknessText { get; init; }
    public required string MinThicknessText { get; init; }
    /// <summary>样品直径展示（mm，空值显示 "—"）。</summary>
    public string DiameterText { get; init; } = "—";
    public required string UsageText { get; init; }
    public required string Status { get; init; }
    public required string StatusText { get; init; }
    public required string LastHeightText { get; init; }
    public required string LastUseText { get; init; }

    /// <summary>上次测高完整时间（yyyy-MM-dd HH:mm:ss；详情面板用，表格列仍显示短格式）。</summary>
    public string LastHeightFullText { get; init; } = "—";

    /// <summary>上次使用完整时间（yyyy-MM-dd HH:mm:ss；详情面板用，表格列仍显示短格式）。</summary>
    public string LastUseFullText { get; init; } = "—";
}

/// <summary>生产样档案行展示模型（表 Production_Sample）。</summary>
public sealed class ProductionRowItem
{
    public required string SampleId { get; init; }
    public string? AlloyType { get; init; }
    public required string MethodText { get; init; }
    /// <summary>样品直径展示（mm，空值显示 "—"）。</summary>
    public string DiameterText { get; init; } = "—";
    /// <summary>进料位展示（中文标签，如 "进料带A"；存量/未记录为 NULL 显示 "—"）。</summary>
    public string FeedPositionText { get; init; } = "—";
    /// <summary>原始状态枚举串（视图 DataTrigger 切换徽章颜色）。</summary>
    public required string Status { get; init; }
    public required string StatusText { get; init; }
    /// <summary>失败原因（非空时状态列以失败色提示）。</summary>
    public string? FailureReason { get; init; }

    /// <summary>是否为分析失败回退样（视图按此切失败色徽章）。</summary>
    public bool HasFailure => FailureReason is not null;

    /// <summary>是否允许手动加入任务队列（仅待分析样可入队；已完成样置灰按钮）。</summary>
    public bool CanJoinQueue => Status == ProductionStatus.Pending;

    public required string CreatedText { get; init; }
    public required string Remark { get; init; }

    /// <summary>原始入库时间（入库日期筛选用；不绑定 UI）。</summary>
    public DateTime? RawCreated { get; init; }
}

/// <summary>生产样详情页分析结果卡片的单元素明细行（原始实测 / 校正后值 / 标准限值 / 超标标记，无 WPF 类型）。</summary>
public sealed class AnalysisElementDetailRow
{
    public required string Element { get; init; }
    /// <summary>元素最终浓度文本（GNR 协议 v1.3 命令 160 返回值，仪器已应用最近标准化系数）。</summary>
    public required string ConcentrationText { get; init; }
    public required string LimitText { get; init; }
    public required bool IsExceeded { get; init; }
    public required string ToolTipText { get; init; }
}

/// <summary>分析结果行展示模型（表 Analysis_Result）。</summary>
public sealed class AnalysisResultRowItem : ILocateHighlightRow
{
    public required string ResultIdText { get; init; }
    public required string SampleId { get; init; }
    public required string SiCell { get; init; }
    public required bool SiExceeded { get; init; }
    public required string FeCell { get; init; }
    public required bool FeExceeded { get; init; }
    public required string CuCell { get; init; }
    public required bool CuExceeded { get; init; }
    public required string MgCell { get; init; }
    public required bool MgExceeded { get; init; }
    public required string ZnCell { get; init; }
    public required bool ZnExceeded { get; init; }
    public required string MnCell { get; init; }
    public required bool MnExceeded { get; init; }
    public required string TiCell { get; init; }
    public required bool TiExceeded { get; init; }
    public required string VCell { get; init; }
    public required bool VExceeded { get; init; }
    public required string GaCell { get; init; }
    public required bool GaExceeded { get; init; }
    public required string AlCell { get; init; }
    public required bool AlExceeded { get; init; }
    public required string CoeffVersionText { get; init; }
    public required string PassText { get; init; }
    /// <summary>是否合格（驱动右侧详情卡片绿色/红色判定徽章 DataTrigger）。</summary>
    public bool IsPass { get; init; } = true;
    /// <summary>不合格时的超标汇总文案（如「超标：Al、Si、Fe、杂质总和」；合格时为 null）。</summary>
    public string? ExceededSummaryText { get; init; }
    /// <summary>右侧详情卡片次要元信息（系数版本 · 归档位置）。</summary>
    public string MetaText { get; init; } = "—";
    /// <summary>右侧详情卡片 10 元素完整明细（Al + 9 元素：实测 / 校正 / 标准限值）。</summary>
    public IReadOnlyList<AnalysisElementDetailRow> ElementRows { get; init; } = Array.Empty<AnalysisElementDetailRow>();
    public required string ResultStatusText { get; init; }
    public required string ArchiveText { get; init; }
    public required string TimeText { get; init; }

    /// <summary>原始分析时间（生产日志跳转的时间匹配用；不绑定 UI）。</summary>
    public DateTime? RawTime { get; init; }

    /// <inheritdoc/>
    public bool IsLocateHighlighted { get; set; }
}

/// <summary>详情面板轨迹日志行展示模型（最近 10 条，时间倒序）。</summary>
public sealed class DetailLogRowItem : ILocateHighlightRow
{
    public required string OperationTimeText { get; init; }
    public required string OperationTypeText { get; init; }
    public required string TriggerReasonText { get; init; }
    public required string ResultStatusText { get; init; }
    /// <summary>原始状态枚举串（视图 DataTrigger 切颜色）。</summary>
    public required string ResultStatus { get; init; }

    /// <summary>原始操作时间（生产日志跳转的时间匹配用；不绑定 UI）。</summary>
    public DateTime? RawTime { get; init; }

    /// <inheritdoc/>
    public bool IsLocateHighlighted { get; set; }
}

/// <summary>
/// 样品详情面板展示模型（左表 + 右详情布局）：SCT 样与生产样共用。
/// Kind 供视图切换子表区域（Sct → 标准值；Production → 分析结果）；Status 为原始枚举串（DataTrigger 切徽章色）。
/// </summary>
public sealed class SampleDetailItem
{
    /// <summary>详情类别键："Sct" / "Production"（对应 SamplesViewModel.Table* 常量语义）。</summary>
    public required string Kind { get; init; }

    public required string SampleId { get; init; }
    public required string TypeDisplay { get; init; }
    public required string AlloyTypeText { get; init; }
    /// <summary>启用状态文案（SCT 样展示"启用/已停用"；生产样恒"启用"且视图隐藏）。</summary>
    public required string ActiveText { get; init; }
    public required string RackPositionText { get; init; }
    public required string MethodText { get; init; }
    /// <summary>样品直径展示（mm，空值显示 "—"，SCT 样与生产样共用）。</summary>
    public string DiameterText { get; init; } = "—";
    public required string ThicknessText { get; init; }
    public required string MinThicknessText { get; init; }
    public required string UsageText { get; init; }
    public required string Status { get; init; }
    public required string StatusText { get; init; }
    public required string LastUseText { get; init; }
    public required string LastHeightText { get; init; }
    public required string CreatedText { get; init; }
    public required string RemarkText { get; init; }
    /// <summary>失败原因（生产样分析失败回退待分析时展示；其余为空串即隐藏）。</summary>
    public required string FailureReasonText { get; init; }
    /// <summary>是否允许手动加入任务队列（仅生产样待分析状态为 true，驱动详情卡片按钮可用性）。</summary>
    public required bool CanJoinQueue { get; init; }
}

/// <summary>
/// 样品档案 ViewModel：从 SQLite（SCT_Sample）加载样品并按类型筛选展示。
/// 数据库 I/O 经 Task.Run + IUiDispatcher 回 UI 线程（I/O 不阻塞 UI，开发规范第 4 节）。
/// </summary>
public sealed partial class SamplesViewModel : ObservableObject, IPageLifecycle
{
    public const string FilterAll = "All";

    // ==================== 数据表切换键（样品档案页可查看的 8 张表） ====================
    public const string TableSample = "Sample";
    public const string TableCertifiedValue = "CertifiedValue";
    public const string TableControlLimit = "ControlLimit";
    public const string TableCoefficient = "Coefficient";
    public const string TableOperationLog = "OperationLog";
    public const string TableProductionSample = "ProductionSample";
    public const string TableAnalysisResult = "AnalysisResult";
    public const string TableGradingStandard = "GradingStandard";

    /// <summary>数据表下拉选项（Key = Table* 常量）。</summary>
    public sealed record TableOption(string Key, string DisplayName);

    /// <summary>可切换的数据表（标准值/控制限/判定标准等可维护；判定标准支持新增与删除）。</summary>
    public IReadOnlyList<TableOption> TableOptions { get; } = new TableOption[]
    {
        new(TableSample, "样品台账（SCT_Sample）"),
        new(TableCertifiedValue, "标准值（SCT_CertifiedValue）"),
        new(TableControlLimit, "控制限（ControlLimit）"),
        new(TableCoefficient, "校正系数（CorrectionCoefficient）"),
        new(TableOperationLog, "操作日志（SCT_OperationLog）"),
        new(TableProductionSample, "生产样档案（Production_Sample）"),
        new(TableAnalysisResult, "分析结果（Analysis_Result）"),
        new(TableGradingStandard, "判定标准（Grading_Standard）"),
    };

    private readonly ISctSampleRepository _samples;
    private readonly IProductionSampleRepository _production;
    private readonly ISctCertifiedValueRepository _certRepo;
    private readonly IControlLimitRepository _limitRepo;
    private readonly ICorrectionCoefficientRepository _coeffRepo;
    private readonly ISctOperationLogRepository _logRepo;
    private readonly IGradingStandardRepository? _gradingRepo;
    private readonly ISctStrategyEngine _strategyEngine;
    private readonly SampleManager.ISampleRegistrationService _registration;
    private readonly IUiDispatcher _ui;
    private readonly IDialogService _dialogs;
    private readonly IErrorCollector _errors;
    private readonly SampleManager.ISampleDataChangeNotifier? _sampleDataChanged;

    /// <summary>全部台账行（非生产样品），未筛选。</summary>
    private List<SampleRowItem> _allSctRows = new();

    /// <summary>子表全量行缓存（未筛选；分页/搜索在 RefreshView 统一切片）。</summary>
    private List<CertifiedValueMatrixRowItem> _allCertified = new();
    private List<ControlLimitRowItem> _allLimits = new();
    private List<CoefficientRowItem> _allCoeffs = new();
    private List<OperationLogRowItem> _allLogs = new();
    private List<ProductionRowItem> _allProduction = new();
    private List<AnalysisResultRowItem> _allAnalysisResults = new();
    private List<GradingStandardRowItem> _allGradingStandards = new();

    [ObservableProperty]
    private ObservableCollection<SampleRowItem> _sctSamples = new();

    [ObservableProperty]
    private ObservableCollection<ProductionRowItem> _productionRows = new();

    [ObservableProperty]
    private ObservableCollection<AnalysisResultRowItem> _analysisResultRows = new();

    /// <summary>当前展示的数据表（默认样品台账；仅样品表显示录入/筛选控件）。
    /// 变化即触发该表数据加载（ComboBox 双向绑定直接改此属性，也走同一入口）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSampleTable))]
    [NotifyPropertyChangedFor(nameof(ActiveTableDisplay))]
    [NotifyPropertyChangedFor(nameof(SearchText))]
    [NotifyPropertyChangedFor(nameof(SearchHint))]
    [NotifyPropertyChangedFor(nameof(HasSearchText))]
    private string _activeTable = TableSample;

    /// <summary>当前激活表的进行中加载任务（切表后可 await 确定性等待；初始为已完成）。</summary>
    private Task _activeTableLoad = Task.CompletedTask;

    /// <summary>搜索框水印提示词（随激活数据表切换，描述该表的可搜索字段）。</summary>
    public string SearchHint => ActiveTable switch
    {
        TableCertifiedValue => "搜索标准值（编号 / 牌号 / 元素）",
        TableControlLimit => "搜索控制限（编号 / 元素）",
        TableCoefficient => "搜索校正系数（方法 / 元素 / 来源样品）",
        TableOperationLog => "搜索操作日志（编号 / 操作类型 / 触发原因）",
        TableProductionSample => "搜索生产样（编号 / 合金 / 状态）",
        TableAnalysisResult => "搜索分析结果（编号 / 归档位置 / 状态）",
        TableGradingStandard => "搜索判定标准（类别 / 牌号 / 标准号）",
        _ => "搜索关键字（编号 / 合金）",
    };

    /// <summary>当前表是否已输入关键词（控制搜索框水印提示词的显隐）。</summary>
    public bool HasSearchText => !string.IsNullOrEmpty(GetTableSearchText(ActiveTable));

    partial void OnActiveTableChanged(string value)
    {
        SelectedRow = null;                     // 切表清空选中与详情面板
        CurrentPage = 1;                        // 切表回到第 1 页
        OnPropertyChanged(nameof(IsCertifiedValueTable));     // 标准值表筛选与新增按钮显隐随表切换
        OnPropertyChanged(nameof(IsProductionSampleTable));   // 生产样筛选控件显隐随表切换
        OnPropertyChanged(nameof(IsGradingStandardTable));    // 判定标准新增按钮显隐随表切换
        _activeTableLoad = LoadActiveTableAsync();
    }

    /// <summary>按当前激活表加载对应数据（无 IsLoading 防抖，供切表路径直接调用）。</summary>
    private async Task LoadActiveTableAsync()
    {
        switch (ActiveTable)
        {
            case TableCertifiedValue:
                await LoadCertifiedValuesAsync();
                break;
            case TableControlLimit:
                await LoadControlLimitsAsync();
                break;
            case TableCoefficient:
                await LoadCoefficientsAsync();
                break;
            case TableOperationLog:
                await LoadOperationLogsAsync();
                break;
            case TableProductionSample:
                await LoadProductionSamplesAsync();
                break;
            case TableAnalysisResult:
                await LoadAnalysisResultsAsync();
                break;
            case TableGradingStandard:
                await LoadGradingStandardsAsync();
                break;
            default:
                await LoadSamplesAsync();
                break;
        }
    }

    /// <summary>是否处于样品台账表（控制录入按钮/类型筛选/状态筛选的显隐）。</summary>
    public bool IsSampleTable => ActiveTable == TableSample;

    /// <summary>是否处于标准值表（控制顶栏类型筛选与「＋ 新增标准值」按钮的显隐）。</summary>
    public bool IsCertifiedValueTable => ActiveTable == TableCertifiedValue;

    /// <summary>是否处于判定标准表（控制顶栏「＋ 新增判定标准」按钮的显隐）。</summary>
    public bool IsGradingStandardTable => ActiveTable == TableGradingStandard;

    /// <summary>当前数据表显示名（卡片标题随切表更新）。</summary>
    public string ActiveTableDisplay => TableOptions.First(o => o.Key == ActiveTable).DisplayName;

    [ObservableProperty]
    private ObservableCollection<CertifiedValueMatrixRowItem> _certifiedValues = new();

    /// <summary>标准值表类型筛选键（All/SettingUp/Control/TypeStd；独立于样品台账的 FilterKey）。</summary>
    [ObservableProperty]
    private string _certifiedTypeFilterKey = FilterAll;

    /// <summary>切换标准值表类型筛选（药丸按钮命令；选「全部」同时清空标准值表搜索词）。</summary>
    [RelayCommand]
    private void SetCertifiedTypeFilter(string? key)
    {
        CertifiedTypeFilterKey = key ?? FilterAll;
        if (CertifiedTypeFilterKey == FilterAll)
        {
            SearchText = string.Empty;
        }
        RefreshView(resetPage: true);
    }

    [ObservableProperty]
    private ObservableCollection<ControlLimitRowItem> _controlLimitRows = new();

    [ObservableProperty]
    private ObservableCollection<CoefficientRowItem> _coefficientRows = new();

    [ObservableProperty]
    private ObservableCollection<OperationLogRowItem> _operationLogRows = new();

    [ObservableProperty]
    private ObservableCollection<GradingStandardRowItem> _gradingStandardRows = new();

    /// <summary>当前筛选键（All/SettingUp/Control/TypeStd/Production）。</summary>
    [ObservableProperty]
    private string _filterKey = FilterAll;

    /// <summary>状态筛选项（Key=null 表示全部；Key 为 SampleStatus 常量）。</summary>
    public sealed record StatusOption(string? Key, string DisplayName)
    {
        /// <summary>「全部状态」选项（下拉默认选中项）。</summary>
        public static StatusOption All { get; } = new(null, "全部状态");
    }

    /// <summary>状态下拉可选项（样品档案只展示三种业务状态：正常/需测高/过薄；Warning 引擎从不写入，不作为筛选项）。</summary>
    public IReadOnlyList<StatusOption> StatusOptions { get; } = new StatusOption[]
    {
        StatusOption.All,
        new(SampleStatus.Normal, "正常"),
        new(SampleStatus.NeedMeasure, "需测高"),
        new(SampleStatus.Disabled, "过薄"),
    };

    /// <summary>当前状态筛选（默认「全部状态」；变化后回到第 1 页刷新）。</summary>
    [ObservableProperty]
    private StatusOption _statusFilter = StatusOption.All;

    partial void OnStatusFilterChanged(StatusOption value) => RefreshView(resetPage: true);

    // ==================== 生产样档案表筛选（状态 + 入库日期） ====================

    /// <summary>是否处于生产样档案表（控制该表状态筛选/日期筛选的显隐）。</summary>
    public bool IsProductionSampleTable => ActiveTable == TableProductionSample;

    /// <summary>生产样状态筛选项（Key=null 表示全部；Pending/Completed 对应状态机，Failed 按失败原因非空判定）。</summary>
    public sealed record ProductionStatusOption(string? Key, string DisplayName)
    {
        /// <summary>「全部状态」选项（下拉默认选中项）。</summary>
        public static ProductionStatusOption All { get; } = new(null, "全部状态");
    }

    /// <summary>生产样状态下拉可选项（仅两种状态机值 + 失败回退视角，不自创状态名）。</summary>
    public IReadOnlyList<ProductionStatusOption> ProductionStatusOptions { get; } = new ProductionStatusOption[]
    {
        ProductionStatusOption.All,
        new("Pending", "待分析"),
        new("Completed", "已完成"),
        new("Failed", "分析失败"),
    };

    /// <summary>生产样当前状态筛选（默认「全部状态」；变化后回到第 1 页刷新）。</summary>
    [ObservableProperty]
    private ProductionStatusOption _productionStatusFilter = ProductionStatusOption.All;

    partial void OnProductionStatusFilterChanged(ProductionStatusOption value) => RefreshView(resetPage: true);

    /// <summary>生产样一级分类筛选键（"GradeAll"=全部；其余为铝锭类别前缀，与 AlloyType"类别-牌号"格式对应）。</summary>
    public const string ProductionGradeAll = "GradeAll";

    /// <summary>生产样一级分类筛选（全部/纯铝/铸造铝/变形铝药丸按钮；变化后回到第 1 页刷新）。</summary>
    [ObservableProperty]
    private string _productionGradeFilterKey = ProductionGradeAll;

    partial void OnProductionGradeFilterKeyChanged(string value) => RefreshView(resetPage: true);

    /// <summary>切换生产样一级分类筛选（药丸按钮命令）。</summary>
    [RelayCommand]
    private void SetProductionGradeFilter(string? key) =>
        ProductionGradeFilterKey = key ?? ProductionGradeAll;

    /// <summary>生产样入库日期筛选（null=全部日期；变化后回到第 1 页刷新）。</summary>
    [ObservableProperty]
    private DateTime? _productionDateFilter;

    partial void OnProductionDateFilterChanged(DateTime? value) => RefreshView(resetPage: true);

    /// <summary>各数据表独立缓存的关键词（键 = ActiveTable 表键；切表互不影响）。</summary>
    private readonly Dictionary<string, string> _tableSearchTexts = new();

    /// <summary>查询关键词（模糊匹配当前表关键字段；空即不过滤）。
    /// 按激活表路由存取：切表时搜索框自动切换为该表上次输入的关键词。</summary>
    public string SearchText
    {
        get => GetTableSearchText(ActiveTable);
        set
        {
            if (string.Equals(GetTableSearchText(ActiveTable), value, StringComparison.Ordinal))
            {
                return;
            }

            _tableSearchTexts[ActiveTable] = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSearchText));
        }
    }

    /// <summary>生产样档案表搜索关键词（兼容存取入口，内部同样走按表缓存）。</summary>
    public string ProductionSearchText
    {
        get => GetTableSearchText(TableProductionSample);
        set
        {
            if (string.Equals(GetTableSearchText(TableProductionSample), value, StringComparison.Ordinal))
            {
                return;
            }

            _tableSearchTexts[TableProductionSample] = value;
            OnPropertyChanged();
        }
    }

    /// <summary>分析结果表搜索关键词（兼容存取入口，内部同样走按表缓存）。</summary>
    public string AnalysisSearchText
    {
        get => GetTableSearchText(TableAnalysisResult);
        set
        {
            if (string.Equals(GetTableSearchText(TableAnalysisResult), value, StringComparison.Ordinal))
            {
                return;
            }

            _tableSearchTexts[TableAnalysisResult] = value;
            OnPropertyChanged();
        }
    }

    /// <summary>读取指定表缓存的关键词（无记录返回空串）。</summary>
    private string GetTableSearchText(string tableKey) =>
        _tableSearchTexts.TryGetValue(tableKey, out var text) ? text : string.Empty;

    /// <summary>分页大小（各数据表每页 15 行，统一行高完整展示）。</summary>
    public const int PageSize = 15;

    /// <summary>当前页码（从 1 起）。</summary>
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

    /// <summary>正在加载标记（防重复加载）。</summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>删除失败提示（空即无错误；如数据库约束冲突）。</summary>
    [ObservableProperty]
    private string? _deleteError;

    /// <summary>加入队列成功提示（详情面板「加入队列」操作反馈；空即隐藏）。</summary>
    [ObservableProperty]
    private string? _joinQueueMessage;

    /// <summary>加入队列失败原因（详情面板「加入队列」操作反馈；空即隐藏）。</summary>
    [ObservableProperty]
    private string? _joinQueueError;

    // ==================== 样品详情面板（左表 + 右详情布局；样品台账/生产样档案两表启用） ====================

    /// <summary>左侧表格当前选中行（DataGrid SelectedItem 绑定；SCT 样与生产样两表共用）。</summary>
    [ObservableProperty]
    private object? _selectedRow;

    /// <summary>右侧详情面板内容（null 即不展示；选中行变化/切表/分页时重算）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailVisible))]
    private SampleDetailItem? _detail;

    /// <summary>切换选中行/切表/分页后清空加入队列的提示，避免上一条反馈残留误导。</summary>
    partial void OnDetailChanged(SampleDetailItem? value)
    {
        JoinQueueMessage = null;
        JoinQueueError = null;
    }

    /// <summary>详情面板标准值子表（仅 SCT 样；经 ISctCertifiedValueRepository.GetBySampleIdOrPair，孪生共享主样一份）。</summary>
    [ObservableProperty]
    private ObservableCollection<CertifiedValueRowItem> _detailCertifiedValues = new();

    /// <summary>详情面板标准值孪生共享提示（存在孪生且有标准值时显示"（与孪生档案 xxx 共用）"，否则 null 折叠）。</summary>
    [ObservableProperty]
    private string? _detailCertifiedSharedHint;

    /// <summary>详情面板分析结果子表（仅生产样；经 IProductionSampleRepository.GetResults）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetailResults))]
    [NotifyPropertyChangedFor(nameof(DetailResultsCountText))]
    private ObservableCollection<AnalysisResultRowItem> _detailResults = new();

    /// <summary>当前生产样是否存在分析结果（控制详情页空态提示与卡片列表显隐）。</summary>
    public bool HasDetailResults => DetailResults.Count > 0;

    /// <summary>当前生产样分析结果条数标题（如「共 2 条」）。</summary>
    public string DetailResultsCountText => $"共 {DetailResults.Count} 条";

    /// <summary>详情面板轨迹日志子表（当前页切片，时间倒序；全量缓存经 GetAllBySampleId 后按页展示）。</summary>
    [ObservableProperty]
    private ObservableCollection<DetailLogRowItem> _detailLogs = new();

    /// <summary>轨迹日志每页行数（详情子表固定 10 条/页）。</summary>
    public const int DetailLogPageSize = 10;

    /// <summary>轨迹日志全量缓存（当前选中样，时间倒序；分页切片在 ApplyDetailLogPageSlice 统一做）。</summary>
    private List<DetailLogRowItem> _detailLogAllCache = new();

    /// <summary>轨迹日志当前页（1 起）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailLogPageDisplay))]
    [NotifyPropertyChangedFor(nameof(HasPrevDetailLogPage))]
    [NotifyPropertyChangedFor(nameof(HasNextDetailLogPage))]
    [NotifyCanExecuteChangedFor(nameof(FirstDetailLogPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrevDetailLogPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextDetailLogPageCommand))]
    private int _detailLogCurrentPage = 1;

    /// <summary>轨迹日志总页数。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailLogPageDisplay))]
    [NotifyPropertyChangedFor(nameof(HasNextDetailLogPage))]
    [NotifyCanExecuteChangedFor(nameof(NextDetailLogPageCommand))]
    private int _detailLogTotalPages = 1;

    /// <summary>轨迹日志总条数（分页脚"共 N 条"；缓存变化时经 ResetDetailLogPaging 主动发通知刷新绑定）。</summary>
    public int DetailLogTotalCount => _detailLogAllCache.Count;

    /// <summary>轨迹日志分页栏文本："第 X / Y 页"。</summary>
    public string DetailLogPageDisplay => $"第 {DetailLogCurrentPage} / {DetailLogTotalPages} 页";

    public bool HasPrevDetailLogPage => DetailLogCurrentPage > 1;

    public bool HasNextDetailLogPage => DetailLogCurrentPage < DetailLogTotalPages;

    /// <summary>轨迹日志跳首页。</summary>
    [RelayCommand(CanExecute = nameof(HasPrevDetailLogPage))]
    private void FirstDetailLogPage()
    {
        DetailLogCurrentPage = 1;
        ApplyDetailLogPageSlice();
    }

    /// <summary>轨迹日志上一页。</summary>
    [RelayCommand(CanExecute = nameof(HasPrevDetailLogPage))]
    private void PrevDetailLogPage()
    {
        DetailLogCurrentPage--;
        ApplyDetailLogPageSlice();
    }

    /// <summary>轨迹日志下一页。</summary>
    [RelayCommand(CanExecute = nameof(HasNextDetailLogPage))]
    private void NextDetailLogPage()
    {
        DetailLogCurrentPage++;
        ApplyDetailLogPageSlice();
    }

    /// <summary>全量缓存按当前页切片刷新 DetailLogs（分页页码属性已带变更通知）。</summary>
    private void ApplyDetailLogPageSlice()
    {
        var page = CompatMath.Clamp(DetailLogCurrentPage, 1, Math.Max(DetailLogTotalPages, 1));
        var rows = _detailLogAllCache
            .Skip((page - 1) * DetailLogPageSize)
            .Take(DetailLogPageSize)
            .ToList();
        DetailLogs = new ObservableCollection<DetailLogRowItem>(rows);
    }

    /// <summary>轨迹日志页码输入框内容（跳页用；解析失败忽略不清空，便于修正）。</summary>
    [ObservableProperty]
    private string _detailLogPageJumpInput = string.Empty;

    /// <summary>轨迹日志页脚「跳转」：解析输入页码直达（收敛越界），非法输入忽略。</summary>
    [RelayCommand]
    private void JumpToDetailLogPage()
    {
        if (!int.TryParse(DetailLogPageJumpInput?.Trim(), out var page))
        {
            return;
        }

        DetailLogCurrentPage = CompatMath.Clamp(page, 1, Math.Max(DetailLogTotalPages, 1));
        ApplyDetailLogPageSlice();
        DetailLogPageJumpInput = string.Empty;
    }

    /// <summary>轨迹日志分页状态重算（选中行变化/切表后调用；targetIndex 非空时跳到该行所在页——生产日志跳转定位用）。</summary>
    private void ResetDetailLogPaging(int? targetIndex = null)
    {
        DetailLogTotalPages = Math.Max(1, (_detailLogAllCache.Count + DetailLogPageSize - 1) / DetailLogPageSize);
        DetailLogCurrentPage = targetIndex is { } i ? i / DetailLogPageSize + 1 : 1;
        ApplyDetailLogPageSlice();
        // 总条数为普通计算属性（直读缓存），缓存替换后无自带通知——此处主动发一次，否则分页脚"共 N 条"停留旧值
        OnPropertyChanged(nameof(DetailLogTotalCount));
    }

    /// <summary>是否显示右侧详情面板（仅两张目标表且选中行非空）。</summary>
    public bool DetailVisible =>
        Detail is not null && ActiveTable is TableSample or TableProductionSample;

    /// <summary>选中行变化 → 重算详情面板（含子表后台查询；失败走错误链不弹窗）。</summary>
    partial void OnSelectedRowChanged(object? value) => _ = RefreshDetailAsync(value);

    // ==================== 生产日志跳转定位（生产监控页双击日志行联动） ====================

    /// <summary>待匹配的日志完成时间（选中行触发详情加载时消费一次；置 null 后普通选中不高亮）。</summary>
    private DateTime? _locateHighlightTime;

    /// <summary>
    /// 从生产日志跳转定位：按样品编号切换对应数据表（生产样→生产样档案，其余→样品台账），
    /// 以编号过滤保证目标行在第一页可见并选中（打开右侧详情）；详情子表中与日志时间
    /// 完全相等且唯一的一条记录高亮（IsLocateHighlighted，视图 DataTrigger 着色；不唯一不标记）。
    /// UI 线程调用（经 MainViewModel 导航进入）。
    /// </summary>
    public async Task LocateSampleAsync(string sampleId, DateTime logTime)
    {
        if (string.IsNullOrWhiteSpace(sampleId))
        {
            return;
        }

        // 判断样品归属表：生产样在 Production_Sample，其余在 SCT_Sample
        var id = sampleId.Trim();
        var isProduction = await Task.Run(() => _production.GetAll()
            .Any(p => string.Equals(p.SampleId, id, StringComparison.Ordinal)));
        var isSct = await Task.Run(() => _samples.GetById(id) is not null);
        if (!isProduction && !isSct)
        {
            _dialogs.Alert("未找到样品", $"样品档案中未找到编号「{id}」对应的样品。");
            return;
        }

        _locateHighlightTime = logTime;   // 详情面板加载子表时按此时间匹配高亮
        var targetTable = isProduction ? TableProductionSample : TableSample;
        var tableSwitched = ActiveTable != targetTable;
        if (tableSwitched)
        {
            ActiveTable = targetTable;    // 触发该表加载（OnActiveTableChanged）
        }

        // 复位筛选并以编号为关键词过滤，确保目标行落在第一页（数据就绪后再显式搜索一次）
        if (FilterKey != FilterAll)
        {
            FilterKey = FilterAll;
        }

        if (StatusFilter.Key is not null)
        {
            StatusFilter = StatusOption.All;
        }

        SearchText = id;
        if (tableSwitched)
        {
            await _activeTableLoad;   // 等切表加载完成（加载内的刷新与关键词赋值存在竞态，不能依赖它消费关键词）
        }
        if (IsLoading)
        {
            // 导航初始加载（LoadCommand）不含 IsLoading 防抖且不更新 _activeTableLoad：轮询等待其结束
            while (IsLoading)
            {
                await Task.Delay(50);
            }
        }

        // 数据就绪后显式按关键词过滤一次：此时必命中，不会误弹"未找到数据"；
        // 旧逻辑在切表加载尚未完成时就执行搜索（空数据+keepPageWhenEmpty）误置 _lastSearchKeptPage 弹"未找到数据"
        SearchCommand.Execute(null);

        // 关键词已按编号过滤，目标行即当前页首行；选中后详情面板自动打开
        SelectedRow = targetTable == TableProductionSample
            ? (object?)ProductionRows.FirstOrDefault()
            : (object?)SctSamples.FirstOrDefault();
    }

    /// <summary>在详情子表行中标记与基准时间唯一精确对应的记录：时间完全相等且仅一条时高亮，否则不标记（杜绝就近误匹配）。</summary>
    private static void MarkUniqueByTime<T>(List<T> rows, DateTime time, Func<T, DateTime?> timeOf) where T : class, ILocateHighlightRow
    {
        T? match = null;
        var matchCount = 0;
        foreach (var row in rows)
        {
            var t = timeOf(row);
            if (t is null || !t.Value.Equals(time))
            {
                continue;
            }

            match = row;
            matchCount++;
        }

        // 仅当唯一命中才高亮；无命中或多条同时间（不唯一）都不标记
        if (matchCount == 1)
        {
            match!.IsLocateHighlighted = true;
        }
    }


    /// <summary>按选中行装配详情：字段直接取行展示模型，标准值/结果/日志后台查询后回填。</summary>
    private async Task RefreshDetailAsync(object? row)
    {
        // 生产日志跳转的时间匹配值只消费一次（本次详情加载后失效，普通选中不高亮）
        var locateTime = _locateHighlightTime;
        _locateHighlightTime = null;

        switch (row)
        {
            case SampleRowItem s:
                Detail = MapSctDetail(s);
                break;
            case ProductionRowItem p:
                Detail = MapProductionDetail(p);
                break;
            default:
                ClearDetail();
                return;
        }

        var sampleId = row switch
        {
            SampleRowItem s2 => s2.SampleId,
            ProductionRowItem p2 => p2.SampleId,
            _ => string.Empty,
        };
        var pairSampleId = row is SampleRowItem s3 ? s3.PairSampleId : null;
        var kind = ((SampleDetailItem)Detail!).Kind;

        try
        {
            // 子表数据后台查询（I/O 不阻塞 UI）；结果回 UI 线程整体替换（孪生档案本体无行时回退查孪生主样，共享同一套标准值）
            var certs = kind == "Sct"
                ? await Task.Run(() => _certRepo.GetBySampleIdOrPair(sampleId, pairSampleId).Select(c => new CertifiedValueRowItem
                {
                    Id = c.Id,
                    SampleId = c.SampleId,
                    Element = c.Element,
                    ValueText = c.CertifiedValue.ToString("0.####"),
                    Unit = c.Unit,
                    UncertaintyText = c.Uncertainty?.ToString("0.####") ?? "—",
                }).ToList())
                : new List<CertifiedValueRowItem>();
            var sharedHint = kind == "Sct" && certs.Count > 0 && !string.IsNullOrWhiteSpace(pairSampleId)
                ? $"（与孪生档案 {pairSampleId} 共用）"
                : null;
            var productionAlloy = Detail?.AlloyTypeText == "—" ? null : Detail?.AlloyTypeText;
            var results = kind == "Production"
                ? await Task.Run(() => _production.GetResults(sampleId).Select(r => MapAnalysisRow(r, productionAlloy)).ToList())
                : new List<AnalysisResultRowItem>();
            var logs = kind == "Sct"
                ? await Task.Run(() => _logRepo.GetAllBySampleId(sampleId).Select(l => new DetailLogRowItem
            {
                OperationTimeText = l.OperationTime,   // 完整时间（yyyy-MM-dd HH:mm:ss）
                OperationTypeText = l.OperationType switch
                {
                    "Standardization" => "标准化",
                    "ControlCheck" => "控制检查",
                    "HeightMeasure" => "测高",
                    SctTaskType.Archive => "归档",
                    _ => l.OperationType,
                },
                TriggerReasonText = l.TriggerReason ?? "—",
                ResultStatusText = l.ResultStatus switch
                {
                    "Success" => "● 成功",
                    "Warning" => "▲ 预警",
                    "Fail" => "✖ 失败",
                    _ => l.ResultStatus,
                },
                ResultStatus = l.ResultStatus,
                RawTime = DateTime.TryParse(l.OperationTime, out var lt) ? lt : null,
            }).ToList())
                : new List<DetailLogRowItem>();

            // 生产日志跳转：详情子表内按时间唯一精确匹配高亮（完全相等且仅一条才标记）
            var locateTargetIndex = (int?)null;
            if (locateTime is { } ht)
            {
                MarkUniqueByTime(results, ht, r => r.RawTime);
                MarkUniqueByTime(logs, ht, l => l.RawTime);
                // 高亮行所在页自动跳转（保证跳转来源行可见；未命中保持第 1 页）
                var hit = logs.FindIndex(l => l.IsLocateHighlighted);
                if (hit >= 0)
                {
                    locateTargetIndex = hit;
                }
            }

            _ui.Invoke(() =>
            {
                // 期间选中行已变化则丢弃本轮结果（防旧查询覆盖新详情）
                if (!ReferenceEquals(SelectedRow, row))
                {
                    return;
                }

                DetailCertifiedValues = new ObservableCollection<CertifiedValueRowItem>(certs);
                DetailCertifiedSharedHint = sharedHint;
                DetailResults = new ObservableCollection<AnalysisResultRowItem>(results);
                _detailLogAllCache = logs;
                ResetDetailLogPaging(locateTargetIndex);
            });
        }
        catch (Exception ex)
        {
            _errors.Collect(ErrorCodes.UnhandledException, "样品详情子表查询失败", sampleId, ex);
        }
    }

    /// <summary>清空详情面板与全部子表。</summary>
    private void ClearDetail()
    {
        Detail = null;
        DetailCertifiedValues = new ObservableCollection<CertifiedValueRowItem>();
        DetailCertifiedSharedHint = null;
        DetailResults = new ObservableCollection<AnalysisResultRowItem>();
        _detailLogAllCache = new List<DetailLogRowItem>();
        ResetDetailLogPaging();
        DetailLogs = new ObservableCollection<DetailLogRowItem>();
    }

    private static SampleDetailItem MapSctDetail(SampleRowItem s) => new()
    {
        Kind = "Sct",
        SampleId = s.SampleId,
        // 兼任孪生提示并入职旁（如 "控样（兼任 HC-01）"），关联合金仅显示合金本身
        TypeDisplay = s.PairText == "—" ? s.TypeDisplay : $"{s.TypeDisplay}（兼任 {s.PairText}）",
        AlloyTypeText = s.AlloyType ?? "—",
        ActiveText = s.IsActive ? "启用" : "已停用",
        RackPositionText = s.RackPosition ?? "—",
        DiameterText = s.DiameterText,
        MethodText = string.IsNullOrEmpty(s.AssociatedMethodText) ? "—" : s.AssociatedMethodText,
        ThicknessText = s.ThicknessText,
        MinThicknessText = s.MinThicknessText,
        UsageText = s.UsageText,
        Status = s.Status,
        StatusText = s.StatusText,
        LastUseText = s.LastUseFullText,      // 详情面板使用完整时间（表格列已同为完整格式）
        LastHeightText = s.LastHeightFullText,
        CreatedText = "—",
        RemarkText = "—",
        FailureReasonText = string.Empty,
        CanJoinQueue = false,   // SCT 样不走生产任务队列
    };

    private static SampleDetailItem MapProductionDetail(ProductionRowItem p) => new()
    {
        Kind = "Production",
        SampleId = p.SampleId,
        TypeDisplay = "生产样",
        AlloyTypeText = p.AlloyType ?? "—",
        ActiveText = "启用",
        // 生产样无架位：详情第 2 行（视图按 Kind 切「架位」/「进料位」标签）对生产样展示进料位
        RackPositionText = p.FeedPositionText,
        MethodText = p.MethodText,
        DiameterText = p.DiameterText,
        ThicknessText = "—",
        MinThicknessText = "—",
        UsageText = "—",
        Status = p.Status,
        StatusText = p.StatusText,
        LastUseText = "—",
        LastHeightText = "—",
        CreatedText = p.CreatedText,
        RemarkText = p.Remark,
        FailureReasonText = p.FailureReason ?? string.Empty,
        CanJoinQueue = p.CanJoinQueue,
    };

    /// <summary>分页/筛选/删除导致行集合整体替换后，按 SampleID 重选保持详情面板；
    /// 无选中时默认选中第一行（详情面板默认展示，样品台账/生产样档案两表生效）。</summary>
    private void RestoreSelection()
    {
        // 其余 5 张表无详情面板，不做默认选中
        if (ActiveTable is not (TableSample or TableProductionSample))
        {
            return;
        }

        var current = SelectedRow;
        var sampleId = current switch
        {
            SampleRowItem s => s.SampleId,
            ProductionRowItem p => p.SampleId,
            _ => null,
        };

        object? reselected = ActiveTable switch
        {
            TableProductionSample => (object?)ProductionRows.FirstOrDefault(r => r.SampleId == sampleId),
            _ => (object?)SctSamples.FirstOrDefault(r => r.SampleId == sampleId),
        };
        // 旧选中还在当前页则保持；否则回退到第一行（空表即 null → 清空详情）
        SelectedRow = reselected ?? ActiveTable switch
        {
            TableProductionSample => (object?)ProductionRows.FirstOrDefault(),
            _ => (object?)SctSamples.FirstOrDefault(),
        };
    }

    /// <summary>查看当前详情样品牌号的判级标准限值（生产样详情"标准详情"按钮）：按 AlloyType 查
    /// StandardGradeLookup 构建展示 VM 弹窗；未匹配到标准（历史遗留类别/空牌号）就地提示。</summary>
    [RelayCommand]
    private void ShowStandardDetail()
    {
        if (Detail is null)
        {
            return;     // 无选中详情不响应（按钮亦仅在详情卡片内可见）
        }

        var alloy = Detail.AlloyTypeText == "—" ? null : Detail.AlloyTypeText;
        var info = Correction.StandardGradeLookup.GetGradeStandard(alloy);
        if (info is null)
        {
            _dialogs.Alert("标准详情", $"未找到牌号「{alloy ?? "未知"}」对应的标准限值");
            return;
        }

        _dialogs.ShowStandardDetail(new StandardDetailViewModel(
            $"标准详情：{alloy}（{info.StandardName}）", info.NotEnteredHint, info.Rows));
    }

    // ==================== 样品注册（复用生产日志的注册弹窗模式） ====================
    /// <summary>打开样品注册弹窗：构建表单 VM（提交委托=注册服务）→ 模态弹窗；注册成功后切回样品台账表并刷新。
    /// 表单字段/校验/合金联动全部由共享 SampleRegisterFormViewModel 承载，本页不再内嵌注册表单。</summary>
    [RelayCommand]
    private void OpenSampleRegister()
    {
        // 提交委托：表单 → 注册表单数据 → 注册服务（校验/查重/入库；生产样自动入队、SCT 样仅入库即用，与生产日志入口同一服务）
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
            // 注册成功：入库已完成（生产样同时入队），切回样品台账表并刷新（新注册样品立即可见）
            ActiveTable = TableSample;
            LoadCommand.Execute(null);

            // 广播样品数据变更：主控台货架示意图与三维货架的库位占用靠此即时同步（示意图另有 30s 定时刷新兜底，三维货架只依赖本事件）
            _sampleDataChanged?.NotifySampleDataChanged();
        }
    }

    /// <summary>手动将待分析生产样加入任务队列（重启/分析失败等遗留的 PendingAnalysis 样补入队；
    /// 引擎按同类型+同目标未完成任务自动去重，重复点击安全；入队留痕由策略引擎写入全流程日志）。
    /// 成功/失败均在详情面板给出即时提示（JoinQueueMessage / JoinQueueError）。</summary>
    [RelayCommand]
    private void JoinQueue(string? sampleId)
    {
        JoinQueueMessage = null;
        JoinQueueError = null;
        if (string.IsNullOrWhiteSpace(sampleId))
        {
            JoinQueueError = "未指定样品，无法加入队列";
            return;
        }

        // 仅待分析状态允许入队；行模型不存在或已完成（Completed）提示失败原因
        var row = _allProduction.FirstOrDefault(r => string.Equals(r.SampleId, sampleId, StringComparison.Ordinal));
        if (row is null)
        {
            JoinQueueError = $"样品「{sampleId}」不存在于生产样档案，无法加入队列";
            return;
        }

        if (!row.CanJoinQueue)
        {
            JoinQueueError = $"样品「{row.SampleId}」当前状态（{row.StatusText}）不可入队，仅待分析状态可加入队列";
            return;
        }

        // 已在队列中（排队中的生产样任务）不再重复入队，红色错误提示
        var alreadyQueued = _strategyEngine.GetQueuedTasks().Any(t =>
            t.TaskType == SctTaskType.Production && string.Equals(t.SampleId, sampleId, StringComparison.Ordinal));
        if (alreadyQueued)
        {
            JoinQueueError = $"生产样「{row.SampleId}」已在任务队列中，请勿重复加入";
            return;
        }

        _strategyEngine.SubmitTask(SctTaskType.Production, sampleId, "手动加入任务队列");
        JoinQueueMessage = $"样品「{row.SampleId}」已加入任务队列";
    }

    public SamplesViewModel(
        ISctSampleRepository samples,
        IProductionSampleRepository production,
        ISctCertifiedValueRepository certifiedValues,
        IControlLimitRepository controlLimits,
        ICorrectionCoefficientRepository coefficients,
        ISctOperationLogRepository operationLogs,
        ISctStrategyEngine strategyEngine,
        SampleManager.ISampleRegistrationService registration,
        IUiDispatcher ui,
        IDialogService dialogs,
        IErrorCollector errors,
        SampleManager.ISampleDataChangeNotifier? sampleDataChanged = null,
        IGradingStandardRepository? gradingStandards = null)
    {
        _samples = samples;
        _production = production;
        _certRepo = certifiedValues;
        _limitRepo = controlLimits;
        _coeffRepo = coefficients;
        _logRepo = operationLogs;
        _gradingRepo = gradingStandards;
        _strategyEngine = strategyEngine;
        _registration = registration;
        _ui = ui;
        _dialogs = dialogs;
        _errors = errors;
        _sampleDataChanged = sampleDataChanged;
        // 订阅样品数据变更（SCT 维护操作/编排任务回喂），当前激活表即时重载（LoadCommand 内含 IsLoading 防重入）
        var notifier = sampleDataChanged ?? new SampleManager.SampleDataChangeNotifier();
        notifier.SampleDataChanged += () => _ui.Invoke(() => LoadCommand.Execute(null));
    }

    /// <summary>导航进入时加载（导航路径为 fire-and-forget；测试可 await LoadCommand.ExecuteAsync 保证确定性）。</summary>
    public void OnNavigatedTo() => LoadCommand.Execute(null);

    /// <summary>从数据库加载当前激活数据表（I/O 在后台线程，结果经 IUiDispatcher 回 UI）。</summary>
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
            await LoadActiveTableAsync();
        }
        finally
        {
            _ui.Invoke(() => IsLoading = false);
        }
    }

    /// <summary>加载样品台账（含生产样，供类型筛选切换查看）。</summary>
    private async Task LoadSamplesAsync()
    {
        var rows = await Task.Run(() => _samples.GetAll().Select(MapRow).ToList());
        _ui.Invoke(() =>
        {
            _allSctRows = rows.ToList();
            ApplyFilter(FilterKey);
        });
    }

    /// <summary>加载标准值表（按样品聚合为横向矩阵行，关联样品类型/牌号/兼任孪生信息；全量入缓存后统一分页/筛选/搜索）。</summary>
    private async Task LoadCertifiedValuesAsync()
    {
        var rows = await Task.Run(() =>
        {
            var allCerts = _certRepo.GetAll();
            var sampleMap = _samples.GetAll().ToDictionary(s => s.SampleId, StringComparer.OrdinalIgnoreCase);
            return allCerts
                .GroupBy(c => c.SampleId, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => BuildCertifiedMatrixRow(g.Key, g.ToList(), sampleMap))
                .ToList();
        });
        _ui.Invoke(() =>
        {
            _allCertified = rows;
            RefreshView();
        });
    }

    private static CertifiedValueMatrixRowItem BuildCertifiedMatrixRow(
        string sampleId,
        IReadOnlyList<SctCertifiedValue> items,
        IReadOnlyDictionary<string, SctSample> sampleMap)
    {
        sampleMap.TryGetValue(sampleId, out var sample);
        var typeKey = sample?.SampleType ?? string.Empty;
        var typeText = string.IsNullOrEmpty(typeKey) ? "—" : FormatSampleType(typeKey);
        var alloyText = string.IsNullOrWhiteSpace(sample?.AlloyType) ? "—" : sample!.AlloyType!;

        string? pairId = string.IsNullOrWhiteSpace(sample?.PairSampleId) ? null : sample!.PairSampleId;
        string? pairTypeKey = null;
        if (pairId is not null && sampleMap.TryGetValue(pairId, out var pairSample))
        {
            pairTypeKey = pairSample.SampleType;
        }
        var twinHint = pairId is not null ? $"兼任 {pairId}" : null;

        var byElement = new Dictionary<string, SctCertifiedValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item.Element))
            {
                byElement[item.Element] = item;
            }
        }

        CertifiedElementCell Cell(string element) =>
            byElement.TryGetValue(element, out var v)
                ? CertifiedElementCell.From(v)
                : CertifiedElementCell.Empty(element);

        var coreSet = new HashSet<string>(CertifiedValueFormViewModel.CoreElements, StringComparer.OrdinalIgnoreCase);
        var extras = items
            .Where(i => !string.IsNullOrWhiteSpace(i.Element) && !coreSet.Contains(i.Element))
            .OrderBy(i => i.Element, StringComparer.OrdinalIgnoreCase)
            .Select(i =>
            {
                var unit = string.IsNullOrWhiteSpace(i.Unit) ? "%" : i.Unit;
                return i.Uncertainty.HasValue
                    ? $"{i.Element}: {i.CertifiedValue:0.####}{unit}(±{i.Uncertainty.Value:0.####})"
                    : $"{i.Element}: {i.CertifiedValue:0.####}{unit}";
            })
            .ToList();
        var extraText = extras.Count > 0 ? $"另含：{string.Join("，", extras)}" : null;

        var tipParts = new List<string> { $"编号：{sampleId}", $"类型：{typeText}", $"牌号：{alloyText}" };
        if (pairId is not null)
        {
            tipParts.Add($"孪生共用：{pairId}");
        }
        if (extraText is not null)
        {
            tipParts.Add(extraText);
        }

        var searchElements = string.Join(" ", items
            .Where(i => !string.IsNullOrWhiteSpace(i.Element))
            .Select(i => i.Element)
            .Distinct(StringComparer.OrdinalIgnoreCase));

        return new CertifiedValueMatrixRowItem
        {
            SampleId = sampleId,
            SampleTypeKey = typeKey,
            SampleTypeText = typeText,
            PairSampleId = pairId,
            PairSampleTypeKey = pairTypeKey,
            TwinHintText = twinHint,
            AlloyTypeText = alloyText,
            Al = Cell("Al"),
            Si = Cell("Si"),
            Fe = Cell("Fe"),
            Cu = Cell("Cu"),
            Mg = Cell("Mg"),
            Zn = Cell("Zn"),
            Mn = Cell("Mn"),
            Ti = Cell("Ti"),
            V = Cell("V"),
            Ga = Cell("Ga"),
            ExtraElementsText = extraText,
            SampleToolTipText = string.Join("\n", tipParts),
            ElementsSearchIndex = searchElements,
        };
    }

    private static string FormatSampleType(string sampleType) => sampleType switch
    {
        SampleType.SettingUp => "标准样",
        SampleType.Control => "检查样",
        SampleType.TypeStd => "控样",
        SampleType.Production => "生产样",
        _ => sampleType,
    };

    /// <summary>加载控制限表（全量入缓存后统一分页/搜索视图）。</summary>
    private async Task LoadControlLimitsAsync()
    {
        var rows = await Task.Run(() => _limitRepo.GetAll().Select(l => new ControlLimitRowItem
        {
            LimitId = l.LimitId,
            SampleId = l.SampleId,
            Element = l.Element,
            UpperText = l.UpperLimit.ToString("0.####"),
            LowerText = l.LowerLimit.ToString("0.####"),
            LimitTypeText = l.LimitType switch
            {
                "Absolute" => "绝对限值",
                "Percent" => "百分比",
                "Sigma" => "σ 偏差",
                _ => l.LimitType,
            },
        }).ToList());
        _ui.Invoke(() =>
        {
            _allLimits = rows;
            RefreshView();
        });
    }

    /// <summary>加载校正系数表（全量入缓存后统一分页/搜索视图）。</summary>
    private async Task LoadCoefficientsAsync()
    {
        var rows = await Task.Run(() => _coeffRepo.GetAll().Select(c => new CoefficientRowItem
        {
            CoeffId = c.CoeffId,
            MethodId = c.MethodId,
            Element = c.Element,
            SlopeText = c.Slope.ToString("0.######"),
            InterceptText = c.Intercept.ToString("0.######"),
            EffectiveTimeText = c.EffectiveTime,
            SourceSampleText = c.SourceSampleId ?? "—",
            CurrentText = c.IsCurrent ? "✓ 当前有效" : "历史版本",
            ReferenceElementText = c.ReferenceElement ?? "—",
            VersionText = $"v{c.Version}",
        }).ToList());
        _ui.Invoke(() =>
        {
            _allCoeffs = rows;
            RefreshView();
        });
    }

    /// <summary>加载操作日志表（按时间倒序，全量入缓存后统一分页/搜索视图）。</summary>
    private async Task LoadOperationLogsAsync()
    {
        var rows = await Task.Run(() => _logRepo.GetAll().Select(l => new OperationLogRowItem
        {
            LogId = l.LogId,
            SampleIdText = l.SampleId ?? "—",
            OperationTypeText = l.OperationType switch
            {
                "Standardization" => "标准化",
                "ControlCheck" => "控制检查",
                "HeightMeasure" => "测高",
                SctTaskType.Archive => "归档",
                _ => l.OperationType,
            },
            TriggerReasonText = l.TriggerReason ?? "—",
            OperationTimeText = l.OperationTime,
            ResultStatusText = l.ResultStatus switch
            {
                "Success" => "● 成功",
                "Warning" => "▲ 预警",
                "Fail" => "✖ 失败",
                _ => l.ResultStatus,
            },
        }).ToList());
        _ui.Invoke(() =>
        {
            _allLogs = rows;
            RefreshView();
        });
    }

    /// <summary>加载生产样档案表（Production_Sample；全量入缓存后统一分页/专属搜索）。</summary>
    private async Task LoadProductionSamplesAsync()
    {
        var rows = await Task.Run(() => _production.GetAll().Select(MapProductionRow).ToList());
        _ui.Invoke(() =>
        {
            _allProduction = rows;
            RefreshView();
        });
    }

    /// <summary>加载分析结果表（Analysis_Result；全量入缓存后统一分页/专属搜索）。</summary>
    private async Task LoadAnalysisResultsAsync()
    {
        var rows = await Task.Run(() =>
        {
            // 牌号按 SampleID 关联生产样档案（一次后台查询内完成，避免逐行查库）；限值经牌号解析
            var alloys = _production.GetAll().ToDictionary(p => p.SampleId, p => p.AlloyType);
            return _production.GetAllResults()
                .Select(r => MapAnalysisRow(r, alloys.GetValueOrDefault(r.SampleId)))
                .ToList();
        });
        _ui.Invoke(() =>
        {
            _allAnalysisResults = rows;
            RefreshView();
        });
    }

    private static ProductionRowItem MapProductionRow(ProductionSample p) => new()
    {
        SampleId = p.SampleId,
        AlloyType = p.AlloyType,
        MethodText = p.AssociatedMethod ?? "—",
        DiameterText = FormatDiameter(p.Diameter),
        FeedPositionText = p.FeedPosition is null ? "—" : Data.Models.ProductionFeedPosition.DisplayName(p.FeedPosition),
        Status = p.Status,
        StatusText = p.Status == ProductionStatus.Completed
            ? "✓ 已完成"
            : p.FailureReason is null ? "● 待分析" : "✖ 分析失败",
        FailureReason = p.FailureReason,
        CreatedText = p.CreatedTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—",
        Remark = p.Remark ?? "—",
        RawCreated = p.CreatedTime,
    };

    /// <summary>
    /// 元素单元格文本（"浓度/限值"；浓度缺失或牌号限值未录入 → "—"）与红标判定：
    /// 限值经 StandardGradeLookup 数值解析——上限（修约比较 MeetsLimit）、区间（越界）、Al 最小含量（低于下限）判超。
    /// </summary>
    private static string BuildCell(AnalysisResult r, string element, string? alloyType, out bool exceeded)
    {
        exceeded = false;
        var concentration = r.CorrectedElements.GetValueOrDefault(element);
        if (concentration is null)
        {
            return "—";
        }
        // 有浓度但无限值依据（待定级原铝 / 不设限元素）：直接展示浓度值，不再退化为 "—" 或畸形文本
        if (!Correction.StandardGradeLookup.TryGetElementLimit(alloyType, element, out var limit)
            || (limit.Min is null && limit.Max is null))
        {
            return concentration.Value.ToString("0.####");
        }

        var limitText = limit.IsMinAl
            ? $">={limit.Min?.ToString($"0.{new string('0', limit.Decimals)}")}%"
            : limit.Max is not null && limit.Min is not null
                ? $"{limit.Min?.ToString($"0.{new string('0', limit.Decimals)}")}~{limit.Max?.ToString($"0.{new string('0', limit.Decimals)}")}%"
                : $"<={limit.Max?.ToString($"0.{new string('0', limit.Decimals)}")}%";

        if (limit.IsMinAl)
        {
            exceeded = concentration < limit.Min;
        }
        else if (limit.Min is not null && limit.Max is not null)
        {
            var rounded = Correction.CompositionStandards.RoundHalfEven(concentration.Value, limit.Decimals);
            exceeded = rounded < limit.Min || rounded > limit.Max;
        }
        else if (limit.Max is not null)
        {
            exceeded = !Correction.CompositionStandards.MeetsLimit(concentration.Value, new Correction.CompositionStandards.LimitItem(limit.Max.Value, limit.Decimals));
        }

        return $"{concentration.Value.ToString($"0.{new string('0', limit.Decimals)}")}/{limitText}";
    }

    /// <summary>构建右侧详情卡片 10 元素完整明细（Al + 9 元素：最终浓度 / 标准限值 / 超标标记）。</summary>
    private static IReadOnlyList<AnalysisElementDetailRow> BuildDetailElementRows(AnalysisResult r, string? alloyType)
    {
        var list = new List<AnalysisElementDetailRow>(CertifiedValueFormViewModel.CoreElements.Count);
        foreach (var element in CertifiedValueFormViewModel.CoreElements)
        {
            var concentration = r.CorrectedElements.GetValueOrDefault(element);
            var hasLimit = Correction.StandardGradeLookup.TryGetElementLimit(alloyType, element, out var limit);
            var hasBound = hasLimit && (limit.Min is not null || limit.Max is not null);
            var fmt = hasLimit ? $"0.{new string('0', limit.Decimals)}" : "0.####";

            var concentrationText = concentration?.ToString(fmt) ?? "—";
            var limitText = !hasBound
                ? "—"
                : limit.IsMinAl
                    ? $"≥{limit.Min!.Value.ToString(fmt)}%"
                    : limit.Min is not null && limit.Max is not null
                        ? $"{limit.Min.Value.ToString(fmt)}~{limit.Max.Value.ToString(fmt)}%"
                        : limit.Max is not null
                            ? $"≤{limit.Max.Value.ToString(fmt)}%"
                            : $"≥{limit.Min!.Value.ToString(fmt)}%";

            var exceeded = false;
            if (concentration is not null && hasBound)
            {
                if (limit.IsMinAl && limit.Min is not null)
                {
                    exceeded = concentration.Value < limit.Min.Value;
                }
                else if (limit.Min is not null && limit.Max is not null)
                {
                    var rounded = Correction.CompositionStandards.RoundHalfEven(concentration.Value, limit.Decimals);
                    exceeded = rounded < limit.Min.Value || rounded > limit.Max.Value;
                }
                else if (limit.Max is not null)
                {
                    exceeded = !Correction.CompositionStandards.MeetsLimit(
                        concentration.Value, new Correction.CompositionStandards.LimitItem(limit.Max.Value, limit.Decimals));
                }
                else if (limit.Min is not null)
                {
                    var rounded = Correction.CompositionStandards.RoundHalfEven(concentration.Value, limit.Decimals);
                    exceeded = rounded < limit.Min.Value;
                }
            }

            var statusTag = exceeded ? "【超标】" : "";
            var tip = $"{element}{statusTag}：浓度 {concentrationText}%｜限值 {limitText}";
            list.Add(new AnalysisElementDetailRow
            {
                Element = element,
                ConcentrationText = concentrationText,
                LimitText = limitText,
                IsExceeded = exceeded,
                ToolTipText = tip,
            });
        }

        return list;
    }

    /// <summary>分析结果行映射（限值查询与超标判定优先使用自动定级牌号 GradedAlloy，其次档案 AlloyType）。</summary>
    private static AnalysisResultRowItem MapAnalysisRow(AnalysisResult r, string? alloyType)
    {
        var effectiveAlloy = string.IsNullOrWhiteSpace(r.GradedAlloy) ? alloyType : r.GradedAlloy;
        var coeffText = r.CoeffVersion is { } v ? $"v{v}" : "—";
        var metaParts = new List<string>();
        if (r.CoeffVersion is { } cv)
        {
            metaParts.Add($"系数 v{cv}");
        }
        if (!string.IsNullOrWhiteSpace(r.ArchivePosition))
        {
            metaParts.Add(r.ArchivePosition);
        }

        string? exceededSummary = null;
        if (!r.IsPass)
        {
            var exceeded = Correction.StandardGradeLookup.EvaluateExceededElements(r, effectiveAlloy);
            exceededSummary = exceeded.Count > 0
                ? $"超标：{string.Join("、", exceeded.Select(e => e.Element))}"
                : "判定不合格（详见限值标准）";
        }

        var limitAlloy = Correction.StandardGradeLookup.ResolveLimitAlloy(effectiveAlloy, fallbackWidestRaw: !r.IsPass);
        var shortGraded = string.IsNullOrWhiteSpace(r.GradedAlloy)
            ? null
            : r.GradedAlloy.StartsWith($"{Correction.CompositionStandards.RawAluminumAlloyPrefix}-", StringComparison.Ordinal)
                ? r.GradedAlloy[(Correction.CompositionStandards.RawAluminumAlloyPrefix.Length + 1)..]
                : r.GradedAlloy;
        var passText = r.IsPass
            ? (string.IsNullOrWhiteSpace(shortGraded) ? "✓ 合格" : $"✓ 合格（{shortGraded}）")
            : "✖ 不合格";

        return new AnalysisResultRowItem
        {
            ResultIdText = $"#{r.ResultId}",
            SampleId = r.SampleId,
            SiCell = BuildCell(r, "Si", limitAlloy, out var siExceeded),
            SiExceeded = siExceeded,
            FeCell = BuildCell(r, "Fe", limitAlloy, out var feExceeded),
            FeExceeded = feExceeded,
            CuCell = BuildCell(r, "Cu", limitAlloy, out var cuExceeded),
            CuExceeded = cuExceeded,
            MgCell = BuildCell(r, "Mg", limitAlloy, out var mgExceeded),
            MgExceeded = mgExceeded,
            ZnCell = BuildCell(r, "Zn", limitAlloy, out var znExceeded),
            ZnExceeded = znExceeded,
            MnCell = BuildCell(r, "Mn", limitAlloy, out var mnExceeded),
            MnExceeded = mnExceeded,
            TiCell = BuildCell(r, "Ti", limitAlloy, out var tiExceeded),
            TiExceeded = tiExceeded,
            VCell = BuildCell(r, "V", limitAlloy, out var vExceeded),
            VExceeded = vExceeded,
            GaCell = BuildCell(r, "Ga", limitAlloy, out var gaExceeded),
            GaExceeded = gaExceeded,
            AlCell = BuildCell(r, "Al", limitAlloy, out var alExceeded),
            AlExceeded = alExceeded,
            CoeffVersionText = coeffText,
            PassText = passText,
            IsPass = r.IsPass,
            ExceededSummaryText = exceededSummary,
            MetaText = metaParts.Count > 0 ? string.Join(" · ", metaParts) : "—",
            ElementRows = BuildDetailElementRows(r, limitAlloy),
            ResultStatusText = r.ResultStatus switch
            {
                AnalysisResultStatus.Success => "● 成功",
                AnalysisResultStatus.Warning => "▲ 预警",
                AnalysisResultStatus.Fail => "✖ 失败",
                _ => r.ResultStatus,
            },
            ArchiveText = r.ArchivePosition ?? "—（未归档）",
            TimeText = r.OperationTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—",
            RawTime = r.OperationTime,
        };
    }

    /// <summary>切换数据表：仅接受 TableOptions 中登记的键；设置属性触发加载并等待其完成（确定性）。</summary>
    [RelayCommand]
    private async Task SetTableAsync(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || TableOptions.All(o => o.Key != key))
        {
            return;
        }

        if (ActiveTable == key)
        {
            return;
        }

        ActiveTable = key;
        await _activeTableLoad;
    }

    /// <summary>打开「新增 / 补录认证标准值」弹窗；保存成功后重载标准值表并广播变更。</summary>
    [RelayCommand]
    private async Task OpenAddCertifiedValuesAsync()
    {
        DeleteError = null;
        var options = await Task.Run(BuildCertifiedSampleOptions);
        var initial = options.FirstOrDefault();
        var form = new CertifiedValueFormViewModel(
            isEditMode: false,
            sampleOptions: options,
            initialSample: initial,
            loadExisting: id => _certRepo.GetBySampleId(id),
            submitAsync: SubmitCertifiedValuesAsync);

        if (_dialogs.ShowEditCertifiedValues(form))
        {
            await LoadCertifiedValuesAsync();
            _sampleDataChanged?.NotifySampleDataChanged();
        }
    }

    /// <summary>打开「编辑认证标准值」弹窗（锁定当前样品，自动回填已有标准值）。</summary>
    [RelayCommand]
    private async Task EditCertifiedValuesAsync(CertifiedValueMatrixRowItem? row)
    {
        if (row is null || IsLoading)
        {
            return;
        }

        DeleteError = null;
        var twinHint = row.PairSampleId is not null
            ? $"该样品与孪生档案「{row.PairSampleId}」为同一物理样品，保存后自动共用此套认证标准值。"
            : null;
        var option = new CertifiedSampleOption(
            row.SampleId,
            row.SampleId,
            row.SampleTypeText,
            row.AlloyTypeText,
            twinHint);
        var form = new CertifiedValueFormViewModel(
            isEditMode: true,
            sampleOptions: new[] { option },
            initialSample: option,
            loadExisting: id => _certRepo.GetBySampleId(id),
            submitAsync: SubmitCertifiedValuesAsync);

        if (_dialogs.ShowEditCertifiedValues(form))
        {
            await LoadCertifiedValuesAsync();
            _sampleDataChanged?.NotifySampleDataChanged();
        }
    }

    /// <summary>构建新增/补录弹窗的可选 SCT 主样列表（过滤孪生副样以免双写；未录标准值优先排前）。</summary>
    private IReadOnlyList<CertifiedSampleOption> BuildCertifiedSampleOptions()
    {
        var samples = _samples.GetAll();
        var byId = samples.ToDictionary(s => s.SampleId, StringComparer.OrdinalIgnoreCase);
        var existingSampleIds = new HashSet<string>(
            _certRepo.GetAll().Select(c => c.SampleId),
            StringComparer.OrdinalIgnoreCase);

        var list = new List<(bool HasCert, CertifiedSampleOption Option)>();
        foreach (var s in samples)
        {
            // 兼任孪生共享主样一份标准值：跳过孪生副样，避免出现双份标准值
            if (!string.IsNullOrWhiteSpace(s.PairSampleId) && byId.TryGetValue(s.PairSampleId, out var pair))
            {
                var selfHasCert = existingSampleIds.Contains(s.SampleId);
                var pairHasCert = existingSampleIds.Contains(pair.SampleId);
                var isSecondaryTwin = (!selfHasCert && pairHasCert)
                    || (!selfHasCert && !pairHasCert
                        && s.SampleType == SampleType.TypeStd
                        && pair.SampleType == SampleType.Control);
                if (isSecondaryTwin)
                {
                    continue;
                }
            }

            var hasCert = existingSampleIds.Contains(s.SampleId);
            var typeText = FormatSampleType(s.SampleType);
            var alloyText = string.IsNullOrWhiteSpace(s.AlloyType) ? "—" : s.AlloyType!;
            var twinHint = !string.IsNullOrWhiteSpace(s.PairSampleId)
                ? $"该样品与孪生档案「{s.PairSampleId}」为同一物理样品，保存后自动共用此套认证标准值。"
                : null;
            var statusSuffix = hasCert ? "（已有标准值）" : "";
            var alloySegment = string.IsNullOrWhiteSpace(s.AlloyType) ? "" : $" · {s.AlloyType}";
            var display = $"{s.SampleId} · {typeText}{alloySegment}{statusSuffix}";

            list.Add((hasCert, new CertifiedSampleOption(s.SampleId, display, typeText, alloyText, twinHint)));
        }

        return list
            .OrderBy(x => x.HasCert)
            .ThenBy(x => x.Option.SampleId, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Option)
            .ToList();
    }

    private async Task<string?> SubmitCertifiedValuesAsync(string sampleId, IReadOnlyList<SctCertifiedValue> values)
    {
        try
        {
            await Task.Run(() => _certRepo.ReplaceBySampleId(sampleId, values));
            return null;
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            _errors.Collect(ErrorCodes.SctSampleMaintainFailed, "认证标准值保存失败", sampleId, ex);
            return $"保存失败：{ex.Message}";
        }
    }

    /// <summary>按样品批量清空全部标准值（弹窗二次确认；失败经统一错误链上报）。</summary>
    [RelayCommand]
    private async Task DeleteCertifiedValueAsync(CertifiedValueMatrixRowItem? row)
    {
        if (row is null || IsLoading)
        {
            return;
        }

        DeleteError = null;
        var twinNotice = row.PairSampleId is not null
            ? $"\n该样品与孪生档案「{row.PairSampleId}」共用标准值，删除后将同步清空展示。"
            : string.Empty;
        if (!_dialogs.Confirm("清空认证标准值", $"确认删除样品「{row.SampleId}」的全部认证标准值？\n删除后不可恢复。{twinNotice}"))
        {
            return;
        }

        try
        {
            await Task.Run(() => _certRepo.DeleteBySampleId(row.SampleId));
            await LoadCertifiedValuesAsync();
            _sampleDataChanged?.NotifySampleDataChanged();
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            DeleteError = $"删除失败：{ex.Message}";
            _errors.Collect(ErrorCodes.SampleDeleteFailed, "标准值删除失败", row.SampleId, ex);
        }
    }

    /// <summary>加载判定标准表（全量入缓存后统一分页/搜索视图；每行对应一个具体牌号）。</summary>
    private async Task LoadGradingStandardsAsync()
    {
        var rows = await Task.Run(() =>
        {
            var list = _gradingRepo?.GetAll() ?? Correction.CompositionStandards.CreateInitialStandards();
            return list.Select(MapGradingStandardRow).ToList();
        });
        _ui.Invoke(() =>
        {
            _allGradingStandards = rows;
            RefreshView();
        });
    }

    private static GradingStandardRowItem MapGradingStandardRow(GradingStandard s)
    {
        static string FormatNum(double v, int dec) => v.ToString($"0.{new string('0', dec)}");
        static string FormatElem(GradingStandard std, string el)
        {
            if (!std.ElementLimits.TryGetValue(el, out var spec))
            {
                return "—";
            }

            if (spec.Min is not null && spec.Max is not null)
            {
                return $"{FormatNum(spec.Min.Value, spec.Decimals)}~{FormatNum(spec.Max.Value, spec.Decimals)}";
            }
            if (spec.Max is not null)
            {
                return $"≤{FormatNum(spec.Max.Value, spec.Decimals)}";
            }
            if (spec.Min is not null)
            {
                return $"≥{FormatNum(spec.Min.Value, spec.Decimals)}";
            }

            return "—";
        }

        return new GradingStandardRowItem
        {
            StandardId = s.StandardId,
            Category = s.Category,
            Grade = s.Grade,
            DisplayName = string.IsNullOrWhiteSpace(s.DisplayName) ? s.Grade : s.DisplayName,
            AliasText = string.IsNullOrWhiteSpace(s.Alias) ? "—" : s.Alias,
            StandardCode = s.StandardCode,
            AlText = s.AlMin is not null ? $"≥{FormatNum(s.AlMin.Value, 2)}" : "—",
            SiText = FormatElem(s, "Si"),
            FeText = FormatElem(s, "Fe"),
            CuText = FormatElem(s, "Cu"),
            MgText = FormatElem(s, "Mg"),
            ZnText = FormatElem(s, "Zn"),
            MnText = FormatElem(s, "Mn"),
            TiText = FormatElem(s, "Ti"),
            VText = FormatElem(s, "V"),
            GaText = FormatElem(s, "Ga"),
            OtherSingleText = s.OtherSingleMax is not null ? $"≤{FormatNum(s.OtherSingleMax.Value, s.OtherSingleDecimals)}" : "—",
            TotalImpurityText = s.TotalImpurityMax is not null ? $"≤{FormatNum(s.TotalImpurityMax.Value, s.TotalImpurityDecimals)}" : "—",
        };
    }

    /// <summary>打开「新增判定标准」弹窗；保存成功后刷新内存标准快照并重载当前表。</summary>
    [RelayCommand]
    private async Task OpenAddGradingStandardAsync()
    {
        if (_gradingRepo is null)
        {
            return;
        }

        DeleteError = null;
        var form = new GradingStandardFormViewModel(async entity =>
        {
            try
            {
                return await Task.Run<string?>(() =>
                {
                    if (_gradingRepo.GetByAlloyType(entity.AlloyType) is not null)
                    {
                        return $"判定标准已存在：{entity.AlloyType}";
                    }

                    _gradingRepo.Insert(entity);
                    Correction.CompositionStandards.LoadFrom(_gradingRepo.GetAll());
                    return null;
                });
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex)
            {
                _errors.Collect(ErrorCodes.SampleInsertFailed, "判定标准写入失败", entity.AlloyType, ex);
                return $"入库失败：{ex.Message}";
            }
        });

        if (_dialogs.ShowAddGradingStandard(form))
        {
            await LoadGradingStandardsAsync();
        }
    }

    /// <summary>删除判定标准（弹窗二次确认；删除后即时同步运行时标准快照并重载）。</summary>
    [RelayCommand]
    private async Task DeleteGradingStandardAsync(GradingStandardRowItem? row)
    {
        if (row is null || IsLoading || _gradingRepo is null)
        {
            return;
        }

        DeleteError = null;
        if (!_dialogs.Confirm("删除判定标准", $"确认删除牌号「{row.Category}-{row.Grade}」的判定标准？\n删除后不可恢复，注册牌号列表与判级标准将同步移除该牌号。"))
        {
            return;
        }

        try
        {
            await Task.Run(() =>
            {
                _gradingRepo.Delete(row.StandardId);
                Correction.CompositionStandards.LoadFrom(_gradingRepo.GetAll());
            });
            await LoadGradingStandardsAsync();
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            DeleteError = $"删除失败：{ex.Message}";
            _errors.Collect(ErrorCodes.SampleDeleteFailed, "判定标准删除失败", $"{row.Category}-{row.Grade}", ex);
        }
    }

    /// <summary>删除控制限（弹窗二次确认；失败经统一错误链上报）。</summary>
    [RelayCommand]
    private async Task DeleteControlLimitAsync(ControlLimitRowItem? row)
    {
        if (row is null || IsLoading)
        {
            return;
        }

        DeleteError = null;
        if (!_dialogs.Confirm("删除控制限", $"确认删除样品「{row.SampleId}」元素「{row.Element}」的控制限？\n删除后不可恢复。"))
        {
            return;
        }

        try
        {
            await Task.Run(() => _limitRepo.Delete(row.LimitId));
            await LoadControlLimitsAsync();
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            DeleteError = $"删除失败：{ex.Message}";
            _errors.Collect(ErrorCodes.SampleDeleteFailed, "控制限删除失败", row.SampleId, ex);
        }
    }

    /// <summary>删除校正系数版本（弹窗二次确认；删除破坏版本化历史，文案注明不可恢复）。</summary>
    [RelayCommand]
    private async Task DeleteCoefficientAsync(CoefficientRowItem? row)
    {
        if (row is null || IsLoading)
        {
            return;
        }

        DeleteError = null;
        if (!_dialogs.Confirm("删除校正系数", $"确认删除「{row.MethodId}」元素「{row.Element}」的 {row.VersionText} 系数版本？\n删除后不可恢复，将破坏版本化历史。"))
        {
            return;
        }

        try
        {
            await Task.Run(() => _coeffRepo.Delete(row.CoeffId));
            await LoadCoefficientsAsync();
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            DeleteError = $"删除失败：{ex.Message}";
            _errors.Collect(ErrorCodes.SampleDeleteFailed, "校正系数删除失败", null, ex);
        }
    }

    /// <summary>删除操作日志（弹窗二次确认；删除破坏审计留痕，文案注明不可恢复）。</summary>
    [RelayCommand]
    private async Task DeleteOperationLogAsync(OperationLogRowItem? row)
    {
        if (row is null || IsLoading)
        {
            return;
        }

        DeleteError = null;
        if (!_dialogs.Confirm("删除操作日志", $"确认删除「{row.SampleIdText}」的操作日志（{row.OperationTypeText} {row.OperationTimeText}）？\n删除后不可恢复，将破坏审计留痕。"))
        {
            return;
        }

        try
        {
            await Task.Run(() => _logRepo.Delete(row.LogId));
            await LoadOperationLogsAsync();
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            DeleteError = $"删除失败：{ex.Message}";
            _errors.Collect(ErrorCodes.SampleDeleteFailed, "操作日志删除失败", null, ex);
        }
    }

    /// <summary>切换类型筛选。</summary>
    [RelayCommand]
    private void SetFilter(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        FilterKey = key;
        if (key == FilterAll)
        {
            // 点「全部」= 查看所有数据：清空当前表搜索框（setter 已按表路由触发刷新，HasSearchText 联动水印）
            SearchText = string.Empty;
        }

        // 切换类型筛选回到第 1 页
        RefreshView(resetPage: true);
    }

    private void ApplyFilter(string key)
    {
        FilterKey = key;
        RefreshView();
    }

    /// <summary>搜索命令：关键词变化后回到第 1 页刷新（回车/按钮触发，对当前激活表生效）。
    /// 无命中时保留当前数据页并弹窗提示（不再清空表格）。</summary>
    [RelayCommand]
    private void Search()
    {
        RefreshView(resetPage: true, keepPageWhenEmpty: true);
        if (_lastSearchKeptPage)
        {
            var keyword = SearchText?.Trim();
            _dialogs.Alert("未找到数据", $"未找到与「{keyword}」匹配的数据，已保留当前数据页。");
        }
    }

    /// <summary>筛选 + 关键词过滤 + 分页切片统一入口（按当前激活表分发到对应集合）。</summary>
    private void RefreshView(bool resetPage = false, bool keepPageWhenEmpty = false)
    {
        // 关键词按激活表路由（各表缓存独立，切表互不影响）
        var keyword = SearchText?.Trim();
        _lastSearchKeptPage = false;
        switch (ActiveTable)
        {
            case TableCertifiedValue:
                IEnumerable<CertifiedValueMatrixRowItem> certQuery = _allCertified;
                if (CertifiedTypeFilterKey != FilterAll)
                {
                    certQuery = certQuery.Where(r =>
                        string.Equals(r.SampleTypeKey, CertifiedTypeFilterKey, StringComparison.Ordinal)
                        || string.Equals(r.PairSampleTypeKey, CertifiedTypeFilterKey, StringComparison.Ordinal));
                }

                ApplyPagedView(
                    certQuery.ToList(),
                    r => Matches(r.SampleId, keyword)
                         || Matches(r.PairSampleId, keyword)
                         || Matches(r.SampleTypeText, keyword)
                         || Matches(r.AlloyTypeText, keyword)
                         || Matches(r.ElementsSearchIndex, keyword),
                    resetPage,
                    keepPageWhenEmpty,
                    page => CertifiedValues = new ObservableCollection<CertifiedValueMatrixRowItem>(page));
                break;
            case TableControlLimit:
                ApplyPagedView(_allLimits, r => Matches(r.SampleId, keyword) || Matches(r.Element, keyword), resetPage, keepPageWhenEmpty,
                    page => ControlLimitRows = new ObservableCollection<ControlLimitRowItem>(page));
                break;
            case TableCoefficient:
                ApplyPagedView(_allCoeffs, r => Matches(r.MethodId, keyword) || Matches(r.Element, keyword) || Matches(r.SourceSampleText, keyword), resetPage, keepPageWhenEmpty,
                    page => CoefficientRows = new ObservableCollection<CoefficientRowItem>(page));
                break;
            case TableOperationLog:
                ApplyPagedView(_allLogs, r => Matches(r.SampleIdText, keyword) || Matches(r.OperationTypeText, keyword) || Matches(r.TriggerReasonText, keyword), resetPage, keepPageWhenEmpty,
                    page => OperationLogRows = new ObservableCollection<OperationLogRowItem>(page));
                break;
            case TableProductionSample:
                // 生产样档案表：一级分类（纯铝/铸造铝/变形铝）+ 状态筛选 + 入库日期筛选 + 关键词
                IEnumerable<ProductionRowItem> productionQuery = _allProduction;
                if (ProductionGradeFilterKey != ProductionGradeAll)
                {
                    // 类别匹配：命中裸类别（如纯铝待定级 "纯铝"）或 "类别-" 前缀（定级后 "纯铝-Al99.70"）；历史遗留格式仅"全部"可见
                    productionQuery = productionQuery.Where(r =>
                    {
                        var alloy = r.AlloyType ?? string.Empty;
                        return string.Equals(alloy, ProductionGradeFilterKey, StringComparison.Ordinal)
                            || alloy.StartsWith($"{ProductionGradeFilterKey}-", StringComparison.Ordinal);
                    });
                }
                if (!string.IsNullOrEmpty(ProductionStatusFilter?.Key))
                {
                    // "Failed" 非状态机值：按失败原因非空判定（分析失败回退待分析并记录 FailureReason）；
                    // "Pending"（待分析）须排除失败回退样（Pending && 无失败原因），与 Failed/Completed 三分支互斥
                    productionQuery = ProductionStatusFilter.Key switch
                    {
                        "Failed" => productionQuery.Where(r => r.HasFailure),
                        "Pending" => productionQuery.Where(r => r.Status == ProductionStatus.Pending && !r.HasFailure),
                        _ => productionQuery.Where(r => r.Status == ProductionStatus.Completed),
                    };
                }

                if (ProductionDateFilter is { } date)
                {
                    productionQuery = productionQuery.Where(r => r.RawCreated?.Date == date.Date);
                }

                ApplyPagedView(productionQuery.ToList(), r => Matches(r.SampleId, keyword)
                    || Matches(r.AlloyType, keyword) || Matches(r.Status, keyword), resetPage, keepPageWhenEmpty,
                    page => ProductionRows = new ObservableCollection<ProductionRowItem>(page));
                break;
            case TableAnalysisResult:
                // 分析结果表：关键词按表路由
                ApplyPagedView(_allAnalysisResults, r => Matches(r.SampleId, keyword) || Matches(r.ArchiveText, keyword)
                    || Matches(r.ResultStatusText, keyword), resetPage, keepPageWhenEmpty,
                    page => AnalysisResultRows = new ObservableCollection<AnalysisResultRowItem>(page));
                break;
            case TableGradingStandard:
                ApplyPagedView(_allGradingStandards, r => Matches(r.Category, keyword) || Matches(r.Grade, keyword)
                    || Matches(r.DisplayName, keyword) || Matches(r.StandardCode, keyword) || Matches(r.AliasText, keyword),
                    resetPage, keepPageWhenEmpty,
                    page => GradingStandardRows = new ObservableCollection<GradingStandardRowItem>(page));
                break;
            default:
                // 样品台账：类型筛选 + 状态筛选 + 关键词
                var filtered = FilterKey == FilterAll
                    ? _allSctRows
                    : _allSctRows.Where(r => r.SampleTypeKey == FilterKey);
                if (!string.IsNullOrEmpty(StatusFilter?.Key))
                {
                    filtered = filtered.Where(r => r.Status == StatusFilter.Key);
                }

                ApplyPagedView(filtered.ToList(), r => Matches(r.SampleId, keyword), resetPage, keepPageWhenEmpty,
                    page => SctSamples = new ObservableCollection<SampleRowItem>(page));
                break;
        }

        RestoreSelection();   // 行集合整体替换后按 SampleID 重选，保持详情面板
    }

    /// <summary>上次刷新是否因搜索无命中而保留了原数据页（Search 据此弹窗提示）。</summary>
    private bool _lastSearchKeptPage;

    /// <summary>通用分页切片：统计总量/页数 → 收敛页码 → 输出当前页行。
    /// keepPageWhenEmpty（搜索路径）：过滤后为空且关键词非空时保留原数据页不动，仅置标记供弹窗提示。</summary>
    private void ApplyPagedView<T>(IReadOnlyList<T> source, Func<T, bool>? predicate, bool resetPage, bool keepPageWhenEmpty, Action<List<T>> sink)
    {
        IEnumerable<T> query = source;
        if (predicate is not null)
        {
            query = query.Where(predicate);
        }

        var list = query.ToList();
        var keyword = SearchText?.Trim();
        if (keepPageWhenEmpty && list.Count == 0 && !string.IsNullOrEmpty(keyword))
        {
            _lastSearchKeptPage = true;     // 无命中：保留当前数据页，不更新任何分页状态
            return;
        }

        TotalCount = list.Count;
        TotalPages = Math.Max(1, (int)Math.Ceiling(list.Count / (double)PageSize));
        if (resetPage || CurrentPage > TotalPages)
        {
            CurrentPage = resetPage ? 1 : TotalPages;
        }

        sink(list.Skip((CurrentPage - 1) * PageSize).Take(PageSize).ToList());
    }

    /// <summary>关键词模糊匹配（忽略大小写；空关键词恒命中；"—" 占位不参与命中）。</summary>
    private static bool Matches(string? text, string? keyword)
    {
        if (string.IsNullOrEmpty(keyword))
        {
            return true;
        }

        return !string.IsNullOrEmpty(text)
            && text != "—"
            && text.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>回首页（已在第 1 页时禁用）。</summary>
    [RelayCommand(CanExecute = nameof(HasPrevPage))]
    private void FirstPage()
    {
        CurrentPage = 1;
        RefreshView();
    }

    /// <summary>上一页（第 1 页时禁用）。</summary>
    [RelayCommand(CanExecute = nameof(HasPrevPage))]
    private void PrevPage() => GoToPage(CurrentPage - 1);

    /// <summary>下一页（末页时禁用）。</summary>
    [RelayCommand(CanExecute = nameof(HasNextPage))]
    private void NextPage() => GoToPage(CurrentPage + 1);

    /// <summary>跳转到指定页码（越界收敛到有效范围）。</summary>
    [RelayCommand]
    private void GoToPage(int page)
    {
        var target = CompatMath.Clamp(page, 1, TotalPages);
        if (target == CurrentPage)
        {
            return;
        }

        CurrentPage = target;
        RefreshView();
    }

    /// <summary>分页脚页码输入框内容（跳页用；解析失败忽略不清空，便于修正）。</summary>
    [ObservableProperty]
    private string _pageJumpInput = string.Empty;

    /// <summary>页脚「跳转」：解析输入页码直达（经 GoToPage 收敛越界），非法输入忽略。</summary>
    [RelayCommand]
    private void JumpToPage()
    {
        if (!int.TryParse(PageJumpInput?.Trim(), out var page))
        {
            return;
        }

        GoToPage(page);
        PageJumpInput = string.Empty;
    }

    // ==================== 样品删除（弹窗确认，危险操作） ====================

    /// <summary>删除：先弹窗确认（不动行数据），确认后按行类型事务级联删除——
    /// SCT 样删 样品+标准值+控制限（操作日志保留）；生产样删 档案+全部分析结果。
    /// 参数取 object：SelectedRow 为样品台账/生产样档案两表共享，两类型都会走到按钮 CanExecute，
    /// 强类型 RelayCommand&lt;T&gt; 对类型不符的参数会抛 ArgumentException（进程崩溃），故此处宽容判型。</summary>
    [RelayCommand]
    private async Task DeleteAsync(object? parameter)
    {
        if (parameter is not (SampleRowItem or ProductionRowItem) || IsLoading)
        {
            return;
        }

        DeleteError = null;
        if (parameter is SampleRowItem row)
        {
            // 兼任孪生（PairSampleId 互指，同一物理样品双角色）：任一方删除对方同步级联删除，
            // 避免残留悬空档案（孪生标准值靠 PairSampleId 回退主样，主样删除后回退源即丢失）
            var pairHint = string.IsNullOrEmpty(row.PairSampleId)
                ? string.Empty
                : $"\n该样品与兼任孪生档案「{row.PairSampleId}」为同一物理样品，将一并删除。";
            if (!_dialogs.Confirm("删除样品", $"确认删除样品「{row.SampleId}」？\n将级联删除其标准值与控制限（操作日志保留）。{pairHint}"))
            {
                return;
            }

            var snapshot = row;
            var pairId = snapshot.PairSampleId;
            try
            {
                await Task.Run(() =>
                {
                    // 单事务删除本体 + 孪生（含双方控制限/标准值；孪生不存在时仅删本体）
                    _samples.DeletePairWithChildren(snapshot.SampleId);
                    // 队列联动：档案已删，排队中的关联任务一并移除（置已取消留痕；执行中/已终结不受影响）
                    _strategyEngine.RemoveQueuedTasksBySample(snapshot.SampleId);
                    if (!string.IsNullOrEmpty(pairId))
                    {
                        _strategyEngine.RemoveQueuedTasksBySample(pairId);
                    }
                });
                _ui.Invoke(() =>
                {
                    // 台账同步移除本体与孪生行（孪生行可能不在当前加载页，按编号过滤兜底）
                    _allSctRows = _allSctRows
                        .Where(r => !ReferenceEquals(r, snapshot) && r.SampleId != pairId)
                        .ToList();
                    // 删除成功即清空当前表搜索关键词：被删样多为按关键词定位，保留过滤会残留空视图（恢复完整列表）
                    SearchText = string.Empty;
                    ApplyFilter(FilterKey);
                });
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex)
            {
                DeleteError = $"删除失败：{ex.Message}";
                _errors.Collect(ErrorCodes.SampleDeleteFailed, "样品删除失败", snapshot.SampleId, ex);
            }
            return;
        }

        // 生产样：事务级联删除 档案 + 全部分析结果
        var production = (ProductionRowItem)parameter;
        if (!_dialogs.Confirm("删除生产样品", $"确认删除生产样品「{production.SampleId}」？\n将级联删除其全部分析结果。"))
        {
            return;
        }

        try
        {
            await Task.Run(() =>
            {
                _production.DeleteWithResults(production.SampleId);
                // 队列联动：档案已删，排队中的关联任务一并移除（置已取消留痕；执行中/已终结不受影响）
                _strategyEngine.RemoveQueuedTasksBySample(production.SampleId);
            });
            _ui.Invoke(() =>
            {
                _allProduction = _allProduction.Where(r => !ReferenceEquals(r, production)).ToList();
                _allAnalysisResults = _allAnalysisResults
                    .Where(r => !string.Equals(r.SampleId, production.SampleId, StringComparison.Ordinal))
                    .ToList();
                // 删除成功即清空当前表搜索关键词：被删样多为按关键词定位，保留过滤会残留空视图（恢复完整列表）
                SearchText = string.Empty;
                RefreshView();
            });
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            DeleteError = $"删除失败：{ex.Message}";
            _errors.Collect(ErrorCodes.SampleDeleteFailed, "生产样品删除失败", production.SampleId, ex);
        }
    }

    private static SampleRowItem MapRow(SctSample s) => new()
    {
        SampleId = s.SampleId,
        SampleTypeKey = s.SampleType,
        TypeDisplay = s.SampleType switch
        {
            SampleType.SettingUp => "标准样",
            SampleType.Control => "检查样",
            SampleType.TypeStd => "控样",
            SampleType.Production => "生产样",
            _ => s.SampleType,
        },
        AlloyType = s.AlloyType,
        PairText = s.PairSampleId ?? "—",
        PairSampleId = s.PairSampleId,
        IsActive = s.IsActive,
        RackPosition = s.RackPosition,
        // 直径可空（存量库补列 NULL 或非正数显示 "—"）
        DiameterText = FormatDiameter(s.Diameter),
        AssociatedMethodText = s.AssociatedMethod ?? string.Empty,
        // 厚度未知（新注册未填初始厚度，存 0 哨兵）显示 "—"
        ThicknessText = s.CurrentThickness > 0 ? $"{s.CurrentThickness:0.0#} / {s.InitialThickness:0.0#}" : "—",
        MinThicknessText = $"{s.MinThickness:0.0#}",
        UsageText = $"{s.UsageCount}/{s.MaxUsageCount}",
        Status = s.Status,
        // 档案状态列只展示三种业务状态：正常 / 需测高 / 过薄（Warning 引擎从不写入，归一为正常展示）
        StatusText = s.Status switch
        {
            SampleStatus.NeedMeasure => "▲ 需测高",
            SampleStatus.Disabled => "✖ 过薄",
            _ => "● 正常",
        },
        LastHeightText = s.LastHeightCheckTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—",
        LastUseText = s.LastUseTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—",
        LastHeightFullText = s.LastHeightCheckTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—",
        LastUseFullText = s.LastUseTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—",
    };

    /// <summary>样品直径展示格式化（mm，与厚度展示口径一致；空值或非正数显示 "—"）。</summary>
    private static string FormatDiameter(double? diameter) =>
        diameter is > 0 ? $"{diameter.Value:0.0#}" : "—";
}
