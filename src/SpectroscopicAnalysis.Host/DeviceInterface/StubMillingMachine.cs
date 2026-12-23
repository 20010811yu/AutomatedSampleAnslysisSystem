namespace SpectroscopicAnalysis.Host.DeviceInterface;

/// <summary>
/// 铣床内存桩（真实铣床未接入的占位实现）：恒离线，MillAsync 记录样品编号后返回跳过——
/// 勾选了铣削的任务仍进入铣削步骤，经接口返回跳过后按预留流程直接进入视觉选点，不报警、不失败。
/// 测试可断言 <see cref="MilledSamples"/> 验证调用；真实实现落地后仅替换 DI 注册。
/// </summary>
public sealed class StubMillingMachine : IMillingMachine
{
    /// <inheritdoc />
    public bool IsConnected => false;

    /// <summary>最近下发的铣削指令样品编号（测试断言用）。</summary>
    public List<string> MilledSamples { get; } = [];

    /// <inheritdoc />
    public Task<MillingResult> MillAsync(string sampleId, CancellationToken ct)
    {
        MilledSamples.Add(sampleId);
        return Task.FromResult(MillingResult.Skip("铣床未接入，按预留流程跳过"));
    }
}
