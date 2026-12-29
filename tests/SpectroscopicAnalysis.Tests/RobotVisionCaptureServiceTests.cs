using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.Vision;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 机器人触发视觉拍照握手单元测试：收到 CAMER_READY → 开灯 → 表面识别流程 → 保持 → 关灯 → 回 CAMER_OK；
/// 各失败路径（方案未加载 / 开灯失败 / 流程失败 / 关灯失败 / 回复失败）按约定回复或不回复且进错误链；
/// 非握手报文忽略；进行中重入忽略；停机取消。保持时长取 20ms 避免真等 3 秒。
/// </summary>
public sealed class RobotVisionCaptureServiceTests
{
    private const string LightAddress = "MB3008";
    private const int HoldMs = 20;

    /// <summary>测试夹具：真实服务 + ABB/PLC/视觉/日志/错误链假件，机器人默认已接入、方案默认已加载。</summary>
    private sealed class Harness
    {
        public FakeAbbRobotServer Abb { get; } = new() { Connected = true };
        public FakePlcMbInt16Access Plc { get; } = new();
        public FakeVisionSolutionService Vision { get; } = new();
        public FakeSystemLogCollector SystemLog { get; } = new();
        public FakeErrorCollector Errors { get; } = new();
        public RobotVisionCaptureService Service { get; }

        private Harness(VisionOptions options)
        {
            options.RobotCaptureLightHoldMs = HoldMs;
            Service = new RobotVisionCaptureService(Abb, Plc, Vision, options, SystemLog, Errors);
        }

        public static async Task<Harness> CreateAsync(bool solutionLoaded = true, VisionOptions? options = null)
        {
            var h = new Harness(options ?? new VisionOptions());
            if (solutionLoaded)
            {
                h.Vision.SimulateLoaded(@"D:\fake\VisionTest.sol");
            }

            await h.Service.StartAsync(CancellationToken.None);
            return h;
        }

        /// <summary>模拟机器人发来一行并等序列收尾（被忽略的行 CurrentRun 为已完成任务，直接返回）。</summary>
        public async Task ReceiveAsync(string line)
        {
            Abb.TriggerRawLineReceived(line);
            await Service.CurrentRun;
        }
    }

    [Fact]
    public async Task 收到CAMER_READY_开灯_执行表面识别流程_保持后关灯并回CAMER_OK()
    {
        var h = await Harness.CreateAsync();

        await h.ReceiveAsync("CAMER_READY");

        // PLC：开 → 关，地址与值均取 PlcAddressTable（plc-addresses.json）
        Assert.Equal(
            new[] { (LightAddress, PlcAddressTable.CameraLightOnValue), (LightAddress, PlcAddressTable.CameraLightOffValue) },
            h.Plc.Writes);
        // VM：执行一次，流程按「表面识别」规则解析
        Assert.Equal(1, h.Vision.RunOnceCallCount);
        Assert.Equal("表面识别", h.Vision.LastRunProcedure);
        // ABB：原文回 CAMER_OK，不走 JSON 信封
        Assert.Equal(new[] { AbbCommandIds.CameraOkSignal }, h.Abb.SentRawLines);
        Assert.Empty(h.Abb.SentMessages);
        Assert.Empty(h.Errors.Collected);

        // 系统日志顺序：开灯 → 流程完成进入保持 → 关灯 → 回复
        var messages = h.SystemLog.Entries.Select(e => e.Message).ToList();
        Assert.True(IndexOf(messages, "相机灯已开") < IndexOf(messages, "相机灯保持"), "开灯应先于流程完成");
        Assert.True(IndexOf(messages, "相机灯保持") < IndexOf(messages, "相机灯已关"), "保持应先于关灯");
        Assert.True(IndexOf(messages, "相机灯已关") < IndexOf(messages, "已回复 CAMER_OK"), "关灯应先于回复");
    }

    [Fact]
    public async Task 配置了表面识别流程名_按配置名执行()
    {
        var h = await Harness.CreateAsync(solutionLoaded: false, options: new VisionOptions { SurfaceProcedureName = "流程A" });
        h.Vision.ProceduresOnLoad = ["流程A", "表面识别"];
        h.Vision.SimulateLoaded(@"D:\fake\VisionTest.sol");

        await h.ReceiveAsync("CAMER_READY");

        Assert.Equal("流程A", h.Vision.LastRunProcedure);
        Assert.Equal(new[] { AbbCommandIds.CameraOkSignal }, h.Abb.SentRawLines);
    }

    [Fact]
    public async Task 报文带空白或回车_仍精确匹配()
    {
        var h = await Harness.CreateAsync();

        await h.ReceiveAsync("  CAMER_READY\r");

        Assert.Equal(1, h.Vision.RunOnceCallCount);
        Assert.Equal(new[] { AbbCommandIds.CameraOkSignal }, h.Abb.SentRawLines);
    }

    [Fact]
    public async Task 非CAMER_READY报文_忽略()
    {
        var h = await Harness.CreateAsync();

        await h.ReceiveAsync("{\"id_command\":100,\"timestamp\":\"2026-12-29 10:00:00\",\"data\":\"{}\"}");
        await h.ReceiveAsync("camer_ready"); // 大小写敏感：RAPID 侧须按常量原样发送
        await h.ReceiveAsync("CAMER_READY_EXTRA");

        Assert.Empty(h.Plc.Writes);
        Assert.Equal(0, h.Vision.RunOnceCallCount);
        Assert.Empty(h.Abb.SentRawLines);
        Assert.Empty(h.Errors.Collected);
    }

