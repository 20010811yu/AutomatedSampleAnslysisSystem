using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.DeviceInterface.Gnr;

/// <summary>
/// GNR 连接集中配置（AGENTS 规则 5：超时与重试上限值取集中配置）。
/// appsettings.json "Gnr" 节绑定（Bind + 单例 POCO，与 PlcConnectionOptions 同模式）。
/// </summary>
public sealed class GnrConnectionOptions
{
    /// <summary>GNR OES 软件（TCP 服务器）地址。</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>GNR OES 监听端口（默认值占位，待现场确认）。</summary>
    public int Port { get; set; } = 9000;

    /// <summary>建立 TCP 连接超时（毫秒）。</summary>
    public int ConnectTimeoutMs { get; set; } = 3_000;

    /// <summary>单次命令请求-响应超时（毫秒；激发耗时的等待由调用方轮询 100 命令完成，不走本超时）。</summary>
    public int ReadWriteTimeoutMs { get; set; } = 5_000;

    /// <summary>通信失败重试上限（耗尽走报警链路，不自动无限重试）。</summary>
    public int RetryCount { get; set; } = 3;

    /// <summary>连接中断后重连间隔（毫秒）。</summary>
    public int ReconnectIntervalMs { get; set; } = 5_000;

    /// <summary>状态轮询（100 命令心跳）周期（毫秒；协议建议固定周期轮询）。</summary>
    public int PollIntervalMs { get; set; } = 1_000;

    /// <summary>心跳连续失败次数阈值（全局心跳 100 命令连续失败达本次数判定光谱仪离线，成功一次即恢复在线）。</summary>
    public int HeartbeatLostThreshold { get; set; } = 3;

    /// <summary>
    /// 启动时快速失败校验：端口/超时/重试越界抛 <see cref="InvalidOperationException"/>
    /// （携带错误码 <see cref="ErrorCodes.GnrConnectionConfigInvalid"/>，"Gnr" 前缀标明配置节上下文）。
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
            Throw("Host 不能为空");
        if (Port is < 1 or > 65535)
            Throw($"Port 越界（{Port}，须 1–65535）");
        if (ConnectTimeoutMs <= 0)
            Throw($"ConnectTimeoutMs 须 >0（当前 {ConnectTimeoutMs}）");
        if (ReadWriteTimeoutMs <= 0)
            Throw($"ReadWriteTimeoutMs 须 >0（当前 {ReadWriteTimeoutMs}）");
        if (RetryCount < 1)
            Throw($"RetryCount 须 ≥1（当前 {RetryCount}）");
        if (ReconnectIntervalMs <= 0)
            Throw($"ReconnectIntervalMs 须 >0（当前 {ReconnectIntervalMs}）");
        if (PollIntervalMs <= 0)
            Throw($"PollIntervalMs 须 >0（当前 {PollIntervalMs}）");
        if (HeartbeatLostThreshold < 1)
            Throw($"HeartbeatLostThreshold 须 ≥1（当前 {HeartbeatLostThreshold}）");

        void Throw(string detail) =>
            throw new InvalidOperationException(
                $"[{ErrorCodes.GnrConnectionConfigInvalid}] GNR 连接配置非法：{detail}（appsettings.json \"Gnr\" 节）");
    }
}
