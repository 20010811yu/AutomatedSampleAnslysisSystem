using SpectroscopicAnalysis.Host.Compatibility;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Linq;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.ViewModels;
using SpectroscopicAnalysis.Host.Vision;
using Workflow = SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 主窗口 ViewModel 测试：导航切换与缩放档位（开发计划 D2 验收项）。
/// </summary>
public sealed class MainViewModelTests
{
    /// <summary>EzCad2 控制器假件：在线状态可控，用于验证激光打标机状态联动（internal 供 ConsoleViewModelTests 复用）。</summary>
    internal sealed class FakeEzCad2Controller : IEzCad2Controller
    {
        public bool IsOnline { get; private set; }

        public event Action? OnlineStateChanged;

        public Task<string?> SwitchEzdFileAsync(string ezdPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<string?> RelaunchAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        /// <summary>模拟进程启动/退出引发的状态变化。</summary>
        internal void SetOnline(bool online)
        {
            IsOnline = online;
            OnlineStateChanged?.Invoke();
        }
    }

    /// <summary>PLC 在线状态假件：在线状态可控，用于验证顶栏 PLC 状态点数据源联动。</summary>
    internal sealed class FakePlcConnectionStatus : SpectroscopicAnalysis.Host.DeviceInterface.Plc.IPlcConnectionStatus
    {
        public bool IsOnline { get; set; }

        public event EventHandler<SpectroscopicAnalysis.Host.DeviceInterface.Plc.PlcConnectionStateChangedEventArgs>? ConnectionStateChanged;

        /// <summary>测试辅助：切换在线状态并广播翻转事件（模拟连接成功/心跳丢失）。</summary>
        internal void SetOnline(bool online)
        {
            IsOnline = online;
            ConnectionStateChanged?.Invoke(this, new SpectroscopicAnalysis.Host.DeviceInterface.Plc.PlcConnectionStateChangedEventArgs(online, online ? "测试上线" : "测试离线"));
        }
    }

