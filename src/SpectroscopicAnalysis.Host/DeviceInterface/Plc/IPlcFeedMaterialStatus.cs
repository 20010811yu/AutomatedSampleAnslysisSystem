namespace SpectroscopicAnalysis.Host.DeviceInterface.Plc;

/// <summary>进料位/进料带有料状态（true = 有料；由三个 MB 区 INT16 有料标志地址读到）。</summary>
/// <param name="ManualFeed">手动进料位（三维监控 M01）是否有料（PlcAddressTable.AddrFeedMaterialManual，默认 MB3016）。</param>
/// <param name="FeedBeltA">进料带A 待夹取位（三维监控 CA）是否有料（PlcAddressTable.AddrFeedMaterialBeltA，默认 MB3020）。</param>
/// <param name="FeedBeltB">进料带B 待夹取位（三维监控 CB）是否有料（PlcAddressTable.AddrFeedMaterialBeltB，默认 MB3018）。</param>
public sealed record PlcFeedMaterialState(bool ManualFeed, bool FeedBeltA, bool FeedBeltB);

/// <summary>进料有料状态事件参数（State = null 表示状态未知：未连接 / 离线 / 读取失败，消费方按无料处理）。</summary>
public sealed class PlcFeedMaterialEventArgs : EventArgs
{
    /// <summary>构造（State = 当前有料状态，null = 未知）。</summary>
    public PlcFeedMaterialEventArgs(PlcFeedMaterialState? state) => State = state;

    /// <summary>当前有料状态（null = 未知：尚未读到或读取失败 / 离线）。</summary>
    public PlcFeedMaterialState? State { get; }
}

/// <summary>
/// PLC 进料位/进料带有料标志视图（MB 区 INT16 只读轮询 + 变化检测——Modbus 无订阅机制；
/// 地址取 PlcAddressTable，读到 <see cref="PlcAddressTable.FeedMaterialPresentValue"/> = 有料）。
/// 由 <see cref="InovancePlcClient"/> 随连接自动轮询维护（连接成功后启动、断线停止、重连恢复）；
/// 消费方（机器人三维监控 VM）只读状态与订阅变化，不感知轮询与报文细节。
/// </summary>
public interface IPlcFeedMaterialStatus
{
    /// <summary>最近一次读到的有料状态（null = 未知：尚未读到或读取失败 / 离线）。</summary>
    PlcFeedMaterialState? Last { get; }

    /// <summary>有料状态变化事件（首次读到、读到值变化或转未知时触发；后台线程触发，订阅方自行经 IUiDispatcher 切线程）。</summary>
    event EventHandler<PlcFeedMaterialEventArgs>? FeedMaterialChanged;
}
