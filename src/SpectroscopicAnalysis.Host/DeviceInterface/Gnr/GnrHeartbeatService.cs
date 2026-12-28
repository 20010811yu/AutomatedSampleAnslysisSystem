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
///   （主界面状态点 / 主控台三维监控 GNR 卡 / WorkflowOrchestrator 激发等待消费）；
/// - 支持手动暂停/恢复（调试页按钮经 <see cref="IGnrHeartbeatControl"/>）：暂停立即取消在途 100 请求与周期休眠
///   （调用方取消不进重试链、不报警），在线状态翻转为离线（原因「心跳已手动暂停」，激发等待随之暂停）；
///   恢复后立即重发 100，首次成功应答重新上线。
/// </summary>
public sealed class GnrHeartbeatService : BackgroundService, IGnrSpectrometerStatus, IGnrHeartbeatControl
{
    /// <summary>手动暂停导致的离线原因（事件 Reason 与日志共用）。</summary>
    private const string PausedReason = "心跳已手动暂停";

    private readonly IGnrOesClient _client;
    private readonly GnrConnectionOptions _options;
    private readonly ISystemLogCollector _systemLog;

    /// <summary>段令牌同步根：<see cref="_segmentCts"/> 的取消（UI 线程 Pause/Resume）与重建（心跳线程）互斥，
    /// 避免对已释放的令牌源调用 Cancel。</summary>
    private readonly object _segmentSync = new();

    /// <summary>是否已手动暂停（Pause 置位 / Resume 复位；volatile：UI 线程写、心跳线程读）。</summary>
    private volatile bool _paused;

    /// <summary>
    /// 当前段令牌源（链接宿主停机令牌）：暂停/恢复时取消以唤醒心跳线程——打断在途 100 请求与周期休眠；
    /// 心跳线程观察到取消后重建。读写均在 <see cref="_segmentSync"/> 内。
    /// </summary>
    private CancellationTokenSource? _segmentCts;

    /// <summary>连续失败计数（成功清零；仅心跳循环线程读写）。</summary>
    private int _consecutiveFailures;

    /// <summary>当前在线状态（启动初始离线；volatile：心跳线程写、UI/编排线程读；手动暂停期间为离线）。</summary>
    private volatile bool _online;

    /// <inheritdoc />
    public bool IsOnline => _online;

    /// <inheritdoc />
    public GnrStatusResponse? LastStatus { get; private set; }

    /// <inheritdoc />
    public event EventHandler<GnrOnlineStateChangedEventArgs>? OnlineStateChanged;

    /// <inheritdoc />
    public event EventHandler<GnrStatusReceivedEventArgs>? StatusReceived;

    /// <inheritdoc />
    public bool IsPaused => _paused;

    /// <summary>构造（DI 单例；随宿主启动为托管服务）。</summary>
    public GnrHeartbeatService(IGnrOesClient client, GnrConnectionOptions options, ISystemLogCollector systemLog)
    {
        _client = client;
        _options = options;
        _systemLog = systemLog;
    }

    /// <inheritdoc />
    public void Pause() => SetPaused(true);

    /// <inheritdoc />
    public void Resume() => SetPaused(false);

    /// <summary>
    /// 暂停/恢复公共实现：翻转标志并取消当前段令牌（同步根内，与心跳线程重建段令牌互斥）。
    /// 令牌上注册的回调只做唤醒/中止等待，不会阻塞调用方（UI 线程）。
    /// </summary>
    private void SetPaused(bool paused)
    {
        lock (_segmentSync)
        {
            if (_paused == paused)
            {
                return;
            }

            _paused = paused;
            _segmentCts?.Cancel();
        }

        _systemLog.Log("光谱仪", paused
            ? "GNR 心跳已暂停（手动停止）：不再发送 100 命令，恢复前光谱仪按离线处理"
            : "GNR 心跳已恢复：立即重发 100 命令并按周期继续轮询");
    }

