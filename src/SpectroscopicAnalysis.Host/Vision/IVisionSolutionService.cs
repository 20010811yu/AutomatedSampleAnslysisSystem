namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>视觉服务操作结果（成功/失败 + 面向界面的中文说明）。</summary>
public sealed record VisionOperationResult(bool Success, string Message);

/// <summary>
/// 海康 VisionMaster 视觉方案与流程运行服务抽象（任务清单第七节）。
/// VisionMaster 4.4.0 SDK 仅支持 .NET Framework 进程内运行，主程序（net48）进程内直接承载：
/// 方案加载/流程执行在本服务完成，渲染由视觉页挂接的 VmRenderControl 原生显示（2026-12-17 起废弃面板子进程自绘链路）。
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

    /// <summary>最近一次单次执行的流程输出值快照（键=输出名，值=格式化文本；激发点规划坐标展示用）。</summary>
    IReadOnlyDictionary<string, string> LastRunValues { get; }

    /// <summary>方案/流程/连续运行等状态发生变化时触发（任意线程，UI 消费方须经 IUiDispatcher 调度）。</summary>
    event Action? StateChanged;

    /// <summary>把视觉页的 VmRenderControl 挂接到服务（服务在其上绑定流程渲染源并补绑当前流程）。</summary>
    void AttachRenderControl(object renderControl);

    /// <summary>视觉页卸载/关闭时摘除渲染控件（服务清空渲染源引用）。</summary>
    void DetachRenderControl();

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

    /// <summary>解析视觉相关异常为面向界面与日志的中文说明。</summary>
    string DescribeException(Exception exception);
}
