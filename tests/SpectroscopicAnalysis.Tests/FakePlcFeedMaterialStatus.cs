using SpectroscopicAnalysis.Host.DeviceInterface.Plc;

namespace SpectroscopicAnalysis.Tests;

/// <summary>PLC 进料位/进料带有料标志假件：测试经 <see cref="Publish"/> 手动广播状态（同步触发订阅方），
/// 记录最后一次广播值；线程安全（PLC 事件在后台线程触发，测试线程订阅）。</summary>
internal sealed class FakePlcFeedMaterialStatus : IPlcFeedMaterialStatus
{
    private readonly object _gate = new();
    private PlcFeedMaterialState? _last;

    /// <inheritdoc />
    public PlcFeedMaterialState? Last
    {
        get
        {
            lock (_gate)
            {
                return _last;
            }
        }
    }

    /// <inheritdoc />
    public event EventHandler<PlcFeedMaterialEventArgs>? FeedMaterialChanged;

    /// <summary>广播一次进料有料状态（null = 未知）：更新 Last 并触发事件。</summary>
    public void Publish(PlcFeedMaterialState? state)
    {
        lock (_gate)
        {
            _last = state;
        }

        FeedMaterialChanged?.Invoke(this, new PlcFeedMaterialEventArgs(state));
    }
}
