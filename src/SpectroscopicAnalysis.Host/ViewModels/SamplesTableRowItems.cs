using SpectroscopicAnalysis.Host.Data.Models;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>支持生产日志跳转时间匹配高亮的行模型（RawTime 参与最近匹配，IsLocateHighlighted 驱动视图着色）。</summary>
public interface ILocateHighlightRow
{
    /// <summary>原始操作时间（生产日志跳转的时间匹配用；不绑定 UI）。</summary>
    DateTime? RawTime { get; }

    /// <summary>是否为生产日志跳转的时间匹配行（视图 DataTrigger 高亮底色）。</summary>
    bool IsLocateHighlighted { get; set; }
}

/// <summary>
/// 样品档案页「切换数据表」的 4 张子表行展示模型（领域数据 → 展示文本映射，开发规范 3.3）。
/// 与 SampleRowItem 同模式：数值格式化 / 枚举中文化在 VM 层完成，View 只做绑定。
/// </summary>

/// <summary>标准值明细行（SCT_CertifiedValue；右侧样品详情面板只读子表用）。</summary>
public sealed class CertifiedValueRowItem
{
    /// <summary>主键（单条删除用）。</summary>
    public long Id { get; init; }
    public string SampleId { get; init; } = string.Empty;
    public string Element { get; init; } = string.Empty;
    public string ValueText { get; init; } = string.Empty;
    public string Unit { get; init; } = string.Empty;
    public string UncertaintyText { get; init; } = "—";
}

/// <summary>标准值矩阵表的单元素展示单元（双行紧凑：上行主值 + 下行灰字 ±不确定度；纯展示模型，不含 WPF 类型）。</summary>
public sealed class CertifiedElementCell
{
    public string ValueText { get; init; } = "—";
    public string UncertaintyText { get; init; } = string.Empty;
    public bool HasValue { get; init; }
    public bool HasUncertainty { get; init; }
    public string ToolTipText { get; init; } = string.Empty;

    public static CertifiedElementCell Empty(string element) => new()
    {
        ValueText = "—",
        UncertaintyText = string.Empty,
        HasValue = false,
        HasUncertainty = false,
        ToolTipText = $"{element}：未录入",
    };

    public static CertifiedElementCell From(Data.Models.SctCertifiedValue value)
    {
        var valText = value.CertifiedValue.ToString("0.####");
        var unit = string.IsNullOrWhiteSpace(value.Unit) ? "%" : value.Unit;
        var hasUnc = value.Uncertainty.HasValue;
        var uncText = hasUnc ? $"±{value.Uncertainty!.Value:0.####}" : string.Empty;
        return new CertifiedElementCell
        {
            ValueText = valText,
            UncertaintyText = uncText,
            HasValue = true,
            HasUncertainty = hasUnc,
            ToolTipText = hasUnc
                ? $"{value.Element}：{valText} {unit}（不确定度 {uncText}）"
                : $"{value.Element}：{valText} {unit}",
        };
    }
}

/// <summary>标准值矩阵行（SCT_CertifiedValue 按样品聚合：每行一个样品，横向展开 Al 及 9 元素与类型/牌号上下文）。</summary>
public sealed class CertifiedValueMatrixRowItem
{
    public string SampleId { get; init; } = string.Empty;
    /// <summary>主样类型键（SettingUp/Control/TypeStd；无档案为空串）。</summary>
    public string SampleTypeKey { get; init; } = string.Empty;
    /// <summary>主样类型中文展示（标准样/检查样/控样；无档案为 —）。</summary>
    public string SampleTypeText { get; init; } = "—";
    /// <summary>兼任孪生档案编号（无则 null）。</summary>
    public string? PairSampleId { get; init; }
    /// <summary>兼任孪生类型键（筛选匹配用，如检查样兼任控样时为 TypeStd）。</summary>
    public string? PairSampleTypeKey { get; init; }
    /// <summary>兼任孪生下行提示（如「兼任 CTL-01-T」，无则 null）。</summary>
    public string? TwinHintText { get; init; }
    /// <summary>关联牌号展示（无则 —）。</summary>
    public string AlloyTypeText { get; init; } = "—";

    public CertifiedElementCell Al { get; init; } = CertifiedElementCell.Empty("Al");
    public CertifiedElementCell Si { get; init; } = CertifiedElementCell.Empty("Si");
    public CertifiedElementCell Fe { get; init; } = CertifiedElementCell.Empty("Fe");
    public CertifiedElementCell Cu { get; init; } = CertifiedElementCell.Empty("Cu");
    public CertifiedElementCell Mg { get; init; } = CertifiedElementCell.Empty("Mg");
    public CertifiedElementCell Zn { get; init; } = CertifiedElementCell.Empty("Zn");
    public CertifiedElementCell Mn { get; init; } = CertifiedElementCell.Empty("Mn");
    public CertifiedElementCell Ti { get; init; } = CertifiedElementCell.Empty("Ti");
    public CertifiedElementCell V { get; init; } = CertifiedElementCell.Empty("V");
    public CertifiedElementCell Ga { get; init; } = CertifiedElementCell.Empty("Ga");

