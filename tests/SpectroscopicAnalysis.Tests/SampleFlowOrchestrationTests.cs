using System.IO;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.SctStrategy;
using SpectroscopicAnalysis.Host.Vision;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 按流程设置编排测试：六个可选步骤（测高/铣削/视觉选点/激发/打标/归档，视觉与激发默认勾选）勾选与跳过、
/// 状态跨过、双废料去向、过薄样废弃、快照语义与视觉选点失败分支。
/// Fake 仓储 + Stub 设备 + VisionSimulator + Fake 打标/归档。
/// </summary>
public sealed class SampleFlowOrchestrationTests
{
    private readonly FakeSctPolicyStore _policy = new();
    private readonly FakeSampleRepository _samples = new();
    private readonly FakeProductionSampleRepository _production = new();
    private readonly FakeOperationLogRepository _logs = new();
    private readonly FakeErrorCollector _errors = new();
    private readonly StubDeviceGateway _gateway = new();
    private readonly VisionSimulator _vision = new();
    private readonly StubMillingMachine _milling = new();
    private readonly FakeLaserMarkingService _marking = new();
    private readonly FakeSctSampleArchiveService _archive = new();
    private readonly FakeFlowSettingsStore _flow = new();

    /// <summary>快轮询配置（测试无需等 500ms；taskDurationMs 可设非零验证快照语义）。</summary>
    private static WorkflowOptions FastOptions(int taskDurationMs = 0) => new()
    {
        PollIntervalMs = 10,
        TaskDurationMs = taskDurationMs,
        EngineTickIntervalMs = 600_000,
        LockTimeoutMs = 1_000,
        StepTimeoutMs = 1_000,
    };

    /// <summary>创建引擎 + 注入全部流程依赖的编排器；返回记录任务状态序列的列表（StateChanged 事件）。</summary>
    private (SctStrategyEngine Engine, WorkflowOrchestrator Orchestrator, List<string> States) Create(
        int taskDurationMs = 0, IArchiveCounterStore? counter = null)
    {
        var engine = new SctStrategyEngine(_policy, _samples, _logs, _errors);
        var states = new List<string>();
        var orchestrator = new WorkflowOrchestrator(
            engine, _gateway, _gateway, _gateway, _gateway, _logs, _samples, _production, _errors,
            new SystemLogCollector(), new SampleDataChangeNotifier(), FastOptions(taskDurationMs),
            policyStore: null, vision: _vision, milling: _milling, marking: _marking,
            archive: _archive, flowSettings: _flow, counter: counter);
        orchestrator.StateChanged += (_, e) => { lock (states) { states.Add(e.Snapshot.TaskState); } };
        return (engine, orchestrator, states);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
    }

    /// <summary>生产样（无合金——绕过合金切换前置检测，直接进入生产流程）。</summary>
    private static ProductionSample MakeProduction(string id) => new()
    {
        SampleId = id,
        SampleType = "Production",
        AssociatedMethod = "M-1",
        Status = ProductionStatus.Pending,
        CreatedTime = DateTime.Now,
    };

    private static SctSample MakeSct(string id, string status = SampleStatus.Normal) => new()
    {
        SampleId = id,
        SampleType = SampleType.SettingUp,
        Status = status,
        CurrentThickness = 10,
        MinThickness = 8,
        MaxUsageCount = 50,
        IsActive = status == SampleStatus.Normal,
    };

    /// <summary>等待任务完成（完成留痕行 TriggerReason 与 ResultStatus 判定）。</summary>
    private Task WaitForCompletionAsync(string reason) =>
        WaitUntilAsync(() => _logs.Store.Any(l => l.TriggerReason == reason && l.ResultStatus == "Success"));

    // ==================== 生产样：可选步骤勾选与状态跨过 ====================

