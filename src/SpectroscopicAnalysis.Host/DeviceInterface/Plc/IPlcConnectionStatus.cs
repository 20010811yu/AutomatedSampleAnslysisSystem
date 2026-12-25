namespace SpectroscopicAnalysis.Host.DeviceInterface.Plc;

/// <summary>PLC 在线状态翻转事件参数（IsOnline = 翻转后状态；Reason = 面向日志/展示的原因文本）。</summary>
public sealed class PlcConnectionStateChangedEventArgs : EventArgs
{
    /// <summary>构造（IsOnline = 翻转后的在线状态，Reason = 翻转原因）。</summary>
    public PlcConnectionStateChangedEventArgs(bool isOnline, string reason)
    {
        IsOnline = isOnline;
        Reason = reason;
    }

    /// <summary>翻转后的在线状态（true = 在线，false = 离线）。</summary>
    public bool IsOnline { get; }

    /// <summary>状态翻转原因（如「Modbus TCP 连接成功」「心跳连续写失败达阈值」「通信异常待重连」）。</summary>
    public string Reason { get; }
}

/// <summary>
/// PLC 在线状态视图（Modbus TCP 连接 + 心跳的产出，由 <see cref="InovancePlcClient"/> 维护）。
/// 消费方（主界面状态点）只读状态与订阅翻转，不感知轮询与重连细节。
/// </summary>
public interface IPlcConnectionStatus
{
    /// <summary>当前是否在线（启动初始为离线；Modbus TCP 连接成功转在线，心跳连续写失败达阈值或通信异常判离线）。</summary>
    bool IsOnline { get; }

    /// <summary>在线状态翻转事件（仅翻转时触发一次；后台线程触发，订阅方自行切线程）。</summary>
    event EventHandler<PlcConnectionStateChangedEventArgs>? ConnectionStateChanged;
}
