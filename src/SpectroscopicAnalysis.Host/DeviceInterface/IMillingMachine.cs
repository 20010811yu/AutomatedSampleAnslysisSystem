namespace SpectroscopicAnalysis.Host.DeviceInterface;

/// <summary>
/// 铣床通信抽象（任务清单 §二.3：本次未配铣床，软件预留该流程——人工上样后直接进视觉，其余流程不变）。
/// 当前实现为 <see cref="StubMillingMachine"/>；真实铣床接入后仅替换 DI 注册（App.xaml.cs），Workflow 零改动。
/// </summary>
public interface IMillingMachine
{
    /// <summary>铣床连接状态（未接入的 Stub 恒为 false）。</summary>
    bool IsConnected { get; }

    /// <summary>下发铣削指令（制样任务协调）。结果经 <see cref="MillingResult"/> 返回：跳过不视为失败。</summary>
    Task<MillingResult> MillAsync(string sampleId, CancellationToken ct);
}

/// <summary>铣削结果（Completed 与 Skipped 互斥：未接入跳过时 Completed=false、Skipped=true）。</summary>
/// <param name="Completed">是否完成铣削。</param>
/// <param name="Skipped">是否跳过（铣床未接入等预留场景，流程继续不失败）。</param>
/// <param name="Detail">结果描述（留痕用）。</param>
public sealed record MillingResult(bool Completed, bool Skipped, string Detail)
{
    /// <summary>跳过结果（设备未接入/预留）。</summary>
    public static MillingResult Skip(string detail) => new(Completed: false, Skipped: true, detail);

    /// <summary>完成结果。</summary>
    public static MillingResult Done(string detail) => new(Completed: true, Skipped: false, detail);
}
