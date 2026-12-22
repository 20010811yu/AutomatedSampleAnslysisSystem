using System.IO;
using SpectroscopicAnalysis.Host.Data.Database;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.SctStrategy;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// SCT 样归档处置服务测试（样品放置到归档位 / 废料位后的档案收尾）：Fake 仓储层验证处置流程
/// （级联删除、历史日志保留、归档留痕、队列联动、变更通知、失败走错误链），真实 SQLite 层见
/// <see cref="SctSampleArchiveServiceIntegrationTests"/>。
/// </summary>
public sealed class SctSampleArchiveServiceTests
{
    /// <summary>放置位描述常量（与三维监控 VM 废料放置写入留痕的取值一致）。</summary>
    private const string WasteTarget = RobotAnimationViewModel.WasteTarget;

    private readonly FakeSampleRepository _samples = new();
    private readonly FakeSctOperationLogRepository _logs = new();
    private readonly FakeErrorCollector _errors = new();
    private readonly SampleDataChangeNotifier _notifier = new();

    /// <summary>创建服务 + 共享同一队列的真实策略引擎（队列联动断言用）。</summary>
    private (SctSampleArchiveService Service, SctStrategyEngine Engine) Create() => Create(_samples, _logs, _errors, _notifier);

    private static (SctSampleArchiveService Service, SctStrategyEngine Engine) Create(ISctSampleRepository samples,
        ISctOperationLogRepository logs, IErrorCollector errors, ISampleDataChangeNotifier notifier)
    {
        var engine = new SctStrategyEngine(new FakeSctPolicyStore(), samples, logs, errors);
        return (new SctSampleArchiveService(samples, logs, engine, errors, new SystemLogCollector(), notifier), engine);
    }

    private static SctSample MakeSample(string id, string type, string rack, string? pair = null) => new()
    {
        SampleId = id,
        SampleType = type,
        RackPosition = rack,
        PairSampleId = pair,
        Status = SampleStatus.Normal,
        IsActive = true,
        CurrentThickness = 10,
        MinThickness = 5,
        MaxUsageCount = 30,
    };

    [Fact]
    public async Task 货架A的SCT样_放置到位_级联删除本体与孪生_历史日志保留_补归档留痕_队列任务移除_发布变更通知()
    {
        // 检查样 + 兼任控样孪生（同一物理样品双角色档案，同架位 A05）；另有一个不相干的标准样
        _samples.Store.Add(MakeSample("CTL-005", SampleType.Control, "A05", pair: "CTL-005-T"));
        _samples.Store.Add(MakeSample("CTL-005-T", SampleType.TypeStd, "A05", pair: "CTL-005"));
        _samples.Store.Add(MakeSample("SUS-001", SampleType.SettingUp, "A01"));
        // 该样品的历史操作日志（审计留痕，必须保留）
        _logs.Store.Add(new SctOperationLog
        {
            SampleId = "CTL-005", OperationType = "ControlCheck", TriggerReason = "人工触发",
            OperationTime = "2026-12-22 08:00:00", ResultStatus = "Success",
        });
        var (service, engine) = Create();
        // 排队任务：本体测高 + 孪生测高（应随档案删除一并移除）+ 另一样品的标准化（不受影响）
        engine.SubmitTask(SctTaskType.HeightMeasure, "CTL-005", SctTaskType.ReasonManualHeightMeasure);
        engine.SubmitTask(SctTaskType.HeightMeasure, "CTL-005-T", SctTaskType.ReasonManualHeightMeasure);
        engine.SubmitTask(SctTaskType.Standardize, "SUS-001", "人工触发");
        var notified = 0;
        _notifier.SampleDataChanged += () => notified++;

        var disposed = await service.ArchivePlacedAsync("A05", "归档盒3");

        Assert.Equal("CTL-005", disposed);
        // 单事务级联删除只调一次（本体；孪生由仓储按 PairSampleId 一并删除），其他样品不受影响
        Assert.Equal(["CTL-005"], _samples.DeletedPairWithChildren);
        Assert.DoesNotContain(_samples.Store, s => s.RackPosition == "A05");
        Assert.Contains(_samples.Store, s => s.SampleId == "SUS-001");
        // 历史日志保留 + 新增一条归档留痕（操作类型 Archive，写明放置位、孪生与处置结果）
        Assert.Single(_logs.Store, l => l.OperationType == "ControlCheck" && l.SampleId == "CTL-005");
        var trace = Assert.Single(_logs.Store, l => l.OperationType == SctTaskType.Archive);
        Assert.Equal("CTL-005", trace.SampleId);
        Assert.Equal("Success", trace.ResultStatus);
        Assert.Contains("归档盒3", trace.TriggerReason);
        Assert.Contains("检查样", trace.TriggerReason);
        Assert.Contains("CTL-005-T", trace.TriggerReason);
        Assert.Contains("操作日志保留", trace.TriggerReason);
        Assert.NotNull(trace.StartTime);
        // 队列联动：本体与孪生的排队任务移除，其他样品的任务保留
        var queued = engine.GetQueuedTasks();
        Assert.DoesNotContain(queued, t => t.SampleId is "CTL-005" or "CTL-005-T");
        Assert.Contains(queued, t => t.SampleId == "SUS-001");
        // 货架示意图 / 三维货架经样品数据变更通知刷新
        Assert.Equal(1, notified);
        Assert.Empty(_errors.Collected);
    }