    /// <summary>除 Al+9 元素外的额外元素摘要（兼容历史/种子数据中的 Cr/Ni 等；无则 null）。</summary>
    public string? ExtraElementsText { get; init; }
    /// <summary>样品编号单元格完整悬停说明（含编号/类型/牌号/孪生/额外元素）。</summary>
    public string SampleToolTipText { get; init; } = string.Empty;
    /// <summary>已录入元素符号拼接索引（供搜索框按元素名检索）。</summary>
    public string ElementsSearchIndex { get; init; } = string.Empty;
}

/// <summary>控制限行（ControlLimit）。</summary>
public sealed class ControlLimitRowItem
{
    /// <summary>主键（删除命令参数）。</summary>
    public long LimitId { get; init; }
    public string SampleId { get; init; } = string.Empty;
    public string Element { get; init; } = string.Empty;
    public string UpperText { get; init; } = string.Empty;
    public string LowerText { get; init; } = string.Empty;
    public string LimitTypeText { get; init; } = string.Empty;
}

/// <summary>校正系数行（CorrectionCoefficient，只读）。</summary>
public sealed class CoefficientRowItem
{
    public long CoeffId { get; init; }
    public string MethodId { get; init; } = string.Empty;
    public string Element { get; init; } = string.Empty;
    public string SlopeText { get; init; } = string.Empty;
    public string InterceptText { get; init; } = string.Empty;
    public string EffectiveTimeText { get; init; } = string.Empty;
    public string SourceSampleText { get; init; } = "—";
    public string CurrentText { get; init; } = string.Empty;
    public string ReferenceElementText { get; init; } = "—";
    public string VersionText { get; init; } = string.Empty;
}

/// <summary>SCT 操作日志行（SCT_OperationLog，只读；生产监控页生产样/SCT 分表与样品档案操作日志共用）。</summary>
public sealed class OperationLogRowItem
{
    public const string GradingNone = "None";
    public const string GradingPass = "Pass";
    public const string GradingFail = "Fail";

    public long LogId { get; init; }
    public string SampleIdText { get; init; } = "—";
    /// <summary>原始 SampleID（类型筛选/跳转关联用；不绑定 UI）。</summary>
    public string RawSampleId { get; init; } = string.Empty;
    public string OperationTypeText { get; init; } = string.Empty;
    /// <summary>合金类型展示（样品档案查询；无档案或未填显示 —，生产日志列用）。</summary>
    public string AlloyTypeText { get; init; } = "—";
    public string TriggerReasonText { get; init; } = "—";
    /// <summary>开始时间展示（生产样=注册提交时刻，SCT 样=指令下发时刻；未采集/历史行显示 —）。</summary>
    public string StartTimeText { get; init; } = "—";
    /// <summary>完成时间展示（全部流程执行完成后的记录时刻）。</summary>
    public string OperationTimeText { get; init; } = string.Empty;
    public string ResultStatusText { get; init; } = string.Empty;
    /// <summary>原始结果状态键（Success/Warning/Fail；驱动视图文字语义着色 DataTrigger）。</summary>
    public string RawResultStatus { get; init; } = string.Empty;
    /// <summary>原始操作时间串（日期过滤/排序用；不绑定 UI）。</summary>
    public string RawOperationTime { get; init; } = string.Empty;
    /// <summary>是否归属生产样日志分表（true=生产样日志；false=SCT 操作日志）。</summary>
    public bool IsProductionLog { get; init; }
    /// <summary>生产样分析判定状态键（None/Pass/Fail；驱动「分析判定」彩色徽章 DataTrigger）。</summary>
    public string GradingStatus { get; init; } = GradingNone;
    /// <summary>生产样分析判定展示文本（✓ 合格 / ✖ 不合格 / —）。</summary>
    public string GradingText { get; init; } = "—";
    /// <summary>不合格时的超标元素短列表（如「Si、Fe」；合格或无超标为 null）。</summary>
    public string? ExceededElementsText { get; init; }
    /// <summary>分析判定悬停明细（实测与限值对比；无判定时为 null）。</summary>
    public string? GradingToolTipText { get; init; }
}

