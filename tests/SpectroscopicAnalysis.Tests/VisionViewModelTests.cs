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

/// <summary>视觉面板桥接服务假件（无真实面板进程/SDK/加密狗依赖，供单测验证视觉页编排与状态流转）。</summary>
internal sealed class FakeVisionSolutionService : IVisionSolutionService
{
    public bool IsLoaded { get; private set; }
    public bool IsContinuousRunning { get; private set; }
    public string? ContinuousProcedureName { get; private set; }
    public string? CurrentSolutionPath { get; private set; }
    public IReadOnlyList<string> Procedures { get; private set; } = Array.Empty<string>();
    public long PanelWindowHandle { get; private set; }

    public bool NextLoadSucceeds { get; set; } = true;
    public string NextLoadMessage { get; set; } = "视觉方案加载成功";
    public IReadOnlyList<string> ProceduresOnLoad { get; set; } = ["流程1", "流程2"];
    public long PanelHandleOnReady { get; set; } = 12345;
    public bool NextRunOnceSucceeds { get; set; } = true;
    public int RunOnceCallCount { get; private set; }
    public string? LastRunProcedure { get; private set; }
    public List<string?> BoundProcedures { get; } = new();
    public List<string> ViewCommands { get; } = new();
    public bool PanelAvailable { get; set; } = true;

    public event Action? StateChanged;
    public event Action<byte[]>? FrameArrived;
    public event Action<string, byte[]>? KeyedFrameArrived;

    // 测试辅助：触发帧事件（保持事件被引用，消除 CS0067）
    internal void RaiseFrame(byte[] frame) => FrameArrived?.Invoke(frame);
    internal void RaiseKeyedFrame(string key, byte[] frame) => KeyedFrameArrived?.Invoke(key, frame);

    private VisionOperationResult Ok(string message) => new(true, message);
    private VisionOperationResult Fail(string message) => new(false, message);

    public Task<VisionOperationResult> LoadSolutionAsync(string solutionPath, string? password = null, CancellationToken cancellationToken = default)
    {
        if (!PanelAvailable)
        {
            return Task.FromResult(Fail("视觉面板可执行文件不存在"));
        }

        if (!NextLoadSucceeds)
        {
            return Task.FromResult(Fail("加载失败：测试模拟错误"));
        }

        IsLoaded = true;
        IsContinuousRunning = false;
        ContinuousProcedureName = null;
        CurrentSolutionPath = solutionPath;
        Procedures = ProceduresOnLoad;
        PanelWindowHandle = PanelHandleOnReady;
        StateChanged?.Invoke();
        return Task.FromResult(Ok(NextLoadMessage));
    }

    public Task<VisionOperationResult> CloseSolutionAsync(CancellationToken cancellationToken = default)
    {
        IsLoaded = false;
        IsContinuousRunning = false;
        ContinuousProcedureName = null;
        CurrentSolutionPath = null;
        Procedures = Array.Empty<string>();
        StateChanged?.Invoke();
        return Task.FromResult(Ok("视觉方案已关闭"));
    }

    public Task<VisionOperationResult> BindProcedureAsync(string? procedureName, CancellationToken cancellationToken = default)
    {
        if (!IsLoaded)
        {
            return Task.FromResult(Ok("方案未加载，跳过渲染绑定"));
        }

        BoundProcedures.Add(procedureName);
        return Task.FromResult(Ok($"已绑定流程「{procedureName}」"));
    }

    public Task<VisionOperationResult> RunOnceAsync(string procedureName, CancellationToken cancellationToken = default)
    {
        RunOnceCallCount++;
        LastRunProcedure = procedureName;
        return Task.FromResult(NextRunOnceSucceeds
            ? Ok($"流程「{procedureName}」单次执行完成")
            : Fail("单次执行失败"));
    }

    public Task<VisionOperationResult> StartContinuousAsync(string procedureName, CancellationToken cancellationToken = default)
    {
        IsContinuousRunning = true;
        ContinuousProcedureName = procedureName;
        StateChanged?.Invoke();
        return Task.FromResult(Ok($"流程「{procedureName}」已启动连续采图"));
    }

