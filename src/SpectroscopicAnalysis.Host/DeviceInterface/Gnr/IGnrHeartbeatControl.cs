namespace SpectroscopicAnalysis.Host.DeviceInterface.Gnr;

/// <summary>
/// GNR 心跳手动控制接口（调试页「停止心跳 / 恢复心跳」入口，由 <see cref="GnrHeartbeatService"/> 实现，
/// 与 <see cref="IGnrSpectrometerStatus"/> 为同一单例）。暂停期间不再发送 100 命令，在线状态按离线处理
/// （流程激发环节随之暂停等待）；恢复后立即重发 100，首次成功应答重新上线。暂停状态不持久化，程序重启后恢复运行。
/// </summary>
public interface IGnrHeartbeatControl
{
    /// <summary>当前是否已手动暂停（宿主启动后默认运行）。</summary>
    bool IsPaused { get; }

    /// <summary>暂停心跳：立即取消在途 100 请求与周期休眠（调用方取消不进重试链、不报警）；已暂停时无动作。</summary>
    void Pause();

    /// <summary>恢复心跳：立即重发 100 并按周期继续轮询；未暂停时无动作。</summary>
    void Resume();
}
