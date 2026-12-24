using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// GNR 在线状态假件：IsOnline 可测试中途切换并广播翻转事件，PublishStatus 模拟心跳逐次应答
/// （编排器激发等待 / 主界面状态点 / 主控台三维监控 GNR 卡联动用例共用）。
/// </summary>
internal sealed class FakeGnrSpectrometerStatus : IGnrSpectrometerStatus
{
    private GnrStatusResponse? _lastStatus;

    public bool IsOnline { get; set; }

    public GnrStatusResponse? LastStatus => _lastStatus;

    public event EventHandler<GnrOnlineStateChangedEventArgs>? OnlineStateChanged;

    public event EventHandler<GnrStatusReceivedEventArgs>? StatusReceived;

    /// <summary>测试辅助：切换在线状态并广播翻转事件（模拟心跳状态翻转）。</summary>
    public void SetOnline(bool online)
    {
        IsOnline = online;
        OnlineStateChanged?.Invoke(this, new GnrOnlineStateChangedEventArgs(online, online ? "测试上线" : "测试离线"));
    }

    /// <summary>测试辅助：模拟心跳收到一次 100 应答（更新 LastStatus 并广播 StatusReceived）。</summary>
    public void PublishStatus(GnrStatusResponse response)
    {
        _lastStatus = response;
        StatusReceived?.Invoke(this, new GnrStatusReceivedEventArgs(response));
    }
}

/// <summary>
/// 脚本化 GNR 协议客户端假件：按脚本依次返回 100 应答或异常（脚本耗尽后返回默认成功应答），
/// 不建 TCP 连接，供心跳服务状态机确定性用例使用。
/// </summary>
internal sealed class ScriptedGnrOesClient : IGnrOesClient
{
    /// <summary>脚本队列：元素为 GnrStatusResponse（该次成功应答）或 Exception（该次调用抛出）。</summary>
    public Queue<object> Script { get; } = new();

    /// <summary>
    /// 脚本耗尽后的调用挂起闸门（非 null 时生效）：测试在停机前冻结状态，消除「停机瞬间额外默认应答」竞态——
    /// 停机令牌经注册自动放行并以取消退出，不产生额外应答/事件；null 时直接返回默认成功应答。
    /// </summary>
    public TaskCompletionSource<bool>? ExhaustedGate { get; set; }

    /// <summary>GetStatusAsync 调用次数。</summary>
    public int CallCount { get; private set; }

    public bool IsConnected => true;

    public Task ConnectAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<GnrStatusResponse> GetStatusAsync(CancellationToken ct)
    {
        CallCount++;
        if (Script.Count > 0)
        {
            return Script.Dequeue() switch
            {
                Exception error => Task.FromException<GnrStatusResponse>(error),
                GnrStatusResponse response => Task.FromResult(response),
                _ => DefaultResponse(),
            };
        }

        return ExhaustedGate is null ? DefaultResponse() : AwaitGate(ExhaustedGate, ct);
    }

    /// <summary>挂起至停机令牌取消（测试断言期间不产生任何默认应答/事件），以取消退出。</summary>
    private static async Task<GnrStatusResponse> AwaitGate(TaskCompletionSource<bool> gate, CancellationToken ct)
    {
        using var registration = ct.Register(() => gate.TrySetResult(true));
        await gate.Task;
        throw new OperationCanceledException(ct);
    }

    private static Task<GnrStatusResponse> DefaultResponse() => Task.FromResult(new GnrStatusResponse
    {
        Status = GnrInstrumentStatus.ReadyNewCycle,
        ErrorInfo = GnrSparkErrorInfo.NoError,
    });

    public Task<GnrCycleStartResponseMessage> StartCycleAsync(GnrCycleStartRequest request, CancellationToken ct) =>
        throw new NotSupportedException("心跳用例不涉及 110 命令");

    public Task<GnrSamplePositionedResponse> NotifySamplePositionedAsync(GnrSamplePositionedRequest request, CancellationToken ct) =>
        throw new NotSupportedException("心跳用例不涉及 120 命令");

    public Task<GnrHomeResponseMessage> HomeAsync(CancellationToken ct) =>
        throw new NotSupportedException("心跳用例不涉及 140 命令");

    public Task<GnrMethodInfoResponse> GetMethodInfoAsync(CancellationToken ct) =>
        throw new NotSupportedException("心跳用例不涉及 150 命令");

    public Task<GnrAnalysisDataResponse> GetAnalysisResultAsync(string sampleCode, CancellationToken ct) =>
        throw new NotSupportedException("心跳用例不涉及 160 命令");

    public Task<GnrStdDataResponse> GetStdResultAsync(string sampleCode, CancellationToken ct) =>
        throw new NotSupportedException("心跳用例不涉及 161 命令");

    public void Dispose()
    {
    }
}

/// <summary>
/// GNR 心跳服务用例：脚本化应答序列驱动状态机——首答转在线、连续失败达阈值离线、
/// 成功一次恢复在线、未达阈值不误报（轮询周期 10ms 快拍）。
/// </summary>
public sealed class GnrHeartbeatServiceTests
{
    private static GnrConnectionOptions FastOptions(int threshold) => new()
    {
        PollIntervalMs = 10,
        HeartbeatLostThreshold = threshold,
    };

