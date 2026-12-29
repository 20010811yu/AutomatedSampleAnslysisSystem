using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 机器人触发夹爪夹紧握手单元测试：收到 GRAB_READE → 夹爪控制地址写「闭」值 → 轮询反馈读到「已夹紧」→ 回 GRAB_OK；
/// 各失败路径（写指令失败 / 读反馈失败 / 反馈故障值 / 等待超时 / 回复失败）按约定不回复且进错误链；
/// 非握手报文忽略；进行中重入忽略；停机取消。轮询间隔与等待上限取 10ms / 500ms 避免真等默认值。
/// </summary>
public sealed class RobotGripperClampServiceTests
{
    private const int PollMs = 10;
    private const int TimeoutMs = 500;

    /// <summary>测试夹具：真实服务 + ABB/PLC/日志/错误链假件，机器人默认已接入。</summary>
    private sealed class Harness
    {
        public FakeAbbRobotServer Abb { get; } = new() { Connected = true };
        public FakePlcMbInt16Access Plc { get; } = new();
        public FakeSystemLogCollector SystemLog { get; } = new();
        public FakeErrorCollector Errors { get; } = new();
        public RobotGripperClampService Service { get; }

        private Harness(int feedbackTimeoutMs)
        {
            var options = new WorkflowOptions
            {
                GripperClampPollIntervalMs = PollMs,
                GripperClampFeedbackTimeoutMs = feedbackTimeoutMs,
            };
            Service = new RobotGripperClampService(Abb, Plc, options, SystemLog, Errors);
        }