    [Fact]
    public async Task 方案未加载_不开灯不执行不回复_进错误链4020()
    {
        var h = await Harness.CreateAsync(solutionLoaded: false);

        await h.ReceiveAsync("CAMER_READY");

        Assert.Empty(h.Plc.Writes);
        Assert.Equal(0, h.Vision.RunOnceCallCount);
        Assert.Empty(h.Abb.SentRawLines);
        Assert.Contains(h.Errors.Collected, e => e.Code == ErrorCodes.VisionConnectFailed);
    }

    [Fact]
    public async Task 开灯失败_不执行流程_不回复_进错误链4006()
    {
        var h = await Harness.CreateAsync();
        h.Plc.ThrowOnWrite = new InvalidOperationException("PLC 未连接，无法写入");

        await h.ReceiveAsync("CAMER_READY");

        Assert.Equal(0, h.Vision.RunOnceCallCount);
        Assert.Empty(h.Abb.SentRawLines);
        Assert.Contains(h.Errors.Collected, e => e.Code == ErrorCodes.PlcConnectFailed);
    }

    [Fact]
    public async Task 流程执行失败_仍关灯_不回CAMER_OK_进错误链4023()
    {
        var h = await Harness.CreateAsync();
        h.Vision.NextRunOnceSucceeds = false;

        await h.ReceiveAsync("CAMER_READY");

        Assert.Equal(
            new[] { PlcAddressTable.CameraLightOnValue, PlcAddressTable.CameraLightOffValue },
            h.Plc.Writes.Select(w => w.Value).ToArray());
        Assert.Empty(h.Abb.SentRawLines);
        Assert.Contains(h.Errors.Collected, e => e.Code == ErrorCodes.VisionResultParseFailed);
    }

    [Fact]
    public async Task 关灯失败_仍回CAMER_OK_进错误链4006()
    {
        var h = await Harness.CreateAsync();
        // 开灯成功后、流程执行期间 PLC 掉线：之后的写入一律失败
        h.Vision.RunOnceGate = () =>
        {
            h.Plc.ThrowOnWrite = new InvalidOperationException("PLC 未连接，无法写入");
            return Task.CompletedTask;
        };

        await h.ReceiveAsync("CAMER_READY");

        Assert.Equal(new[] { (LightAddress, PlcAddressTable.CameraLightOnValue) }, h.Plc.Writes);
        Assert.Equal(new[] { AbbCommandIds.CameraOkSignal }, h.Abb.SentRawLines);
        Assert.Contains(h.Errors.Collected, e => e.Code == ErrorCodes.PlcConnectFailed && e.Message.Contains("相机灯关闭失败"));
    }

    [Fact]
    public async Task 回复时机器人未接入_灯已关_进错误链4016()
    {
        var h = await Harness.CreateAsync();
        // 拍照完成前机器人断开：回复前把假件置为未接入
        h.Vision.RunOnceGate = () =>
        {
            h.Abb.Connected = false;
            return Task.CompletedTask;
        };

        await h.ReceiveAsync("CAMER_READY");

        Assert.Equal(
            new[] { PlcAddressTable.CameraLightOnValue, PlcAddressTable.CameraLightOffValue },
            h.Plc.Writes.Select(w => w.Value).ToArray());
        Assert.Empty(h.Abb.SentRawLines);
        Assert.Contains(h.Errors.Collected, e => e.Code == ErrorCodes.AbbRobotCommFailed);
    }

    [Fact]
    public async Task 进行中再次收到CAMER_READY_忽略不排队()
    {
        var h = await Harness.CreateAsync();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Vision.RunOnceGate = () => gate.Task;

        h.Abb.TriggerRawLineReceived("CAMER_READY");
        var first = h.Service.CurrentRun;
        h.Abb.TriggerRawLineReceived("CAMER_READY"); // 第一轮仍卡在流程执行中
        Assert.Same(first, h.Service.CurrentRun); // 未启动第二轮

        gate.SetResult(true);
        await first;

        Assert.Equal(1, h.Vision.RunOnceCallCount);
        Assert.Equal(2, h.Plc.Writes.Count);
        Assert.Equal(new[] { AbbCommandIds.CameraOkSignal }, h.Abb.SentRawLines);
        Assert.Contains(h.SystemLog.Entries, e => e.Level == "Warning" && e.Message.Contains("本次忽略"));
        Assert.Empty(h.Errors.Collected);
    }

    [Fact]
    public async Task 停机取消保持期_灯已关_不回复_不报警_退订后不再响应()
    {
        var h = await Harness.CreateAsync();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Vision.RunOnceGate = () => gate.Task;

        h.Abb.TriggerRawLineReceived("CAMER_READY");
        var stop = h.Service.StopAsync(CancellationToken.None); // 在途序列卡在流程中：停机须等其收尾
        Assert.False(stop.IsCompleted);

        gate.SetResult(true); // 流程返回后进入保持期，随即被停机取消
        await stop;

        Assert.Equal(
            new[] { PlcAddressTable.CameraLightOnValue, PlcAddressTable.CameraLightOffValue },
            h.Plc.Writes.Select(w => w.Value).ToArray());
        Assert.Empty(h.Abb.SentRawLines);
        Assert.Empty(h.Errors.Collected);
        Assert.Contains(h.SystemLog.Entries, e => e.Level == "Warning" && e.Message.Contains("停机取消"));

        h.Abb.TriggerRawLineReceived("CAMER_READY"); // 已退订：不再启动新序列
        Assert.Equal(1, h.Vision.RunOnceCallCount);
    }

    /// <summary>取首个包含该片段的日志下标；缺失时断言失败并打印全部日志便于定位。</summary>
    private static int IndexOf(IReadOnlyList<string> messages, string part)
    {
        var index = messages.ToList().FindIndex(m => m.Contains(part, StringComparison.Ordinal));
        Assert.True(index >= 0, $"系统日志缺少「{part}」：{string.Join(" | ", messages)}");
        return index;
    }
}