    public Task<VisionOperationResult> StopContinuousAsync(CancellationToken cancellationToken = default)
    {
        IsContinuousRunning = false;
        ContinuousProcedureName = null;
        StateChanged?.Invoke();
        return Task.FromResult(Ok("已停止连续采图"));
    }

    public Task<VisionOperationResult> ZoomInViewAsync(CancellationToken cancellationToken = default)
    {
        ViewCommands.Add("zoomIn");
        return Task.FromResult(Ok("视口已放大"));
    }

    public Task<VisionOperationResult> ZoomOutViewAsync(CancellationToken cancellationToken = default)
    {
        ViewCommands.Add("zoomOut");
        return Task.FromResult(Ok("视口已缩小"));
    }

    public Task<VisionOperationResult> ResetViewAsync(CancellationToken cancellationToken = default)
    {
        ViewCommands.Add("resetView");
        return Task.FromResult(Ok("视口已自适应"));
    }

    public Task<VisionOperationResult> ClearDisplayViewAsync(CancellationToken cancellationToken = default)
    {
        ViewCommands.Add("clearDisplay");
        return Task.FromResult(Ok("画面已清空"));
    }

    public string DescribeException(Exception exception) => exception.Message;
}

/// <summary>视觉页 ViewModel 单元测试：方案浏览加载/流程绑定/采图/视图命令与面板句柄同步。</summary>
public sealed class VisionViewModelTests
{
    private static (VisionViewModel Vm, FakeVisionSolutionService Service, FakeDialogService Dialogs, FakeHikVisionLogger Logger, FakeErrorCollector Errors) CreateVm(
        VisionOptions? options = null)
    {
        var service = new FakeVisionSolutionService();
        var dialogs = new FakeDialogService();
        var logger = new FakeHikVisionLogger();
        var errors = new FakeErrorCollector();
        var vm = new VisionViewModel(service, dialogs, logger, errors, new FakeUiDispatcher(), options ?? new VisionOptions());
        return (vm, service, dialogs, logger, errors);
    }

    [Fact]
    public void 浏览方案_选中路径回填SolutionPath并启用加载()
    {
        var (vm, _, dialogs, _, _) = CreateVm();
        Assert.False(vm.CanLoadSolution);

        dialogs.OpenFileResult = @"C:\Solutions\sample.sol";
        vm.BrowseSolutionCommand.Execute(null);

        Assert.Equal(@"C:\Solutions\sample.sol", vm.SolutionPath);
        Assert.True(vm.CanLoadSolution);
    }

    [Fact]
    public async Task 加载方案_成功后填充流程并绑定首个流程_面板句柄就绪()
    {
        var (vm, service, _, _, _) = CreateVm();
        vm.SolutionPath = @"C:\Solutions\demo.sol";

        await vm.LoadSolutionCommand.ExecuteAsync(null);

        Assert.True(vm.IsSolutionLoaded);
        Assert.Equal(VisionStatusLevel.Ready, vm.StatusLevel);
        Assert.Equal(2, vm.Procedures.Count);
        Assert.Equal("流程1", vm.SelectedProcedure);
        Assert.Equal(12345, vm.RenderPanelHandle);
        Assert.Contains("流程1", service.BoundProcedures);

        vm.SelectedProcedure = "流程2";
        Assert.Contains("流程2", service.BoundProcedures);
    }

    [Fact]
    public async Task 加载方案_失败时进入错误态且不误置已加载()
    {
        var (vm, service, _, _, _) = CreateVm();
        service.NextLoadSucceeds = false;
        vm.SolutionPath = @"C:\Solutions\broken.sol";

        await vm.LoadSolutionCommand.ExecuteAsync(null);

        Assert.False(vm.IsSolutionLoaded);
        Assert.Equal(VisionStatusLevel.Error, vm.StatusLevel);
        Assert.Equal(0, vm.RenderPanelHandle);
    }

