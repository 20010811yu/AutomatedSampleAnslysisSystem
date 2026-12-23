namespace SpectroscopicAnalysis.Host.Workflow;

/// <summary>
/// 可选流程步骤（主控台勾选，位标志组合）。视觉选点与激发默认勾选、可取消（2026-12-23 起同为可选项）——
/// 全不勾选时任务仅执行抓取/放置。
/// </summary>
[Flags]
public enum SampleFlowStep
{
    /// <summary>未勾选任何步骤。</summary>
    None = 0,

    /// <summary>测高（任务执行前测一次厚度）。</summary>
    HeightMeasure = 1,

    /// <summary>铣削（铣床未接入时经接口返回跳过，不失败）。</summary>
    Milling = 2,

    /// <summary>激光打标（打印指令未接入前为占位留痕）。</summary>
    Marking = 4,

    /// <summary>归档（生产样按判定分流到合格料盒/废料去向；SCT 样仅对过薄不合格样废弃）。</summary>
    Archive = 8,

    /// <summary>视觉选点（默认勾选；取消后任务跳过视觉直接用默认激发位）。</summary>
    VisionSelect = 16,

    /// <summary>激发分析（默认勾选；取消后生产样不分析保持待分析、SCT 任务跳过激发与系数/次数更新）。</summary>
    Spark = 32,
}

/// <summary>分析流程执行阶段（固定顺序：测高 → 铣削 → 视觉选点 → 激发 → 打标 → 归档）。</summary>
public enum SampleFlowStage
{
    /// <summary>测高。</summary>
    HeightMeasure,

    /// <summary>铣削。</summary>
    Milling,

    /// <summary>视觉选点。</summary>
    VisionSelect,

    /// <summary>激发分析。</summary>
    Spark,

    /// <summary>激光打标。</summary>
    Marking,

    /// <summary>归档放置。</summary>
    Archive,
}

/// <summary>按勾选步骤展开为固定顺序的执行阶段列表与流程描述文本（供编排与队列展示共用）。</summary>
public static class SampleFlow
{
    /// <summary>展开为固定顺序的执行阶段（六个步骤均按勾选包含；全不勾选返回空列表）。</summary>
    public static IReadOnlyList<SampleFlowStage> Resolve(SampleFlowStep steps)
    {
        var stages = new List<SampleFlowStage>();
        if (steps.HasFlag(SampleFlowStep.HeightMeasure))
        {
            stages.Add(SampleFlowStage.HeightMeasure);
        }

        if (steps.HasFlag(SampleFlowStep.Milling))
        {
            stages.Add(SampleFlowStage.Milling);
        }

        if (steps.HasFlag(SampleFlowStep.VisionSelect))
        {
            stages.Add(SampleFlowStage.VisionSelect);
        }

        if (steps.HasFlag(SampleFlowStep.Spark))
        {
            stages.Add(SampleFlowStage.Spark);
        }

        if (steps.HasFlag(SampleFlowStep.Marking))
        {
            stages.Add(SampleFlowStage.Marking);
        }

        if (steps.HasFlag(SampleFlowStep.Archive))
        {
            stages.Add(SampleFlowStage.Archive);
        }

        return stages;
    }

    /// <summary>流程描述文本（如「测高→铣削→视觉选点→激发」；全不勾选为「视觉选点→激发」）。</summary>
    public static string Describe(SampleFlowStep steps) =>
        string.Join("→", Resolve(steps).Select(StageName));

    /// <summary>阶段中文名（队列「流程」列与日志摘要共用）。</summary>
    public static string StageName(SampleFlowStage stage) => stage switch
    {
        SampleFlowStage.HeightMeasure => "测高",
        SampleFlowStage.Milling => "铣削",
        SampleFlowStage.VisionSelect => "视觉选点",
        SampleFlowStage.Spark => "激发",
        SampleFlowStage.Marking => "打标",
        SampleFlowStage.Archive => "归档",
        _ => stage.ToString(),
    };
}
