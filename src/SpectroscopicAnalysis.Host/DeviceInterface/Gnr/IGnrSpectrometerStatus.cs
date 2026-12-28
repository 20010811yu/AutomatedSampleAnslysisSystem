namespace SpectroscopicAnalysis.Host.DeviceInterface.Gnr;

/// <summary>GNR 光谱仪在线状态翻转事件参数（IsOnline = 翻转后状态；Reason = 面向日志/展示的原因文本）。</summary>
public sealed class GnrOnlineStateChangedEventArgs : EventArgs
{
    /// <summary>构造（IsOnline = 翻转后的在线状态，Reason = 翻转原因）。</summary>
    public GnrOnlineStateChangedEventArgs(bool isOnline, string reason)
    {
        IsOnline = isOnline;
        Reason = reason;
    }

    /// <summary>翻转后的在线状态（true = 在线，false = 离线）。</summary>
    public bool IsOnline { get; }

    /// <summary>状态翻转原因（如「连续 N 次心跳失败」「收到 STATUS_REQUEST 应答」）。</summary>
    public string Reason { get; }
}

/// <summary>GNR 心跳收到应答事件参数（Response = 本次 100 命令应答，供界面刷新仪器状态展示）。</summary>
public sealed class GnrStatusReceivedEventArgs : EventArgs
{
    /// <summary>构造（Response = 本次成功收到的 100 命令应答）。</summary>
    public GnrStatusReceivedEventArgs(GnrStatusResponse response)
    {
        Response = response;
    }

    /// <summary>本次成功收到的 100 命令应答（ID_STATUS/SAMPLECODE/N_SPARK 等）。</summary>
    public GnrStatusResponse Response { get; }
}

/// <summary>
/// GNR 光谱仪在线状态视图（100 STATUS_REQUEST 心跳的产出，由 <see cref="GnrHeartbeatService"/> 维护）。
/// 消费方（主界面状态点 / 主控台三维监控 GNR 卡 / 流程编排激发等待）只读状态与订阅事件，不感知轮询与重连细节。
/// </summary>
public interface IGnrSpectrometerStatus
{
    /// <summary>当前是否在线（启动初始为离线，首次成功应答后转在线；连续失败达 HeartbeatLostThreshold 判离线；
    /// 心跳经 <see cref="IGnrHeartbeatControl"/> 手动暂停期间一律为离线，恢复后首次成功应答重新上线）。</summary>
    bool IsOnline { get; }

    /// <summary>最近一次 100 命令应答（null = 尚无成功应答；含 ID_STATUS 等仪器状态，供展示）。</summary>
    GnrStatusResponse? LastStatus { get; }

    /// <summary>在线状态翻转事件（仅翻转时触发一次；心跳后台线程触发，订阅方自行切线程）。</summary>
    event EventHandler<GnrOnlineStateChangedEventArgs>? OnlineStateChanged;

    /// <summary>每次成功收到 100 命令应答时触发（含首次；心跳后台线程触发，订阅方自行切线程）。</summary>
    event EventHandler<GnrStatusReceivedEventArgs>? StatusReceived;
}
