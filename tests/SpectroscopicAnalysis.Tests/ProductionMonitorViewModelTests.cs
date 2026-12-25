using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.SctStrategy;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.ViewModels;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>生产监控 ViewModel 测试：样品注册/队列/KPI 刷新 + 运行日志加载/分页（日志模块已迁入本页）。</summary>
public sealed class ProductionMonitorViewModelTests
{
    private static ProductionMonitorViewModel CreateVm(
        FakeDialogService? dialogs = null,
        FakeSampleRegistrationService? registration = null,
        FakeSctOperationLogRepository? logs = null,
        FakeSctStrategyEngine? engine = null,
        FakeSampleRepository? samples = null,
        FakeProductionSampleRepository? production = null)
    {
        var dialogSvc = dialogs ?? new FakeDialogService();
        var regSvc = registration ?? new FakeSampleRegistrationService();
        return new ProductionMonitorViewModel(
            logs ?? new FakeSctOperationLogRepository(),
            samples ?? new FakeSampleRepository(),
            production ?? new FakeProductionSampleRepository(),
            engine ?? new FakeSctStrategyEngine(),
            new FakeWorkflowOrchestrator(),
            new FakeUiDispatcher(), new FakeErrorCollector(), dialogSvc, regSvc, new SampleDataChangeNotifier());
    }

    [Fact]
    public void OpenSampleRegister_弹出注册表单并传入提交委托()
    {
        var dialogs = new FakeDialogService();
        var vm = CreateVm(dialogs: dialogs);

        vm.OpenSampleRegisterCommand.Execute(null);

        Assert.Single(dialogs.RegisterForms);       // 弹窗打开且表单 VM 传入
    }

    [Fact]
    public async Task OpenSampleRegister_确认入库后刷新队列与KPI()
    {
        var dialogs = new FakeDialogService();
        // 用真实注册服务（Fake 仓储）+ 真实策略引擎：注册入库并自动入队后，队列/KPI 可断言任务数
        var productionRepo = new FakeProductionSampleRepository();
        var samplesRepo = new FakeSampleRepository();
        var engine = new SctStrategyEngine(new FakeSctPolicyStore(), samplesRepo,
            new FakeSctOperationLogRepository(), new FakeErrorCollector());
        var registration = new SampleRegistrationService(samplesRepo, productionRepo, new FakeCertifiedValueRepository(), engine, new FakeErrorCollector(), new SystemLogCollector());
        var vm = new ProductionMonitorViewModel(new FakeSctOperationLogRepository(), samplesRepo, productionRepo, engine,
            new FakeWorkflowOrchestrator(), new FakeUiDispatcher(), new FakeErrorCollector(), dialogs, registration, new SampleDataChangeNotifier());

        // 模拟模态弹窗交互：弹窗显示期间填写表单并点确认入库（真实弹窗确认发生在返回之前）
        dialogs.OnShown = async form =>
        {
            form.SampleId = "P-100";
                        form.AnalysisMethod = "GB/T 7999-A";
            form.SelectedGrade = "3003";   // 生产样牌号必选（合成 AlloyType）
            form.Diameter = "50";
            form.FeedPosition = ProductionFeedPosition.BeltA;   // 生产样进料位必选
            await form.ConfirmCommand.ExecuteAsync(null);
        };

        vm.OpenSampleRegisterCommand.Execute(null);
        await WaitQueueAsync(vm);                   // 队列/KPI 为 fire-and-forget，轮询等待两者都落到 UI

        var form = dialogs.RegisterForms.Single();
        Assert.True(form.Confirmed);                // 注册成功
        Assert.Single(productionRepo.Store);        // 生产样入库
        Assert.Equal(1, vm.QueueTotalCount);        // 注册自动入队后队列卡刷新
        Assert.Equal(1, vm.QueuePendingCount);      // KPI 待分析同步刷新
    }

