using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>Fake 分析流程设置存储：内存保存当前设置，记录 Load 次数（快照语义断言用）。</summary>
internal sealed class FakeFlowSettingsStore : IFlowSettingsStore
{
    public FlowSettings Current { get; set; } = new();

    /// <summary>Load 调用次数（编排器按任务开始读取一次的快照语义断言用）。</summary>
    public int LoadCount { get; private set; }

    public FlowSettings Load()
    {
        LoadCount++;
        return Current;
    }

    public void Save(FlowSettings settings) => Current = settings;
}

/// <summary>Fake SCT 样归档处置服务：仅记录调用（过薄废弃/归档放置断言用），不做档案删除。</summary>
internal sealed class FakeSctSampleArchiveService : ISctSampleArchiveService
{
    /// <summary>ArchivePlacedAsync 调用记录 (库位号, 放置位描述)。</summary>
    public List<(string RackPosition, string PlacementTarget)> Calls { get; } = new();

    public Task<string?> ArchivePlacedAsync(string rackPosition, string placementTarget)
    {
        Calls.Add((rackPosition, placementTarget));
        return Task.FromResult<string?>(rackPosition);
    }
}