    [Fact]
    public async Task 生产样_默认流程_视觉与激发执行()
    {
        _production.Store.Add(MakeProduction("P-001"));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-001", "测试");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.Store[0].Status == ProductionStatus.Completed);
        await orchestrator.StopAsync(CancellationToken.None);

        lock (states)
        {
            Assert.Contains("Preparing", states);
            Assert.Contains("Placing", states);
            Assert.Contains("Analyzing", states);
            Assert.Contains("Completed", states);
            Assert.DoesNotContain("Milling", states);    // 未勾选铣削：连状态一起跨过
            Assert.DoesNotContain("Archiving", states);  // 未勾选打标/归档：同上
        }

        Assert.True(_vision.RecognizeCallCount > 0);     // 视觉选点默认勾选
        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 1 && c.SampleId == "P-001");
        Assert.Empty(_milling.MilledSamples);
    }

    [Fact]
    public async Task 生产样_勾选铣削归档_进入对应状态并回写归档位置()
    {
        _flow.Current = new FlowSettings
        {
            ProductionSteps = SampleFlowStep.Milling | SampleFlowStep.Archive | SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
        };
        _production.Store.Add(MakeProduction("P-002"));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-002", "测试");

        await orchestrator.StartAsync(CancellationToken.None);
        // 状态置 Completed 在归档放置之前——按归档位置回写等待（含放置完成后）
        await WaitUntilAsync(() => _production.GetResults("P-002").Any(r => r.ArchivePosition is not null));
        await WaitUntilAsync(() => { lock (states) { return states.Contains("Completed"); } });
        await orchestrator.StopAsync(CancellationToken.None);

        lock (states)
        {
            Assert.Contains("Milling", states);
            Assert.Contains("Archiving", states);
        }

        Assert.Contains("P-002", _milling.MilledSamples);
        // 判级数据未接入 → 按合格处理 → 合格料归档盒（默认归档盒1），去向回写最新结果
        var result = _production.GetResults("P-002").Single();
        Assert.Equal("归档盒1", result.ArchivePosition);
    }

    [Fact]
    public async Task 生产样_勾选归档_放置后对应盒计数加一并落盘()
    {
        _flow.Current = new FlowSettings
        {
            ProductionSteps = SampleFlowStep.Archive | SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
        };
        _production.Store.Add(MakeProduction("P-002C"));
        var path = Path.Combine(Path.GetTempPath(), $"archive-counter-{Guid.NewGuid():N}.json");
        try
        {
            var counter = new ArchiveCounterStore(path);
            var (engine, orchestrator, states) = Create(counter: counter);
            engine.SubmitTask(SctTaskType.Production, "P-002C", "测试");

            await orchestrator.StartAsync(CancellationToken.None);
            // 归档位置回写发生在放置之后——按它等待，此时计数已完成
            await WaitUntilAsync(() => _production.GetResults("P-002C").Any(r => r.ArchivePosition is not null));
            await orchestrator.StopAsync(CancellationToken.None);

            // 合格料默认归档盒1：内存计数 +1，且已落盘（重开存储仍可读）
            Assert.Equal(1, counter.Load().Counts["归档盒1"]);
            Assert.Equal(1, new ArchiveCounterStore(path).Load().Counts["归档盒1"]);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task 生产样_勾选测高_测高一次且完成日志行带厚度()
    {
        _flow.Current = new FlowSettings
        {
            ProductionSteps = SampleFlowStep.HeightMeasure | SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
        };
        _gateway.MeasuredThickness = 12.5;
        _production.Store.Add(MakeProduction("P-003"));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-003", "测试");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.Store[0].Status == ProductionStatus.Completed);
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Contains("P-003", _gateway.MeasuredHeights);
        Assert.Contains(_logs.Store, l => l.SampleId == "P-003" && l.ThicknessAfter == 12.5);
    }

    [Fact]
    public async Task 生产样_勾选打标_打印占位被调用()
    {
        _flow.Current = new FlowSettings
        {
            ProductionSteps = SampleFlowStep.Marking | SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
        };
        _production.Store.Add(MakeProduction("P-004"));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-004", "测试");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.Store[0].Status == ProductionStatus.Completed);
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Contains("P-004", _marking.PrintedContents);
    }

    [Fact]
    public async Task 生产样_未勾选激发_保持待分析且跨过激发状态()
    {
        _flow.Current = new FlowSettings { ProductionSteps = SampleFlowStep.None };
        _production.Store.Add(MakeProduction("P-005"));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-005", "测试");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitForCompletionAsync("测试");
        await orchestrator.StopAsync(CancellationToken.None);

        lock (states)
        {
            Assert.Contains("Placing", states);
            Assert.DoesNotContain("Analyzing", states);   // 未勾选激发：跨过激发状态
        }

        Assert.Equal(ProductionStatus.Pending, _production.Store[0].Status);
        Assert.Contains("未勾选激发", _production.Store[0].FailureReason);   // 记原因保持待分析
        Assert.Empty(_production.GetResults("P-005"));                 // 无结果、不判级不归档
        Assert.Empty(_marking.PrintedContents);                         // 打标归档均跳过
    }

    [Fact]
    public async Task 生产样_未勾选视觉_视觉不被调用仍激发()
    {
        _flow.Current = new FlowSettings { ProductionSteps = SampleFlowStep.Spark };
        _production.Store.Add(MakeProduction("P-006"));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-006", "测试");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.Store[0].Status == ProductionStatus.Completed);
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Equal(0, _vision.RecognizeCallCount);
        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 1 && c.SampleId == "P-006");   // 默认位继续激发
    }

    // ==================== SCT：测高并存与过薄废弃 ====================

    [Fact]
    public async Task SCT标准化_Normal样未勾选测高_不测高直接激发()
    {
        _samples.Store.Add(MakeSct("SUS-201"));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-201", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitForCompletionAsync("人工触发");
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.DoesNotContain(_gateway.MeasuredHeights, h => h == "SUS-201");
        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 2 && c.SampleId == "SUS-201");
    }

    [Fact]
    public async Task SCT标准化_勾选测高_执行前测高一次后继续()
    {
        _flow.Current = new FlowSettings
        {
            SctSteps = SampleFlowStep.HeightMeasure | SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
        };
        _samples.Store.Add(MakeSct("SUS-202"));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-202", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitForCompletionAsync("人工触发");
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Equal(1, _gateway.MeasuredHeights.Count(h => h == "SUS-202"));   // 同一任务只测一次
        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 2 && c.SampleId == "SUS-202");
        Assert.Contains(_logs.Store, l => l.TriggerReason == "执行前测高（流程勾选）");
    }

    [Fact]
    public async Task SCT标准化_NeedMeasure且勾选测高_强制前置与勾选不叠加仍只测一次()
    {
        _flow.Current = new FlowSettings
        {
            SctSteps = SampleFlowStep.HeightMeasure | SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
        };
        _samples.Store.Add(MakeSct("SUS-203", SampleStatus.NeedMeasure));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-203", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitForCompletionAsync("人工触发");
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Equal(1, _gateway.MeasuredHeights.Count(h => h == "SUS-203"));
        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 2 && c.SampleId == "SUS-203");   // 测高合格后继续标准化
    }

    [Fact]
    public async Task SCT_勾选归档_过薄样按SCT废料去向废弃并任务内换样继续()
    {
        _flow.Current = new FlowSettings
        {
            SctSteps = SampleFlowStep.Archive | SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
            SctWastePlacement = 4,   // SCT 废料去向与生产废料分开设置
        };
        var thin = MakeSct("SUS-204", SampleStatus.NeedMeasure);
        thin.RackPosition = "A01";
        _samples.Store.Add(thin);
        _samples.Store.Add(MakeSct("SUS-205"));   // Normal 替代样
        _gateway.MeasuredThickness = 3;           // 低于最小厚度 8 → 过薄不合格
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-204", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _gateway.SentCycles.Any(c => c.IdCycle == 2 && c.SampleId == "SUS-205"));
        await WaitForCompletionAsync("人工触发");
        await orchestrator.StopAsync(CancellationToken.None);

        // 过薄样以 SCT 废料去向（归档盒4）废弃处置
        Assert.Contains(("A01", "归档盒4"), _archive.Calls);
        // 换样后继续原任务
        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 2 && c.SampleId == "SUS-205");
    }

    [Fact]
    public async Task SCT_未勾选归档_过薄样仅禁用换样不废弃()
    {
        var thin = MakeSct("SUS-206", SampleStatus.NeedMeasure);
        thin.RackPosition = "A02";
        _samples.Store.Add(thin);
        _samples.Store.Add(MakeSct("SUS-207"));
        _gateway.MeasuredThickness = 3;
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-206", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _gateway.SentCycles.Any(c => c.IdCycle == 2 && c.SampleId == "SUS-207"));
        await WaitForCompletionAsync("人工触发");
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Empty(_archive.Calls);   // 未勾选归档：保持原行为（禁用+报警+换样），不自动废弃
    }

    [Fact]
    public async Task SCT_未勾选激发_跳过激发与次数更新不回喂()
    {
        _flow.Current = new FlowSettings { SctSteps = SampleFlowStep.None };
        var sample = MakeSct("SUS-208");
        _samples.Store.Add(sample);
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-208", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitForCompletionAsync("人工触发");
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Equal(0, _samples.GetById("SUS-208")!.UsageCount);      // 未激发：使用次数不更新
        Assert.Null(_samples.GetById("SUS-208")!.LastUseTime);
        Assert.Empty(_production.GetAllResults());                     // 无结果归档
    }

    // ==================== 快照语义与视觉失败分支 ====================

    [Fact]
    public async Task 任务执行中修改设置不影响当前任务_设置仅任务开始读取一次()
    {
        _flow.Current = new FlowSettings
        {
            ProductionSteps = SampleFlowStep.Marking | SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
        };
        _production.Store.Add(MakeProduction("P-007"));
        var (engine, orchestrator, states) = Create(taskDurationMs: 400);
        engine.SubmitTask(SctTaskType.Production, "P-007", "测试");

        await orchestrator.StartAsync(CancellationToken.None);
        // 放置阶段（时长补足窗口内）移除打标——打标仍应按任务开始时的快照执行
        await WaitUntilAsync(() => { lock (states) { return states.Contains("Placing"); } });
        _flow.Current = new FlowSettings();   // 默认流程（无打标）
        await WaitUntilAsync(() => _production.Store[0].Status == ProductionStatus.Completed);
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Single(_marking.PrintedContents);
        Assert.Equal(1, _flow.LoadCount);   // 整个任务只在开始时读取一次设置
    }

    [Fact]
    public async Task 视觉未检测到样品_报1002走默认位继续完成()
    {
        _vision.SampleDetected = false;
        _production.Store.Add(MakeProduction("P-008"));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-008", "测试");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.Store[0].Status == ProductionStatus.Completed);
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Contains(_errors.Collected, c => c.Message.Contains("未检测到样品"));
        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 1 && c.SampleId == "P-008");   // 默认位继续激发
    }

    [Fact]
    public async Task 视觉服务异常_任务失败不激发()
    {
        _vision.SimulatedException = new InvalidOperationException("视觉离线");
        _production.Store.Add(MakeProduction("P-009"));
        var (engine, orchestrator, states) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-009", "测试");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => engine.GetRecentTasks().Any(t => t.SampleId == "P-009" && t.Status == SctTaskStatus.Failed));
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Contains(_errors.Collected, c => c.Message.Contains("视觉选点失败"));
        Assert.Equal(ProductionStatus.Pending, _production.Store[0].Status);
        Assert.Empty(_production.GetResults("P-009"));
    }
}
