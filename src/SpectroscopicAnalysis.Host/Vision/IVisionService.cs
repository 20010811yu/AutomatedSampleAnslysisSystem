namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>视觉识别的激发点位（任务清单第七节：激发点规划坐标回传 PLC/Host PC）。</summary>
/// <param name="Index">点位序号（从 1 起，按规划顺序）。</param>
/// <param name="X">样品坐标系 X（mm）。</param>
/// <param name="Y">样品坐标系 Y（mm）。</param>
public sealed record VisionPoint(int Index, double X, double Y);

/// <summary>表面识别结果（表面类型/置信度；未检测到样品时 <see cref="SampleDetected"/> 为 false）。</summary>
/// <param name="SampleDetected">是否检测到样品（false 时走错误码 1002 → 默认位）。</param>
/// <param name="SurfaceText">表面状态描述（如「平整」「氧化皮」）。</param>
/// <param name="Confidence">识别置信度（0~1）。</param>
public sealed record VisionSurfaceResult(bool SampleDetected, string SurfaceText, double Confidence);

/// <summary>激发点规划结果（含点位列表与规划时间）。</summary>
/// <param name="Points">规划的激发点列表（至少一个）。</param>
/// <param name="PlannedTime">规划完成时间。</param>
public sealed record VisionSpotPlanResult(IReadOnlyList<VisionPoint> Points, DateTime PlannedTime);

/// <summary>
/// 视觉服务抽象（海康 VM 方案对接，任务清单第七节：表面识别 + 激发点规划）。
/// 真实 VM 互操作落地前由 <see cref="VisionSimulator"/> 仿真实现承担；
/// Workflow 编排（生产步骤 4「视觉选点坐标（可选）」）与视觉页面均仅依赖本接口。
/// </summary>
public interface IVisionService
{
    /// <summary>海康 VM 方案在线状态（方案已加载且可执行）。</summary>
    bool IsOnline { get; }

    /// <summary>在线状态变化事件（任意线程触发，订阅方自行切回 UI 线程）。</summary>
    event Action? OnlineStateChanged;

    /// <summary>表面识别（识别样品表面状态；未检测到样品时结果 <see cref="VisionSurfaceResult.SampleDetected"/> 为 false）。</summary>
    Task<VisionSurfaceResult> RecognizeSurfaceAsync(CancellationToken cancellationToken = default);

    /// <summary>激发点规划（基于表面识别结果规划激发点位坐标）。</summary>
    Task<VisionSpotPlanResult> PlanSparksAsync(CancellationToken cancellationToken = default);
}
