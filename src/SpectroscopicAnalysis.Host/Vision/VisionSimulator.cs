namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>
/// 视觉服务仿真实现（海康 VM 真实互操作接入前的本地仿真桩；可编程状态与结果供调试与测试）。
/// 每次表面识别与激发点规划均经 <see cref="IHikVisionLogger"/> 留痕至 logs\hikvm\ 与全流程日志。
/// </summary>
public sealed class VisionSimulator : IVisionService
{
    /// <summary>默认仿真激发点（铝锭样品表面典型三点分布，单位 mm）。</summary>
    private static readonly IReadOnlyList<VisionPoint> DefaultPoints =
    [
        new VisionPoint(1, 12.50, 10.00),
        new VisionPoint(2, 25.00, 10.00),
        new VisionPoint(3, 18.75, 22.00),
    ];

    private readonly IHikVisionLogger? _logger;
    private bool _isOnline = true;

    public VisionSimulator(IHikVisionLogger? logger = null)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public bool IsOnline => _isOnline;

    /// <inheritdoc />
    public event Action? OnlineStateChanged;

    /// <summary>测试缝：是否检测到样品（默认 true；置 false 模拟未检测到样品场景）。</summary>
    public bool SampleDetected { get; set; } = true;

    /// <summary>测试缝：仿真表面识别描述。</summary>
    public string SurfaceText { get; set; } = "表面平整（仿真）";

    /// <summary>测试缝：仿真识别置信度（0~1）。</summary>
    public double Confidence { get; set; } = 0.98;

    /// <summary>测试缝：自定义激发点列表（为 null 时使用默认三点分布）。</summary>
    public IReadOnlyList<VisionPoint>? SimulatedPoints { get; set; }

    /// <summary>测试缝：下次调用抛出的异常（为 null 时正常返回）。</summary>
    public Exception? SimulatedException { get; set; }

    /// <summary>测试缝：表面识别调用次数。</summary>
    public int RecognizeCallCount { get; private set; }

    /// <summary>测试缝：激发点规划调用次数。</summary>
    public int PlanCallCount { get; private set; }

    /// <summary>切换仿真在线状态并触发 <see cref="OnlineStateChanged"/>。</summary>
    public void SetOnline(bool online)
    {
        if (_isOnline == online)
        {
            return;
        }

        _isOnline = online;
        _logger?.Log(online ? HikVisionLogLevel.Info : HikVisionLogLevel.Warn,
            online ? "海康 VM 仿真方案已在线" : "海康 VM 仿真方案已离线");
        OnlineStateChanged?.Invoke();
    }

    /// <inheritdoc />
    public Task<VisionSurfaceResult> RecognizeSurfaceAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecognizeCallCount++;

        if (SimulatedException is not null)
        {
            _logger?.Log(HikVisionLogLevel.Error, $"表面识别失败（仿真注入异常）：{SimulatedException.Message}");
            return Task.FromException<VisionSurfaceResult>(SimulatedException);
        }

        if (!_isOnline)
        {
            var ex = new InvalidOperationException("海康 VM 视觉方案未在线，无法执行表面识别。");
            _logger?.Log(HikVisionLogLevel.Error, ex.Message);
            return Task.FromException<VisionSurfaceResult>(ex);
        }

        var result = SampleDetected
            ? new VisionSurfaceResult(true, SurfaceText, Confidence)
            : new VisionSurfaceResult(false, "未检测到样品", 0);

        _logger?.Log(
            result.SampleDetected ? HikVisionLogLevel.Info : HikVisionLogLevel.Warn,
            result.SampleDetected
                ? $"表面识别完成：{result.SurfaceText}（置信度 {result.Confidence:P0}）"
                : "表面识别未检测到样品");

        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<VisionSpotPlanResult> PlanSparksAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PlanCallCount++;

        if (SimulatedException is not null)
        {
            _logger?.Log(HikVisionLogLevel.Error, $"激发点规划失败（仿真注入异常）：{SimulatedException.Message}");
            return Task.FromException<VisionSpotPlanResult>(SimulatedException);
        }

        if (!_isOnline)
        {
            var ex = new InvalidOperationException("海康 VM 视觉方案未在线，无法执行激发点规划。");
            _logger?.Log(HikVisionLogLevel.Error, ex.Message);
            return Task.FromException<VisionSpotPlanResult>(ex);
        }

        var points = SimulatedPoints ?? DefaultPoints;
        var result = new VisionSpotPlanResult(points, DateTime.Now);
        var summary = string.Join("；", points.Select(p => $"#{p.Index}({p.X:F2}, {p.Y:F2})"));
        _logger?.Log(HikVisionLogLevel.Info, $"激发点规划完成（共 {points.Count} 点）：{summary}");
        return Task.FromResult(result);
    }
}