    [Fact]
    public async Task Confirm_注册服务报错时留在弹窗显示错误()
    {
        var dialogs = new FakeDialogService();
        var registration = new FakeSampleRegistrationService { NextError = "样品编号已存在" };
        var vm = CreateVm(dialogs: dialogs, registration: registration);

        vm.OpenSampleRegisterCommand.Execute(null);
        var form = dialogs.RegisterForms[0];
        // 先通过字段级校验（必填项补全），错误来自服务端（Fake 预设）
        form.SampleId = "P-ERR";
                form.AnalysisMethod = "GB/T 7999-A";
        form.SelectedGrade = "3003";   // 生产样牌号必选（合成 AlloyType）
        form.Diameter = "50";
        form.FeedPosition = ProductionFeedPosition.BeltA;   // 生产样进料位必选
        await form.ConfirmCommand.ExecuteAsync(null);

        Assert.False(form.Confirmed);
        Assert.Null(form.SampleIdError);            // 字段级校验已通过，错误来自服务端
        Assert.Equal("样品编号已存在", form.RegisterError);
    }

    /// <summary>等待 fire-and-forget 的队列/KPI 刷新完成（后台取数 + Dispatcher 回 UI，轮询直到两者非默认值或超时）。</summary>
    [Fact]
    public async Task Load_任务队列_仅显示等待与进行中且按时间正序()
    {
        var engine = new FakeSctStrategyEngine();
        engine.RecentTasks.AddRange(
        [
            MakeTask(1, "P-003", SctTaskStatus.Queued, new DateTime(2026, 11, 20, 9, 10, 0)),
            MakeTask(2, "P-001", SctTaskStatus.Running, new DateTime(2026, 11, 20, 9, 9, 0)),
            MakeTask(3, "P-004", SctTaskStatus.Queued, new DateTime(2026, 11, 20, 9, 11, 0)),
            MakeTask(4, "P-002", SctTaskStatus.Completed, new DateTime(2026, 11, 20, 9, 8, 0)),   // 已完成不显示
            MakeTask(5, "P-005", SctTaskStatus.Cancelled, new DateTime(2026, 11, 20, 9, 7, 0)),   // 已取消不显示
        ]);
        var vm = CreateVm(engine: engine);

        vm.OnNavigatedTo();     // 队列刷新在导航进入时同步执行

        Assert.Equal(3, vm.QueueItems.Count);                                   // 过滤后仅 3 条
        Assert.Equal(["#2", "#1", "#3"], vm.QueueItems.Select(q => q.TaskIdText));   // 入队时间正序（执行中也在序列内）
        Assert.DoesNotContain(vm.QueueItems, q => q.StatusText == "已完成");
    }

    private static SctTask MakeTask(int id, string sampleId, string status, DateTime enqueueTime) => new()
    {
        TaskId = id,
        TaskType = SctTaskType.Production,
        SampleId = sampleId,
        Reason = "样品注册自动入队",
        EnqueueTime = enqueueTime,
        Status = status,
    };

    [Fact]
    public void 任务队列_流程列按任务类型与流程设置显示()
    {
        var engine = new FakeSctStrategyEngine();
        var baseTime = new DateTime(2026, 12, 23, 9, 0, 0);
        SctTask TaskOf(int id, string sampleId, string taskType) => new()
        {
            TaskId = id,
            TaskType = taskType,
            SampleId = sampleId,
            Reason = "测试",
            EnqueueTime = baseTime.AddSeconds(id),
            Status = SctTaskStatus.Queued,
        };
        engine.RecentTasks.AddRange(
        [
            TaskOf(1, "P-100", SctTaskType.Production),
            TaskOf(2, "S-1", SctTaskType.Standardize),
            TaskOf(3, "H-1", SctTaskType.HeightMeasure),
            TaskOf(4, "G-1", SctTaskType.Grading),
        ]);
        var flow = new FakeFlowSettingsStore
        {
            Current = new FlowSettings { ProductionSteps = SampleFlowStep.HeightMeasure | SampleFlowStep.Milling },
        };
        var vm = new ProductionMonitorViewModel(new FakeSctOperationLogRepository(), new FakeSampleRepository(),
            new FakeProductionSampleRepository(), engine, new FakeWorkflowOrchestrator(), new FakeUiDispatcher(),
            new FakeErrorCollector(), new FakeDialogService(), new FakeSampleRegistrationService(),
            new SampleDataChangeNotifier(), flow);

        vm.OnNavigatedTo();

        Assert.Equal("测高→铣削", vm.QueueItems.Single(q => q.TaskIdText == "#1").FlowText);   // 生产任务读生产样组（未勾视觉/激发则不含）
        Assert.Equal("视觉选点→激发", vm.QueueItems.Single(q => q.TaskIdText == "#2").FlowText);   // SCT 任务读 SCT 组（默认勾选视觉/激发）
        Assert.Equal("测高", vm.QueueItems.Single(q => q.TaskIdText == "#3").FlowText);                          // 测高任务本身即测高
        Assert.Equal("—", vm.QueueItems.Single(q => q.TaskIdText == "#4").FlowText);                             // 判级任务无流程
    }

