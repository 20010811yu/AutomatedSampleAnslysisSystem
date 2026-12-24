using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.SctStrategy;
using SpectroscopicAnalysis.Host.ViewModels;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>主控台 ViewModel 测试：报警面板确认、全流程日志映射、货架示意映射（SCT 5×5 + 分析样 5×5）、SCT 当前策略摘要。</summary>
public sealed class ConsoleViewModelTests
{
    private static ConsoleViewModel CreateVm(
        FakeErrorCollector? errors = null,
        FakeSampleRepository? samples = null,
        FakeProductionSampleRepository? production = null,
        FakeSctPolicyStore? policy = null,
        FakeWorkflowOrchestrator? orchestrator = null,
        SampleDataChangeNotifier? notifier = null,
        FakeFlowSettingsStore? flow = null,
        FakeDialogService? flowDialogs = null,
        IArchiveCounterStore? archiveCounter = null,
        FakeGnrSpectrometerStatus? spectrometerStatus = null)
    {
        return new ConsoleViewModel(errors ?? new FakeErrorCollector(), new SystemLogCollector(),
            samples ?? new FakeSampleRepository(), production ?? new FakeProductionSampleRepository(),
            policy ?? new FakeSctPolicyStore(),
            new FakeUiDispatcher(), new LaserMarkingViewModel(new FakeLaserMarkingService(), new MainViewModelTests.FakeEzCad2Controller(), new FakeUiDispatcher()), new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier()),
            orchestrator ?? new FakeWorkflowOrchestrator(), notifier ?? new SampleDataChangeNotifier(),
            flow, flowDialogs, archiveCounter, spectrometerStatus);
    }

    // ==================== GNR 光谱仪状态（三维监控卡：100 命令心跳联动） ====================

    [Fact]
    public void GNR状态_初始取心跳最近应答且逐次刷新()
    {
        var status = new FakeGnrSpectrometerStatus { IsOnline = true };
        status.PublishStatus(new GnrStatusResponse
        {
            Status = GnrInstrumentStatus.Processing,
            SampleCode = "SC-100",
            SparkCount = 2,
            TotalSparks = 3,
        });
        var vm = CreateVm(spectrometerStatus: status);

        Assert.True(vm.SpectrometerOnline);                        // 初始在线取心跳当前值
        Assert.Equal("处理中（火花激发）", vm.SpectrometerWorkStatus);
        Assert.Equal("SC-100", vm.SpectrometerSampleCode);
        Assert.Equal("2/3", vm.SpectrometerSparkProgress);

        status.SetOnline(false);                                   // 心跳判离线 → 徽标数据源翻转
        Assert.False(vm.SpectrometerOnline);

        status.PublishStatus(new GnrStatusResponse                 // 新应答 → 三行值逐次刷新
        {
            Status = GnrInstrumentStatus.ReadyNewCycle,
            SampleCode = "",
            SparkCount = 3,
            TotalSparks = 3,
        });
        Assert.Equal("就绪（可开始新流程）", vm.SpectrometerWorkStatus);
        Assert.Equal("—", vm.SpectrometerSampleCode);              // 空样品编号保持 — 占位
        Assert.Equal("3/3", vm.SpectrometerSparkProgress);
    }

    [Fact]
    public void GNR状态_未注入状态源时保持离线占位()
    {
        var vm = CreateVm();

        Assert.False(vm.SpectrometerOnline);
        Assert.Equal("—", vm.SpectrometerWorkStatus);
        Assert.Equal("—", vm.SpectrometerSampleCode);
        Assert.Equal("—", vm.SpectrometerSparkProgress);
    }

    // ==================== 分析流程设置（主控台勾选） ====================

    [Fact]
    public void 流程设置_加载回填六项勾选与三下拉互斥()
    {
        var flow = new FakeFlowSettingsStore
        {
            Current = new FlowSettings
            {
                ProductionSteps = SampleFlowStep.Milling | SampleFlowStep.Spark,
                SctSteps = SampleFlowStep.HeightMeasure | SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
                QualifiedArchiveBox = 2,
                ProductionWastePlacement = 3,
                SctWastePlacement = 4,
            },
        };
        var vm = CreateVm(flow: flow);

        Assert.True(vm.ProductionFlowMilling);
        Assert.False(vm.ProductionFlowVision);        // 生产样取消视觉
        Assert.True(vm.ProductionFlowSpark);
        Assert.False(vm.ProductionFlowMarking);
        Assert.False(vm.ProductionFlowArchive);
        Assert.True(vm.SctFlowHeight);
        Assert.True(vm.SctFlowVision);
        Assert.True(vm.SctFlowSpark);
        Assert.Equal("归档盒2", vm.SelectedQualifiedBox);
        Assert.Equal("归档盒3", vm.SelectedProductionWasteOption);
        Assert.Equal("归档盒4", vm.SelectedSctWasteOption);
        // 三盒互斥：各下拉排除另两个去向占用的盒
        Assert.DoesNotContain("归档盒3", vm.QualifiedBoxOptions);
        Assert.DoesNotContain("归档盒4", vm.QualifiedBoxOptions);
        Assert.DoesNotContain("归档盒2", vm.ProductionWasteOptions);
        Assert.DoesNotContain("归档盒4", vm.ProductionWasteOptions);
        Assert.DoesNotContain("归档盒2", vm.SctWasteOptions);
        Assert.DoesNotContain("归档盒3", vm.SctWasteOptions);
        Assert.Equal("None", vm.FlowSettingsHintKind);   // 加载回填不触发脏提示
    }

    [Fact]
    public void 流程设置_勾选后提示未保存_保存写入并提示已保存()
    {
        var flow = new FakeFlowSettingsStore();
        var vm = CreateVm(flow: flow);

        vm.ProductionFlowArchive = true;
        vm.SctFlowMarking = true;
        vm.ProductionFlowSpark = false;   // 取消生产样激发
        Assert.Equal("Dirty", vm.FlowSettingsHintKind);

        vm.SaveFlowSettingsCommand.Execute(null);
        Assert.Equal(
            SampleFlowStep.Archive | SampleFlowStep.VisionSelect,
            flow.Current.ProductionSteps);
        Assert.Equal(
            SampleFlowStep.Marking | SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
            flow.Current.SctSteps);
        Assert.Equal("Saved", vm.FlowSettingsHintKind);
    }

    [Fact]
    public void 流程设置_选中被占用盒_先冲突先归位并提示()
    {
        var flow = new FakeFlowSettingsStore
        {
            Current = new FlowSettings { QualifiedArchiveBox = 2, ProductionWastePlacement = 3, SctWastePlacement = 4 },
        };
        var vm = CreateVm(flow: flow);

        // 合格料选中 SCT 废料盒（下拉已排除该选项，此处走防御路径）：合格料自动调到其他盒
        vm.SelectedQualifiedBox = "归档盒4";
        Assert.NotEqual("归档盒4", vm.SelectedQualifiedBox);
        Assert.Equal("归档盒4", vm.SelectedSctWasteOption);   // SCT 废料去向不受影响
        Assert.Contains("合格料归档盒已自动调整", vm.FlowSettingsHint);

        // SCT 废料选中合格料盒（同防御路径）：先冲突的合格料被调开，SCT 废料保持所选
        vm.SelectedSctWasteOption = "归档盒1";   // 当前合格料盒（上一步归位结果）
        Assert.Equal("归档盒1", vm.SelectedSctWasteOption);
        Assert.NotEqual("归档盒1", vm.SelectedQualifiedBox);
        Assert.Contains("合格料归档盒已自动调整", vm.FlowSettingsHint);
    }

    [Fact]
    public void 流程设置_废料盒互选被排除_生产与SCT废料盒不相同()
    {
        var flow = new FakeFlowSettingsStore();
        var vm = CreateVm(flow: flow);

        vm.SelectedProductionWasteOption = "归档盒3";
        Assert.DoesNotContain("归档盒3", vm.SctWasteOptions);   // SCT 废料下拉排除生产废料盒
        Assert.DoesNotContain("归档盒3", vm.QualifiedBoxOptions);
        Assert.Contains("废料位", vm.SctWasteOptions);          // 废料位恒可选
    }

    [Fact]
    public void 流程设置_新开启SCT归档_取消确认不保存()
    {
        var flow = new FakeFlowSettingsStore();
        var dialogs = new FakeDialogService { Result = false };
        var vm = CreateVm(flow: flow, flowDialogs: dialogs);

        vm.SctFlowArchive = true;
        vm.SaveFlowSettingsCommand.Execute(null);

        Assert.Single(dialogs.Messages);                          // 弹二次确认（说明后果）
        Assert.Contains("SCT 样归档", dialogs.Messages[0]);
        Assert.Equal(
            SampleFlowStep.VisionSelect | SampleFlowStep.Spark,
            flow.Current.SctSteps);                               // 取消：未保存（默认仅视觉+激发）
        Assert.NotEqual("Saved", vm.FlowSettingsHintKind);
    }

    [Fact]
    public void 流程设置_更换废料归档盒_确认后保存()
    {
        var flow = new FakeFlowSettingsStore
        {
            Current = new FlowSettings { QualifiedArchiveBox = 1, ProductionWastePlacement = 2, SctWastePlacement = 0 },
        };
        var dialogs = new FakeDialogService { Result = true };
        var vm = CreateVm(flow: flow, flowDialogs: dialogs);

        vm.SelectedProductionWasteOption = "归档盒3";
        vm.SaveFlowSettingsCommand.Execute(null);

        Assert.Single(dialogs.Messages);                          // 原废料盒恢复可选的清空确认
        Assert.Contains("生产废料去向原归档盒2", dialogs.Messages[0]);
        Assert.Equal(3, flow.Current.ProductionWastePlacement);
        Assert.Equal("Saved", vm.FlowSettingsHintKind);
    }

    // ==================== 当前任务卡（与任务队列执行中任务绑定） ====================

    [Fact]
    public void RefreshCurrentTask_执行中快照_标题含样品编号与任务类型()
    {
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample
        {
            SampleId = "SUS-G675", SampleType = SampleType.SettingUp,
            Status = SampleStatus.Normal, IsActive = true, UsageCount = 0, CreatedTime = DateTime.Now,
        });
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample
        {
            SampleId = "PRD-G2850", SampleType = "Production",
            AlloyType = "3003", Status = ProductionStatus.Pending, CreatedTime = DateTime.Now,
        });
        var orchestrator = new FakeWorkflowOrchestrator
        {
            Snapshot = new WorkflowSnapshot(12, SctTaskType.Production, "PRD-G2850", TaskState.Analyzing, null, IsRunning: true, new Dictionary<string, bool>()),
        };
        var vm = CreateVm(production: production, samples: samples, orchestrator: orchestrator);

        Assert.Equal("当前任务 PRD-G2850 生产样分析", vm.CurrentTaskTitle);
        Assert.Equal("● 激发分析中", vm.CurrentTaskBadgeText);
        Assert.True(vm.CurrentTaskRunning);
        Assert.Contains("PRD-G2850", vm.CurrentTaskDesc);
        Assert.Contains("3003", vm.CurrentTaskDesc);
    }

    [Fact]
    public void RefreshCurrentTask_空闲快照_显示空闲文案()
    {
        var orchestrator = new FakeWorkflowOrchestrator();     // 默认 Idle 快照
        var vm = CreateVm(orchestrator: orchestrator);

        Assert.Equal("当前任务：空闲", vm.CurrentTaskTitle);
        Assert.Equal("● 空闲", vm.CurrentTaskBadgeText);
        Assert.False(vm.CurrentTaskRunning);
    }

    // ==================== SCT 当前策略摘要 ====================

    [Fact]
    public void RefreshPolicySummary_按数量插入_渲染选样规则与间隔与重测上限()
    {
        var policy = new FakeSctPolicyStore
        {
            Current = new SctPolicyOptions   // 默认：ByCount、LeastUsed、轮换启用
            {
                ControlInsertCount = 15,
                ControlRecheckMaxCount = 2,
            },
        };
        var vm = CreateVm(policy: policy);

        vm.OnNavigatedTo();

        Assert.Equal("选样规则：最少使用优先 · 多块轮换", vm.SettingRuleText);
        Assert.Equal("检查样插入：每 15 个生产样 1 次", vm.ControlInsertText);
        Assert.Equal("超差重测：上限 2 次", vm.RecheckLimitText);
    }

    [Fact]
    public void RefreshPolicySummary_按时间插入_渲染分钟间隔()
    {
        var policy = new FakeSctPolicyStore
        {
            Current = new SctPolicyOptions
            {
                ControlInsertMode = ControlInsertMode.ByTime,
                ControlInsertMinutes = 60,
                SettingSampleSelectionMode = SettingSampleSelectionMode.RoundRobin,
                ControlRotationEnabled = false,
            },
        };
        var vm = CreateVm(policy: policy);

        vm.OnNavigatedTo();

        Assert.Equal("选样规则：轮询", vm.SettingRuleText);       // 轮换关闭不追加说明
        Assert.Equal("检查样插入：每 60 分钟 1 次", vm.ControlInsertText);
    }

    // ==================== 报警面板 ====================

    [Fact]
    public void RefreshAlarms_加载报警快照并映射字段()
    {
        var errors = new FakeErrorCollector();
        errors.Collect(1001, "机器人抓取失败", "P-001");
        errors.Collect(5001, "检查样偏差超限");
        var vm = CreateVm(errors: errors);

        vm.OnNavigatedTo();

        Assert.True(vm.HasAlarms);
        Assert.Equal(2, vm.AlarmRows.Count);            // 最新在前
        Assert.Equal("5001", vm.AlarmRows[0].ErrorCodeText);
        Assert.Equal("—", vm.AlarmRows[0].SampleIdText); // 无样品上下文显示占位
        Assert.Equal("P-001", vm.AlarmRows[1].SampleIdText);
    }

    [Fact]
    public void AckAlarm_单条确认后计数同步()
    {
        var errors = new FakeErrorCollector();
        errors.Collect(1001, "抓取失败");
        errors.Collect(1002, "激发失败");
        var vm = CreateVm(errors: errors);
        vm.OnNavigatedTo();

        var acked = vm.AlarmRows[0];
        vm.AckAlarmCommand.Execute(acked.AlarmId);   // 参数类型与 AlarmId（long）一致，绑定传 Int64 不再抛 ArgumentException

        Assert.Equal(1, vm.UnackAlarmCount);
        Assert.True(vm.AlarmRows.Single(r => r.AlarmId == acked.AlarmId).IsAcknowledged);
    }

    [Fact]
    public void AckAllAlarms_全部确认后未确认计数清零()
    {
        var errors = new FakeErrorCollector();
        errors.Collect(1001, "抓取失败");
        errors.Collect(1002, "激发失败");
        var vm = CreateVm(errors: errors);
        vm.OnNavigatedTo();

        vm.AckAllAlarmsCommand.Execute(null);

        Assert.Equal(0, vm.UnackAlarmCount);
        Assert.All(vm.AlarmRows, r => Assert.True(r.IsAcknowledged));
    }

    // ==================== 货架（SCT 5×5 + 分析样 5×5） ====================

    [Fact]
    public void Rack_占用映射与范围外计数()
    {
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-001", SampleType = SampleType.SettingUp,
            AlloyType = "AL", RackPosition = "A01", Status = SampleStatus.Normal,
        });
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-002", SampleType = SampleType.Control,
            AlloyType = "AL", RackPosition = "C12", Status = SampleStatus.Normal,   // 迁移前遗留旧编号，超出新示意范围
        });
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-003", SampleType = SampleType.TypeStd,
            AlloyType = "AL", RackPosition = "A02", Status = SampleStatus.Disabled,
        });
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-004", SampleType = SampleType.SettingUp,
            AlloyType = "AL", RackPosition = "A03", Status = SampleStatus.NeedMeasure,
        });
        // 生产样不再绑定架位（Production_Sample 无货架列）：无需构造生产样占用

        var vm = CreateVm(samples: samples, production: new FakeProductionSampleRepository());
        vm.OnNavigatedTo();
        vm.RefreshRack();                           // 货架查询为后台任务，同步再刷一轮保证确定性

        Assert.Equal(5, vm.RackRows.Count);
        Assert.All(vm.RackRows, r => Assert.Equal(5, r.Slots.Count));

        // SCT 货架库位状态着色：可用=Normal（蓝）/ 需测高（黄）/ 禁用（红）/ 空位（灰）；生产样不再混画
        Assert.Equal(RackSlotItem.StateNormal, vm.RackRows[0].Slots[0].SlotState);        // A01 可用
        Assert.Equal(RackSlotItem.StateDisabled, vm.RackRows[0].Slots[1].SlotState);      // A02 禁用
        Assert.True(vm.RackRows[0].Slots[1].IsOccupied);
        Assert.Equal(RackSlotItem.StateNeedMeasure, vm.RackRows[0].Slots[2].SlotState);   // A03 需测高
        Assert.Equal(RackSlotItem.StateEmpty, vm.RackRows[0].Slots[3].SlotState);         // A04 空位
        Assert.False(vm.RackRows[0].Slots[3].IsOccupied);
        Assert.Equal(RackSlotItem.StateEmpty, vm.RackRows[2].Slots[2].SlotState);         // C03 SCT 货架空位（生产样已分卡）

        Assert.Equal(3, vm.RackOccupiedCount);
        Assert.Equal(1, vm.RackOutOfRangeCount);                                 // C12 迁移前遗留旧编号，示意外
        Assert.Equal(25, vm.RackTotalCount);

        // 货架B：本用例无 B 编号占用，示意恒为空位（卡片保留展示，规格 8×4）
        Assert.Equal(8, vm.RackBRows.Count);
        Assert.All(vm.RackBRows, r => Assert.Equal(4, r.Slots.Count));
        Assert.All(vm.RackBRows.SelectMany(r => r.Slots),
            s => Assert.Equal(RackSlotItem.StateEmpty, s.SlotState));
        Assert.Equal("B03", vm.RackBRows[0].Slots[2].PositionCode);   // 编号示意仍在

        Assert.Equal(0, vm.RackBOccupiedCount);
        Assert.Equal(0, vm.RackBOutOfRangeCount);
    }

    [Fact]
    public void Rack_SCT样落在货架B编号_画入货架B卡片且不计货架A范围外()
    {
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-201", SampleType = SampleType.SettingUp,
            AlloyType = "AL", RackPosition = "B01", Status = SampleStatus.Normal,
        });

        var vm = CreateVm(samples: samples, production: new FakeProductionSampleRepository());
        vm.OnNavigatedTo();
        vm.RefreshRack();

        // 货架A：B01 不属于 A01–A25，不计占用、不计范围外
        Assert.Equal(0, vm.RackOccupiedCount);
        Assert.Equal(0, vm.RackOutOfRangeCount);

        // 货架B：B01 第1行第1格展示占用，其余空位
        Assert.Equal(1, vm.RackBOccupiedCount);
        Assert.Equal(RackSlotItem.StateNormal, vm.RackBRows[0].Slots[0].SlotState);
        Assert.True(vm.RackBRows[0].Slots[0].IsOccupied);
        Assert.Equal("TS-201", vm.RackBRows[0].Slots[0].SampleIdText);
        Assert.Equal(0, vm.RackBOutOfRangeCount);
    }

    [Fact]
    public void Rack_人工停用样映射为ManualDisabled_过薄禁用仍为Disabled()
    {
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-101", SampleType = SampleType.SettingUp,
            AlloyType = "AL", RackPosition = "A01", Status = SampleStatus.Normal,
            IsActive = false,   // 人工停用只翻 IsActive 不写 Status → 货架橙色「人工禁用」
        });
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-102", SampleType = SampleType.Control,
            AlloyType = "AL", RackPosition = "A02", Status = SampleStatus.Disabled,
            IsActive = false,   // 过薄报废：Status=Disabled + IsActive=false → 货架红色「过薄」
        });
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-103", SampleType = SampleType.Control,
            AlloyType = "AL", RackPosition = "A03", Status = SampleStatus.NeedMeasure,
            IsActive = false,   // 达最大使用次数自动需测高停用：Status 优先 → 货架黄色「需测高」
        });

        var vm = CreateVm(samples: samples);
        vm.OnNavigatedTo();
        vm.RefreshRack();                           // 货架查询为后台任务，同步再刷一轮保证确定性

        Assert.Equal(RackSlotItem.StateManualDisabled, vm.RackRows[0].Slots[0].SlotState);   // A01 人工禁用（正常样人工停用）
        Assert.Equal("人工禁用", vm.RackRows[0].Slots[0].StateText);
        Assert.Equal(RackSlotItem.StateDisabled, vm.RackRows[0].Slots[1].SlotState);         // A02 过薄禁用
        Assert.Equal("过薄", vm.RackRows[0].Slots[1].StateText);
        Assert.Equal(RackSlotItem.StateNeedMeasure, vm.RackRows[0].Slots[2].SlotState);      // A03 需测高（Status 优先）
        Assert.Equal("需测高", vm.RackRows[0].Slots[2].StateText);
        Assert.Equal("TS-103（需测高）", vm.RackRows[0].Slots[2].ToolTipText);
    }

    [Fact]
    public async Task SampleDataChanged_通知后台架即时重载()
    {
        var notifier = new SampleDataChangeNotifier();
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-201", SampleType = SampleType.SettingUp,
            AlloyType = "AL", RackPosition = "A01", Status = SampleStatus.Normal, IsActive = true,
        });
        var vm = CreateVm(samples: samples, notifier: notifier);
        vm.OnNavigatedTo();
        vm.RefreshRack();
        Assert.Equal(RackSlotItem.StateNormal, vm.RackRows[0].Slots[0].SlotState);

        // 模拟 SCT 页人工停用后发布通知（不经主控台导航，不等 30 秒定时器）
        samples.Store.Single(s => s.SampleId == "TS-201").IsActive = false;
        notifier.NotifySampleDataChanged();

        // 通知触发的货架刷新在后台线程执行，轮询等待其落回 UI（与真实异步刷新语义一致）
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && vm.RackRows[0].Slots[0].SlotState != RackSlotItem.StateManualDisabled)
        {
            await Task.Delay(10);
        }

        Assert.Equal(RackSlotItem.StateManualDisabled, vm.RackRows[0].Slots[0].SlotState);
        Assert.Equal("人工禁用", vm.RackRows[0].Slots[0].StateText);
    }

    [Fact]
    public async Task SampleDataChanged_归档放置删除档案后_货架示意图对应库位腾空()
    {
        var notifier = new SampleDataChangeNotifier();
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample
        {
            SampleId = "CTL-005", SampleType = SampleType.Control,
            AlloyType = "AL", RackPosition = "A05", Status = SampleStatus.Normal, IsActive = true,
        });
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-201", SampleType = SampleType.SettingUp,
            AlloyType = "AL", RackPosition = "B12", Status = SampleStatus.Normal, IsActive = true,
        });
        var vm = CreateVm(samples: samples, notifier: notifier);
        vm.OnNavigatedTo();
        vm.RefreshRack();
        Assert.Equal(1, vm.RackOccupiedCount);
        Assert.True(vm.RackRows[0].Slots[4].IsOccupied);              // A05：第 1 行第 5 格

        // 模拟归档处置服务删除档案后发布通知（货架A 的 A05 放入归档位 / 废料位；货架B 不受影响）
        samples.Store.RemoveAll(s => s.SampleId == "CTL-005");
        notifier.NotifySampleDataChanged();

        // 通知触发的货架刷新在后台线程执行，轮询等待其落回 UI
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && vm.RackRows[0].Slots[4].IsOccupied)
        {
            await Task.Delay(10);
        }

        Assert.False(vm.RackRows[0].Slots[4].IsOccupied);
        Assert.Equal(RackSlotItem.StateEmpty, vm.RackRows[0].Slots[4].SlotState);
        Assert.Equal(string.Empty, vm.RackRows[0].Slots[4].SampleIdText);
        Assert.Equal(0, vm.RackOccupiedCount);
        Assert.Equal(1, vm.RackBOccupiedCount);
    }

    // ==================== 归档计数（原生产监控模块并入主控台） ====================

    [Fact]
    public void 归档计数_快照映射到归档盒与废料滑槽()
    {
        var path = Path.Combine(Path.GetTempPath(), $"archive_{Guid.NewGuid():N}.json");
        try
        {
            var store = new ArchiveCounterStore(path);
            store.SetCapacity("归档盒1", 5);
            store.RecordPlacement("归档盒1");
            store.RecordPlacement("废料滑槽");
            var vm = CreateVm(archiveCounter: store);

            // 6 个归档盒三行两列展示，废料滑槽整行；快照数量/容量就地映射
            Assert.Equal(6, vm.ArchiveBoxes.Count);
            Assert.All(vm.ArchiveBoxes, b => Assert.StartsWith("归档盒", b.Target, StringComparison.Ordinal));
            Assert.Equal("归档盒1", vm.ArchiveBoxes[0].Target);
            Assert.Equal(1, vm.ArchiveBoxes[0].Count);
            Assert.Equal(5, vm.ArchiveBoxes[0].Capacity);
            Assert.Equal("1 / 5", vm.ArchiveBoxes[0].CountText);
            Assert.False(vm.ArchiveBoxes[0].IsFull);
            Assert.Equal("废料滑槽", vm.WasteChute.Target);
            Assert.Equal(1, vm.WasteChute.Count);
            Assert.Equal(0, vm.WasteChute.Capacity);
            Assert.Equal("1 / 不限", vm.WasteChute.CountText);
            Assert.Equal("5", vm.ArchiveBoxes[0].CapacityInput);   // 容量回填输入框
            Assert.Equal(string.Empty, vm.WasteChute.CapacityInput);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void 归档计数_已清空_确认归零取消不动()
    {
        var path = Path.Combine(Path.GetTempPath(), $"archive_{Guid.NewGuid():N}.json");
        try
        {
            var store = new ArchiveCounterStore(path);
            store.RecordPlacement("归档盒2");
            store.RecordPlacement("归档盒2");

            // 取消确认：计数不动
            var cancelVm = CreateVm(flowDialogs: new FakeDialogService { Result = false }, archiveCounter: store);
            cancelVm.ClearArchiveCountCommand.Execute("归档盒2");
            Assert.Equal(2, store.Load().Counts["归档盒2"]);

            // 确认清空：归 0 且 Changed 事件驱动格子就地刷新
            var okVm = CreateVm(flowDialogs: new FakeDialogService { Result = true }, archiveCounter: store);
            okVm.ClearArchiveCountCommand.Execute("归档盒2");
            Assert.Equal(0, store.Load().Counts["归档盒2"]);
            Assert.Equal(0, okVm.ArchiveBoxes.Single(b => b.Target == "归档盒2").Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void 归档计数_容量输入_合法写回留空不限非法提示()
    {
        var path = Path.Combine(Path.GetTempPath(), $"archive_{Guid.NewGuid():N}.json");
        try
        {
            var store = new ArchiveCounterStore(path);
            store.SetCapacity("归档盒3", 3);
            var dialogs = new FakeDialogService();
            var vm = CreateVm(flowDialogs: dialogs, archiveCounter: store);
            var box = vm.ArchiveBoxes.Single(b => b.Target == "归档盒3");

            box.CapacityInput = "7";                    // 合法：写回存储
            Assert.Equal(7, store.Load().Capacities["归档盒3"]);

            box.CapacityInput = string.Empty;           // 留空：不限（0）
            Assert.Equal(0, store.Load().Capacities["归档盒3"]);

            box.CapacityInput = "abc";                  // 非法：Alert 提示且不改存储
            Assert.Single(dialogs.Messages);
            Assert.Contains("容量无效", dialogs.Messages[0]);
            Assert.Equal(0, store.Load().Capacities["归档盒3"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ==================== 全流程运行日志 ====================

    [Fact]
    public void SystemLog_采集与快照最新在前()
    {
        var log = new SystemLogCollector();
        log.Log("应用", "上位机启动");
        log.Log("设备操作", "任务下发", "Failed");
        log.Log("PLC连接", "Stub 网关", "Warning");

        var entries = log.GetEntries();

        Assert.Equal(3, entries.Count);
        Assert.Equal("PLC连接", entries[0].Category);     // 最新在前
        Assert.Equal("Warning", entries[0].Level);
        Assert.Equal("Failed", entries[1].Level);
        Assert.Equal("应用", entries[2].Category);
    }

    [Fact]
    public void ErrorCollect_联动写入全流程日志()
    {
        var log = new SystemLogCollector();
        var errors = new ErrorCollector(log);

        errors.Collect(1001, "抓取失败", "P-001");

        var entry = Assert.Single(log.GetEntries());
        Assert.Equal("报警", entry.Category);
        Assert.Equal("Failed", entry.Level);
        Assert.Contains("1001", entry.Message);
        Assert.Contains("P-001", entry.Message);
    }

    [Fact]
    public void SystemLog_封顶淘汰最旧()
    {
        var log = new SystemLogCollector();
        for (var i = 0; i < 505; i++)
        {
            log.Log("测试", $"第 {i} 条");
        }

        var entries = log.GetEntries();
        Assert.Equal(500, entries.Count);              // 封顶 500
        Assert.Contains("第 504 条", entries[0].Message); // 最新保留
        Assert.DoesNotContain(entries, e => e.Message == "第 1 条"); // 最旧淘汰
    }
}
