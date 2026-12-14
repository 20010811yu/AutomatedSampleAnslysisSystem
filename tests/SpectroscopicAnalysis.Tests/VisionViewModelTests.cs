using CommunityToolkit.Mvvm.ComponentModel;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.ViewModels;
using SpectroscopicAnalysis.Host.Vision;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 可编程视觉服务假件：结果/异常/在线状态可控，并记录调用次数。
/// </summary>
internal sealed class FakeVisionService : IVisionService
{
    private bool _isOnline = true;

    public bool IsOnline => _isOnline;

    public event Action? OnlineStateChanged;

    /// <summary>表面识别返回值（默认检测到样品）。</summary>
    public VisionSurfaceResult SurfaceResult { get; set; } = new(true, "表面平整（仿真）", 0.98);

    /// <summary>激发点规划返回值（默认三点）。</summary>
    public VisionSpotPlanResult PlanResult { get; set; } =
        new([new VisionPoint(1, 12.50, 10.00), new VisionPoint(2, 25.00, 10.00)], new DateTime(2026, 12, 14, 10, 0, 0));

    /// <summary>下次调用抛出的异常（为 null 时正常返回）。</summary>
    public Exception? SimulatedException { get; set; }

    public int RecognizeCallCount { get; private set; }

    public int PlanCallCount { get; private set; }

    /// <summary>切换在线状态并触发事件（供跨线程通知验证）。</summary>
    public void SetOnline(bool online)
    {
        _isOnline = online;
        OnlineStateChanged?.Invoke();
    }

    public Task<VisionSurfaceResult> RecognizeSurfaceAsync(CancellationToken cancellationToken = default)
    {
        RecognizeCallCount++;
        if (SimulatedException is not null)
        {
            return Task.FromException<VisionSurfaceResult>(SimulatedException);
        }

        return Task.FromResult(SurfaceResult);
    }

    public Task<VisionSpotPlanResult> PlanSparksAsync(CancellationToken cancellationToken = default)
    {
        PlanCallCount++;
        if (SimulatedException is not null)
        {
            return Task.FromException<VisionSpotPlanResult>(SimulatedException);
        }

        return Task.FromResult(PlanResult);
    }
}

/// <summary>
/// 视觉页 ViewModel 测试：手动触发识别/选点、异常进错误链、在线状态跨线程联动。
/// </summary>
public sealed class VisionViewModelTests
{
    private static (VisionViewModel Vm, FakeVisionService Service, FakeErrorCollector Errors) Create()
    {
        var service = new FakeVisionService();
        var errors = new FakeErrorCollector();
        var vm = new VisionViewModel(service, new FakeUiDispatcher(), errors);
        return (vm, service, errors);
    }

    [Fact]
    public async Task 触发激发点规划_成功后坐标行刷新()
    {
        var (vm, service, _) = Create();

        await vm.PlanSparksCommand.ExecuteAsync(null);

        Assert.Equal(1, service.PlanCallCount);
        Assert.Equal(2, vm.PointRows.Count);
        Assert.Equal("#1", vm.PointRows[0].IndexText);
        Assert.Equal("12.50", vm.PointRows[0].XText);
        Assert.Equal("2026-12-14 10:00:00", vm.LastPlanTimeText);
        Assert.Contains("2 点", vm.LastStatus);
        Assert.True(vm.HasPoints);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 触发表面识别_未检测到样品进错误链1002()
    {
        var (vm, service, errors) = Create();
        service.SurfaceResult = new VisionSurfaceResult(false, "未检测到样品", 0);

        await vm.RecognizeCommand.ExecuteAsync(null);

        Assert.Single(errors.Collected);
        Assert.Equal(SpectroscopicAnalysis.Host.LoggingAlarm.ErrorCodes.SampleNotDetected, errors.Collected[0].Code);
        Assert.Equal("未检测到样品", vm.SurfaceResultText);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 触发异常_错误链收到4020且状态提示失败且复位()
    {
        var (vm, service, errors) = Create();
        service.SimulatedException = new InvalidOperationException("方案未在线");

        await vm.PlanSparksCommand.ExecuteAsync(null);

        Assert.Single(errors.Collected);
        Assert.Equal(SpectroscopicAnalysis.Host.LoggingAlarm.ErrorCodes.VisionConnectFailed, errors.Collected[0].Code);
        Assert.Contains("失败", vm.LastStatus);
        Assert.False(vm.IsBusy);
        Assert.Empty(vm.PointRows);
    }

    [Fact]
    public async Task 规划结果无点位_进错误链4023()
    {
        var (vm, service, errors) = Create();
        service.PlanResult = new VisionSpotPlanResult([], DateTime.Now);

        await vm.PlanSparksCommand.ExecuteAsync(null);

        Assert.Single(errors.Collected);
        Assert.Equal(SpectroscopicAnalysis.Host.LoggingAlarm.ErrorCodes.VisionResultParseFailed, errors.Collected[0].Code);
        Assert.Empty(vm.PointRows);
    }

    [Fact]
    public void 在线状态变化_经调度器联动属性()
    {
        var (vm, service, _) = Create();

        Assert.True(vm.IsOnline);
        service.SetOnline(false);
        Assert.False(vm.IsOnline);
        service.SetOnline(true);
        Assert.True(vm.IsOnline);
    }

    [Fact]
    public void 导航进入页面_刷新在线状态()
    {
        var (vm, service, _) = Create();
        service.SetOnline(false);

        vm.OnNavigatedTo();

        Assert.False(vm.IsOnline);
    }

    [Fact]
    public void 渲染控件就绪通知_更新渲染状态文案()
    {
        var (vm, _, errors) = Create();

        vm.ReportRenderReady("VMRender 渲染控件已就绪");

        Assert.Equal("VMRender 渲染控件已就绪", vm.RenderStatusText);
        Assert.Empty(errors.Collected);
    }

    [Fact]
    public void 渲染控件失败通知_进错误链4020且更新状态文案()
    {
        var (vm, _, errors) = Create();
        var ex = new InvalidOperationException("未检测到加密狗");

        vm.ReportRenderFailed("渲染控件初始化失败：未检测到加密狗", ex);

        Assert.Single(errors.Collected);
        Assert.Equal(ErrorCodes.VisionConnectFailed, errors.Collected[0].Code);
        Assert.Contains("未检测到加密狗", vm.RenderStatusText);
    }
}
