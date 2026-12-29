using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.ViewModels;
using SpectroscopicAnalysis.Host.Vision;

namespace SpectroscopicAnalysis.Tests;

/// <summary>海康 VM 专用日志假件（测试验证日志写入，不落磁盘）。</summary>
internal sealed class FakeHikVisionLogger : IHikVisionLogger
{
    public List<(string Level, string Content)> Entries { get; } = new();

    public void Log(string level, string content) => Entries.Add((level, content));
}

/// <summary>进程内视觉方案服务假件（无真实 VM SDK/加密狗依赖，供单测验证视觉页编排与状态流转）。</summary>
internal sealed class FakeVisionSolutionService : IVisionSolutionService
{
    public bool IsLoaded { get; private set; }
    public bool IsContinuousRunning { get; private set; }
    public string? ContinuousProcedureName { get; private set; }
    public string? CurrentSolutionPath { get; private set; }
    public IReadOnlyList<string> Procedures { get; private set; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, string> LastRunValues { get; private set; } =
        new Dictionary<string, string>();

    public string NextLoadMessage { get; set; } = "视觉方案加载成功";
    public IReadOnlyList<string> ProceduresOnLoad { get; set; } = ["表面识别", "激发点规划"];
    public bool NextRunOnceSucceeds { get; set; } = true;
    public int RunOnceCallCount { get; private set; }
    public string? LastRunProcedure { get; private set; }
    public int AttachRenderCallCount { get; private set; }
    public int DetachRenderCallCount { get; private set; }

    /// <summary>非空时 RunOnceAsync 先等待其返回（模拟 VM 流程执行耗时，供并发/重入测试卡住流程）。</summary>
    public Func<Task>? RunOnceGate { get; set; }

    public event Action? StateChanged;

    public void AttachRenderControl(object renderControl) => AttachRenderCallCount++;
    public void DetachRenderControl() => DetachRenderCallCount++;

    // 测试辅助：模拟方案加载/卸载/输出值回传
    internal void SimulateLoaded(string path)
    {
        IsLoaded = true;
        CurrentSolutionPath = path;
        Procedures = ProceduresOnLoad;
        StateChanged?.Invoke();
    }

    internal void SimulateDisconnected()
    {
        IsLoaded = false;
        CurrentSolutionPath = null;
        Procedures = Array.Empty<string>();
        StateChanged?.Invoke();
    }

    internal void SimulateRunValues(Dictionary<string, string> values) =>
        LastRunValues = new Dictionary<string, string>(values);

    public Task<VisionOperationResult> LoadSolutionAsync(string solutionPath, string? password = null, CancellationToken cancellationToken = default)
    {
        SimulateLoaded(solutionPath);
        return Task.FromResult(new VisionOperationResult(true, NextLoadMessage));
    }

    public Task<VisionOperationResult> CloseSolutionAsync(CancellationToken cancellationToken = default)
    {
        SimulateDisconnected();
        return Task.FromResult(new VisionOperationResult(true, "视觉方案已关闭"));
    }

    public Task<VisionOperationResult> BindProcedureAsync(string? procedureName, CancellationToken cancellationToken = default)
        => Task.FromResult(new VisionOperationResult(IsLoaded, $"已绑定流程「{procedureName}」"));

    public async Task<VisionOperationResult> RunOnceAsync(string procedureName, CancellationToken cancellationToken = default)
    {
        RunOnceCallCount++;
        LastRunProcedure = procedureName;
        if (RunOnceGate is { } gate)
        {
            await gate();
        }

        return NextRunOnceSucceeds
            ? new VisionOperationResult(true, $"流程「{procedureName}」单次执行完成")
            : new VisionOperationResult(false, "单次执行失败");
    }

    public Task<VisionOperationResult> StartContinuousAsync(string procedureName, CancellationToken cancellationToken = default)
        => Task.FromResult(new VisionOperationResult(true, $"流程「{procedureName}」已启动连续采图"));

    public Task<VisionOperationResult> StopContinuousAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new VisionOperationResult(true, "已停止连续采图"));

    public string DescribeException(Exception exception) => exception.Message;
}

/// <summary>视觉页 ViewModel 单元测试：方案在线状态/手动触发（表面识别、激发点规划）/渲染降级与状态同步。</summary>
public sealed class VisionViewModelTests
{
    private static (VisionViewModel Vm, FakeVisionSolutionService Service, FakeHikVisionLogger Logger, FakeErrorCollector Errors) CreateVm(
        VisionOptions? options = null)
    {
        var service = new FakeVisionSolutionService();
        var logger = new FakeHikVisionLogger();
        var errors = new FakeErrorCollector();
        var vm = new VisionViewModel(service, logger, errors, new FakeUiDispatcher(), options ?? new VisionOptions());
        return (vm, service, logger, errors);
    }

    [Fact]
    public void 初始态_方案未加载待自动加载_按钮不可用()
    {
        var (vm, _, _, _) = CreateVm();

        Assert.False(vm.IsSolutionLoaded);
        Assert.Equal(VisionStatusLevel.Offline, vm.StatusLevel);
        Assert.Equal("离线", vm.StatusBadgeText);
        Assert.True(vm.ShowNotReadyHint);
        Assert.False(vm.CanRunSurface);
        Assert.False(vm.CanRunIgnitionPlan);
    }