    /// <summary>等待 fire-and-forget 的队列/KPI 刷新完成（后台取数 + Dispatcher 回 UI，轮询直到两者非默认值或超时）。</summary>
    private static async Task WaitQueueAsync(ProductionMonitorViewModel vm)
    {
        for (var i = 0; i < 100 && (vm.QueueTotalCount == 0 || vm.QueuePendingCount == 0); i++)
        {
            await Task.Delay(10);
        }
    }
    [Fact]
    public async Task RefreshKpis_今日已完成_按完成样品与当日结果统计()
    {
        var productionRepo = new FakeProductionSampleRepository();
        var today = DateTime.Today;
        // 完成 + 当日结果：计入；待分析：不计入；完成但结果在昨日：不计入
        productionRepo.Store.Add(new ProductionSample { SampleId = "P-1", SampleType = "生产", Status = ProductionStatus.Completed, CreatedTime = today.AddHours(-1) });
        productionRepo.Store.Add(new ProductionSample { SampleId = "P-2", SampleType = "生产", Status = ProductionStatus.Pending, CreatedTime = today.AddHours(-1) });
        productionRepo.Store.Add(new ProductionSample { SampleId = "P-3", SampleType = "生产", Status = ProductionStatus.Completed, CreatedTime = today.AddDays(-1) });
        productionRepo.Results.Add(new AnalysisResult { SampleId = "P-1", IsPass = true, ResultStatus = AnalysisResultStatus.Success, OperationTime = today.AddHours(8) });
        productionRepo.Results.Add(new AnalysisResult { SampleId = "P-3", IsPass = true, ResultStatus = AnalysisResultStatus.Success, OperationTime = today.AddDays(-1).AddHours(8) });
        // 显式传入同一仓储实例（CreateVm 默认自建实例，见不到本测试造的数据）
        var vm = new ProductionMonitorViewModel(new FakeSctOperationLogRepository(), new FakeSampleRepository(),
            productionRepo, new FakeSctStrategyEngine(), new FakeWorkflowOrchestrator(),
            new FakeUiDispatcher(), new FakeErrorCollector(), new FakeDialogService(), new FakeSampleRegistrationService(), new SampleDataChangeNotifier());

        vm.OnNavigatedTo();
        for (var i = 0; i < 100 && vm.TodayCompletedCount == 0; i++)
        {
            await Task.Delay(10);       // KPI 为 fire-and-forget，轮询等待落 UI
        }

        Assert.Equal(1, vm.TodayCompletedCount);
    }

