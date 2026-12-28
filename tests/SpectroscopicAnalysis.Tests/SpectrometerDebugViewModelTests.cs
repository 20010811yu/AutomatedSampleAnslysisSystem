using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 调试页·光谱仪调试面板 ViewModel 用例：配置快照填充/保存往返/校验异常红字/测试连接入参/
/// 协议命令调用与响应 JSON 展示/方法下拉回填/轮询开关启停/全局心跳停止与恢复开关。
/// </summary>
public sealed class SpectrometerDebugViewModelTests
{
    private static SpectrometerDebugViewModel Create(FakeGnrOesClient? client = null,
        FakeDeviceSettingsService? settings = null, FakeConnectionTester? tester = null,
        GnrConnectionOptions? options = null, FakeGnrHeartbeatControl? heartbeat = null)
    {
        return new SpectrometerDebugViewModel(
            client ?? new FakeGnrOesClient(),
            settings ?? new FakeDeviceSettingsService(),
            tester ?? new FakeConnectionTester(),
            options ?? new GnrConnectionOptions(),
            new FakeUiDispatcher(),
            heartbeat ?? new FakeGnrHeartbeatControl());
    }

    [Fact]
    public void 构造后_配置表单填充设置服务快照值()
    {
        var settings = new FakeDeviceSettingsService();
        var vm = Create(settings: settings);

        Assert.Equal(settings.GetGnrOptions().Host, vm.GnrHost);
        Assert.Equal(settings.GetGnrOptions().Port, vm.GnrPort);
        Assert.Equal(settings.GetGnrOptions().PollIntervalMs, vm.GnrPollIntervalMs);
        Assert.False(vm.IsPolling);
        Assert.Null(vm.LastError);
    }

    [Fact]
    public async Task 保存配置_经设置服务写回并刷新表单()
    {
        var settings = new FakeDeviceSettingsService();
        var vm = Create(settings: settings);
        vm.GnrHost = "10.1.1.50";
        vm.GnrPort = 9500;

        await vm.SaveGnrCommand.ExecuteAsync(null);

        Assert.NotNull(settings.LastSavedGnr);
        Assert.Equal("10.1.1.50", settings.LastSavedGnr.Host);
        Assert.Equal(9500, settings.LastSavedGnr.Port);
        Assert.NotNull(vm.GnrSaveStatus);
        Assert.Null(vm.LastError);
    }

    [Fact]
    public async Task 保存配置_校验失败_红字提示且不落盘()
    {
        var settings = new FakeDeviceSettingsService
        {
            // 模拟真实服务校验失败抛错误码异常（校验在服务内完成，Fake 注入异常走同一红字路径）
            SaveError = () => new InvalidOperationException("[4014] GNR 连接配置非法"),
        };
        var vm = Create(settings: settings);
        vm.GnrPort = 0; // 越界值（真实服务会校验拦截）

        await vm.SaveGnrCommand.ExecuteAsync(null);

        Assert.Null(settings.LastSavedGnr);
        Assert.NotNull(vm.LastError);
        Assert.Contains("4014", vm.LastError);
    }

    [Fact]
    public async Task 测试连接_经连接测试器并回显结果()
    {
        var tester = new FakeConnectionTester { Result = new ConnectionTestResult(true, "连接成功", 5) };
        var vm = Create(tester: tester);
        vm.GnrHost = "192.168.1.9";
        vm.GnrPort = 9001;

        await vm.TestGnrConnectionCommand.ExecuteAsync(null);

        Assert.Equal(("192.168.1.9", 9001, vm.GnrConnectTimeoutMs), tester.LastCall);
        Assert.Contains("连接成功", vm.GnrTestStatus);
        Assert.Null(vm.LastError);
    }

