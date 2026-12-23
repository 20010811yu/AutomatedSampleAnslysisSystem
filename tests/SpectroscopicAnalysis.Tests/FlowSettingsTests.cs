using System.IO;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>分析流程设置测试：JSON 往返、文件缺失/损坏回默认值、双废料去向与三盒互斥归一、旧版本迁移。</summary>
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
            ProductionSteps = SampleFlowStep.Milling | SampleFlowStep.Archive | SampleFlowStep.Spark,
            SctSteps = SampleFlowStep.HeightMeasure | SampleFlowStep.Marking | SampleFlowStep.VisionSelect,
            QualifiedArchiveBox = 4,
            ProductionWastePlacement = 2,
            SctWastePlacement = 5,
        });

        var loaded = new JsonFlowSettingsStore(_path).Load();
        Assert.Equal(SampleFlowStep.Milling | SampleFlowStep.Archive | SampleFlowStep.Spark, loaded.ProductionSteps);
        Assert.Equal(SampleFlowStep.HeightMeasure | SampleFlowStep.Marking | SampleFlowStep.VisionSelect, loaded.SctSteps);
        Assert.Equal(4, loaded.QualifiedArchiveBox);
        Assert.Equal(2, loaded.ProductionWastePlacement);
        Assert.Equal(5, loaded.SctWastePlacement);
        Assert.Equal("归档盒4", loaded.QualifiedTarget);
        Assert.Equal("归档盒2", loaded.ProductionWasteTarget);
        Assert.Equal("归档盒5", loaded.SctWasteTarget);
        Assert.Equal(FlowSettings.CurrentVersion, loaded.Version);
    }

    [Fact]
    public void 文件缺失_返回默认值_视觉与激发默认勾选()
    {
        var loaded = new JsonFlowSettingsStore(_path).Load();
        Assert.Equal(SampleFlowStep.VisionSelect | SampleFlowStep.Spark, loaded.ProductionSteps);
        Assert.Equal(SampleFlowStep.VisionSelect | SampleFlowStep.Spark, loaded.SctSteps);
        Assert.Equal(1, loaded.QualifiedArchiveBox);
        Assert.Equal(0, loaded.ProductionWastePlacement);
        Assert.Equal(0, loaded.SctWastePlacement);
        Assert.Equal("废料滑槽", loaded.ProductionWasteTarget);
        Assert.Equal("废料滑槽", loaded.SctWasteTarget);
    }

    [Fact]
    public void 文件损坏_回退默认值()
    {
        File.WriteAllText(_path, "{ 不是合法 JSON");
        var loaded = new JsonFlowSettingsStore(_path).Load();
        Assert.Equal(SampleFlowStep.VisionSelect | SampleFlowStep.Spark, loaded.ProductionSteps);
    }

    [Fact]
    public void 异常配置归一_序号越界收敛且三盒互不相同()
    {
        var settings = new FlowSettings { QualifiedArchiveBox = 99, ProductionWastePlacement = 2, SctWastePlacement = 2 };
        settings.Normalize();
        Assert.Equal(FlowSettings.ArchiveBoxCount, settings.QualifiedArchiveBox);   // 越界收敛到上限 6
        Assert.NotEqual(settings.QualifiedArchiveBox, settings.ProductionWastePlacement);
        Assert.NotEqual(settings.ProductionWastePlacement, settings.SctWastePlacement);   // 两废料盒互不相同

        // 合格料盒=生产废料盒：生产废料调到空闲盒
        var conflict = new FlowSettings { QualifiedArchiveBox = 3, ProductionWastePlacement = 3, SctWastePlacement = 0 };
        conflict.Normalize();
        Assert.Equal(3, conflict.QualifiedArchiveBox);
        Assert.NotEqual(3, conflict.ProductionWastePlacement);

        // 合格料盒=SCT 废料盒：SCT 废料调到空闲盒
        var sctConflict = new FlowSettings { QualifiedArchiveBox = 2, ProductionWastePlacement = 0, SctWastePlacement = 2 };
        sctConflict.Normalize();
        Assert.NotEqual(2, sctConflict.SctWastePlacement);

        // 三者全同：按 合格料 → 生产废料 → SCT 废料 顺序依次调开
        var allSame = new FlowSettings { QualifiedArchiveBox = 5, ProductionWastePlacement = 5, SctWastePlacement = 5 };
        allSame.Normalize();
        Assert.Equal(5, allSame.QualifiedArchiveBox);
        Assert.NotEqual(5, allSame.ProductionWastePlacement);
        Assert.All(new[] { allSame.QualifiedArchiveBox, allSame.ProductionWastePlacement, allSame.SctWastePlacement },
            n => Assert.Single(new[] { allSame.QualifiedArchiveBox, allSame.ProductionWastePlacement, allSame.SctWastePlacement }, x => x == n));

        // 废料位（0）不与任何盒冲突
        var chute = new FlowSettings { QualifiedArchiveBox = 1, ProductionWastePlacement = 0, SctWastePlacement = 0 };
        chute.Normalize();
        Assert.Equal(1, chute.QualifiedArchiveBox);
        Assert.Equal("废料滑槽", chute.ProductionWasteTarget);
        Assert.Equal("废料滑槽", chute.SctWasteTarget);
    }

    [Fact]
    public void 旧版本文件迁移_补上视觉与激发勾选_旧废料字段废弃()
    {
        // 旧结构：无 Version（=0）、无视觉/激发位、单一 WastePlacement 字段
        File.WriteAllText(_path,
            "{\"ProductionSteps\":2,\"SctSteps\":0,\"QualifiedArchiveBox\":1,\"WastePlacement\":3}");
        var loaded = new JsonFlowSettingsStore(_path).Load();

        Assert.Equal(SampleFlowStep.Milling | SampleFlowStep.VisionSelect | SampleFlowStep.Spark, loaded.ProductionSteps);
        Assert.Equal(SampleFlowStep.VisionSelect | SampleFlowStep.Spark, loaded.SctSteps);
        Assert.Equal(FlowSettings.CurrentVersion, loaded.Version);
        Assert.Equal(0, loaded.ProductionWastePlacement);   // 旧 WastePlacement 废弃：重置为废料位
        Assert.Equal(0, loaded.SctWastePlacement);
    }

    [Fact]
    public void 当前版本文件_不强制补勾选()
    {
        // Version=1 的文件取消视觉/激发应原样保留（可选语义）
        var store = new JsonFlowSettingsStore(_path);
        store.Save(new FlowSettings { ProductionSteps = SampleFlowStep.None, SctSteps = SampleFlowStep.HeightMeasure });
        var loaded = new JsonFlowSettingsStore(_path).Load();
        Assert.Equal(SampleFlowStep.None, loaded.ProductionSteps);
        Assert.Equal(SampleFlowStep.HeightMeasure, loaded.SctSteps);
    }

    public void Dispose()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }
}
