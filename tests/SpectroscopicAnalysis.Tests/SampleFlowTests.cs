using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>SampleFlow 流程模型测试：六步骤条件包含、固定顺序展开、描述文本（视觉选点/激发同为可选项）。</summary>
public sealed class SampleFlowTests
{
    [Fact]
    public void 全不勾选_阶段为空()
    {
        Assert.Empty(SampleFlow.Resolve(SampleFlowStep.None));
        Assert.Equal(string.Empty, SampleFlow.Describe(SampleFlowStep.None));
    }

    [Fact]
    public void 默认组合_仅视觉选点与激发()
    {
        Assert.Equal(
            [SampleFlowStage.VisionSelect, SampleFlowStage.Spark],
            SampleFlow.Resolve(SampleFlowStep.VisionSelect | SampleFlowStep.Spark));
        Assert.Equal("视觉选点→激发", SampleFlow.Describe(SampleFlowStep.VisionSelect | SampleFlowStep.Spark));
    }

    [Fact]
    public void 全部勾选_按固定顺序展开()
    {
        var all = SampleFlowStep.HeightMeasure | SampleFlowStep.Milling | SampleFlowStep.VisionSelect
            | SampleFlowStep.Spark | SampleFlowStep.Marking | SampleFlowStep.Archive;
        Assert.Equal(
        [
            SampleFlowStage.HeightMeasure, SampleFlowStage.Milling,
            SampleFlowStage.VisionSelect, SampleFlowStage.Spark,
            SampleFlowStage.Marking, SampleFlowStage.Archive,
        ], SampleFlow.Resolve(all));
        Assert.Equal("测高→铣削→视觉选点→激发→打标→归档", SampleFlow.Describe(all));
    }

    [Fact]
    public void 部分勾选_可选步骤按勾选包含_顺序不变()
    {
        // 乱序组合位标志，展开仍按固定顺序：测高 → 激发 → 归档（未勾选视觉/铣削/打标）
        var steps = SampleFlowStep.Archive | SampleFlowStep.HeightMeasure | SampleFlowStep.Spark;
        Assert.Equal(
        [
            SampleFlowStage.HeightMeasure, SampleFlowStage.Spark, SampleFlowStage.Archive,
        ], SampleFlow.Resolve(steps));
        Assert.Equal("测高→激发→归档", SampleFlow.Describe(steps));
    }
}