    [Fact]
    public async Task 状态查询_更新状态区与响应JSON()
    {
        var client = new FakeGnrOesClient
        {
            StatusResponse = new GnrStatusResponse
            {
                SampleCode = "P001",
                Status = GnrInstrumentStatus.Processing,
                CycleType = GnrCycleType.Analysis,
                ErrorInfo = GnrSparkErrorInfo.NoError,
                SparkCount = 2,
                TotalSparks = 3,
                SampleIndex = 1,
                TotalSamples = 1,
            },
        };
        var vm = Create(client: client);

        await vm.QueryStatusCommand.ExecuteAsync(null);

        Assert.Equal(1, client.CallCounts[100]);
        Assert.Equal("处理中（火花激发）", vm.InstrumentStatusText);
        Assert.Equal("分析", vm.CycleTypeText);
        Assert.Equal("P001", vm.CurrentSampleCode);
        Assert.Equal("2/3", vm.SparkProgressText);
        Assert.Contains("\"SAMPLECODE\":\"P001\"", vm.LastResponseJson);
        Assert.Null(vm.LastError);
    }

    [Fact]
    public async Task 状态查询_异常写红字LastError()
    {
        var client = new FakeGnrOesClient { ErrorToThrow = new InvalidOperationException("[4011] 超时") };
        var vm = Create(client: client);

        await vm.QueryStatusCommand.ExecuteAsync(null);

        Assert.NotNull(vm.LastError);
        Assert.Contains("4011", vm.LastError);
    }

    [Fact]
    public async Task 启动流程_入参透传客户端且响应写JSON()
    {
        var client = new FakeGnrOesClient();
        var vm = Create(client: client);
        vm.SampleCode = "P20261118001";
        vm.MethodId = 335;
        vm.OffsetTypeId = 1;
        vm.SelectedCycleType = GnrCycleType.Analysis;

        await vm.StartCycleCommand.ExecuteAsync(null);

        var sent = client.LastCycleStart;
        Assert.NotNull(sent);
        Assert.Equal("P20261118001", sent.SampleCode);
        Assert.Equal(335, sent.MethodId);
        Assert.Equal(GnrCycleType.Analysis, sent.CycleType);
        Assert.Contains("\"TOT_SPARKS\":3", vm.LastResponseJson);
        Assert.Null(vm.LastError);
    }

    [Fact]
    public async Task 样品就位_入参透传客户端()
    {
        var client = new FakeGnrOesClient();
        var vm = Create(client: client);
        vm.SampleCode = "P001";
        vm.SparkIndex = 2;

        await vm.NotifyPositionedCommand.ExecuteAsync(null);

        var sent = client.LastPositioned;
        Assert.NotNull(sent);
        Assert.Equal("P001", sent.SampleCode);
        Assert.Equal(2, sent.SparkIndex);
        Assert.Contains("\"RESPONSE\":1", vm.LastResponseJson);
    }

    [Fact]
    public async Task 方法信息_填充方法下拉并快捷回填110入参()
    {
        var client = new FakeGnrOesClient();
        var vm = Create(client: client);

        await vm.GetMethodInfoCommand.ExecuteAsync(null);

        Assert.Equal(1, client.CallCounts[150]);
        var option = Assert.Single(vm.MethodOptions);
        Assert.Equal(349, option.MethodId);
        Assert.Equal(895, option.OffsetTypeId);
        // 选中下拉项即回填入参
        vm.SelectedMethod = option;
        Assert.Equal(349, vm.MethodId);
        Assert.Equal(895, vm.OffsetTypeId);
        Assert.Contains("\"MethodID\":349", vm.LastResponseJson);
    }

    [Fact]
    public async Task 取分析数据_样品代码透传客户端()
    {
        var client = new FakeGnrOesClient();
        var vm = Create(client: client);
        vm.SampleCode = "P001";

        await vm.GetAnalysisDataCommand.ExecuteAsync(null);
        await vm.GetStdDataCommand.ExecuteAsync(null);

        Assert.Equal(1, client.CallCounts[160]);
        Assert.Equal(1, client.CallCounts[161]);
        Assert.Equal("P001", client.LastResultSampleCode);
        Assert.Contains("\"METHOD_ID\":349", vm.LastResponseJson);
        Assert.Null(vm.LastError);
    }

