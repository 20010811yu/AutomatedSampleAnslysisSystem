namespace SpectroscopicAnalysis.Host.Data.Models;

/// <summary>生产样品分析状态（Production_Sample 专用状态机，与 SCT 样品状态互不影响）。
/// 仅两种：注册后待分析 → 分析完成置已完成；分析失败不作为独立状态，状态回待分析并记录 FailureReason。</summary>
public static class ProductionStatus
{
    public const string Pending = "PendingAnalysis";
    public const string Completed = "Completed";
}

/// <summary>生产样进料位编码（表 Production_Sample.FeedPosition；与三维监控进料放料位库位号同一套编码）。</summary>
public static class ProductionFeedPosition
{
    /// <summary>手动进料位（三维监控 M01）。</summary>
    public const string Manual = "M01";

    /// <summary>进料带A 待夹取位（三维监控 CA）。</summary>
    public const string BeltA = "CA";

    /// <summary>进料带B 待夹取位（三维监控 CB）。</summary>
    public const string BeltB = "CB";

    /// <summary>全部合法进料位（注册校验用）。</summary>
    public static readonly string[] All = [Manual, BeltA, BeltB];

    /// <summary>进料位中文显示名（未知编码原样返回；空值由展示层处理为 "—"）。</summary>
    public static string DisplayName(string code) => code switch
    {
        Manual => "手动进料位",
        BeltA => "进料带A",
        BeltB => "进料带B",
        _ => code,
    };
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
    public string? AssociatedMethod { get; set; }
    /// <summary>样品直径（mm；表级可空兼容存量数据，注册表单必填 > 0）。</summary>
    public double? Diameter { get; set; }
    /// <summary>进料位编码（M01 手动进料位 / CA 进料带A / CB 进料带B；注册表单必填，存量行为 NULL 显示 "—"）。</summary>
    public string? FeedPosition { get; set; }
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