    /// <summary>轮询等待条件成立（10ms 快拍下应远快于超时；超时未成立由后续断言暴露）。</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task 首次成功应答后转在线_仅一次翻转事件()
    {
        var client = new ScriptedGnrOesClient();
        client.Script.Enqueue(new GnrStatusResponse { Status = GnrInstrumentStatus.ReadyNewCycle });   // ① 首次成功应答
        client.ExhaustedGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new GnrHeartbeatService(client, FastOptions(threshold: 3), new SystemLogCollector());
        var transitions = new List<bool>();
        service.OnlineStateChanged += (_, e) => transitions.Add(e.IsOnline);
        using var cts = new CancellationTokenSource();

        await service.StartAsync(cts.Token);
        await WaitUntilAsync(() => service.IsOnline);
        await service.StopAsync(cts.Token);

        Assert.True(service.IsOnline);
        Assert.NotNull(service.LastStatus);
        Assert.Single(transitions);          // 启动初始离线 → 首次成功应答上线，仅此一次翻转
        Assert.True(transitions[0]);
    }

    [Fact]
    public async Task 连续失败达阈值判离线_成功应答后恢复在线()
    {
        var client = new ScriptedGnrOesClient();
        client.Script.Enqueue(new GnrStatusResponse { Status = GnrInstrumentStatus.ReadyNewCycle });   // ① 在线
        client.Script.Enqueue(new InvalidOperationException("[4011] 模拟心跳失败"));                    // ② 失败 1
        client.Script.Enqueue(new InvalidOperationException("[4011] 模拟心跳失败"));                    // ③ 失败 2
        client.Script.Enqueue(new InvalidOperationException("[4011] 模拟心跳失败"));                    // ④ 失败 3 → 离线
        client.Script.Enqueue(new GnrStatusResponse { Status = GnrInstrumentStatus.Processing });      // ⑤ 恢复
        client.ExhaustedGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new GnrHeartbeatService(client, FastOptions(threshold: 3), new SystemLogCollector());
        var transitions = new List<bool>();
        service.OnlineStateChanged += (_, e) => transitions.Add(e.IsOnline);
        var received = new List<GnrStatusResponse>();
        service.StatusReceived += (_, e) => received.Add(e.Response);
        using var cts = new CancellationTokenSource();

        await service.StartAsync(cts.Token);
        await WaitUntilAsync(() => client.CallCount >= 5);
        await service.StopAsync(cts.Token);

        Assert.True(service.IsOnline);   // 最终恢复在线
        Assert.Equal(new[] { true, false, true }, transitions);   // 上线 / 离线 / 恢复各翻转一次
        // 恢复应答经 StatusReceived 留痕（LastStatus 可能被停机前的后续默认应答覆盖，不作断言）
        Assert.Contains(received, r => r.Status == GnrInstrumentStatus.Processing);
        Assert.NotNull(service.LastStatus);
    }

    [Fact]
    public async Task 连续失败未达阈值_保持在线不误报()
    {
        var client = new ScriptedGnrOesClient();
        client.Script.Enqueue(new GnrStatusResponse { Status = GnrInstrumentStatus.ReadyNewCycle });   // ① 在线
        client.Script.Enqueue(new InvalidOperationException("[4011] 偶发失败"));                       // ② 失败 1
        client.Script.Enqueue(new InvalidOperationException("[4011] 偶发失败"));                       // ③ 失败 2（未达阈值 3）
        client.Script.Enqueue(new GnrStatusResponse { Status = GnrInstrumentStatus.ReadyNewCycle });   // ④ 成功清零
        client.ExhaustedGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new GnrHeartbeatService(client, FastOptions(threshold: 3), new SystemLogCollector());
        var transitions = new List<bool>();
        service.OnlineStateChanged += (_, e) => transitions.Add(e.IsOnline);
        using var cts = new CancellationTokenSource();

        await service.StartAsync(cts.Token);
        await WaitUntilAsync(() => client.CallCount >= 4);
        await service.StopAsync(cts.Token);

        Assert.True(service.IsOnline);
        Assert.Single(transitions);          // 仅上线一次，偶发失败未达阈值不误报离线
        Assert.True(transitions[0]);
    }

    [Fact]
    public async Task 每次成功应答触发StatusReceived_失败不触发()
    {
        var client = new ScriptedGnrOesClient();
        client.Script.Enqueue(new GnrStatusResponse { Status = GnrInstrumentStatus.ReadyNewCycle });   // ① 成功
        client.Script.Enqueue(new InvalidOperationException("[4011] 模拟失败"));                        // ② 失败
        client.Script.Enqueue(new GnrStatusResponse { Status = GnrInstrumentStatus.Processing });      // ③ 成功
        client.ExhaustedGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new GnrHeartbeatService(client, FastOptions(threshold: 3), new SystemLogCollector());
        var received = new List<GnrStatusResponse>();
        service.StatusReceived += (_, e) => received.Add(e.Response);
        using var cts = new CancellationTokenSource();

        await service.StartAsync(cts.Token);
        await WaitUntilAsync(() => client.CallCount >= 3);
        await service.StopAsync(cts.Token);

        Assert.Equal(2, received.Count);     // 仅两次成功应答触发（失败不触发；闸门冻结停机前状态）
        Assert.Equal(GnrInstrumentStatus.ReadyNewCycle, received[0].Status);
        Assert.Equal(GnrInstrumentStatus.Processing, received[1].Status);
    }
}
