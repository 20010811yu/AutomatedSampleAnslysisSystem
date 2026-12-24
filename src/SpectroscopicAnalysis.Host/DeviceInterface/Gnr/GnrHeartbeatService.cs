using Microsoft.Extensions.Hosting;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.DeviceInterface.Gnr;

/// <summary>
/// GNR 光谱仪全局心跳服务（100 STATUS_REQUEST 固定周期轮询，作为上位机 ↔ GNR 通信心跳与在线状态检测）。
/// - 周期取 <see cref="GnrConnectionOptions.PollIntervalMs"/>（协议 v1.3：100 命令固定周期轮询，兼作通信心跳；
///   替代原先仅调试页手动轮询的在线检测方案）；
/// - 收到合法应答（<see cref="IGnrOesClient.GetStatusAsync"/> 不抛异常）= 在线；连续失败达
///   <see cref="GnrConnectionOptions.HeartbeatLostThreshold"/> 判离线，成功一次即恢复；
/// - 报警不在此重复采集：单次失败已由 <see cref="GnrOesClient"/> 内部重试耗尽后走 4010/4011 错误链；
/// - 状态翻转写全流程日志并触发 <see cref="IGnrSpectrometerStatus.OnlineStateChanged"/>，
///   每次成功应答触发 <see cref="IGnrSpectrometerStatus.StatusReceived"/>
///   （主界面状态点 / 主控台三维监控 GNR 卡 / WorkflowOrchestrator 激发等待消费）。
/// </summary>
public sealed class GnrHeartbeatService : BackgroundService, IGnrSpectrometerStatus
{
    private readonly IGnrOesClient _client;
    private readonly GnrConnectionOptions _options;
    private readonly ISystemLogCollector _systemLog;

    /// <summary>连续失败计数（成功清零；仅心跳循环线程读写）。</summary>
    private int _consecutiveFailures;

    /// <summary>当前在线状态（启动初始离线；volatile：心跳线程写、UI/编排线程读）。</summary>
    private volatile bool _online;

    /// <inheritdoc />
    public bool IsOnline => _online;

    /// <inheritdoc />
    public GnrStatusResponse? LastStatus { get; private set; }

    /// <inheritdoc />
    public event EventHandler<GnrOnlineStateChangedEventArgs>? OnlineStateChanged;

    /// <inheritdoc />
    public event EventHandler<GnrStatusReceivedEventArgs>? StatusReceived;

    /// <summary>构造（DI 单例；随宿主启动为托管服务）。</summary>
    public GnrHeartbeatService(IGnrOesClient client, GnrConnectionOptions options, ISystemLogCollector systemLog)
    {
        _client = client;
        _options = options;
        _systemLog = systemLog;
    }

    /// <summary>心跳主循环：周期发送 100 命令 → 按结果维护在线状态 → 周期间隔休眠（停机令牌可打断）。</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _systemLog.Log("光谱仪",
            $"GNR 心跳启动（{_options.Host}:{_options.Port}，周期 {_options.PollIntervalMs}ms，连续 {_options.HeartbeatLostThreshold} 次失败判离线）");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var response = await _client.GetStatusAsync(stoppingToken);
                OnHeartbeatSuccess(response);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;   // 宿主停机：正常退出路径
            }
            catch (Exception ex)
            {
                // 失败经 GnrOesClient 内部重试后仍异常：计入连续失败（报警已在客户端内部进 4010/4011 错误链）
                OnHeartbeatFailure(ex);
            }

            try
            {
                await Task.Delay(_options.PollIntervalMs, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        _systemLog.Log("光谱仪", "GNR 心跳停止");
    }

    /// <summary>心跳成功：失败计数清零；每次应答广播 StatusReceived（界面仪器状态展示刷新）；
    /// 由离线转在线时留痕并广播 OnlineStateChanged（启动后首次成功即上线）。</summary>
    private void OnHeartbeatSuccess(GnrStatusResponse response)
    {
        _consecutiveFailures = 0;
        LastStatus = response;
        StatusReceived?.Invoke(this, new GnrStatusReceivedEventArgs(response));
        if (!_online)
        {
            _online = true;
            var reason = $"收到 STATUS_REQUEST 应答（仪器状态 {(int)response.Status}）";
            _systemLog.Log("光谱仪", $"GNR 光谱仪上线：{reason}");
            OnlineStateChanged?.Invoke(this, new GnrOnlineStateChangedEventArgs(true, reason));
        }
    }

    /// <summary>心跳失败：连续计数；达阈值由在线转离线时留痕并广播（同一中断期只翻转一次）。</summary>
    private void OnHeartbeatFailure(Exception ex)
    {
        _consecutiveFailures++;
        if (_online && _consecutiveFailures >= _options.HeartbeatLostThreshold)
        {
            _online = false;
            var reason = $"连续 {_consecutiveFailures} 次心跳失败：{ex.Message}";
            _systemLog.Log("光谱仪", $"GNR 光谱仪离线：{reason}", "Warning");
            OnlineStateChanged?.Invoke(this, new GnrOnlineStateChangedEventArgs(false, reason));
        }
    }
}
