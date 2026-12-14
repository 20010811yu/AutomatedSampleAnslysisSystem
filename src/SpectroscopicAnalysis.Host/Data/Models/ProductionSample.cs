namespace SpectroscopicAnalysis.Host.Data.Models;

/// <summary>生产样品分析状态（Production_Sample 专用状态机，与 SCT 样品状态互不影响）。
/// 仅两种：注册后待分析 → 分析完成置已完成；分析失败不作为独立状态，状态回待分析并记录 FailureReason。</summary>
public static class ProductionStatus
{
    public const string Pending = "PendingAnalysis";
    public const string Completed = "Completed";
}

/// <summary>分析结果状态（Analysis_Result；与 SCT 操作日志结果状态一致）。</summary>
public static class AnalysisResultStatus
{
    public const string Success = "Success";
    public const string Warning = "Warning";
    public const string Fail = "Fail";
}

/// <summary>生产样品档案（表 Production_Sample，取通用样品表的生产样子集独立建表）。</summary>
public sealed class ProductionSample
{
    public string SampleId { get; set; } = string.Empty;
    public string SampleType { get; set; } = "Production";
    public string? AlloyType { get; set; }
    public string? RackPosition { get; set; }
    public string? AssociatedMethod { get; set; }
    /// <summary>样品直径（mm；表级可空兼容存量数据，注册表单必填 > 0）。</summary>
    public double? Diameter { get; set; }
    public string Status { get; set; } = ProductionStatus.Pending;
    public DateTime? CreatedTime { get; set; }
    public string? Remark { get; set; }
    /// <summary>失败原因（分析失败时记录，状态回待分析；正常为 NULL）。</summary>
    public string? FailureReason { get; set; }
}

/// <summary>分析结果（表 Analysis_Result，每个生产样 1 条或多条；GNR 最终浓度 + 系数版本可追溯）。</summary>
public sealed class AnalysisResult
{
    public long ResultId { get; set; }
    public string SampleId { get; set; } = string.Empty;
    public string? RawIntensity { get; set; }
    /// <summary>元素最终浓度（GNR 协议 v1.3 命令 160 返回值，仪器已应用最近标准化系数；键=元素名 Si/Fe/Cu/Mg/Zn/Mn/Ti/V/Ga/Al；缺失元素无键或 null）。</summary>
    public Dictionary<string, double?> CorrectedElements { get; set; } = new();
    public int? CoeffVersion { get; set; }
    public bool IsPass { get; set; } = true;
    public string ResultStatus { get; set; } = AnalysisResultStatus.Success;
    public string? ArchivePosition { get; set; }
    public DateTime? OperationTime { get; set; }
    /// <summary>本次分析自动定级得出的牌号（如原铝定级 "纯铝-Al99.70"；未定级/非原铝/定级失败为 null）。</summary>
    public string? GradedAlloy { get; set; }
}