    [Fact]
    public async Task 标准化流程_全时序自动执行并取161()
    {
        var client = new FakeGnrOesClient
        {
            CycleStartResponse = new GnrCycleStartResponseMessage
            {
                Response = GnrCycleStartResponse.Ok,
                TotalSparks = 1,
            },
        };
        // 状态脚本：初始就绪(4) → 等待放置(2) → 激发中(3) → 激发完成回到等待放置且计数=1
        client.EnqueueStatus(GnrInstrumentStatus.ReadyNewCycle);
        client.EnqueueStatus(GnrInstrumentStatus.ReadyWaitingSample);
        client.EnqueueStatus(GnrInstrumentStatus.Processing);
        client.EnqueueStatus(GnrInstrumentStatus.ReadyWaitingSample, sparkCount: 1);
        var options = new GnrConnectionOptions { PollIntervalMs = 10 };
        var vm = Create(client: client, options: options);
        vm.SampleCode = "STD01";
        vm.MethodId = 335;

        await vm.RunStandardizationFlowCommand.ExecuteAsync(null);

        Assert.Equal(1, client.CallCounts[110]);
        Assert.Equal(1, client.CallCounts[120]);
        Assert.Equal(1, client.CallCounts[161]);
        Assert.Equal(0, client.CallCounts.GetValueOrDefault(160));
        Assert.Equal("STD01", client.LastPositioned?.SampleCode);
        Assert.Equal(1, client.LastPositioned?.SparkIndex);
        Assert.Contains("完成", vm.FlowStatusText);
        Assert.Contains("\"METHOD_ID\":349", vm.LastResponseJson);
        Assert.Contains("\"SAMPLECODE\":\"STD01\"", vm.LastResponseJson);
        Assert.Null(vm.LastError);
    }

    [Fact]
    public async Task 生产分析流程_全时序自动执行并取160()
    {
        var client = new FakeGnrOesClient
        {
            CycleStartResponse = new GnrCycleStartResponseMessage
            {
                Response = GnrCycleStartResponse.Ok,
                TotalSparks = 1,
            },
        };
        client.EnqueueStatus(GnrInstrumentStatus.ReadyNewCycle);
        client.EnqueueStatus(GnrInstrumentStatus.ReadyWaitingSample);
        client.EnqueueStatus(GnrInstrumentStatus.Processing);
        client.EnqueueStatus(GnrInstrumentStatus.ReadyWaitingSample, sparkCount: 1);
        var options = new GnrConnectionOptions { PollIntervalMs = 10 };
        var vm = Create(client: client, options: options);
        vm.SampleCode = "P20261118001";

        await vm.RunProductionFlowCommand.ExecuteAsync(null);

        Assert.Equal(1, client.CallCounts[110]);
        Assert.Equal(1, client.CallCounts[120]);
        Assert.Equal(1, client.CallCounts[160]);
        Assert.Equal(0, client.CallCounts.GetValueOrDefault(161));
        // 生产分析走 ID_CYCLE=1
        Assert.Equal(GnrCycleType.Analysis, client.LastCycleStart?.CycleType);
        Assert.Contains("\"METHOD_ID\":349", vm.LastResponseJson);
        Assert.Null(vm.LastError);
    }

    [Fact]
    public async Task 控样检查流程_全时序自动执行并取160()
    {
        var client = new FakeGnrOesClient
        {
            CycleStartResponse = new GnrCycleStartResponseMessage
            {
                Response = GnrCycleStartResponse.Ok,
                TotalSparks = 1,
            },
        };
        client.EnqueueStatus(GnrInstrumentStatus.ReadyNewCycle);
        client.EnqueueStatus(GnrInstrumentStatus.ReadyWaitingSample);
        client.EnqueueStatus(GnrInstrumentStatus.Processing);
        client.EnqueueStatus(GnrInstrumentStatus.ReadyWaitingSample, sparkCount: 1);
        var options = new GnrConnectionOptions { PollIntervalMs = 10 };
        var vm = Create(client: client, options: options);
        vm.SampleCode = "CTRL01";

        await vm.RunControlCheckFlowCommand.ExecuteAsync(null);

        Assert.Equal(1, client.CallCounts[110]);
        Assert.Equal(1, client.CallCounts[120]);
        Assert.Equal(1, client.CallCounts[160]);
        Assert.Equal(0, client.CallCounts.GetValueOrDefault(161));
        // 控样检查走 ID_CYCLE=3
        Assert.Equal(GnrCycleType.ControlCheck, client.LastCycleStart?.CycleType);
        Assert.Null(vm.LastError);
    }