    [Fact]
    public async Task 货架B的SCT样_放入废料位_同样级联删除档案()
    {
        _samples.Store.Add(MakeSample("TS-ZL104S", SampleType.TypeStd, "B12"));
        var (service, _) = Create();
        var notified = 0;
        _notifier.SampleDataChanged += () => notified++;

        var disposed = await service.ArchivePlacedAsync("B12", WasteTarget);

        Assert.Equal("TS-ZL104S", disposed);
        Assert.Empty(_samples.Store);
        var trace = Assert.Single(_logs.Store, l => l.OperationType == SctTaskType.Archive);
        Assert.Contains(WasteTarget, trace.TriggerReason);
        Assert.Contains("控样", trace.TriggerReason);
        Assert.DoesNotContain("孪生", trace.TriggerReason);
        Assert.Equal(1, notified);
        Assert.Empty(_errors.Collected);
    }

    [Fact]
    public async Task 库位无SCT样_空位或进料位生产样_不处置档案_不写留痕_不发布通知()
    {
        _samples.Store.Add(MakeSample("SUS-001", SampleType.SettingUp, "A01"));
        var (service, _) = Create();
        var notified = 0;
        _notifier.SampleDataChanged += () => notified++;

        Assert.Null(await service.ArchivePlacedAsync("A07", "归档盒1"));                                    // 空位
        Assert.Null(await service.ArchivePlacedAsync(RobotAnimationViewModel.ManualFeedCode, WasteTarget));   // 手动进料位：生产样不绑定档案
        Assert.Null(await service.ArchivePlacedAsync(" C07 ", "归档盒1"));                                 // 货架A/B 编号范围外的库位

        Assert.Empty(_samples.DeletedPairWithChildren);
        Assert.Single(_samples.Store);
        Assert.Empty(_logs.Store);
        Assert.Equal(0, notified);
        Assert.Empty(_errors.Collected);
    }

