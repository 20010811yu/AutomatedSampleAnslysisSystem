using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.SctStrategy;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// WorkflowOrchestrator 编排测试（编排设计文档 §12）：预检拦截、生产/SCT/测高任务编排、
/// 引擎回喂、急停清队，Fake 仓储 + Stub 设备网关（可注入失败场景）。
/// </summary>
public sealed class WorkflowOrchestratorTests
{
    private readonly FakeSctPolicyStore _policy = new();
    private readonly FakeSampleRepository _samples = new();
    private readonly FakeProductionSampleRepository _production = new();
    private readonly FakeOperationLogRepository _logs = new();
    private readonly FakeErrorCollector _errors = new();
    private readonly StubDeviceGateway _gateway = new();

    /// <summary>快轮询配置（测试无需等 500ms；任务时长补足同归零）。</summary>
    private static WorkflowOptions FastOptions() => new()
    {
        PollIntervalMs = 10,
        TaskDurationMs = 0,
        EngineTickIntervalMs = 600_000,
        LockTimeoutMs = 1_000,
        StepTimeoutMs = 1_000,
    };

    /// <summary>创建引擎 + 共享该实例的编排器（同一队列，与真实 DI 装配一致）。</summary>
    private (SctStrategyEngine Engine, WorkflowOrchestrator Orchestrator) Create()
    {
        var engine = new SctStrategyEngine(_policy, _samples, _logs, _errors);
        var orchestrator = new WorkflowOrchestrator(
            engine, _gateway, _gateway, _gateway, _gateway, _logs, _samples, _production, _errors, new SystemLogCollector(),
            new SampleDataChangeNotifier(), FastOptions());
        return (engine, orchestrator);
    }