    [Fact]
    public async Task RefreshKpis_按数量插入_标题切为计数()
    {
        var policy = new FakeSctPolicyStore
        {
            Current = new SctPolicyOptions { ControlInsertMode = ControlInsertMode.ByCount, ControlInsertCount = 15 },
        };
        var engine = new FakeSctStrategyEngine { Countdown = new SctControlCountdown { Mode = ControlInsertMode.ByCount, ProductionSinceControl = 3, ControlInsertCount = 15 } };
        var vm = new ProductionMonitorViewModel(new FakeSctOperationLogRepository(), new FakeSampleRepository(),
            new FakeProductionSampleRepository(), engine, new FakeWorkflowOrchestrator(),
            new FakeUiDispatcher(), new FakeErrorCollector(), new FakeDialogService(), new FakeSampleRegistrationService(), new SampleDataChangeNotifier());

        vm.OnNavigatedTo();
        for (var i = 0; i < 100 && vm.ControlCountdownText == "—"; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal("检查样插入计数", vm.ControlCountdownTitle);
        Assert.Equal("3 / 15", vm.ControlCountdownText);
    }

    [Fact]
    public async Task RefreshKpis_按时间插入_倒计时精确到秒()
    {
        var policy = new FakeSctPolicyStore
        {
            Current = new SctPolicyOptions { ControlInsertMode = ControlInsertMode.ByTime, ControlInsertMinutes = 60 },
        };
        var engine = new FakeSctStrategyEngine
        {
            Countdown = new SctControlCountdown
            {
                Mode = ControlInsertMode.ByTime,
                ControlInsertMinutes = 60,
                ControlDueTime = DateTime.Now.AddSeconds(90),   // 90 秒后到期
            },
        };
        var vm = new ProductionMonitorViewModel(new FakeSctOperationLogRepository(), new FakeSampleRepository(),
            new FakeProductionSampleRepository(), engine, new FakeWorkflowOrchestrator(),
            new FakeUiDispatcher(), new FakeErrorCollector(), new FakeDialogService(), new FakeSampleRegistrationService(), new SampleDataChangeNotifier());

        vm.OnNavigatedTo();
        for (var i = 0; i < 100 && vm.ControlCountdownText == "—"; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal("检查样插入倒计时", vm.ControlCountdownTitle);
        Assert.Matches(@"^剩余 \d{2}:\d{2}:\d{2}$", vm.ControlCountdownText);   // hh:mm:ss 秒级格式
    }

    [Fact]
    public async Task RefreshKpis_按时间无上次记录_显示到期待插入()
    {
        var policy = new FakeSctPolicyStore
        {
            Current = new SctPolicyOptions { ControlInsertMode = ControlInsertMode.ByTime, ControlInsertMinutes = 60 },
        };
        var engine = new FakeSctStrategyEngine
        {
            Countdown = new SctControlCountdown { Mode = ControlInsertMode.ByTime, ControlInsertMinutes = 60 },   // DueTime=null
        };
        var vm = new ProductionMonitorViewModel(new FakeSctOperationLogRepository(), new FakeSampleRepository(),
            new FakeProductionSampleRepository(), engine, new FakeWorkflowOrchestrator(),
            new FakeUiDispatcher(), new FakeErrorCollector(), new FakeDialogService(), new FakeSampleRegistrationService(), new SampleDataChangeNotifier());

        vm.OnNavigatedTo();
        for (var i = 0; i < 100 && vm.ControlCountdownText == "—"; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal("到期待插入", vm.ControlCountdownText);
    }

    [Fact]
    public async Task RefreshKpis_标准化期限倒计时_三种文案()
    {
        // 开关关闭=未启用；定期标准化剩余时间=hh:mm:ss；类型标准化超 24h=剩余 X天 hh:mm:ss；类型标准化无记录=到期待执行
        var engine = new FakeSctStrategyEngine
        {
            StandardizeCountdown = new SctStandardizeCountdown(
                PeriodicEnabled: true,
                StandardizeDueTime: DateTime.Now.AddSeconds(90),
                TypeStdEnabled: true,
                TypeStdDueTime: DateTime.Now.AddDays(2).AddHours(3)),
        };
        var vm = new ProductionMonitorViewModel(new FakeSctOperationLogRepository(), new FakeSampleRepository(),
            new FakeProductionSampleRepository(), engine, new FakeWorkflowOrchestrator(),
            new FakeUiDispatcher(), new FakeErrorCollector(), new FakeDialogService(), new FakeSampleRegistrationService(), new SampleDataChangeNotifier());

        vm.OnNavigatedTo();
        // 注意 1 秒节拍会先按默认缓存算出"未启用"，需等到首次 KPI 刷新后出现"剩余"文案
        for (var i = 0; i < 100 && !vm.StandardizeCountdownText.StartsWith("剩余"); i++)
        {
            await Task.Delay(10);
        }

        Assert.Matches(@"^剩余 \d{2}:\d{2}:\d{2}$", vm.StandardizeCountdownText);
        Assert.Matches(@"^剩余 \d+天 \d{2}:\d{2}:\d{2}$", vm.TypeStdCountdownText);

        // 关闭开关 → 未启用；开启但无记录（DueTime=null）→ 到期待执行
        engine.StandardizeCountdown = new SctStandardizeCountdown(
            PeriodicEnabled: false, StandardizeDueTime: null,
            TypeStdEnabled: true, TypeStdDueTime: null);
        vm.OnNavigatedTo();     // 再次导航触发一次 KPI 刷新（StartKpiTimer 幂等，仅重查快照）
        await Task.Delay(50);

        Assert.Equal("未启用", vm.StandardizeCountdownText);
        Assert.Equal("到期待执行", vm.TypeStdCountdownText);
    }

    [Fact]
    public async Task Load_日志进入表格_映射正确()
    {
        var vm = CreateWithLogs(
            MakeLog(1),
            MakeLog(2),
            MakeLog(3));

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal(3, vm.LogRows.Count);
        Assert.True(vm.HasLogs);
    }

    [Fact]
    public async Task Load_空库时无日志()
    {
        var vm = CreateWithLogs();
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Empty(vm.LogRows);
        Assert.False(vm.HasLogs);
        Assert.Equal(1, vm.TotalPages);
    }

    [Fact]
    public async Task Load_日志开始时间映射_有值显示原时间_空值显示占位()
    {
        var withStart = MakeLog(1);
        withStart.StartTime = "2026-11-20 08:05:00";        // 新日志：开始时间已采集
        var legacy = MakeLog(2);                             // 历史日志：StartTime 为 NULL
        var vm = CreateWithLogs(withStart, legacy);

        await vm.LoadCommand.ExecuteAsync(null);

        var newRow = vm.LogRows.Single(r => r.SampleIdText == "P-001");
        Assert.Equal("2026-11-20 08:05:00", newRow.StartTimeText);
        var legacyRow = vm.LogRows.Single(r => r.SampleIdText == "P-002");
        Assert.Equal("—", legacyRow.StartTimeText);
    }

    [Fact]
    public async Task Load_导航入口与加载命令一致()
    {
        var vm = CreateWithLogs(MakeLog(1));

        // OnNavigatedTo 为 fire-and-forget，与导航路径等价地直接 await 加载命令保证确定性
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Single(vm.LogRows);
    }

    [Fact]
    public async Task Load_按日期过滤_仅显当日日志()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var yesterday = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd");
        var vm = CreateWithLogs(
            MakeLog(1, today),
            MakeLog(2, yesterday));

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Single(vm.LogRows);                              // 默认筛选今天，昨日日志不显示
        Assert.Equal("P-001", vm.LogRows[0].SampleIdText);
        Assert.Equal(1, vm.TotalCount);
        Assert.False(vm.HasNextPage);

        // 切到昨日日期：回第 1 页并只显示昨日日志（日期变更自动重查为 fire-and-forget，等待其空闲）
        vm.SelectedDate = DateTime.Today.AddDays(-1);
        await WaitIdleAsync(vm);

        Assert.Single(vm.LogRows);
        Assert.Equal("P-002", vm.LogRows[0].SampleIdText);
    }

    [Fact]
    public async Task NextPage_分页_取下一页数据()
    {
        var repo = new FakeSctOperationLogRepository();
        var baseTime = DateTime.Today;
        for (var i = 1; i <= 45; i++)
        {
            // 每条错开 1 分钟，保证倒序唯一：时间倒序后第 i 条为 seq 45-(i-1)
            var log = MakeLog(i);
            log.OperationTime = baseTime.AddMinutes(i).ToString("yyyy-MM-dd HH:mm:ss");
            repo.Store.Add(log);
        }

        var vm = CreateVm(logs: repo);
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal(10, vm.LogRows.Count);                     // 第 1 页 10 条
        Assert.Equal(45, vm.TotalCount);
        Assert.Equal(5, vm.TotalPages);
        Assert.True(vm.HasNextPage);
        Assert.Equal("P-045", vm.LogRows[0].SampleIdText);      // 时间倒序，最新在前
    }

    [Fact]
    public async Task NextPage_PrevPage_往返翻页正确()
    {
        var repo = new FakeSctOperationLogRepository();
        var baseTime = DateTime.Today;
        for (var i = 1; i <= 45; i++)
        {
            var log = MakeLog(i);
            log.OperationTime = baseTime.AddMinutes(i).ToString("yyyy-MM-dd HH:mm:ss");
            repo.Store.Add(log);
        }

        var vm = CreateVm(logs: repo);
        await vm.LoadCommand.ExecuteAsync(null);

        await InvokePagingAsync(vm.NextPageCommand);
        Assert.Equal(2, vm.CurrentPage);
        Assert.Equal(10, vm.LogRows.Count);
        Assert.Equal("P-035", vm.LogRows[0].SampleIdText);      // 第二页首行
        Assert.True(vm.HasPrevPage);
        Assert.True(vm.HasNextPage);

        await InvokePagingAsync(vm.NextPageCommand);
        Assert.Equal(3, vm.CurrentPage);
        Assert.Equal("P-025", vm.LogRows[0].SampleIdText);

        await InvokePagingAsync(vm.NextPageCommand);
        await InvokePagingAsync(vm.NextPageCommand);
        Assert.Equal(5, vm.CurrentPage);
        Assert.Equal(5, vm.LogRows.Count);                      // 末页剩余 5 条
        Assert.False(vm.HasNextPage);

        await InvokePagingAsync(vm.PrevPageCommand);
        Assert.Equal(4, vm.CurrentPage);
        Assert.Equal("P-015", vm.LogRows[0].SampleIdText);      // 反向回到第四页

        await InvokePagingAsync(vm.FirstPageCommand);
        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal("P-045", vm.LogRows[0].SampleIdText);
        Assert.False(vm.HasPrevPage);
    }

    [Fact]
    public async Task 生产样与SCT日志彻底分表_互不混合且独立计数与筛选()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample { SampleId = "SUS-1", SampleType = SampleType.SettingUp, Status = SampleStatus.Normal, IsActive = true });
        samples.Store.Add(new SctSample { SampleId = "CTL-1", SampleType = SampleType.Control, AlloyType = "纯铝-Al99.70", Status = SampleStatus.Normal, IsActive = true });

        var prod = new FakeProductionSampleRepository();
        prod.Store.Add(new ProductionSample { SampleId = "P-101", AlloyType = "纯铝-Al99.70", Status = ProductionStatus.Completed });
        prod.Store.Add(new ProductionSample { SampleId = "P-102", AlloyType = "纯铝-Al99.70", Status = ProductionStatus.Completed });
        prod.Results.Add(new AnalysisResult
        {
            ResultId = 1, SampleId = "P-101", IsPass = true, ResultStatus = AnalysisResultStatus.Success,
            OperationTime = DateTime.Today.AddHours(9),
            CorrectedElements = new Dictionary<string, double?> { ["Al"] = 99.75, ["Si"] = 0.08, ["Fe"] = 0.12 },
        });
        prod.Results.Add(new AnalysisResult
        {
            ResultId = 2, SampleId = "P-102", IsPass = false, ResultStatus = AnalysisResultStatus.Success,
            OperationTime = DateTime.Today.AddHours(10),
            CorrectedElements = new Dictionary<string, double?> { ["Al"] = 99.60, ["Si"] = 0.15, ["Fe"] = 0.25 },
        });

        var logs = new FakeSctOperationLogRepository();
        logs.Store.Add(new SctOperationLog { LogId = 1, SampleId = "SUS-1", OperationType = "Standardization", TriggerReason = "定时标准化", OperationTime = $"{today} 08:00:00", ResultStatus = AnalysisResultStatus.Success });
        logs.Store.Add(new SctOperationLog { LogId = 2, SampleId = "CTL-1", OperationType = "ControlCheck", TriggerReason = "周期控制检查", OperationTime = $"{today} 08:30:00", ResultStatus = AnalysisResultStatus.Warning });
        logs.Store.Add(new SctOperationLog { LogId = 3, SampleId = "P-101", OperationType = SctTaskType.Production, TriggerReason = "队列调度", OperationTime = $"{today} 09:00:00", ResultStatus = AnalysisResultStatus.Success });
        logs.Store.Add(new SctOperationLog { LogId = 4, SampleId = "P-102", OperationType = SctTaskType.Production, TriggerReason = "队列调度", OperationTime = $"{today} 10:00:00", ResultStatus = AnalysisResultStatus.Success });

        var vm = CreateVm(logs: logs, samples: samples, production: prod);
        await vm.LoadCommand.ExecuteAsync(null);

        // 默认进入「生产样日志」分表：不含任何 SCT 标样行，两表计数各自准确
        Assert.Equal(ProductionMonitorViewModel.LogTabProduction, vm.ActiveLogTab);
        Assert.Equal(2, vm.ProductionLogCount);
        Assert.Equal(2, vm.SctLogCount);
        Assert.Equal(2, vm.LogRows.Count);
        Assert.All(vm.LogRows, r => Assert.True(r.IsProductionLog));

        // 生产样判定筛选：合格 / 不合格
        vm.SetGradingFilterCommand.Execute(ProductionMonitorViewModel.GradingFilterPass);
        Assert.Equal("P-101", Assert.Single(vm.LogRows).SampleIdText);

        vm.SetGradingFilterCommand.Execute(ProductionMonitorViewModel.GradingFilterFail);
        var failRow = Assert.Single(vm.LogRows);
        Assert.Equal("P-102", failRow.SampleIdText);
        Assert.Equal("✖ 不合格", failRow.GradingText);
        Assert.Equal("Al、Si、Fe、杂质总和", failRow.ExceededElementsText);
        Assert.Contains("Si：0.15%", failRow.GradingToolTipText);
        Assert.Contains("Fe：0.25%", failRow.GradingToolTipText);

        // 切到「SCT 操作日志」分表：仅含 SCT 标样行，支持按标准样/检查样过滤
        vm.SetLogTabCommand.Execute(ProductionMonitorViewModel.LogTabSct);
        Assert.True(vm.IsSctLogTab);
        Assert.Equal(2, vm.LogRows.Count);
        Assert.All(vm.LogRows, r => Assert.False(r.IsProductionLog));
        Assert.All(vm.LogRows, r => Assert.Equal(OperationLogRowItem.GradingNone, r.GradingStatus));

        vm.SetFilterCommand.Execute(SampleType.Control);
        var ctlRow = Assert.Single(vm.LogRows);
        Assert.Equal("CTL-1", ctlRow.SampleIdText);
        Assert.Equal(AnalysisResultStatus.Warning, ctlRow.RawResultStatus);
    }