    /// <summary>
    /// 心跳主循环：段令牌续期 → 暂停闸门 → 周期发送 100 命令 → 按结果维护在线状态 → 周期间隔休眠。
    /// 在途请求与休眠均以段令牌控制：宿主停机与手动暂停都能立即打断。
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _systemLog.Log("光谱仪",
            $"GNR 心跳启动（{_options.Host}:{_options.Port}，周期 {_options.PollIntervalMs}ms，连续 {_options.HeartbeatLostThreshold} 次失败判离线）");
        while (!stoppingToken.IsCancellationRequested)
        {
            var segmentToken = RenewSegmentToken(stoppingToken);

            // ① 暂停闸门：已手动暂停则不再发 100——在线翻转为离线，等待恢复（停机令牌可打断）
            if (_paused)
            {
                OnPaused();
                try
                {
                    await WaitForResumeOrStopAsync(segmentToken, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    if (stoppingToken.IsCancellationRequested)
                    {
                        break;   // 宿主停机：正常退出路径
                    }

                    // Resume 取消了本段令牌（或本段令牌是被暂停取消的旧令牌）：回到循环头按当前状态继续
                }

                continue;
            }

            try
            {
                var response = await _client.GetStatusAsync(segmentToken);
                if (_paused)
                {
                    // 暂停在请求在途期间下达而应答先一步到达：丢弃本次应答（保持离线），交给暂停闸门
                    continue;
                }

                OnHeartbeatSuccess(response);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;   // 宿主停机：正常退出路径
            }
            catch (OperationCanceledException) when (segmentToken.IsCancellationRequested)
            {
                continue;   // 手动暂停打断在途请求：不计失败、不报警，进入暂停闸门
            }
            catch (Exception ex)
            {
                // 失败经 GnrOesClient 内部重试后仍异常：计入连续失败（报警已在客户端内部进 4010/4011 错误链）
                OnHeartbeatFailure(ex);
            }

            try
            {
                await Task.Delay(_options.PollIntervalMs, segmentToken);
            }
            catch (OperationCanceledException)
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    break;   // 宿主停机：正常退出路径
                }

                // 手动暂停打断周期休眠：进入暂停闸门
            }
        }

        _systemLog.Log("光谱仪", "GNR 心跳停止");
    }

    /// <summary>
    /// 取当前段令牌；上一段已被暂停/恢复取消（或首次进入）时重建并链接宿主停机令牌。
    /// 旧段令牌到此处已无在途使用（其注册随在途调用退出而释放，且仅心跳线程使用），可安全释放。
    /// </summary>
    private CancellationToken RenewSegmentToken(CancellationToken stoppingToken)
    {
        lock (_segmentSync)
        {
            var segment = _segmentCts;
            if (segment is null || segment.IsCancellationRequested)
            {
                segment?.Dispose();
                segment = _segmentCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            }

            return segment.Token;
        }
    }

    /// <summary>暂停闸门等待：直到 Resume 取消当前段令牌或宿主停机——两者均以 OperationCanceledException 结束，由调用方按停机令牌区分。</summary>
    private static async Task WaitForResumeOrStopAsync(CancellationToken segmentToken, CancellationToken stoppingToken)
    {
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(segmentToken, stoppingToken);
        await Task.Delay(Timeout.Infinite, waitCts.Token);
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

    /// <summary>进入暂停（心跳线程，闸门内调用；幂等）：在线则翻转为离线并留痕广播——暂停期间不再探测，
    /// 在线状态不可知，一律按离线处理（流程激发等待随之暂停；恢复后首次成功应答重新上线）。</summary>
    private void OnPaused()
    {
        if (!_online)
        {
            return;
        }

        _online = false;
        _systemLog.Log("光谱仪", $"GNR 光谱仪离线：{PausedReason}（激发环节将等待心跳恢复）", "Warning");
        OnlineStateChanged?.Invoke(this, new GnrOnlineStateChangedEventArgs(false, PausedReason));
    }
}
