namespace SpectroscopicAnalysis.Host.Data.Models;

/// <summary>样品状态（与任务清单状态机枚举命名一致，禁止自创状态名）。</summary>
public static class SampleStatus
{
    public const string Normal = "Normal";
    public const string NeedMeasure = "NeedMeasure";
    public const string Warning = "Warning";
    public const string Disabled = "Disabled";
}

/// <summary>样品类型（SCT 样品 + 生产样品）。</summary>
public static class SampleType
{
    public const string SettingUp = "SettingUp";
    public const string Control = "Control";
    public const string TypeStd = "TypeStd";
    public const string Production = "Production";

    /// <summary>类型键 → 中文显示名（下拉/台账展示用；入库与表单流转仍为英文键）。</summary>
    public static readonly IReadOnlyDictionary<string, string> DisplayNames = new Dictionary<string, string>
    {
        [Production] = "生产样品",
        [SettingUp] = "标准样",
        [Control] = "检查样",
        [TypeStd] = "控样",
    };
}

/// <summary>样品类型下拉选项（键 + 中文名成对；SelectedValue 取 Key 入库，Display 仅展示）。</summary>
public sealed record SampleTypeOption(string Key, string Display);

/// <summary>样品档案（表 SCT_Sample，字段见任务清单 2.1）。</summary>
public sealed class SctSample
{
    public string SampleId { get; set; } = string.Empty;
    public string SampleType { get; set; } = string.Empty;
    public string? AlloyType { get; set; }
    public string? RackPosition { get; set; }
    public string? AssociatedMethod { get; set; }
    /// <summary>兼任孪生档案编号（检查样 ↔ 控样互指；同一物理样品双角色，空=无兼任）。</summary>
    public string? PairSampleId { get; set; }
    public double InitialThickness { get; set; }
    public double CurrentThickness { get; set; }
    public double MinThickness { get; set; }
    /// <summary>样品直径（mm；表级可空兼容存量数据，注册表单必填 > 0）。</summary>
    public double? Diameter { get; set; }
    public int UsageCount { get; set; }
    public int MaxUsageCount { get; set; }
    public string Status { get; set; } = SampleStatus.Normal;
    public DateTime? LastUseTime { get; set; }
    public DateTime? LastHeightCheckTime { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? CreatedTime { get; set; }
}