    [Fact]
    public async Task 流程启动_仪器未就绪_报错且不发110()
    {
        var client = new FakeGnrOesClient();
        client.EnqueueStatus(GnrInstrumentStatus.NotReady);
        var options = new GnrConnectionOptions { PollIntervalMs = 10 };
        var vm = Create(client: client, options: options);

        await vm.RunTypeStdFlowCommand.ExecuteAsync(null);

        Assert.Equal(0, client.CallCounts.GetValueOrDefault(110));
        Assert.NotNull(vm.LastError);
        Assert.Contains("未就绪", vm.LastError);
        Assert.False(vm.IsFlowRunning);
    }

    [Fact]
    public async Task 流程启动_火花异常_报错终止()
    {
        var client = new FakeGnrOesClient
        {
            CycleStartResponse = new GnrCycleStartResponseMessage
            {
                Response = GnrCycleStartResponse.Ok,
                TotalSparks = 1,
            },
        };
        client.EnqueueStatus(GnrInstrumentStatus.ReadyNewCycle);
        client.EnqueueStatus(GnrInstrumentStatus.ReadyWaitingSample);
        // 放置通知后轮询到火花异常
        client.StatusQueue ??= new Queue<GnrStatusResponse>();
        client.StatusQueue.Enqueue(new GnrStatusResponse
        {
            Status = GnrInstrumentStatus.Processing,
            ErrorInfo = GnrSparkErrorInfo.SparkAbnormal,
        });
        var options = new GnrConnectionOptions { PollIntervalMs = 10 };
        var vm = Create(client: client, options: options);
        vm.SampleCode = "P001";

        await vm.RunStandardizationFlowCommand.ExecuteAsync(null);

        Assert.NotNull(vm.LastError);
        Assert.Contains("火花异常", vm.LastError);
        Assert.Equal(0, client.CallCounts.GetValueOrDefault(161));
    }

    [Fact]
    public async Task 轮询开关_开启后按周期轮询关闭后停止()
    {
        var client = new FakeGnrOesClient();
        var options = new GnrConnectionOptions { PollIntervalMs = 10 };
        var vm = Create(client: client, options: options);

        vm.TogglePollingCommand.Execute(null);
        Assert.True(vm.IsPolling);

        // 轮询周期 10ms：等待至多 2s 内应发出多次 100 命令
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (client.CallCounts.GetValueOrDefault(100) < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        vm.TogglePollingCommand.Execute(null);
        Assert.False(vm.IsPolling);
        var countAfterStop = client.CallCounts.GetValueOrDefault(100);
        Assert.True(countAfterStop >= 3, $"轮询 2s 内应发出 ≥3 次 100 命令，实际 {countAfterStop}");

        // 关闭后再等待 100ms，计数不应继续增长
        await Task.Delay(100);
        Assert.Equal(countAfterStop, client.CallCounts.GetValueOrDefault(100));
    }

    [Fact]
    public void 心跳开关_停止后置为已暂停_再次切换恢复()
    {
        var heartbeat = new FakeGnrHeartbeatControl();
        var vm = Create(heartbeat: heartbeat);
        Assert.False(vm.IsHeartbeatPaused);
        Assert.Equal("运行中", vm.HeartbeatStateText);

        vm.ToggleHeartbeatCommand.Execute(null);

        Assert.True(heartbeat.IsPaused);
        Assert.Equal(1, heartbeat.PauseCount);
        Assert.True(vm.IsHeartbeatPaused);
        Assert.Equal("已暂停", vm.HeartbeatStateText);

        vm.ToggleHeartbeatCommand.Execute(null);

        Assert.False(heartbeat.IsPaused);
        Assert.Equal(1, heartbeat.ResumeCount);
        Assert.False(vm.IsHeartbeatPaused);
        Assert.Equal("运行中", vm.HeartbeatStateText);
    }

    [Fact]
    public void 构造后_心跳开关状态取自心跳控制接口当前值()
    {
        var heartbeat = new FakeGnrHeartbeatControl();
        heartbeat.Pause();

        var vm = Create(heartbeat: heartbeat);

        Assert.True(vm.IsHeartbeatPaused);
        Assert.Equal("已暂停", vm.HeartbeatStateText);
    }
}