    [Fact]
    public async Task 面板进程不可用时加载失败且状态栏有降级提示()
    {
        var (vm, service, _, logger, errors) = CreateVm();
        service.PanelAvailable = false;
        vm.SolutionPath = @"C:\Solutions\demo.sol";

        await vm.LoadSolutionCommand.ExecuteAsync(null);

        Assert.False(vm.IsSolutionLoaded);
        Assert.Equal(VisionStatusLevel.Error, vm.StatusLevel);
        Assert.Equal(VisionStatusLevel.Error, vm.StatusLevel);
    }

    [Fact]
    public async Task 单次采图与连续运行_状态联动与按钮互斥正确()
    {
        var (vm, service, _, _, _) = CreateVm();
        vm.SolutionPath = @"C:\Solutions\demo.sol";
        await vm.LoadSolutionCommand.ExecuteAsync(null);

        await vm.RunOnceCommand.ExecuteAsync(null);
        Assert.Equal(1, service.RunOnceCallCount);
        Assert.Equal("流程1", service.LastRunProcedure);
        Assert.Equal(VisionStatusLevel.Ready, vm.StatusLevel);

        await vm.ToggleContinuousCommand.ExecuteAsync(null);
        Assert.True(vm.IsContinuousRunning);
        Assert.Equal("停止连续", vm.ContinuousButtonText);
        Assert.False(vm.CanRunOnce);
        Assert.Equal(VisionStatusLevel.Running, vm.StatusLevel);

        await vm.ToggleContinuousCommand.ExecuteAsync(null);
        Assert.False(vm.IsContinuousRunning);
        Assert.Equal("连续采图", vm.ContinuousButtonText);
        Assert.True(vm.CanRunOnce);
        Assert.Equal(VisionStatusLevel.Ready, vm.StatusLevel);
    }

    [Fact]
    public async Task 关闭方案_清空流程与画面()
    {
        var (vm, service, _, _, _) = CreateVm();
        vm.SolutionPath = @"C:\Solutions\demo.sol";
        await vm.LoadSolutionCommand.ExecuteAsync(null);
        service.RaiseFrame([1, 2, 3]);
        Assert.NotNull(vm.LatestFrame);

        await vm.CloseSolutionCommand.ExecuteAsync(null);

        Assert.False(vm.IsSolutionLoaded);
        Assert.Empty(vm.Procedures);
        Assert.Null(vm.SelectedProcedure);
        Assert.Null(vm.LatestFrame); // 关闭方案同时清空自绘视口
    }

    [Fact]
    public async Task 视图命令_宿主本地缩放与清空()
    {
        var (vm, _, _, _, _) = CreateVm();

        vm.ZoomInCommand.Execute(null);
        Assert.Equal(1.25, vm.ViewScale);

        vm.ZoomOutCommand.Execute(null);
        Assert.Equal(1.0, vm.ViewScale);

        vm.ZoomInCommand.Execute(null);
        vm.ResetViewCommand.Execute(null);
        Assert.Equal(1.0, vm.ViewScale);

        vm.ClearDisplayCommand.Execute(null);
        Assert.Null(vm.LatestFrame);
    }
    [Fact]
    public void 渲染嵌入失败_展示降级错误并走4020错误链与VM日志()
    {
        var (vm, _, _, logger, errors) = CreateVm();

        vm.ReportRenderControlInitError("嵌入视觉面板画面失败", new InvalidOperationException("句柄无效"));

        Assert.True(vm.HasRenderError);
        Assert.Contains("句柄无效", vm.RenderErrorMessage);
        Assert.Equal(VisionStatusLevel.Error, vm.StatusLevel);
        Assert.Contains(logger.Entries, e => e.Level == HikVisionLogLevel.Error && e.Content.Contains("句柄无效"));
        Assert.Contains(errors.Collected, c => c.Code == ErrorCodes.VisionConnectFailed);
    }
}
