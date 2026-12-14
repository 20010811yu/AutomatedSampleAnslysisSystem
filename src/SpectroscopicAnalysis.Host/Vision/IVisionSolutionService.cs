namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>视觉服务操作结果（成功/失败 + 面向界面的中文说明）。</summary>
public sealed record VisionOperationResult(bool Success, string Message);

/// <summary>
/// 海康 VisionMaster 视觉方案与流程运行服务抽象（任务清单第七节）。
/// VisionMaster 4.4.0 SDK 仅支持 .NET Framework 进程内运行，主程序（.NET 10）经
/// VmPanelBridgeService 桥接独立视觉面板进程（tools/VmVisionPanel，net48）实现，
/// 渲染画面由面板进程经窗口嵌入方式显示在视觉页。
/// </summary>
public interface IVisionSolutionService
{
    /// <summary>当前是否已成功加载 .sol 视觉方案。</summary>
    bool IsLoaded { get; }

    /// <summary>当前是否处于连续运行（实时采图）状态。</summary>
    bool IsContinuousRunning { get; }

    /// <summary>当前正在连续运行的流程名（未连续运行时为 null）。</summary>
    string? ContinuousProcedureName { get; }

    /// <summary>当前已加载的方案路径（未加载时为 null）。</summary>
    string? CurrentSolutionPath { get; }

    /// <summary>当前方案内包含的所有流程名称列表（只读快照）。</summary>
    IReadOnlyList<string> Procedures { get; }

    /// <summary>视觉面板窗口句柄（0 = 面板进程未就绪；宿主经此句柄把面板画面嵌入视觉页）。</summary>
    long PanelWindowHandle { get; }

    /// <summary>方案/流程/连续运行/面板句柄等状态发生变化时触发（任意线程，UI 消费方须经 IUiDispatcher 调度）。</summary>
    event Action? StateChanged;

    /// <summary>自绘显示：收到面板进程回传的最新帧（JPEG 字节）时触发（面板 UI 线程，消费方自行调度）。</summary>
    event Action<byte[]>? FrameArrived;

    /// <summary>异步加载指定 .sol 视觉方案，并刷新流程列表。</summary>
    Task<VisionOperationResult> LoadSolutionAsync(string solutionPath, string? password = null, CancellationToken cancellationToken = default);

    /// <summary>异步关闭当前视觉方案（若正在连续运行则先停止）。</summary>
    Task<VisionOperationResult> CloseSolutionAsync(CancellationToken cancellationToken = default);

    /// <summary>把指定流程绑定到面板渲染控件显示（null 清空画面）。</summary>
    Task<VisionOperationResult> BindProcedureAsync(string? procedureName, CancellationToken cancellationToken = default);

    /// <summary>异步对指定流程执行单次采图与视觉计算。</summary>
    Task<VisionOperationResult> RunOnceAsync(string procedureName, CancellationToken cancellationToken = default);

    /// <summary>启动指定流程的连续运行（相机连续采集与渲染）。</summary>
    Task<VisionOperationResult> StartContinuousAsync(string procedureName, CancellationToken cancellationToken = default);

    /// <summary>停止当前正在连续运行的流程。</summary>
    Task<VisionOperationResult> StopContinuousAsync(CancellationToken cancellationToken = default);

    /// <summary>渲染视口放大（面板进程内执行纯视图操作）。</summary>
    Task<VisionOperationResult> ZoomInViewAsync(CancellationToken cancellationToken = default);

    /// <summary>渲染视口缩小。</summary>
    Task<VisionOperationResult> ZoomOutViewAsync(CancellationToken cancellationToken = default);

    /// <summary>渲染视口自适应复位。</summary>
    Task<VisionOperationResult> ResetViewAsync(CancellationToken cancellationToken = default);

    /// <summary>清空渲染画面。</summary>
    Task<VisionOperationResult> ClearDisplayViewAsync(CancellationToken cancellationToken = default);

    /// <summary>解析视觉相关异常为面向界面与日志的中文说明。</summary>
    string DescribeException(Exception exception);
}
