using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// GNR 心跳控制假件：记录暂停/恢复调用次数并维护 IsPaused，供调试页「停止心跳」按钮 ViewModel 单测使用
/// （心跳状态机本身由 GnrHeartbeatServiceTests 以真实服务覆盖）。
/// </summary>
internal sealed class FakeGnrHeartbeatControl : IGnrHeartbeatControl
{
    public bool IsPaused { get; private set; }

    /// <summary>Pause 调用次数。</summary>
    public int PauseCount { get; private set; }

    /// <summary>Resume 调用次数。</summary>
    public int ResumeCount { get; private set; }

    public void Pause()
    {
        IsPaused = true;
        PauseCount++;
    }

    public void Resume()
    {
        IsPaused = false;
        ResumeCount++;
    }
}