    private static MainViewModel CreateMain(FakeEzCad2Controller? ezCad2 = null, FakeGnrSpectrometerStatus? gnrStatus = null,
        FakePlcConnectionStatus? plcStatus = null)
    {
        var controller = ezCad2 ?? new FakeEzCad2Controller();
        return new(        new ProductionMonitorViewModel(new FakeSctOperationLogRepository(), new FakeSampleRepository(), new FakeProductionSampleRepository(), new FakeSctStrategyEngine(), new FakeWorkflowOrchestrator(), new FakeUiDispatcher(), new FakeErrorCollector(), new FakeDialogService(), new FakeSampleRegistrationService(), new SampleDataChangeNotifier()),
        new ConsoleViewModel(new FakeErrorCollector(), new SystemLogCollector(), new FakeSampleRepository(), new FakeProductionSampleRepository(), new FakeSctPolicyStore(), new FakeUiDispatcher(), new LaserMarkingViewModel(new FakeLaserMarkingService(), new FakeEzCad2Controller(), new FakeUiDispatcher()), new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier()), new FakeWorkflowOrchestrator(), new SampleDataChangeNotifier()),
        new SamplesViewModel(new FakeSampleRepository(), new FakeProductionSampleRepository(), new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), new FakeDialogService(), new FakeErrorCollector()),
        new SctViewModel(new FakeSampleRepository(), new FakeOperationLogRepository(), new FakeSctPolicyStore(),
            new FakeUiDispatcher(), new FakeDialogService(), new FakeErrorCollector()),
        new CoefficientsViewModel(new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeUiDispatcher(), new FakeErrorCollector()),
        new VisionViewModel(new FakeVisionSolutionService(), new FakeHikVisionLogger(), new FakeErrorCollector(), new FakeUiDispatcher(), new VisionOptions()),
        new DebugViewModel(
            new SpectrometerDebugViewModel(new FakeGnrOesClient(), new FakeDeviceSettingsService(), new FakeConnectionTester(), new GnrConnectionOptions(), new FakeUiDispatcher(), new FakeGnrHeartbeatControl()),
            new AbbRobotDebugViewModel(new FakeAbbRobotServer(), new FakeDeviceSettingsService(), new SpectroscopicAnalysis.Host.DeviceInterface.Abb.AbbConnectionOptions(), new FakeUiDispatcher())),
        new SettingsViewModel(new FakeDeviceSettingsService(), new FakeConnectionTester(), new FakePlcMbInt16Access(), new FakeErrorCollector(), new FakePlcMxBoolAccess()),
        controller,
        new FakeSctStrategyEngine(),
        new FakeUiDispatcher(),
        gnrStatus,
        plcStatus);
    }

    [Fact]
    public void 构造后_默认落在生产监控且分组展开()
    {
        var main = CreateMain();

        Assert.IsType<ConsoleViewModel>(main.CurrentViewModel);
        var group = main.NavItems[0];
        Assert.Equal("主控台 · 生产监控", group.Title);      // 首项为二级分组
        Assert.NotNull(group.Children);
        Assert.Equal(2, group.Children.Count);
        Assert.True(group.Children[0].IsSelected);           // 默认选中「主控台」子项（子项顺序：主控台在前）
        Assert.Equal("主控台", group.Children[0].Title);
        Assert.Equal("主控台", group.Children[0].Title);
        Assert.True(group.IsExpanded);                       // 子项导航自动展开分组
    }

    [Fact]
    public void NavigateTo_二级子项切换对应页面()
    {
        var main = CreateMain();
        var consoleItem = main.NavItems[0].Children!.Single(n => n.Title == "主控台");

        main.NavigateToCommand.Execute(consoleItem);

        Assert.IsType<ConsoleViewModel>(main.CurrentViewModel);
        Assert.True(consoleItem.IsSelected);
        Assert.False(main.NavItems[0].Children![1].IsSelected); // 生产监控子项取消选中
    }

    [Fact]
    public void NavigateTo_切换页面并维护选中态()
    {
        var main = CreateMain();
        var target = main.NavItems.First(n => n.Title == "SCT 管理");

        main.NavigateToCommand.Execute(target);

        Assert.IsType<SctViewModel>(main.CurrentViewModel);
        Assert.True(target.IsSelected);
        Assert.False(main.NavItems[0].Children![1].IsSelected); // 原选中项（生产监控子项）取消
    }

    [Fact]
    public void NavigateTo_视觉页可导航且导航项就位()
    {
        var main = CreateMain();
        var visionItem = main.NavItems.First(n => n.Title == "视觉");
        // 视觉项位于系数管理与调试之间（一级普通项）
        Assert.Equal("系数管理", main.NavItems[main.NavItems.IndexOf(visionItem) - 1].Title);
        Assert.Equal("调试", main.NavItems[main.NavItems.IndexOf(visionItem) + 1].Title);

        main.NavigateToCommand.Execute(visionItem);

        Assert.IsType<VisionViewModel>(main.CurrentViewModel);
        Assert.True(visionItem.IsSelected);
    }

    [Fact]
    public void NavigateTo_空参数不抛异常()
    {
        var main = CreateMain();
        main.NavigateToCommand.Execute(null); // 不应抛异常，状态不变
        Assert.IsType<ConsoleViewModel>(main.CurrentViewModel);
    }

    [Theory]
    [InlineData("1.0", 1.0)]
    [InlineData("1.25", 1.25)]
    [InlineData("1.5", 1.5)]
    public void SetScale_合法档位生效(string scaleText, double expected)
    {
        var main = CreateMain();
        main.SetScaleCommand.Execute(scaleText);
        Assert.Equal(expected, main.UiScale);
    }

    [Theory]
    [InlineData("2.0")]   // 不在档位
    [InlineData("abc")]   // 非数字
    [InlineData(null)]    // 空参数
    public void SetScale_非法档位被拒绝(string? scaleText)
    {
        var main = CreateMain();
        main.SetScaleCommand.Execute(scaleText);
        Assert.Equal(1.0, main.UiScale);   // 保持原档位
    }

    [Fact]
    public void 激光打标机_初始与状态变化联动()
    {
        var ezCad2 = new FakeEzCad2Controller();
        var main = CreateMain(ezCad2);

        Assert.False(main.LaserOnline);            // 启动前掉线

        ezCad2.SetOnline(true);
        Assert.True(main.LaserOnline);             // 启动后在线

        ezCad2.SetOnline(false);
        Assert.False(main.LaserOnline);            // 退出后掉线
    }

    [Fact]
    public void 光谱仪_初始与心跳翻转联动()
    {
        var gnrStatus = new FakeGnrSpectrometerStatus();
        var main = CreateMain(gnrStatus: gnrStatus);

        Assert.False(main.SpectrometerOnline);     // 启动初始离线（心跳尚无成功应答）

        gnrStatus.SetOnline(true);
        Assert.True(main.SpectrometerOnline);      // 心跳收到合法应答 → 在线

        gnrStatus.SetOnline(false);
        Assert.False(main.SpectrometerOnline);     // 连续失败达阈值 → 离线
    }

    [Fact]
    public void PLC_初始与连接翻转联动()
    {
        var plcStatus = new FakePlcConnectionStatus();
        var main = CreateMain(plcStatus: plcStatus);

        Assert.False(main.PlcOnline);              // 启动初始离线（连接尚未建立）

        plcStatus.SetOnline(true);
        Assert.True(main.PlcOnline);               // Modbus TCP 连接成功 → 在线

        plcStatus.SetOnline(false);
        Assert.False(main.PlcOnline);              // 心跳丢失/通信异常 → 离线
    }

    [Fact]
    public void 系统模式_启动默认手动且激活态正确()
    {
        var main = CreateMain();

        Assert.Equal(Workflow.SystemMode.Manual, main.SystemMode);
        Assert.True(main.IsManualMode);
        Assert.False(main.IsAutoMode);
        Assert.False(main.IsMaintenanceMode);
    }

    [Theory]
    [InlineData("Auto")]
    [InlineData("Maintenance")]
    [InlineData("Manual")]
    public void 系统模式_切换联动激活态与引擎通知(string modeText)
    {
        var engine = new FakeSctStrategyEngine();
        var controller = new FakeEzCad2Controller();
        var main = new MainViewModel(
            new ProductionMonitorViewModel(new FakeSctOperationLogRepository(), new FakeSampleRepository(), new FakeProductionSampleRepository(), engine, new FakeWorkflowOrchestrator(), new FakeUiDispatcher(), new FakeErrorCollector(), new FakeDialogService(), new FakeSampleRegistrationService(), new SampleDataChangeNotifier()),
            new ConsoleViewModel(new FakeErrorCollector(), new SystemLogCollector(), new FakeSampleRepository(), new FakeProductionSampleRepository(), new FakeSctPolicyStore(), new FakeUiDispatcher(), new LaserMarkingViewModel(new FakeLaserMarkingService(), new FakeEzCad2Controller(), new FakeUiDispatcher()), new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier()), new FakeWorkflowOrchestrator(), new SampleDataChangeNotifier()),
            new SamplesViewModel(new FakeSampleRepository(), new FakeProductionSampleRepository(), new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
                new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
                new FakeSampleRegistrationService(), new FakeUiDispatcher(), new FakeDialogService(), new FakeErrorCollector()),
            new SctViewModel(new FakeSampleRepository(), new FakeOperationLogRepository(), new FakeSctPolicyStore(),
                new FakeUiDispatcher(), new FakeDialogService(), new FakeErrorCollector()),
            new CoefficientsViewModel(new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeUiDispatcher(), new FakeErrorCollector()),
            new VisionViewModel(new FakeVisionSolutionService(), new FakeHikVisionLogger(), new FakeErrorCollector(), new FakeUiDispatcher(), new VisionOptions()),
            new DebugViewModel(
                new SpectrometerDebugViewModel(new FakeGnrOesClient(), new FakeDeviceSettingsService(), new FakeConnectionTester(), new GnrConnectionOptions(), new FakeUiDispatcher(), new FakeGnrHeartbeatControl()),
                new AbbRobotDebugViewModel(new FakeAbbRobotServer(), new FakeDeviceSettingsService(), new SpectroscopicAnalysis.Host.DeviceInterface.Abb.AbbConnectionOptions(), new FakeUiDispatcher())),
            new SettingsViewModel(new FakeDeviceSettingsService(), new FakeConnectionTester(), new FakePlcMbInt16Access(), new FakeErrorCollector(), new FakePlcMxBoolAccess()),
            controller,
            engine,
            new FakeUiDispatcher());

        main.SetModeCommand.Execute(modeText);

        var mode = (Workflow.SystemMode)Enum.Parse(typeof(Workflow.SystemMode), modeText);
        Assert.Equal(mode, main.SystemMode);
        Assert.Equal(mode == Workflow.SystemMode.Auto, main.IsAutoMode);
        Assert.Equal(mode == Workflow.SystemMode.Manual, main.IsManualMode);
        Assert.Equal(mode == Workflow.SystemMode.Maintenance, main.IsMaintenanceMode);
        // 启动默认手动：切换 Manual 为同模式去重，不通知引擎；Auto/Maintenance 均通知（true/false）
        Assert.Equal(mode == Workflow.SystemMode.Manual ? null : mode == Workflow.SystemMode.Auto, engine.LastModeChangedAutoMode);
    }

    [Fact]
    public void 系统模式_非法与重复切换被忽略()
    {
        var main = CreateMain();

        main.SetModeCommand.Execute("Emergency");   // 急停不可由模式按钮进入
        Assert.Equal(Workflow.SystemMode.Manual, main.SystemMode);

        main.SetModeCommand.Execute("Bogus");       // 非法值忽略
        Assert.Equal(Workflow.SystemMode.Manual, main.SystemMode);

        main.SetModeCommand.Execute("Manual");      // 重复切换忽略（不重复通知引擎）
        Assert.Equal(Workflow.SystemMode.Manual, main.SystemMode);
    }
}
