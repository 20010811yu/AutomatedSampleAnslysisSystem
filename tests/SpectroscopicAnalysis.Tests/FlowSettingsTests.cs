using System.IO;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>分析流程设置测试：JSON 往返、文件缺失/损坏回默认值、去向文案与异常配置归一。</summary>
public sealed class FlowSettingsTests : IDisposable
{
    private readonly string _path =
        Path.Combine(Path.GetTempPath(), $"flow-test-{Guid.NewGuid():N}.json");

    [Fact]
    public void JSON往返_保存后读取一致()
    {
        var store = new JsonFlowSettingsStore(_path);
        store.Save(new FlowSettings
        {
            ProductionSteps = SampleFlowStep.Milling | SampleFlowStep.Archive,
            SctSteps = SampleFlowStep.HeightMeasure | SampleFlowStep.Marking,
            QualifiedArchiveBox = 4,
            WastePlacement = 2,
        });

        var loaded = new JsonFlowSettingsStore(_path).Load();
        Assert.Equal(SampleFlowStep.Milling | SampleFlowStep.Archive, loaded.ProductionSteps);
        Assert.Equal(SampleFlowStep.HeightMeasure | SampleFlowStep.Marking, loaded.SctSteps);
        Assert.Equal(4, loaded.QualifiedArchiveBox);
        Assert.Equal(2, loaded.WastePlacement);
        Assert.Equal("归档盒4", loaded.QualifiedTarget);
        Assert.Equal("归档盒2", loaded.WasteTarget);
    }

    [Fact]
    public void 文件缺失_返回默认值()
    {
        var loaded = new JsonFlowSettingsStore(_path).Load();
        Assert.Equal(SampleFlowStep.None, loaded.ProductionSteps);
        Assert.Equal(SampleFlowStep.None, loaded.SctSteps);
        Assert.Equal(1, loaded.QualifiedArchiveBox);
        Assert.Equal(0, loaded.WastePlacement);
        Assert.Equal("废料滑槽", loaded.WasteTarget);
    }

    [Fact]
    public void 文件损坏_回退默认值()
    {
        File.WriteAllText(_path, "{ 不是合法 JSON");
        var loaded = new JsonFlowSettingsStore(_path).Load();
        Assert.Equal(SampleFlowStep.None, loaded.ProductionSteps);
    }

    [Fact]
    public void 异常配置归一_序号越界收敛且废料盒不与合格料盒相同()
    {
        var settings = new FlowSettings { QualifiedArchiveBox = 99, WastePlacement = 2 };
        settings.Normalize();
        Assert.Equal(FlowSettings.ArchiveBoxCount, settings.QualifiedArchiveBox);   // 越界收敛到上限 6
        Assert.NotEqual(settings.WastePlacement, settings.QualifiedArchiveBox);

        // 废料盒=合格料盒：合格料盒自动调到其他盒
        var conflict = new FlowSettings { QualifiedArchiveBox = 3, WastePlacement = 3 };
        conflict.Normalize();
        Assert.Equal(3, conflict.WastePlacement);
        Assert.NotEqual(3, conflict.QualifiedArchiveBox);

        // 废料位（0）不与任何合格料盒冲突
        var chute = new FlowSettings { QualifiedArchiveBox = 1, WastePlacement = 0 };
        chute.Normalize();
        Assert.Equal(1, chute.QualifiedArchiveBox);
        Assert.Equal("废料滑槽", chute.WasteTarget);
    }

    public void Dispose()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }
}
