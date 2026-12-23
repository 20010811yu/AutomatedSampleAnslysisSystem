using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>SampleFlow 流程模型测试：固定顺序展开、必选流程恒包含、描述文本。</summary>
public sealed class SampleFlowTests
{
    [Fact]
    public void 全不勾选_仅必选的视觉选点与激发()
    {
        Assert.Equal(
            [SampleFlowStage.VisionSelect, SampleFlowStage.Spark],
            SampleFlow.Resolve(SampleFlowStep.None));
        Assert.Equal("视觉选点→激发", SampleFlow.Describe(SampleFlowStep.None));
    }

    [Fact]
    public void 全部勾选_按固定顺序展开()
    {
        var stages = SampleFlow.Resolve(
            SampleFlowStep.Marking | SampleFlowStep.HeightMeasure | SampleFlowStep.Archive | SampleFlowStep.Milling);
        Assert.Equal(
        [
            SampleFlowStage.HeightMeasure, SampleFlowStage.Milling,
            SampleFlowStage.VisionSelect, SampleFlowStage.Spark,
            SampleFlowStage.Marking, SampleFlowStage.Archive,
        ], stages);
        Assert.Equal("测高→铣削→视觉选点→激发→打标→归档", SampleFlow.Describe(SampleFlowStep.Marking | SampleFlowStep.HeightMeasure | SampleFlowStep.Archive | SampleFlowStep.Milling));
    }

    [Fact]
    public void 部分勾选_可选步骤按勾选包含_顺序不变()
    {
        // 乱序组合位标志，展开仍按固定顺序：测高 → 视觉选点 → 激发 → 归档
        var stages = SampleFlow.Resolve(SampleFlowStep.Archive | SampleFlowStep.HeightMeasure);
        Assert.Equal(
        [
            SampleFlowStage.HeightMeasure, SampleFlowStage.VisionSelect,
            SampleFlowStage.Spark, SampleFlowStage.Archive,
        ], stages);
    }
}
