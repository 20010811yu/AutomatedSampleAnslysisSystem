namespace SpectroscopicAnalysis.Host.SampleManager;

/// <summary>
/// 样品注册表单数据（纯数据，与 UI 无关；字符串保留原始输入，解析/校验在服务内）。
/// 字段与共享注册表单 ViewModel（SampleRegisterFormViewModel）一致。
/// </summary>
public sealed class SampleRegisterForm
{
    /// <summary>样品类型键（SampleType.Production/SettingUp/Control/TypeStd）。</summary>
    public string SampleType { get; set; } = Data.Models.SampleType.Production;

    /// <summary>样品编号（手输，全库唯一）。</summary>
    public string SampleId { get; set; } = string.Empty;

    /// <summary>分析方法（生产样必选）。</summary>
    public string? AnalysisMethod { get; set; }

    /// <summary>关联合金（生产样/控样/勾选兼任的检查样必填；其余禁填）。</summary>
    public string? AlloyType { get; set; }

    /// <summary>检查样兼任控样（true 时同事务创建 TypeStd 孪生档案：编号 -T 后缀、同架位、互指 PairSampleId）。</summary>
    public bool RegisterAsTypeStdTwin { get; set; }

    /// <summary>注册数量文本（仅生产样使用；≥1 整数，默认 1，一次自动注册 N 个、编号连续自动生成）。</summary>
    public string Quantity { get; set; } = "1";

    /// <summary>货架位置（SCT 样必填，全库唯一）。</summary>
    public string? RackPosition { get; set; }

    /// <summary>进料位编码（仅生产样必填：M01 手动进料位 / CA 进料带A / CB 进料带B，见 ProductionFeedPosition）。</summary>
    public string? FeedPosition { get; set; }

    /// <summary>初始厚度文本（SCT 样非必填；填了须 >0 且 > 最小厚度，留空则注册后强制先测高）。</summary>
    public string InitialThickness { get; set; } = string.Empty;

    /// <summary>最小厚度文本（SCT 样必填，>0）。</summary>
    public string MinThickness { get; set; } = string.Empty;

    /// <summary>样品直径文本（mm；所有类型样品必填，>0）。</summary>
    public string Diameter { get; set; } = string.Empty;

    /// <summary>最大使用次数文本（SCT 样必填，≥1）。</summary>
    public string MaxUsageCount { get; set; } = string.Empty;

    /// <summary>认证标准值输入行（仅检查样/控样可填；Al + 9 元素逐行，字符串保留原始输入，解析在注册服务）。</summary>
    public IReadOnlyList<CertifiedValueInput> CertifiedValues { get; set; } = Array.Empty<CertifiedValueInput>();
}

/// <summary>注册表单单个元素的认证标准值输入行（纯数据，与 UI 无关）。</summary>
public sealed class CertifiedValueInput
{
    /// <summary>元素符号（Al/Si/Fe/Cu/Mg/Zn/Mn/Ti/V/Ga，只读）。</summary>
    public string Element { get; init; } = string.Empty;

    /// <summary>标准值文本（可留空=不设限；填了须为 (0,100] 数值）。</summary>
    public string ValueText { get; set; } = string.Empty;

    /// <summary>不确定度文本（可留空；填了须为 ≥0 数值）。</summary>
    public string UncertaintyText { get; set; } = string.Empty;
}