    /// <summary>轮询等待条件成立（Stub 任务即时完成，10ms 步长内应达成）。</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
    }

    private static SctSample MakeSample(
        string id,
        string type = SampleType.SettingUp,
        string status = SampleStatus.Normal,
        double thickness = 10,
        double minThickness = 8) => new()
    {
        SampleId = id,
                SampleType = type,
        Status = status,
        CurrentThickness = thickness,
        MinThickness = minThickness,
        MaxUsageCount = 50,
        IsActive = true,
    };

    // ==================== 预检 ====================

    [Fact]
    public async Task 预检未通过_任务失败并报警不入设备()
    {
        _gateway.SafetyOk = false;                          // 模拟安全门打开
        _samples.Store.Add(MakeSample("SUS-001"));
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-001", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _errors.Collected.Count > 0);
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Contains(_errors.Collected, c => c.Message.Contains("预检未通过"));
        Assert.Empty(_gateway.SentCycles);                  // 预检拦截，不下发设备
        Assert.Contains(_logs.Store, l => l.TriggerReason == "预检未通过，任务失败");
    }

    // ==================== SCT 任务编排 ====================

    [Fact]
    public async Task 标准化任务_ID_CYCLE映射与回喂引擎()
    {
        _samples.Store.Add(MakeSample("SUS-001"));
        var usageBefore = _samples.GetById("SUS-001")!.UsageCount;
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-001", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _logs.Store.Any(l => l.TriggerReason == "人工触发"));
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 2 && c.SampleId == "SUS-001");   // ID_CYCLE=2 标准化
        // 一行一任务：完成行触发原因=下发原因，且带开始时间（指令下发时刻）
        Assert.Contains(_logs.Store, l => l.TriggerReason == "人工触发" && l.ResultStatus == "Success" && l.StartTime is not null);
        Assert.Equal(1, _logs.Store.Count(l => l.OperationType == "Standardization" && l.TriggerReason == "人工触发"));   // 入队行已并入完成行
        // 激发后档案落库：使用次数+1、上次使用时间刷新（修复台账「上次使用」不更新缺口）
        var sample = _samples.GetById("SUS-001")!;
        Assert.Contains("SUS-001", _samples.SparkedIds);
        Assert.Equal(usageBefore + 1, sample.UsageCount);
        Assert.NotNull(sample.LastUseTime);
        // Analysis_Result 仅归档生产样（表外键引用 Production_Sample）；SCT 样审计在 SCT_OperationLog
        Assert.Empty(_production.GetResults("SUS-001"));
        // 引擎回喂：标准化完成记录时间 → 定时标准化不再立即到期
        engine.OnTick();
        Assert.False(engine.TryDequeue(out _));
    }

    [Fact]
    public async Task 控制检查任务_结果回喂超差闭环()
    {
        _policy.Current.AutoStandardizeOnControlFail = true;
        _samples.Store.Add(MakeSample("SUS-001"));
        var (engine, orchestrator) = Create();

        // 直接激发失败（Stub）→ 判定超差 → 引擎闭环：标准化入队并由编排器自动执行
        _gateway.SparkSucceeds = false;
        engine.SubmitTask(SctTaskType.ControlCheck, "CTL-001", "人工触发");
        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _logs.Store.Any(l => l.OperationType == "Standardization" && l.TriggerReason == "检查样超差"));
        await orchestrator.StopAsync(CancellationToken.None);

        // 闭环证据：超差日志 + 闭环标准化完成行（触发原因=下发原因「检查样超差」，入队行已并入完成行）+ 两次下发
        Assert.Contains(_logs.Store, l => l.OperationType == "ControlCheck" && l.IsPass == false);
        Assert.Contains(_logs.Store, l => l.OperationType == "Standardization" && l.TriggerReason == "检查样超差" && l.StartTime is not null);
        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 3 && c.SampleId == "CTL-001");
    }

    // ==================== 测高任务 ====================

    [Fact]
    public async Task 测高任务_厚度充足恢复正常()
    {
        _samples.Store.Add(MakeSample("SUS-001", status: SampleStatus.NeedMeasure, thickness: 9, minThickness: 8));
        _gateway.MeasuredThickness = 8.5;
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.HeightMeasure, "SUS-001", "人工测高触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _samples.GetById("SUS-001")!.Status == SampleStatus.Normal);
        await orchestrator.StopAsync(CancellationToken.None);

        var sample = _samples.GetById("SUS-001")!;
        Assert.Equal(8.5, sample.CurrentThickness);             // 回填厚度
        Assert.Contains(_gateway.MeasuredHeights, id => id == "SUS-001");
    }

    [Fact]
    public async Task 测高任务_低于最小厚度禁用并报警()
    {
        _samples.Store.Add(MakeSample("SUS-001", status: SampleStatus.NeedMeasure, thickness: 9, minThickness: 8));
        _gateway.MeasuredThickness = 4;
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.HeightMeasure, "SUS-001", "人工测高触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _errors.Collected.Any(c => c.Code == ErrorCodes.SctThicknessBelowMinimum));
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Equal(SampleStatus.Disabled, _samples.GetById("SUS-001")!.Status);
    }

    [Fact]
    public async Task 测高任务_样品已恢复Normal跳过不重复测高()
    {
        var sample = MakeSample("SUS-001");                 // Normal（测高已在别处闭环）
        _samples.Store.Add(sample);
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.HeightMeasure, "SUS-001", "使用次数达到上限，自动插入测高任务");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => engine.GetRecentTasks().Any(t => t.TaskId == 1 && t.Status == SctTaskStatus.Completed));
        await orchestrator.StopAsync(CancellationToken.None);

        // 跳过留痕且不触发设备测高指令
        Assert.Empty(_gateway.MeasuredHeights);
        Assert.Contains(_logs.Store, l => l.OperationType == "HeightMeasure" && l.TriggerReason == "样品已无需测高，跳过");
    }

    [Fact]
    public async Task 注册测高任务_合格后按样品类型补入分析任务()
    {
        _samples.Store.Add(MakeSample("SUS-001", status: SampleStatus.NeedMeasure, thickness: 0, minThickness: 8));
        _gateway.MeasuredThickness = 8.5;
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.HeightMeasure, "SUS-001", SctTaskType.ReasonRegistrationMeasure);

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => engine.GetRecentTasks().Any(t =>
            t.TaskType == SctTaskType.Standardize && t.Status == SctTaskStatus.Completed));
        await orchestrator.StopAsync(CancellationToken.None);

        // 测高合格（恢复 Normal）后自动补入注册分析任务（标准化）并执行完成
        var followUp = engine.GetRecentTasks().First(t => t.TaskType == SctTaskType.Standardize);
        Assert.Equal("SUS-001", followUp.SampleId);
        Assert.Equal(SctTaskStatus.Completed, followUp.Status);
        Assert.Contains(_logs.Store, l => l.OperationType == "Standardization" && l.TriggerReason == "测高合格，注册分析任务自动入队");
    }

    [Fact]
    public async Task 注册测高任务_不合格禁用不补分析任务()
    {
        _samples.Store.Add(MakeSample("SUS-001", status: SampleStatus.NeedMeasure, thickness: 0, minThickness: 8));
        _gateway.MeasuredThickness = 4;                     // 低于最小厚度 → Disabled
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.HeightMeasure, "SUS-001", SctTaskType.ReasonRegistrationMeasure);

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _samples.GetById("SUS-001")!.Status == SampleStatus.Disabled);
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.DoesNotContain(engine.GetRecentTasks(), t => t.TaskType == SctTaskType.Standardize);
        Assert.Contains(_errors.Collected, c => c.Code == ErrorCodes.SctThicknessBelowMinimum);
    }

    // ==================== SCT 操作前置测高（需测高样兜底候选） ====================

    [Fact]
    public async Task 标准化任务_需测高样前置测高合格后继续执行()
    {
        _samples.Store.Add(MakeSample("SUS-A", status: SampleStatus.NeedMeasure, thickness: 9, minThickness: 8));
        _gateway.MeasuredThickness = 8.5;                   // 测高合格（≥ 最小厚度）
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-A", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _samples.GetById("SUS-A")!.UsageCount > 0);
        await orchestrator.StopAsync(CancellationToken.None);

        // 先测高后标准化：测高指令与 ID_CYCLE=2 均下发，测高合格恢复 Normal 后原操作完成
        Assert.Contains(_gateway.MeasuredHeights, id => id == "SUS-A");
        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 2 && c.SampleId == "SUS-A");
        Assert.Equal(SampleStatus.Normal, _samples.GetById("SUS-A")!.Status);
        Assert.Contains(_logs.Store, l => l.TriggerReason == "执行前测高（需测高样强制前置）");
    }

    [Fact]
    public async Task 标准化任务_前置测高不合格禁用并任务内换样继续()
    {
        _samples.Store.Add(MakeSample("SUS-A", status: SampleStatus.NeedMeasure, thickness: 9, minThickness: 8));
        _samples.Store.Add(MakeSample("SUS-B"));            // 替代样（Normal）
        _gateway.MeasuredThickness = 4;                     // 测高不合格（< 最小厚度 8）
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-A", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => engine.GetRecentTasks().Any(t => t.Reason.Contains("人工触发") && t.Status == SctTaskStatus.Completed));
        await orchestrator.StopAsync(CancellationToken.None);

        // SUS-A 测高不合格禁用；同一任务换 SUS-B 继续并成功完成（任务不失败）
        Assert.Equal(SampleStatus.Disabled, _samples.GetById("SUS-A")!.Status);
        Assert.Contains(_gateway.SentCycles, c => c.IdCycle == 2 && c.SampleId == "SUS-B");
        Assert.DoesNotContain(_gateway.SentCycles, c => c.IdCycle == 2 && c.SampleId == "SUS-A");
        Assert.Contains(_logs.Store, l => l.TriggerReason != null && l.TriggerReason.Contains("测高不合格禁用"));
        var task = engine.GetRecentTasks().Single(t => t.Reason.Contains("人工触发"));
        Assert.Equal(SctTaskStatus.Completed, task.Status);
        Assert.Equal("SUS-B", task.SampleId);               // 任务记录已换样
        Assert.Contains("前置测高不合格禁用", task.Reason);   // 换样原因留痕在任务记录
    }

    [Fact]
    public async Task 标准化任务_前置测高不合格且无替代样_任务失败()
    {
        _samples.Store.Add(MakeSample("SUS-A", status: SampleStatus.NeedMeasure, thickness: 9, minThickness: 8));
        _gateway.MeasuredThickness = 4;                     // 测高不合格且无其他可用样
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-A", "人工触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _errors.Collected.Any(c => c.Message.Contains("无替代样品")));
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.Equal(SampleStatus.Disabled, _samples.GetById("SUS-A")!.Status);
        Assert.DoesNotContain(_gateway.SentCycles, c => c.IdCycle == 2);    // 未激发任何标准化
        var task = engine.GetRecentTasks().Single(t => t.Reason.Contains("人工触发"));
        Assert.Equal(SctTaskStatus.Failed, task.Status);
    }

    // ==================== 急停 ====================

    [Fact]
    public async Task 急停_队列清空并主循环退出()
    {
        _samples.Store.Add(MakeSample("SUS-001"));
        _samples.Store.Add(MakeSample("SUS-002"));
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Standardize, "SUS-001", "人工触发");
        engine.SubmitTask(SctTaskType.HeightMeasure, "SUS-002", "人工测高触发");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => orchestrator.Snapshot.IsRunning);
        await orchestrator.EmergencyStopAsync("测试急停");

        Assert.False(engine.TryDequeue(out _));                 // 引擎队列清空（EmergencyReset）
        Assert.False(orchestrator.Snapshot.IsRunning);          // 主循环退出
        Assert.Contains(_errors.Collected, c => c.Code == ErrorCodes.EmergencyStop);
        Assert.Equal(TaskState.Idle, orchestrator.Snapshot.TaskState);
    }

    // ==================== Snapshot ====================

    [Fact]
    public async Task 生产任务_激发结果归档生产样()
    {
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-001",
                        SampleType = "Production",
            AssociatedMethod = "M-1",
            Status = ProductionStatus.Pending,
            CreatedTime = DateTime.Now,
        });
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-001", "样品注册自动入队");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-001").Any());
        await orchestrator.StopAsync(CancellationToken.None);

        // 激发结果归档：原始强度按协议原文落库（Analysis_Result 外键引用 Production_Sample）
        var result = _production.GetResults("P-001").Single();
        Assert.Equal("1000", result.RawIntensity);
        Assert.Equal(AnalysisResultStatus.Success, result.ResultStatus);
        Assert.True(result.IsPass);
        Assert.NotNull(result.OperationTime);
    }

    // ==================== 判级任务（生产样专用） ====================

    /// <summary>注册纯铝生产样并归档一条待判级结果（判级用例前置）。</summary>
    private ProductionSample SeedRawAluminumWithResult(string id = "P-201")
    {
        _production.Store.Add(new ProductionSample
        {
            SampleId = id,
                        SampleType = "Production",
            AlloyType = "纯铝",
            Status = ProductionStatus.Completed,
            CreatedTime = DateTime.Now,
        });
        _production.InsertResult(new AnalysisResult
        {
            SampleId = id,
            RawIntensity = "1000",
            IsPass = true,   // 归档默认 true = 待判级
            ResultStatus = AnalysisResultStatus.Success,
            OperationTime = DateTime.Now,
        });
        return _production.Store.Single(s => s.SampleId == id);
    }

    [Fact]
    public async Task 判级任务_超限浓度回写IsPass失败()
    {
        SeedRawAluminumWithResult();
        var (engine, orchestrator) = Create();
        // Fe 0.60 超全部牌号限值（Al99.00 限 0.50）→ 判定不合格
        engine.SubmitTask(SctTaskType.Grading, "P-201", SctTaskType.ReasonProductionGrading,
            new Dictionary<string, double> { ["Si"] = 0.35, ["Fe"] = 0.60 });

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => engine.GetRecentTasks().Any(t => t.TaskType == SctTaskType.Grading && t.Status == SctTaskStatus.Completed));
        await orchestrator.StopAsync(CancellationToken.None);

        Assert.False(_production.GetResults("P-201").Single().IsPass);
        Assert.Null(_production.GetResults("P-201").Single().GradedAlloy);
        Assert.Equal("纯铝", _production.Store.Single(s => s.SampleId == "P-201").AlloyType);
    }

    [Fact]
    public async Task 判级任务_达标浓度IsPass保持合格且回写定级牌号()
    {
        SeedRawAluminumWithResult();
        var (engine, orchestrator) = Create();
        // 全元素达标（杂质总和 0.096 ≤ 0.15）→ 定级 Al99.85，同时回写 Analysis_Result.GradedAlloy 与 Production_Sample.AlloyType
        engine.SubmitTask(SctTaskType.Grading, "P-201", SctTaskType.ReasonProductionGrading,
            new Dictionary<string, double>
            {
                ["Si"] = 0.04, ["Fe"] = 0.06, ["Cu"] = 0.004, ["Ga"] = 0.02,
                ["Mg"] = 0.005, ["Zn"] = 0.01, ["V"] = 0.005, ["Ti"] = 0.005,
            });

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => engine.GetRecentTasks().Any(t => t.TaskType == SctTaskType.Grading && t.Status == SctTaskStatus.Completed));
        await orchestrator.StopAsync(CancellationToken.None);

        var result = _production.GetResults("P-201").Single();
        Assert.True(result.IsPass);
        Assert.Equal("纯铝-Al99.85", result.GradedAlloy);
        Assert.Equal("纯铝-Al99.85", _production.Store.Single(s => s.SampleId == "P-201").AlloyType);
    }

    [Fact]
    public async Task 判级任务_浓度缺失跳过不失败()
    {
        SeedRawAluminumWithResult();
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Grading, "P-201", SctTaskType.ReasonProductionGrading);   // 无浓度（三参签名）

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => engine.GetRecentTasks().Any(t => t.TaskType == SctTaskType.Grading && t.Status == SctTaskStatus.Completed));
        await orchestrator.StopAsync(CancellationToken.None);

        // 数据未就绪：任务完成但 IsPass 不变（待判级语义保留）
        Assert.True(_production.GetResults("P-201").Single().IsPass);
    }

    [Fact]
    public async Task 任务时长_执行过程补足到配置时长()
    {
        // 时长 300ms：单个 Stub 生产任务从开始到结果归档应历时 ≥300ms（模拟真实流程耗时）
        var options = FastOptions();
        options.TaskDurationMs = 300;
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-001", SampleType = "Production",
            AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        var engine = new SctStrategyEngine(_policy, _samples, _logs, _errors);
        var orchestrator = new WorkflowOrchestrator(
            engine, _gateway, _gateway, _gateway, _gateway, _logs, _samples, _production, _errors, new SystemLogCollector(),
            new SampleDataChangeNotifier(), options);
        engine.SubmitTask(SctTaskType.Production, "P-001", "样品注册自动入队");

        var start = DateTime.UtcNow;
        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-001").Any());
        await orchestrator.StopAsync(CancellationToken.None);
        var elapsed = DateTime.UtcNow - start;

        Assert.True(elapsed.TotalMilliseconds >= 300, $"任务耗时 {elapsed.TotalMilliseconds}ms，未补足配置时长");
        Assert.Equal(ProductionStatus.Completed, _production.Store.Single(p => p.SampleId == "P-001").Status);
    }

    [Fact]
    public async Task 任务时长_标准化执行历时补足到配置时长()
    {
        // 时长 300ms：标准化任务从开始到完成日志落笔应历时 ≥300ms（与生产任务一致，流程末尾落结果）
        var options = FastOptions();
        options.TaskDurationMs = 300;
        _samples.Store.Add(MakeSample("SUS-001"));
        var engine = new SctStrategyEngine(_policy, _samples, _logs, _errors);
        var orchestrator = new WorkflowOrchestrator(
            engine, _gateway, _gateway, _gateway, _gateway, _logs, _samples, _production, _errors, new SystemLogCollector(),
            new SampleDataChangeNotifier(), options);
        engine.SubmitTask(SctTaskType.Standardize, "SUS-001", "人工触发");

        var start = DateTime.UtcNow;
        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _logs.Store.Any(l => l.TriggerReason == "人工触发"));
        await orchestrator.StopAsync(CancellationToken.None);
        var elapsed = DateTime.UtcNow - start;

        Assert.True(elapsed.TotalMilliseconds >= 300, $"标准化耗时 {elapsed.TotalMilliseconds}ms，未补足配置时长");
        Assert.Contains(_logs.Store, l => l.TriggerReason == "人工触发" && l.ResultStatus == "Success");   // 完成后写执行日志
    }

    [Fact]
    public void 快照_初始态与锁占用()
    {
        var (_, orchestrator) = Create();
        var snapshot = orchestrator.Snapshot;

        Assert.Null(snapshot.CurrentTaskId);
        Assert.Equal(TaskState.Idle, snapshot.TaskState);
        Assert.False(snapshot.IsRunning);
        Assert.Contains(WorkflowLockName.Robot, snapshot.LockOccupancy.Keys);
    }

    // ==================== 生产前合金切换前置类型标准化 ====================

    [Fact]
    public async Task 无匹配合金控样_生产样跳过置待分析并继续下一任务()
    {
        // 生产样 1（合金 9999 无匹配控样）→ 生产样 2（合金 3003 有匹配）：样 1 跳过生产置待分析，样 2 正常生产
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-9999", SampleType = "Production",
            AlloyType = "9999", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-3003", SampleType = "Production",
            AlloyType = "3003", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        var typeStd3003 = MakeSample("TYP-3003", type: SampleType.TypeStd);
        typeStd3003.AlloyType = "3003";
        _samples.Store.Add(typeStd3003);

        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-9999", "样品注册自动入队");
        engine.SubmitTask(SctTaskType.Production, "P-3003", "样品注册自动入队");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-3003").Any());
        await orchestrator.StopAsync(CancellationToken.None);

        // P-9999 不进生产流程：无 ID_CYCLE=1、报警 5103、状态置待分析、任务移出队列
        Assert.DoesNotContain(_gateway.SentCycles, c => c.SampleId == "P-9999");
        Assert.Contains(_errors.Collected, c => c.Code == ErrorCodes.SctTypeStdUnavailable
            && c.SampleId == "P-9999");
        Assert.Equal(ProductionStatus.Pending, _production.Store.Single(p => p.SampleId == "P-9999").Status);
        Assert.DoesNotContain(engine.GetRecentTasks(), t => t.SampleId == "P-9999" && t.Status == SctTaskStatus.Completed);

        // P-3003 不受影响：前置类型标准化 + 正常生产完成
        var cycles = _gateway.SentCycles.Select(c => (c.SampleId, c.IdCycle)).ToList();
        Assert.Contains(("TYP-3003", 2), cycles);
        Assert.Contains(("P-3003", 1), cycles);
        Assert.Equal(ProductionStatus.Completed, _production.Store.Single(p => p.SampleId == "P-3003").Status);
    }

    [Fact]
    public async Task 合金切换_生产前先执行匹配合金的类型标准化()
    {
        // 生产样 1（合金 3003）→ 生产样 2（合金 6061）：第二个生产任务前应先对 6061 的控样执行 ID_CYCLE=2
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-3003", SampleType = "Production",
            AlloyType = "3003", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-6061", SampleType = "Production",
            AlloyType = "6061", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        var typeStd6061 = MakeSample("TYP-6061", type: SampleType.TypeStd);
        typeStd6061.AlloyType = "6061";
        _samples.Store.Add(typeStd6061);

        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-3003", "样品注册自动入队");
        engine.SubmitTask(SctTaskType.Production, "P-6061", "样品注册自动入队");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-6061").Any());
        await orchestrator.StopAsync(CancellationToken.None);

        // 执行次序：P-3003（合金 3003 无匹配控样）跳过生产 → TYP-6061 前置类型标准化（ID_CYCLE=2）→ P-6061 生产
        var cycles = _gateway.SentCycles.Select(c => (c.SampleId, c.IdCycle)).ToList();
        Assert.Equal(2, cycles.Count);
        Assert.Equal(("TYP-6061", 2), cycles[0]);       // 前置类型标准化（合金匹配 6061）
        Assert.Equal(("P-6061", 1), cycles[1]);
        // P-3003 跳过生产：无 ID_CYCLE=1、5103 报警、状态保持待分析、任务移出队列（不入完成历史）
        Assert.DoesNotContain(_gateway.SentCycles, c => c.SampleId == "P-3003");
        Assert.Contains(_errors.Collected, c => c.Code == ErrorCodes.SctTypeStdUnavailable && c.SampleId == "P-3003");
        Assert.Equal(ProductionStatus.Pending, _production.Store.Single(p => p.SampleId == "P-3003").Status);
        Assert.DoesNotContain(engine.GetRecentTasks(), t => t.SampleId == "P-3003" && t.Status == SctTaskStatus.Completed);
        // 前置类型标准化完成行落库（一行一任务）
        Assert.Contains(_logs.Store, l => l.OperationType == "TypeStandardize" && l.SampleId == "TYP-6061"
            && (l.TriggerReason ?? string.Empty).Contains("号牌切换") && l.ResultStatus == "Success");
        // 前置类型标准化经任务队列调度（引擎历史含该任务，状态已完成）而非编排器内联执行
        Assert.Contains(engine.GetRecentTasks(), t => t.TaskType == SctTaskType.TypeStandardize
            && t.SampleId == "TYP-6061" && t.Status == SctTaskStatus.Completed
            && (t.Reason ?? string.Empty).Contains("号牌切换"));
        // P-6061 正常完成
        Assert.Equal(ProductionStatus.Completed, _production.Store.Single(p => p.SampleId == "P-6061").Status);
    }

    [Fact]
    public async Task 同合金_生产前不插入类型标准化()
    {
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-A", SampleType = "Production",
            AlloyType = "3003", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-B", SampleType = "Production",
            AlloyType = "3003", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        var typeStd3003 = MakeSample("TYP-3003", type: SampleType.TypeStd);
        typeStd3003.AlloyType = "3003";
        _samples.Store.Add(typeStd3003);

        // 从日志恢复最近一次类型标准化合金基准：TYP-3003 为 3003 → 同合金直接生产
        _logs.Store.Add(new SctOperationLog
        {
            SampleId = "TYP-3003", OperationType = "TypeStandardize", TriggerReason = "手动触发",
            OperationTime = DateTime.Now.AddMinutes(-30).ToString("yyyy-MM-dd HH:mm:ss"), ResultStatus = "Success",
        });

        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-A", "样品注册自动入队");
        engine.SubmitTask(SctTaskType.Production, "P-B", "样品注册自动入队");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-B").Any());
        await orchestrator.StopAsync(CancellationToken.None);

        // 同合金直接生产：仅两次 ID_CYCLE=1，无前置类型标准化（种子基准日志除外）
        Assert.All(_gateway.SentCycles, c => Assert.Equal(1, c.IdCycle));
        Assert.Equal(2, _gateway.SentCycles.Count);
        Assert.DoesNotContain(_logs.Store, l => l.OperationType == "TypeStandardize" && (l.TriggerReason ?? string.Empty).Contains("前置"));
    }

    [Fact]
    public async Task 基准未知_首个生产样前置类型标准化()
    {
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-A", SampleType = "Production",
            AlloyType = "3003", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        var typeStd3003 = MakeSample("TYP-3003", type: SampleType.TypeStd);
        typeStd3003.AlloyType = "3003";
        _samples.Store.Add(typeStd3003);

        // 日志无生产历史（基准未知）：首个生产样也须先做本次合金的类型标准化再生产
        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-A", "样品注册自动入队");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-A").Any());
        await orchestrator.StopAsync(CancellationToken.None);

        // 执行次序：TYP-3003 类型标准化（ID_CYCLE=2）先于 P-A 生产（ID_CYCLE=1）
        var cycles = _gateway.SentCycles.Select(c => (c.SampleId, c.IdCycle)).ToList();
        Assert.Equal(2, cycles.Count);
        Assert.Equal(("TYP-3003", 2), cycles[0]);
        Assert.Equal(("P-A", 1), cycles[1]);
        // 前置类型标准化经任务队列调度且完成行落库
        Assert.Contains(engine.GetRecentTasks(), t => t.TaskType == SctTaskType.TypeStandardize
            && t.SampleId == "TYP-3003" && t.Status == SctTaskStatus.Completed);
        Assert.Contains(_logs.Store, l => l.OperationType == "TypeStandardize" && l.SampleId == "TYP-3003"
            && (l.TriggerReason ?? string.Empty).Contains("号牌切换") && l.ResultStatus == "Success");
    }

    [Fact]
    public async Task 混用开启_合金切换无TypeStd时选用同牌号检查样前置类型标准化()
    {
        _policy.Current.ControlTypeStdMixed = true;
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-MIX", SampleType = "Production",
            AlloyType = "纯铝-Al99.70", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        var otherControl = MakeSample("CTL-OTHER", type: SampleType.Control);
        otherControl.AlloyType = "铸造铝-ZL101-S";
        var matchControl = MakeSample("CTL-MATCH", type: SampleType.Control);
        matchControl.AlloyType = "纯铝-Al99.70";
        _samples.Store.Add(otherControl);
        _samples.Store.Add(matchControl);

        var engine = new SctStrategyEngine(_policy, _samples, _logs, _errors);
        var orchestrator = new WorkflowOrchestrator(
            engine, _gateway, _gateway, _gateway, _gateway, _logs, _samples, _production, _errors, new SystemLogCollector(),
            new SampleDataChangeNotifier(), FastOptions(), _policy);
        engine.SubmitTask(SctTaskType.Production, "P-MIX", "样品注册自动入队");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-MIX").Any());
        await orchestrator.StopAsync(CancellationToken.None);

        // 混用开启且无 TypeStd 时，应选用同牌号检查样 CTL-MATCH（忽略不同牌号 CTL-OTHER）先做类型标准化，
        // 随后号牌切换紧跟同牌号控制检查（CTL-MATCH），最后进入生产样分析
        var cycles = _gateway.SentCycles.Select(c => (c.SampleId, c.IdCycle)).ToList();
        Assert.Equal(3, cycles.Count);
        Assert.Equal(("CTL-MATCH", 2), cycles[0]);
        Assert.Equal(("CTL-MATCH", 3), cycles[1]);
        Assert.Equal(("P-MIX", 1), cycles[2]);
    }

    [Fact]
    public async Task 号牌切换_先类型标准化再控制检查最后进入生产样分析()
    {
        // 既有类型标准化基准为 3003；待分析生产样切换为 6061，且 6061 同时具备控样与检查样
        var typeStd3003 = MakeSample("TYP-3003", type: SampleType.TypeStd);
        typeStd3003.AlloyType = "3003";
        var typeStd6061 = MakeSample("TYP-6061", type: SampleType.TypeStd);
        typeStd6061.AlloyType = "6061";
        var ctl3003 = MakeSample("CTL-3003", type: SampleType.Control);
        ctl3003.AlloyType = "3003";
        var ctl6061 = MakeSample("CTL-6061", type: SampleType.Control);
        ctl6061.AlloyType = "6061";
        _samples.Store.AddRange([typeStd3003, typeStd6061, ctl3003, ctl6061]);

        _logs.Store.Add(new SctOperationLog
        {
            SampleId = "TYP-3003", OperationType = SctTaskType.TypeStandardize, TriggerReason = "历史基准",
            OperationTime = DateTime.Now.AddMinutes(-30).ToString("yyyy-MM-dd HH:mm:ss"), ResultStatus = "Success",
        });

        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-6061", SampleType = "Production",
            AlloyType = "6061", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });

        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-6061", "样品注册自动入队");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-6061").Any());
        await orchestrator.StopAsync(CancellationToken.None);

        // 严格顺序：TYP-6061 类型标准化（ID_CYCLE=2）→ CTL-6061 控制检查（ID_CYCLE=3）→ P-6061 生产分析（ID_CYCLE=1）
        var cycles = _gateway.SentCycles.Select(c => (c.SampleId, c.IdCycle)).ToList();
        Assert.Equal(3, cycles.Count);
        Assert.Equal(("TYP-6061", 2), cycles[0]);
        Assert.Equal(("CTL-6061", 3), cycles[1]);
        Assert.Equal(("P-6061", 1), cycles[2]);
        Assert.Contains(_logs.Store, l => l.OperationType == SctTaskType.ControlCheck && l.SampleId == "CTL-6061"
            && (l.TriggerReason ?? string.Empty).Contains("号牌切换控制检查"));
    }

    [Fact]
    public async Task 号牌切换_无匹配检查样时不写空控制检查日志并继续生产()
    {
        var typeStd6061 = MakeSample("TYP-6061", type: SampleType.TypeStd);
        typeStd6061.AlloyType = "6061";
        _samples.Store.Add(typeStd6061);
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-6061", SampleType = "Production",
            AlloyType = "6061", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });

        var (engine, orchestrator) = Create();
        engine.SubmitTask(SctTaskType.Production, "P-6061", "样品注册自动入队");

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-6061").Any());
        await orchestrator.StopAsync(CancellationToken.None);

        // 无匹配检查样：上报 5101 报警，但 SCT_OperationLog 中不得出现无样品ID的空控制检查记录
        Assert.Contains(_errors.Collected, c => c.Code == ErrorCodes.SctSettingSampleUnavailable && c.Message.Contains("6061"));
        Assert.DoesNotContain(_logs.Store, l => l.OperationType == SctTaskType.ControlCheck && string.IsNullOrEmpty(l.SampleId));
        var cycles = _gateway.SentCycles.Select(c => (c.SampleId, c.IdCycle)).ToList();
        Assert.Equal(2, cycles.Count);
        Assert.Equal(("TYP-6061", 2), cycles[0]);
        Assert.Equal(("P-6061", 1), cycles[1]);
    }

    [Fact]
    public async Task 类型标准化到期_下一生产样同牌号且控制检查未到期_不执行控制检查直接进入生产()
    {
        // 控制检查未到期（按数量阈值设为 100），类型标准化已启用且上次执行超过 7 天
        _policy.Current.ControlInsertMode = ControlInsertMode.ByCount;
        _policy.Current.ControlInsertCount = 100;
        _policy.Current.TypeStandardizePeriodEnabled = true;
        _policy.Current.TypeStandardizePeriodDays = 7;

        var typeStd3003 = MakeSample("TYP-3003", type: SampleType.TypeStd);
        typeStd3003.AlloyType = "3003";
        var ctl3003 = MakeSample("CTL-3003", type: SampleType.Control);
        ctl3003.AlloyType = "3003";
        _samples.Store.AddRange([typeStd3003, ctl3003]);

        // 历史日志：8 天前做过 3003 的类型标准化（已到期，但基准仍为 3003），10 分钟前刚做过控制检查（未到期）
        _logs.Store.Add(new SctOperationLog
        {
            SampleId = "TYP-3003", OperationType = SctTaskType.TypeStandardize, TriggerReason = "历史",
            OperationTime = DateTime.Now.AddDays(-8).ToString("yyyy-MM-dd HH:mm:ss"), ResultStatus = "Success",
        });
        _logs.Store.Add(new SctOperationLog
        {
            SampleId = "CTL-3003", OperationType = SctTaskType.ControlCheck, TriggerReason = "历史",
            OperationTime = DateTime.Now.AddMinutes(-10).ToString("yyyy-MM-dd HH:mm:ss"), ResultStatus = "Success",
        });

        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-3003-NEXT", SampleType = "Production",
            AlloyType = "3003", AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });

        var engine = new SctStrategyEngine(_policy, _samples, _logs, _errors);
        engine.UpdateCurrentAlloy("3003");
        // 先触发到期选样入队类型标准化，再入队同牌号生产样
        engine.OnTick();
        engine.SubmitTask(SctTaskType.Production, "P-3003-NEXT", "样品注册自动入队");

        var orchestrator = new WorkflowOrchestrator(
            engine, _gateway, _gateway, _gateway, _gateway, _logs, _samples, _production, _errors, new SystemLogCollector(),
            new SampleDataChangeNotifier(), FastOptions(), _policy);

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-3003-NEXT").Any());
        await orchestrator.StopAsync(CancellationToken.None);

        // 类型标准化到期后，下一生产样牌号仍为 3003 且控制检查未到期 → 仅执行类型标准化 + 生产样，不插入控制检查
        var cycles = _gateway.SentCycles.Select(c => (c.SampleId, c.IdCycle)).ToList();
        Assert.Equal(2, cycles.Count);
        Assert.Equal(("TYP-3003", 2), cycles[0]);
        Assert.Equal(("P-3003-NEXT", 1), cycles[1]);
        Assert.DoesNotContain(_gateway.SentCycles, c => c.IdCycle == 3);
    }

    [Fact]
    public async Task 原铝未知牌号生产样_按纯铝大类匹配控样与检查样_连续两块纯铝不重复切换()
    {
        _policy.Current.TypeStandardizeOnAlloySwitch = true;
        _policy.Current.StandardizeOnAutoMode = false;
        _policy.Current.ControlInsertMode = ControlInsertMode.ByCount;
        _policy.Current.ControlInsertCount = 50;

        // 标样库注册具体牌号的纯铝控样（Al99.70）与纯铝检查样（Al99.80）
        _samples.Store.Add(new SctSample
        {
            SampleId = "TS-RAW-70", SampleType = SampleType.TypeStd, AlloyType = "纯铝-Al99.70",
            RackPosition = "B01", InitialThickness = 15, CurrentThickness = 15, MinThickness = 5, MaxUsageCount = 50,
            Status = SampleStatus.Normal, IsActive = true,
        });
        _samples.Store.Add(new SctSample
        {
            SampleId = "CTL-RAW-80", SampleType = SampleType.Control, AlloyType = "纯铝-Al99.80",
            RackPosition = "B02", InitialThickness = 15, CurrentThickness = 15, MinThickness = 5, MaxUsageCount = 50,
            Status = SampleStatus.Normal, IsActive = true,
        });

        // 连续两块未知牌号原铝生产样（AlloyType = "纯铝"）
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-RAW-1", SampleType = "Production", AlloyType = "纯铝",
            AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        _production.Store.Add(new ProductionSample
        {
            SampleId = "P-RAW-2", SampleType = "Production", AlloyType = "纯铝",
            AssociatedMethod = "M-1", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now.AddSeconds(1),
        });

        var engine = new SctStrategyEngine(_policy, _samples, _logs, _errors);
        engine.SubmitTask(SctTaskType.Production, "P-RAW-1", "样品注册自动入队");
        engine.SubmitTask(SctTaskType.Production, "P-RAW-2", "样品注册自动入队");

        var orchestrator = new WorkflowOrchestrator(
            engine, _gateway, _gateway, _gateway, _gateway, _logs, _samples, _production, _errors, new SystemLogCollector(),
            new SampleDataChangeNotifier(), FastOptions(), _policy);

        await orchestrator.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _production.GetResults("P-RAW-2").Any());
        await orchestrator.StopAsync(CancellationToken.None);

        // 严格顺序：纯铝控样(类型标准化) → 纯铝检查样(控制检查) → P-RAW-1 → P-RAW-2（不重复触发类型标准化）
        var cycles = _gateway.SentCycles.Select(c => (c.SampleId, c.IdCycle)).ToList();
        Assert.Equal(4, cycles.Count);
        Assert.Equal(("TS-RAW-70", 2), cycles[0]);
        Assert.Equal(("CTL-RAW-80", 3), cycles[1]);
        Assert.Equal(("P-RAW-1", 1), cycles[2]);
        Assert.Equal(("P-RAW-2", 1), cycles[3]);
    }

    [Fact]
    public void SQLite集成_UpdateLatestResultGrading单事务回写GradedAlloy与ProductionSample牌号()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"rawgrade_{Guid.NewGuid():N}.db");
        try
        {
            var db = new Host.Data.Database.Db(path);
            new Host.Data.Database.DbInitializer(db).EnsureCreated();
            var repo = new Host.Data.Repositories.ProductionSampleRepository(db);

            repo.Insert(new ProductionSample
            {
                SampleId = "P-SQL-1", SampleType = SampleType.Production, AlloyType = "纯铝",
                AssociatedMethod = "GB/T 7999-A", Status = ProductionStatus.Completed,
                CreatedTime = DateTime.Now,
            });
            repo.InsertResult(new AnalysisResult
            {
                SampleId = "P-SQL-1", IsPass = true, ResultStatus = AnalysisResultStatus.Success,
                CorrectedElements = new() { ["Al"] = 99.75, ["Si"] = 0.08, ["Fe"] = 0.12 },
                OperationTime = DateTime.Now,
            });

            repo.UpdateLatestResultGrading("P-SQL-1", isPass: true, gradedAlloy: "纯铝-Al99.70");

            var updatedSample = repo.GetAll().Single(s => s.SampleId == "P-SQL-1");
            var updatedResult = repo.GetResults("P-SQL-1").Single();
            Assert.Equal("纯铝-Al99.70", updatedSample.AlloyType);
            Assert.True(updatedResult.IsPass);
            Assert.Equal("纯铝-Al99.70", updatedResult.GradedAlloy);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (System.IO.File.Exists(path))
            {
                System.IO.File.Delete(path);
            }
        }
    }
}