    [Fact]
    public async Task 生产样日志_同一样品多次分析按时间匹配结果_失败行显示占位()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var prod = new FakeProductionSampleRepository();
        prod.Store.Add(new ProductionSample { SampleId = "P-200", AlloyType = "铸造铝-ZL104-S", Status = ProductionStatus.Completed });
        // 第一次复测前不合格（Si 超出 8.00~10.50%），第二次复测合格
        prod.Results.Add(new AnalysisResult
        {
            ResultId = 20, SampleId = "P-200", IsPass = true, ResultStatus = AnalysisResultStatus.Success,
            OperationTime = DateTime.Today.AddHours(11),
            CorrectedElements = new Dictionary<string, double?> { ["Si"] = 9.20, ["Mg"] = 0.25, ["Fe"] = 0.30 },
        });
        prod.Results.Add(new AnalysisResult
        {
            ResultId = 10, SampleId = "P-200", IsPass = false, ResultStatus = AnalysisResultStatus.Success,
            OperationTime = DateTime.Today.AddHours(9),
            CorrectedElements = new Dictionary<string, double?> { ["Si"] = 11.20, ["Mg"] = 0.25, ["Fe"] = 0.30 },
        });

        var logs = new FakeSctOperationLogRepository();
        logs.Store.Add(new SctOperationLog { LogId = 1, SampleId = "P-200", OperationType = SctTaskType.Production, OperationTime = $"{today} 08:00:00", ResultStatus = AnalysisResultStatus.Fail });
        logs.Store.Add(new SctOperationLog { LogId = 2, SampleId = "P-200", OperationType = SctTaskType.Production, OperationTime = $"{today} 09:00:05", ResultStatus = AnalysisResultStatus.Success });
        logs.Store.Add(new SctOperationLog { LogId = 3, SampleId = "P-200", OperationType = SctTaskType.Production, OperationTime = $"{today} 11:00:03", ResultStatus = AnalysisResultStatus.Success });

