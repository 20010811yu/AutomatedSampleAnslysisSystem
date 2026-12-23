using System.IO;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>归档计数存储测试：放入递增与落盘、清空归零、容量持久化、满盒事件恰一次、非法目标忽略、文件损坏回退默认。</summary>
public sealed class ArchiveCounterStoreTests : IDisposable
{
    private readonly string _path =
        Path.Combine(Path.GetTempPath(), $"archive-counter-{Guid.NewGuid():N}.json");

    [Fact]
    public void 放置递增并落盘_重开存储读取一致()
    {
        var store = new ArchiveCounterStore(_path);
        store.RecordPlacement("归档盒1");
        store.RecordPlacement("归档盒1");
        store.RecordPlacement("废料滑槽");

        var state = store.Load();
        Assert.Equal(2, state.Counts["归档盒1"]);
        Assert.Equal(1, state.Counts["废料滑槽"]);
        Assert.Equal(0, state.Counts["归档盒2"]);

        var reopened = new ArchiveCounterStore(_path).Load();
        Assert.Equal(2, reopened.Counts["归档盒1"]);
        Assert.Equal(1, reopened.Counts["废料滑槽"]);
        Assert.Equal(ArchiveCounterStore.CurrentVersion, reopened.Version);
    }

    [Fact]
    public void 清空归零并落盘()
    {
        var store = new ArchiveCounterStore(_path);
        store.RecordPlacement("归档盒3");
        store.Clear("归档盒3");
        Assert.Equal(0, store.Load().Counts["归档盒3"]);
        Assert.Equal(0, new ArchiveCounterStore(_path).Load().Counts["归档盒3"]);
    }

    [Fact]
    public void 容量修改持久化_负值收敛为零()
    {
        var store = new ArchiveCounterStore(_path);
        store.SetCapacity("归档盒2", 50);
        store.SetCapacity("废料滑槽", -3);
        var reopened = new ArchiveCounterStore(_path).Load();
        Assert.Equal(50, reopened.Capacities["归档盒2"]);
        Assert.Equal(0, reopened.Capacities["废料滑槽"]);
    }

    [Fact]
    public void 达到容量_满盒事件恰好触发一次_清空后再满再次触发()
    {
        var store = new ArchiveCounterStore(_path);
        store.SetCapacity("归档盒1", 2);
        var fullEvents = new List<(string Target, int Capacity)>();
        store.BoxFull += (target, capacity) => fullEvents.Add((target, capacity));
        var changedCount = 0;
        store.Changed += () => changedCount++;

        store.RecordPlacement("归档盒1");
        store.RecordPlacement("归档盒1");   // 计数到 2：触发
        store.RecordPlacement("归档盒1");   // 超放：不重复触发
        store.Clear("归档盒1");
        store.RecordPlacement("归档盒1");
        store.RecordPlacement("归档盒1");   // 清空后再满：再次触发

        Assert.Equal(2, fullEvents.Count(e => e.Target == "归档盒1"));
        Assert.All(fullEvents, e => Assert.Equal(2, e.Capacity));
        Assert.Equal(6, changedCount);      // 放置 3 + 清空 1 + 放置 2（改容量在订阅前，不计）
    }

    [Fact]
    public void 容量为零不限_不触发满盒()
    {
        var store = new ArchiveCounterStore(_path);
        var fired = false;
        store.BoxFull += (_, _) => fired = true;
        store.RecordPlacement("废料滑槽");
        Assert.False(fired);
    }

    [Fact]
    public void 非法目标_忽略且不写文件()
    {
        var store = new ArchiveCounterStore(_path);
        var changed = false;
        store.Changed += () => changed = true;
        store.RecordPlacement("归档盒7");      // 超出盒总数
        store.RecordPlacement("货架A01");     // 非放置目标
        store.RecordPlacement(string.Empty);
        store.Clear("随便");
        store.SetCapacity("归档盒0", 5);

        Assert.False(changed);
        Assert.False(File.Exists(_path));
        Assert.All(new ArchiveCounterStore(_path).Load().Counts.Values, v => Assert.Equal(0, v));
    }

    [Fact]
    public void 文件损坏_回退默认值()
    {
        File.WriteAllText(_path, "{ 不是合法 JSON");
        var state = new ArchiveCounterStore(_path).Load();
        Assert.All(state.Counts.Values, v => Assert.Equal(0, v));
        Assert.All(state.Capacities.Values, v => Assert.Equal(0, v));
    }

    [Fact]
    public void 键集齐全_含六个归档盒与废料滑槽()
    {
        var state = new ArchiveCounterStore(_path).Load();
        for (var n = 1; n <= FlowSettings.ArchiveBoxCount; n++)
        {
            Assert.Contains($"归档盒{n}", state.Counts.Keys);
            Assert.Contains($"归档盒{n}", state.Capacities.Keys);
        }

        Assert.Contains("废料滑槽", state.Counts.Keys);
        Assert.Contains("废料滑槽", state.Capacities.Keys);
    }

    public void Dispose()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }
}