    [Fact]
    public async Task 档案删除失败_走错误链5005_写失败留痕_仍发布变更通知()
    {
        var samples = new ThrowingDeleteSampleRepository();
        samples.Store.Add(MakeSample("SUS-009", SampleType.SettingUp, "B12"));
        var logs = new FakeSctOperationLogRepository();
        var errors = new FakeErrorCollector();
        var notifier = new SampleDataChangeNotifier();
        var (service, _) = Create(samples, logs, errors, notifier);
        var notified = 0;
        notifier.SampleDataChanged += () => notified++;

        var disposed = await service.ArchivePlacedAsync("B12", WasteTarget);

        // 样品确已离开货架（返回其编号）但档案删除失败：报警提示人工处理，留痕按失败记录，各台账按档案现状重载
        Assert.Equal("SUS-009", disposed);
        var error = Assert.Single(errors.Collected, e => e.Code == ErrorCodes.SampleDeleteFailed);
        Assert.Equal("SUS-009", error.SampleId);
        Assert.Contains(WasteTarget, error.Message);
        Assert.Contains("手动删除", error.Message);
        var trace = Assert.Single(logs.Store, l => l.OperationType == SctTaskType.Archive);
        Assert.Equal("SUS-009", trace.SampleId);
        Assert.Equal("Fail", trace.ResultStatus);
        Assert.Contains("删除失败", trace.TriggerReason);
        Assert.Equal(1, notified);
    }

    [Fact]
    public async Task 入参为空_抛参数异常()
    {
        var (service, _) = Create();

        await Assert.ThrowsAsync<ArgumentException>(() => service.ArchivePlacedAsync(" ", "归档盒1"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ArchivePlacedAsync("A05", ""));
        Assert.Empty(_samples.DeletedPairWithChildren);
        Assert.Empty(_logs.Store);
    }

    /// <summary>删除即抛异常的样品仓储（模拟 SQLite 约束 / I/O 失败），其余行为委托内存 Fake。</summary>
    private sealed class ThrowingDeleteSampleRepository : ISctSampleRepository
    {
        private readonly FakeSampleRepository _inner = new();

        public List<SctSample> Store => _inner.Store;

        public SctSample? GetById(string sampleId) => _inner.GetById(sampleId);

        public IReadOnlyList<SctSample> GetAll() => _inner.GetAll();

        public void Insert(SctSample sample) => _inner.Insert(sample);

        public void Update(SctSample sample) => _inner.Update(sample);

        public void Delete(string sampleId) => _inner.Delete(sampleId);

        public void DeleteWithChildren(string sampleId) => throw new InvalidOperationException("模拟写库失败");

        public void DeletePairWithChildren(string sampleId) => throw new InvalidOperationException("模拟写库失败");

        public void UpdateAfterSpark(string sampleId, double currentThickness, string status, DateTime usedAt) =>
            _inner.UpdateAfterSpark(sampleId, currentThickness, status, usedAt);
    }
}

/// <summary>归档处置的真实 SQLite 集成测试（临时文件库）：数据库级联语义——档案 / 标准值 / 控制限删除，操作日志保留，系数来源置空。</summary>
public sealed class SctSampleArchiveServiceIntegrationTests : IDisposable
{
    private readonly string _dbPath;
    private readonly Db _db;

    public SctSampleArchiveServiceIntegrationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "sct_archive_test", $"{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
        _db.Open().Dispose();   // 触发目录创建
        new DbInitializer(_db).EnsureCreated();
    }