    [Fact]
    public void 方案加载_状态在线_按钮可用_未就绪提示消失()
    {
        var (vm, service, _, _) = CreateVm();
        service.SimulateLoaded(@"C:\Solutions\demo.sol");

        Assert.True(vm.IsSolutionLoaded);
        Assert.Equal(VisionStatusLevel.Online, vm.StatusLevel);
        Assert.Equal("在线", vm.StatusBadgeText);
        Assert.False(vm.ShowNotReadyHint);
        Assert.True(vm.CanRunSurface);
        Assert.True(vm.CanRunIgnitionPlan);
    }

    [Fact]
    public void 方案卸载_状态回落离线并显示未就绪提示()
    {
        var (vm, service, _, _) = CreateVm();
        service.SimulateLoaded(@"C:\Solutions\demo.sol");
        service.SimulateDisconnected();

        Assert.Equal(VisionStatusLevel.Offline, vm.StatusLevel);
        Assert.True(vm.ShowNotReadyHint);
        Assert.False(vm.CanRunSurface);
    }

    [Fact]
    public async Task 表面识别_按配置流程执行_成功后刷新识别状态()
    {
        var (vm, service, _, _) = CreateVm(new VisionOptions { SurfaceProcedureName = "表面识别" });
        service.SimulateLoaded(@"C:\Solutions\demo.sol");

        await vm.RunSurfaceRecognitionCommand.ExecuteAsync(null);

        Assert.Equal(1, service.RunOnceCallCount);
        Assert.Equal("表面识别", service.LastRunProcedure);
        Assert.Contains("已识别", vm.SurfaceStateText);
        Assert.Equal(VisionStatusLevel.Online, vm.StatusLevel); // 执行完成回到在线态
    }

    [Fact]
    public async Task 表面识别_未显式配置时按流程名含表面自动匹配()
    {
        var (vm, service, _, _) = CreateVm();
        service.SimulateLoaded(@"C:\Solutions\demo.sol");

        await vm.RunSurfaceRecognitionCommand.ExecuteAsync(null);

        Assert.Equal("表面识别", service.LastRunProcedure);
    }

    [Fact]
    public async Task 激发点规划_成功后刷新规划时间与坐标展示()
    {
        var (vm, service, _, _) = CreateVm(new VisionOptions { IgnitionPlanProcedureName = "激发点规划" });
        service.SimulateLoaded(@"C:\Solutions\demo.sol");
        service.SimulateRunValues(new Dictionary<string, string> { ["X"] = "12.5", ["Y"] = "3.4" });

        await vm.RunIgnitionPlanCommand.ExecuteAsync(null);

        Assert.Equal("激发点规划", service.LastRunProcedure);
        Assert.NotEqual("—", vm.LastPlanTimeText);
        Assert.Contains("X = 12.5 mm", vm.IgnitionResultText);
        Assert.Contains("Y = 3.4 mm", vm.IgnitionResultText);
    }

    [Fact]
    public async Task 激发点规划_未取到输出时给出配置提示文案()
    {
        var (vm, service, _, _) = CreateVm();
        service.SimulateLoaded(@"C:\Solutions\demo.sol");

        await vm.RunIgnitionPlanCommand.ExecuteAsync(null);

        Assert.Contains("未取到坐标输出", vm.IgnitionResultText);
    }

    [Fact]
    public async Task 手动触发失败_进入错误态_状态文案与错误链齐备()
    {
        var (vm, service, logger, errors) = CreateVm();
        service.SimulateLoaded(@"C:\Solutions\demo.sol");
        service.NextRunOnceSucceeds = false;

        await vm.RunSurfaceRecognitionCommand.ExecuteAsync(null);

        Assert.Equal(VisionStatusLevel.Error, vm.StatusLevel);
        Assert.Contains("失败", vm.SurfaceStateText);
        Assert.Contains(logger.Entries, e => e.Level == HikVisionLogLevel.Error);
        Assert.Contains(errors.Collected, c => c.Code == ErrorCodes.VisionResultParseFailed);
    }

    [Fact]
    public async Task 手动触发_执行完成后忙碌态复位且按钮恢复可用()
    {
        var (vm, service, _, _) = CreateVm();
        service.SimulateLoaded(@"C:\Solutions\demo.sol");
        Assert.True(vm.CanRunSurface);

        // 同步假件立即完成，验证执行后忙碌态复位
        await vm.RunSurfaceRecognitionCommand.ExecuteAsync(null);
        Assert.False(vm.IsBusy);
        Assert.True(vm.CanRunIgnitionPlan);
    }

    [Fact]
    public void 渲染初始化失败_展示降级错误并走错误链与VM日志()
    {
        var (vm, _, logger, errors) = CreateVm();

        vm.ReportRenderControlInitError("嵌入视觉面板画面失败", new InvalidOperationException("句柄无效"));

        Assert.True(vm.HasRenderError);
        Assert.True(vm.ShowNotReadyHint);
        Assert.Contains("句柄无效", vm.RenderErrorMessage);
        Assert.Equal(VisionStatusLevel.Error, vm.StatusLevel);
        Assert.Contains(logger.Entries, e => e.Level == HikVisionLogLevel.Error && e.Content.Contains("句柄无效"));
        Assert.Contains(errors.Collected, c => c.Code == ErrorCodes.VisionConnectFailed);
    }
}