/// <summary>判定标准行（Grading_Standard，按牌号一行展示 10 元素与杂质限值，支持新增与删除）。</summary>
public sealed class GradingStandardRowItem
{
    public long StandardId { get; init; }
    public string Category { get; init; } = string.Empty;
    public string Grade { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string AliasText { get; init; } = "—";
    public string StandardCode { get; init; } = string.Empty;
    public string AlText { get; init; } = "—";
    public string SiText { get; init; } = "—";
    public string FeText { get; init; } = "—";
    public string CuText { get; init; } = "—";
    public string MgText { get; init; } = "—";
    public string ZnText { get; init; } = "—";
    public string MnText { get; init; } = "—";
    public string TiText { get; init; } = "—";
    public string VText { get; init; } = "—";
    public string GaText { get; init; } = "—";
    public string OtherSingleText { get; init; } = "—";
    public string TotalImpurityText { get; init; } = "—";
}


/// <summary>报警行（主控台「报警面板」，来源 ErrorCollector 内存报警表快照，最新在前）。</summary>
public sealed class AlarmRowItem
{
    public long AlarmId { get; init; }
    public string TimeText { get; init; } = string.Empty;
    public string ErrorCodeText { get; init; } = string.Empty;
    public string MessageText { get; init; } = string.Empty;
    /// <summary>样品上下文（无关联显示 —；仅 ToolTip 用）。</summary>
    public string SampleIdText { get; init; } = "—";
    /// <summary>整行文案（时间/错误码/消息在 VM 拼接；有样品上下文才追加「（样品 …）」，无样品报警不显示空占位）。</summary>
    public string DisplayText { get; init; } = string.Empty;
    /// <summary>是否已确认（视图淡化徽章并隐藏确认按钮）。</summary>
    public bool IsAcknowledged { get; init; }
}

/// <summary>全流程日志行（主控台「运行日志」面板，来源 SystemLogCollector 快照，最新在前）。</summary>
public sealed class SystemLogRowItem
{
    public string TimeText { get; init; } = string.Empty;
    /// <summary>类目（应用/PLC连接/VM方案加载/设备操作/报警 等）。</summary>
    public string CategoryText { get; init; } = string.Empty;
    public string MessageText { get; init; } = string.Empty;
    /// <summary>等级（Info/Warning/Failed；视图按等级着色）。</summary>
    public string Level { get; init; } = "Info";
}

/// <summary>货架示意库位（主控台「货架示意」模块；5 行×5 列）。颜色按样品状态区分。</summary>
public sealed class RackSlotItem
{
    /// <summary>库位状态：Empty（灰）/ Normal（蓝=可用）/ NeedMeasure（黄）/ Disabled（红）/ ManualDisabled（橙=人工禁用）。</summary>
    public const string StateEmpty = "Empty";
    public const string StateNormal = "Normal";
    public const string StateNeedMeasure = "NeedMeasure";
    public const string StateDisabled = "Disabled";
    public const string StateManualDisabled = "ManualDisabled";
    /// <summary>手动进料位（三维监控 M01）与进料带待夹取位（CA/CB）专用：PLC 报有料时显示的生产样，固定生产样色。</summary>
    public const string StateProduction = "Production";
    /// <summary>分析样货架专用：待分析（黄）/ 已完成（绿）。</summary>
    public const string StatePending = "Pending";
    public const string StateCompleted = "Completed";

    /// <summary>架位编号（A01…E08）。</summary>
    public string PositionCode { get; init; } = string.Empty;
    /// <summary>占用样品编号（空闲为空串）。</summary>
    public string SampleIdText { get; init; } = string.Empty;
    /// <summary>是否被样品占用（占位计数用）。</summary>
    public bool IsOccupied { get; init; }
    /// <summary>库位状态（驱动格子底色）。</summary>
    public string SlotState { get; init; } = StateEmpty;
    /// <summary>状态中文（ToolTip 用）。</summary>
    public string StateText { get; init; } = "空位";
    /// <summary>ToolTip 完整文案（占用=样品号+状态中文；空位=「空位」）。</summary>
    public string ToolTipText { get; init; } = "空位";

    /// <summary>SCT 样品 → 库位状态映射（Status 优先：过薄报废红、需测高黄，均不受人工停用影响；
    /// 仅 Status 正常且被人工停用才展示橙「人工禁用」。货架卡与三维监控库位渲染共用同一映射）。</summary>
    public static (string State, string StateText) StateFor(SctSample s)
    {
        return s.Status switch
        {
            SampleStatus.Disabled => (StateDisabled, "过薄"),
            SampleStatus.NeedMeasure => (StateNeedMeasure, "需测高"),
            _ when !s.IsActive => (StateManualDisabled, "人工禁用"),
            _ => (StateNormal, "可用"),
        };
    }
}

/// <summary>货架示意行（一行 8 个库位）。</summary>
public sealed class RackRowItem
{
    /// <summary>行标识（A–E）。</summary>
    public string RowLabel { get; init; } = string.Empty;
    public List<RackSlotItem> Slots { get; init; } = new();
}