    public void Dispose()
    {
        // 连接池（Pooling=true）会持有文件句柄，先清池再删临时文件（WAL 模式的 -wal / -shm 旁文件一并清理）
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task 真实数据库_检查样放置到位_本体与孪生标准值控制限级联删除_操作日志保留_系数来源置空()
    {
        var samples = new SctSampleRepository(_db);
        var logs = new SctOperationLogRepository(_db);
        var certified = new SctCertifiedValueRepository(_db);
        var limits = new ControlLimitRepository(_db);
        var coefficients = new CorrectionCoefficientRepository(_db);
        // 检查样 CTL-013（货架A A13）+ 兼任控样孪生 CTL-013-T（同架位）；标准样 SUS-002 作对照
        samples.Insert(new SctSample
        {
            SampleId = "CTL-013", SampleType = SampleType.Control, AlloyType = "铸造铝-ZL104-S", RackPosition = "A13",
            PairSampleId = "CTL-013-T", InitialThickness = 10, CurrentThickness = 10, MinThickness = 5, MaxUsageCount = 30,
        });
        samples.Insert(new SctSample
        {
            SampleId = "CTL-013-T", SampleType = SampleType.TypeStd, AlloyType = "铸造铝-ZL104-S", RackPosition = "A13",
            PairSampleId = "CTL-013", InitialThickness = 10, CurrentThickness = 10, MinThickness = 5, MaxUsageCount = 30,
        });
        samples.Insert(new SctSample
        {
            SampleId = "SUS-002", SampleType = SampleType.SettingUp, RackPosition = "A01",
            InitialThickness = 10, CurrentThickness = 10, MinThickness = 5, MaxUsageCount = 30,
        });
        certified.ReplaceBySampleId("CTL-013",
        [
            new SctCertifiedValue { SampleId = "CTL-013", Element = "Si", CertifiedValue = 7.0 },
            new SctCertifiedValue { SampleId = "CTL-013", Element = "Fe", CertifiedValue = 0.3 },
        ]);
        certified.ReplaceBySampleId("SUS-002",
        [
            new SctCertifiedValue { SampleId = "SUS-002", Element = "Si", CertifiedValue = 0.08 },
        ]);
        using (var conn = _db.Open())
        using (var cmd = conn.CreateCommand())
        {
            // 控制限（仅检查样可关联，触发器强制）+ 以孪生控样为来源的系数版本 + 该样品的历史操作日志
            cmd.CommandText = """
                INSERT INTO ControlLimit (SampleID, Element, UpperLimit, LowerLimit, LimitType)
                VALUES ('CTL-013', 'Si', 7.3, 6.7, 'Absolute'), ('CTL-013', 'Fe', 0.35, 0.25, 'Absolute');
                INSERT INTO CorrectionCoefficient (MethodID, Element, Slope, Intercept, EffectiveTime, SourceSampleID, IsCurrent, Version)
                VALUES ('GB/T 7999', 'Si', 1.0, 0.0, '2026-12-22 08:00:00', 'CTL-013-T', 1, 1);
                INSERT INTO SCT_OperationLog (SampleID, OperationType, TriggerReason, OperationTime, ResultStatus)
                VALUES ('CTL-013', 'ControlCheck', '人工触发', '2026-12-22 08:00:00', 'Success');
                """;
            cmd.ExecuteNonQuery();
        }

        var errors = new FakeErrorCollector();
        var notifier = new SampleDataChangeNotifier();
        var engine = new SctStrategyEngine(new FakeSctPolicyStore(), samples, logs, errors);
        var service = new SctSampleArchiveService(samples, logs, engine, errors, new SystemLogCollector(), notifier);
        var notified = 0;
        notifier.SampleDataChanged += () => notified++;

        var disposed = await service.ArchivePlacedAsync("A13", "归档盒2");

        Assert.Equal("CTL-013", disposed);
        // 档案：本体与孪生删除，对照样品保留
        Assert.Null(samples.GetById("CTL-013"));
        Assert.Null(samples.GetById("CTL-013-T"));
        Assert.NotNull(samples.GetById("SUS-002"));
        // 标准值：随档案删除；对照样品的标准值保留
        Assert.Empty(certified.GetBySampleId("CTL-013"));
        Assert.Single(certified.GetBySampleId("SUS-002"));
        // 控制限：随档案删除
        Assert.Empty(limits.GetAll());
        // 校正系数：版本保留，来源样品置空（ON DELETE SET NULL）
        var coefficient = Assert.Single(coefficients.GetAll());
        Assert.Null(coefficient.SourceSampleId);
        Assert.Equal(1, coefficient.Version);
        // 操作日志：历史行保留 + 新增一条归档留痕
        var historyLogs = logs.GetAllBySampleId("CTL-013");
        Assert.Contains(historyLogs, l => l.OperationType == "ControlCheck");
        var trace = Assert.Single(historyLogs, l => l.OperationType == SctTaskType.Archive);
        Assert.Equal("Success", trace.ResultStatus);
        Assert.Contains("归档盒2", trace.TriggerReason);
        Assert.Equal(1, notified);
        Assert.Empty(errors.Collected);
    }
}