        public static async Task<Harness> CreateAsync(int feedbackTimeoutMs = TimeoutMs)
        {
            var h = new Harness(feedbackTimeoutMs);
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
    public async Task 收到GRAB_READE_写闭值到夹爪控制地址_反馈已夹紧后回GRAB_OK()
    {
        var h = await Harness.CreateAsync();
        h.Plc.ReadValues[PlcAddressTable.AddrGripperFeedback] = PlcAddressTable.GripperClampedValue;

        await h.ReceiveAsync("GRAB_READE");

        // PLC：向夹爪控制地址写「闭」值（地址/值取 PlcAddressTable，即 plc-addresses.json 默认 MB3012=5）
        Assert.Equal(new[] { (PlcAddressTable.AddrGripperCommand, PlcAddressTable.GripperCloseValue) }, h.Plc.Writes);
        // ABB：原文回 GRAB_OK，不走 JSON 信封
        Assert.Equal(new[] { AbbCommandIds.GrabOkSignal }, h.Abb.SentRawLines);
        Assert.Empty(h.Abb.SentMessages);
        Assert.Empty(h.Errors.Collected);

        // 系统日志顺序：闭指令已下发 → 已夹紧 → 回复
        var messages = h.SystemLog.Entries.Select(e => e.Message).ToList();
        Assert.True(IndexOf(messages, "闭指令已下发") < IndexOf(messages, "夹爪已夹紧"), "闭指令下发应先于反馈确认");
        Assert.True(IndexOf(messages, "夹爪已夹紧") < IndexOf(messages, "已回复 GRAB_OK"), "反馈确认应先于回复");
    }

    [Fact]
    public async Task 反馈先读到其他值_持续轮询到已夹紧才回复()
    {
        var h = await Harness.CreateAsync();
        // 夹爪仍处于「已打开」：验证是轮询等待而非读一次即判
        h.Plc.ReadValues[PlcAddressTable.AddrGripperFeedback] = PlcAddressTable.GripperOpenedValue;
        var reads = 0;
        h.Plc.ReadGate = _ =>
        {
            // 第一次读到「已打开」，其后翻转「已夹紧」
            if (Interlocked.Increment(ref reads) > 1)
            {
                h.Plc.ReadValues[PlcAddressTable.AddrGripperFeedback] = PlcAddressTable.GripperClampedValue;
            }

            return Task.CompletedTask;
        };

        await h.ReceiveAsync("GRAB_READE");

        Assert.True(reads >= 2, $"反馈应至少轮询两次（先其他值后已夹紧），实际 {reads} 次");
        Assert.Equal(new[] { AbbCommandIds.GrabOkSignal }, h.Abb.SentRawLines);
        Assert.Empty(h.Errors.Collected);
    }

    [Fact]
    public async Task 反馈读到故障值_报警4008_不回复()
    {
        var h = await Harness.CreateAsync();
        h.Plc.ReadValues[PlcAddressTable.AddrGripperFeedback] = PlcAddressTable.GripperFaultValue;

        await h.ReceiveAsync("GRAB_READE");

        // 闭指令已发出（写入先于反馈轮询），但不回复
        Assert.Equal(new[] { (PlcAddressTable.AddrGripperCommand, PlcAddressTable.GripperCloseValue) }, h.Plc.Writes);
        Assert.Empty(h.Abb.SentRawLines);
        Assert.Contains(h.Errors.Collected, e => e.Code == ErrorCodes.PlcGripperFault && e.Message.Contains("夹爪故障"));
    }

    [Fact]
    public async Task 等待超时未夹紧_报警4008_不回复()
    {
        var h = await Harness.CreateAsync(feedbackTimeoutMs: 30);
        h.Plc.ReadValues[PlcAddressTable.AddrGripperFeedback] = PlcAddressTable.GripperOpenedValue; // 一直不夹紧

        await h.ReceiveAsync("GRAB_READE");

        Assert.Empty(h.Abb.SentRawLines);
        Assert.Contains(h.Errors.Collected, e => e.Code == ErrorCodes.PlcGripperFault && e.Message.Contains("超时"));
    }

    [Fact]
    public async Task 写闭指令失败_报警4006_不轮询反馈不回复()
    {
        var h = await Harness.CreateAsync();
        h.Plc.ThrowOnWrite = new InvalidOperationException("PLC 未连接，无法写入");

        await h.ReceiveAsync("GRAB_READE");

        Assert.Empty(h.Abb.SentRawLines);
        Assert.Contains(h.Errors.Collected, e => e.Code == ErrorCodes.PlcConnectFailed && e.Message.Contains("闭指令写入失败"));
    }

    [Fact]
    public async Task 读反馈失败_报警4006_不回复()
    {
        var h = await Harness.CreateAsync();
        h.Plc.ThrowOnRead = new InvalidOperationException("PLC 未连接，无法读取");

        await h.ReceiveAsync("GRAB_READE");

        Assert.Equal(new[] { (PlcAddressTable.AddrGripperCommand, PlcAddressTable.GripperCloseValue) }, h.Plc.Writes);
        Assert.Empty(h.Abb.SentRawLines);
        Assert.Contains(h.Errors.Collected, e => e.Code == ErrorCodes.PlcConnectFailed && e.Message.Contains("读取夹爪反馈失败"));
    }

    [Fact]
    public async Task 已夹紧回复时机器人断开_报警4016()
    {
        var h = await Harness.CreateAsync();
        h.Plc.ReadValues[PlcAddressTable.AddrGripperFeedback] = PlcAddressTable.GripperClampedValue;
        h.Plc.ReadGate = _ =>
        {
            h.Abb.Connected = false; // 反馈确认夹紧时机器人已断开
            return Task.CompletedTask;
        };

        await h.ReceiveAsync("GRAB_READE");

        Assert.Empty(h.Abb.SentRawLines);
        Assert.Contains(h.Errors.Collected, e => e.Code == ErrorCodes.AbbRobotCommFailed);
    }

    [Fact]
    public async Task 非GRAB_READE报文_忽略()
    {
        var h = await Harness.CreateAsync();

        await h.ReceiveAsync("CAMER_READY"); // 拍照握手信号：属 RobotVisionCaptureService，本服务不消费
        await h.ReceiveAsync("GRAB_READ"); // 少一个 E：不匹配
        await h.ReceiveAsync("grab_reade"); // 大小写敏感：RAPID 侧须按常量原样发送
        await h.ReceiveAsync("PING"); // 通信层心跳：本服务不消费
        await h.ReceiveAsync("{\"id_command\":100,\"timestamp\":\"2026-12-29 10:00:00\",\"data\":\"{}\"}");

        Assert.Empty(h.Plc.Writes);
        Assert.Empty(h.Abb.SentRawLines);
        Assert.Empty(h.Errors.Collected);
    }

    [Fact]
    public async Task 报文带空白或回车_仍精确匹配()
    {
        var h = await Harness.CreateAsync();
        h.Plc.ReadValues[PlcAddressTable.AddrGripperFeedback] = PlcAddressTable.GripperClampedValue;

        await h.ReceiveAsync("  GRAB_READE\r");

        Assert.Equal(new[] { AbbCommandIds.GrabOkSignal }, h.Abb.SentRawLines);
    }

    [Fact]
    public async Task 进行中再次收到GRAB_READE_忽略不排队()
    {
        var h = await Harness.CreateAsync();
        h.Plc.ReadValues[PlcAddressTable.AddrGripperFeedback] = PlcAddressTable.GripperClampedValue;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Plc.ReadGate = _ => gate.Task; // 第一轮卡在反馈读取

        h.Abb.TriggerRawLineReceived("GRAB_READE");
        var first = h.Service.CurrentRun;
        h.Abb.TriggerRawLineReceived("GRAB_READE"); // 第一轮仍在进行
        Assert.Same(first, h.Service.CurrentRun); // 未启动第二轮

        gate.SetResult(true);
        await first;

        // 仅第一轮写一次闭值、回复一次 GRAB_OK
        Assert.Equal(new[] { (PlcAddressTable.AddrGripperCommand, PlcAddressTable.GripperCloseValue) }, h.Plc.Writes);
        Assert.Equal(new[] { AbbCommandIds.GrabOkSignal }, h.Abb.SentRawLines);
        Assert.Contains(h.SystemLog.Entries, e => e.Level == "Warning" && e.Message.Contains("本次忽略"));
        Assert.Empty(h.Errors.Collected);
    }

    [Fact]
    public async Task 停机取消反馈等待_不回复_不报警_退订后不再响应()
    {
        var h = await Harness.CreateAsync();
        h.Plc.ReadValues[PlcAddressTable.AddrGripperFeedback] = PlcAddressTable.GripperOpenedValue;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Plc.ReadGate = _ => gate.Task; // 第一轮卡在反馈读取

        h.Abb.TriggerRawLineReceived("GRAB_READE");
        var stop = h.Service.StopAsync(CancellationToken.None); // 在途序列卡在反馈读取中：停机须等其收尾
        Assert.False(stop.IsCompleted);

        gate.SetResult(true); // 读取放行后继续轮询等待，随即被停机取消
        await stop;

        Assert.Equal(new[] { (PlcAddressTable.AddrGripperCommand, PlcAddressTable.GripperCloseValue) }, h.Plc.Writes);
        Assert.Empty(h.Abb.SentRawLines);
        Assert.Empty(h.Errors.Collected);
        Assert.Contains(h.SystemLog.Entries, e => e.Level == "Warning" && e.Message.Contains("停机取消"));

        h.Abb.TriggerRawLineReceived("GRAB_READE"); // 已退订：不再启动新序列
        Assert.Single(h.Plc.Writes);
    }

    /// <summary>取首个包含该片段的日志下标；缺失时断言失败并打印全部日志便于定位。</summary>
    private static int IndexOf(IReadOnlyList<string> messages, string part)
    {
        var index = messages.ToList().FindIndex(m => m.Contains(part, StringComparison.Ordinal));
        Assert.True(index >= 0, $"系统日志缺少「{part}」：{string.Join(" | ", messages)}");
        return index;
    }
}