        var vm = CreateVm(logs: logs, production: prod);
        await vm.LoadCommand.ExecuteAsync(null);

        var failExec = vm.LogRows.Single(r => r.LogId == 1);
        Assert.Equal(OperationLogRowItem.GradingNone, failExec.GradingStatus);
        Assert.Equal("—", failExec.GradingText);

        var firstRun = vm.LogRows.Single(r => r.LogId == 2);
        Assert.Equal(OperationLogRowItem.GradingFail, firstRun.GradingStatus);
        Assert.Equal("Si", firstRun.ExceededElementsText);

        var secondRun = vm.LogRows.Single(r => r.LogId == 3);
        Assert.Equal(OperationLogRowItem.GradingPass, secondRun.GradingStatus);
        Assert.Equal("✓ 合格", secondRun.GradingText);
        Assert.Null(secondRun.ExceededElementsText);
    }

    [Fact]
    public async Task 生产样日志_原铝自动定级展示牌号_全不达标按Al9900展示超标元素()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var prod = new FakeProductionSampleRepository();
        prod.Store.Add(new ProductionSample { SampleId = "P-RAW-OK", AlloyType = "纯铝-Al99.80", Status = ProductionStatus.Completed });
        prod.Store.Add(new ProductionSample { SampleId = "P-RAW-NG", AlloyType = "纯铝", Status = ProductionStatus.Completed });
        prod.Results.Add(new AnalysisResult
        {
            ResultId = 31, SampleId = "P-RAW-OK", IsPass = true, GradedAlloy = "纯铝-Al99.80",
            ResultStatus = AnalysisResultStatus.Success, OperationTime = DateTime.Today.AddHours(10),
            CorrectedElements = new Dictionary<string, double?> { ["Al"] = 99.82, ["Si"] = 0.06, ["Fe"] = 0.10 },
        });
        prod.Results.Add(new AnalysisResult
        {
            ResultId = 32, SampleId = "P-RAW-NG", IsPass = false, GradedAlloy = null,
            ResultStatus = AnalysisResultStatus.Success, OperationTime = DateTime.Today.AddHours(11),
            CorrectedElements = new Dictionary<string, double?> { ["Al"] = 98.80, ["Si"] = 0.45, ["Fe"] = 0.65 },
        });

        var logs = new FakeSctOperationLogRepository();
        logs.Store.Add(new SctOperationLog { LogId = 1, SampleId = "P-RAW-OK", OperationType = SctTaskType.Production, OperationTime = $"{today} 10:00:05", ResultStatus = AnalysisResultStatus.Success });
        logs.Store.Add(new SctOperationLog { LogId = 2, SampleId = "P-RAW-NG", OperationType = SctTaskType.Production, OperationTime = $"{today} 11:00:05", ResultStatus = AnalysisResultStatus.Success });

        var vm = CreateVm(logs: logs, production: prod);
        await vm.LoadCommand.ExecuteAsync(null);

        var okRow = vm.LogRows.Single(r => r.SampleIdText == "P-RAW-OK");
        Assert.Equal("✓ Al99.80", okRow.GradingText);
        Assert.Contains("Al99.80", okRow.GradingToolTipText);

        var ngRow = vm.LogRows.Single(r => r.SampleIdText == "P-RAW-NG");
        Assert.Equal("✖ 不合格", ngRow.GradingText);
        Assert.Contains("Al", ngRow.ExceededElementsText);
        Assert.Contains("Si", ngRow.ExceededElementsText);
        Assert.Contains("Fe", ngRow.ExceededElementsText);
    }

    private static SctOperationLog MakeLog(int seq, string? date = null)
    {
        // 同一天内按分钟区分时间（倒序断言确定性）；date 为空默认今天，默认归属生产样日志分表
        var day = date ?? DateTime.Today.ToString("yyyy-MM-dd");
        return new SctOperationLog
        {
            LogId = seq,
            SampleId = $"P-{seq:000}",
            OperationType = SctTaskType.Production,
            TriggerReason = $"触发原因 {seq}",
            OperationTime = $"{day} 08:{seq % 60:00}:{seq % 60:00}",
            ResultStatus = seq % 7 == 0 ? AnalysisResultStatus.Warning : AnalysisResultStatus.Success,
        };
    }

    private static ProductionMonitorViewModel CreateWithLogs(params SctOperationLog[] logs)
    {
        var repo = new FakeSctOperationLogRepository();
        repo.Store.AddRange(logs);
        return CreateVm(logs: repo);
    }

    /// <summary>等待 fire-and-forget 重查完成（IsLoading 回落即表示本次加载结束）。</summary>
    private static async Task WaitIdleAsync(ProductionMonitorViewModel vm)
    {
        for (var i = 0; i < 100 && vm.IsLoading; i++)
        {
            await Task.Delay(10);
        }
    }

    /// <summary>翻页命令为 fire-and-forget 异步路径；经 AsyncRelayCommand 的 ExecutionTask 等待其完成（确定性）。</summary>
    private static async Task InvokePagingAsync(System.Windows.Input.ICommand command)
    {
        command.Execute(null);
        var async = command as CommunityToolkit.Mvvm.Input.IAsyncRelayCommand;
        if (async?.ExecutionTask is { IsCompleted: false } task)
        {
            await task;
        }
    }
}
