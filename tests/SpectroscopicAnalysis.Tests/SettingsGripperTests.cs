using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 设置页机器人夹爪手动控制单元测试：MB 地址与「开」「闭」写入值均取 PlcAddressTable（plc-addresses.json，默认地址 MB3012 / 开 4 / 闭 5），
/// 地址为空时不发起写入，写入失败时状态栏展示原因且不中断后续操作。
/// </summary>
public sealed class SettingsGripperTests
{
    private const string GripperAddress = "MB3010";

    private static (SettingsViewModel Vm, FakePlcMbInt16Access Writer) CreateVm()
    {
        var writer = new FakePlcMbInt16Access();
        var vm = new SettingsViewModel(new FakeDeviceSettingsService(), new FakeConnectionTester(), writer, new FakeErrorCollector(), new FakePlcMxBoolAccess());
        return (vm, writer);
    }

    private static SettingsViewModel CreateReadyVm(out FakePlcMbInt16Access writer)
    {
        var (vm, w) = CreateVm();
        vm.GripperAddress = GripperAddress;
        writer = w;
        return vm;
    }

    [Fact]
    public async Task 夹爪开_向输入框地址写入INT4()
    {
        var vm = CreateReadyVm(out var writer);

        await vm.GripperOpenCommand.ExecuteAsync(null);

        var write = Assert.Single(writer.Writes);
        Assert.Equal(GripperAddress, write.Address);
        Assert.Equal(PlcAddressTable.GripperOpenValue, write.Value);
        Assert.Contains("已开", vm.GripperStatus);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 夹爪闭_向输入框地址写入INT5()
    {
        var vm = CreateReadyVm(out var writer);

        await vm.GripperCloseCommand.ExecuteAsync(null);

        var write = Assert.Single(writer.Writes);
        Assert.Equal(GripperAddress, write.Address);
        Assert.Equal(PlcAddressTable.GripperCloseValue, write.Value);
        Assert.Contains("已闭", vm.GripperStatus);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 地址默认MB3012_不修改即可直接下发()
    {
        var (vm, writer) = CreateVm();

        await vm.GripperOpenCommand.ExecuteAsync(null);

        var write = Assert.Single(writer.Writes);
        Assert.Equal(PlcAddressTable.AddrGripperCommand, write.Address);
        Assert.Equal("MB3012", write.Address);
        Assert.Equal(PlcAddressTable.GripperOpenValue, write.Value);
    }

    [Fact]
    public async Task 地址为空_不写入并提示()
    {
        var (vm, writer) = CreateVm();
        vm.GripperAddress = "   ";

        await vm.GripperOpenCommand.ExecuteAsync(null);

        Assert.Empty(writer.Writes);
        Assert.Contains("夹爪地址", vm.GripperStatus);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 地址含首尾空白_去除后下发()
    {
        var (vm, writer) = CreateVm();
        vm.GripperAddress = $"  {GripperAddress}  ";

        await vm.GripperCloseCommand.ExecuteAsync(null);

        var write = Assert.Single(writer.Writes);
        Assert.Equal(GripperAddress, write.Address);
    }

    [Fact]
    public async Task 开关交替_写入地址与值序列正确()
    {
        var vm = CreateReadyVm(out var writer);

        await vm.GripperOpenCommand.ExecuteAsync(null);
        await vm.GripperCloseCommand.ExecuteAsync(null);

        Assert.Equal(2, writer.Writes.Count);
        Assert.All(writer.Writes, w => Assert.Equal(GripperAddress, w.Address));
        Assert.Equal(new[] { PlcAddressTable.GripperOpenValue, PlcAddressTable.GripperCloseValue }, writer.Writes.Select(w => w.Value).ToArray());
    }

    [Fact]
    public async Task 写入失败_状态栏展示原因且忙碌态复位()
    {
        var vm = CreateReadyVm(out var writer);
        writer.ThrowOnWrite = new InvalidOperationException("PLC 未连接，无法写入");

        await vm.GripperCloseCommand.ExecuteAsync(null);

        Assert.Contains("PLC 未连接", vm.GripperStatus);
        Assert.False(vm.IsBusy);
    }
}

/// <summary>
/// 设置页夹爪反馈常驻刷新单元测试：构造即后台轮询夹爪反馈地址（plc-addresses.json，默认 MB3014），反馈框持续显示实时值。
/// 反馈取值含义取 PlcAddressTable（默认 2 已打开 / 3 已夹紧 / 4 故障）：点「开」后等到「已打开」值提示并结束等待，
/// 点「闭」后等到「已夹紧」值提示并结束等待；等待中读到故障值报警（4008 上报警面板）并结束等待；其它值（含另一稳定状态）继续等待。
/// 轮询全程只读，不向 PLC 写入任何数据。
/// </summary>
public sealed class SettingsGripperFeedbackTests
{
    private static string Feedback => PlcAddressTable.AddrGripperFeedback; // plc-addresses.json 默认 MB3014
    private static short Opened => PlcAddressTable.GripperOpenedValue; // 默认 2
    private static short Clamped => PlcAddressTable.GripperClampedValue; // 默认 3
    private static short Fault => PlcAddressTable.GripperFaultValue; // 默认 4
    private const string GripperAddress = "MB3010";
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    private sealed class TestContext
    {
        public required SettingsViewModel Vm { get; init; }
        public required FakePlcMbInt16Access Writer { get; init; }
        public required FakeErrorCollector Errors { get; init; }
    }

    private static TestContext CreateVm()
    {
        var writer = new FakePlcMbInt16Access();
        var errors = new FakeErrorCollector();
        var vm = new SettingsViewModel(new FakeDeviceSettingsService(), new FakeConnectionTester(), writer, errors, new FakePlcMxBoolAccess(), PollInterval)
        {
            GripperAddress = GripperAddress,
        };
        return new TestContext { Vm = vm, Writer = writer, Errors = errors };
    }

    /// <summary>等待条件成立（5 秒超时）。</summary>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("等待条件超时");
            }

            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task 点开后读到已打开值_提示已打开并结束等待_不报警不写PLC()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = Opened;

        await ctx.Vm.GripperOpenCommand.ExecuteAsync(null);

        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪已打开"));
        Assert.Equal(Opened.ToString(), ctx.Vm.GripperFeedback);
        Assert.Empty(ctx.Errors.Collected);

        // 全程只有夹爪指令这一笔写入
        var write = Assert.Single(ctx.Writer.Writes);
        Assert.Equal((GripperAddress, PlcAddressTable.GripperOpenValue), write);

        // 等待已结束：反馈框继续常驻刷新（改成故障值只更新显示，等待中才报警，故不产生新报警）
        ctx.Writer.ReadValues[Feedback] = Fault;
        await WaitForAsync(() => ctx.Vm.GripperFeedback == Fault.ToString());
        Assert.Empty(ctx.Errors.Collected);
        Assert.False(ctx.Vm.IsBusy);
    }

    [Fact]
    public async Task 点闭后读到已夹紧值_提示已夹紧并结束等待()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = Clamped;

        await ctx.Vm.GripperCloseCommand.ExecuteAsync(null);

        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪已夹紧"));
        Assert.Equal(Clamped.ToString(), ctx.Vm.GripperFeedback);
        Assert.Empty(ctx.Errors.Collected);

        // 全程只有夹爪指令这一笔写入
        var write = Assert.Single(ctx.Writer.Writes);
        Assert.Equal((GripperAddress, PlcAddressTable.GripperCloseValue), write);

        // 等待已结束：反馈框继续常驻刷新（改成故障值只更新显示，不产生新报警）
        ctx.Writer.ReadValues[Feedback] = Fault;
        await WaitForAsync(() => ctx.Vm.GripperFeedback == Fault.ToString());
        Assert.Empty(ctx.Errors.Collected);
    }

    [Fact]
    public async Task 点开后仍读到已夹紧值_视为尚未打开继续等待_读到已打开值后才提示()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = Clamped; // 夹爪还处在夹紧状态，开爪动作尚未完成

        await ctx.Vm.GripperOpenCommand.ExecuteAsync(null);

        await Task.Delay(150);
        Assert.Equal(Clamped.ToString(), ctx.Vm.GripperFeedback);
        Assert.Contains("等待反馈", ctx.Vm.GripperStatus);
        Assert.DoesNotContain("已夹紧", ctx.Vm.GripperStatus);
        Assert.Empty(ctx.Errors.Collected);

        // 夹爪打开完成：读到已打开值后提示并结束等待
        ctx.Writer.ReadValues[Feedback] = Opened;
        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪已打开"));
        Assert.Equal(Opened.ToString(), ctx.Vm.GripperFeedback);
        Assert.Empty(ctx.Errors.Collected);
    }

    [Fact]
    public async Task 读到故障值_报警面板产生夹爪故障报警并停止监听()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = Fault;

        await ctx.Vm.GripperCloseCommand.ExecuteAsync(null);

        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪故障"));
        Assert.Equal(Fault.ToString(), ctx.Vm.GripperFeedback);

        // 报警链路：错误码 4008，消息含反馈地址与故障值
        var alarm = Assert.Single(ctx.Errors.Collected);
        Assert.Equal(ErrorCodes.PlcGripperFault, alarm.Code);
        Assert.Equal(4008, alarm.Code);
        Assert.Contains("夹爪故障", alarm.Message);
        Assert.Contains(Feedback, alarm.Message);
        Assert.Contains($"={Fault}", alarm.Message);
        Assert.Equal(1, ctx.Errors.UnacknowledgedCount);

        // 全程只有夹爪指令这一笔写入
        var write = Assert.Single(ctx.Writer.Writes);
        Assert.Equal((GripperAddress, PlcAddressTable.GripperCloseValue), write);

        // 等待已结束：反馈框继续常驻刷新（改成已夹紧值只更新显示，不再产生新报警）
        ctx.Writer.ReadValues[Feedback] = Clamped;
        await WaitForAsync(() => ctx.Vm.GripperFeedback == Clamped.ToString());
        Assert.Single(ctx.Errors.Collected);
        Assert.False(ctx.Vm.IsBusy);
    }

    [Fact]
    public async Task 故障后再次点击且故障仍在_产生新报警()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = Fault;

        await ctx.Vm.GripperOpenCommand.ExecuteAsync(null);
        await WaitForAsync(() => ctx.Errors.Collected.Count == 1);

        // 再次点击：重新监听，仍读到故障值 → 新增一条报警
        await ctx.Vm.GripperCloseCommand.ExecuteAsync(null);
        await WaitForAsync(() => ctx.Errors.Collected.Count == 2);

        Assert.All(ctx.Errors.Collected, a => Assert.Equal(ErrorCodes.PlcGripperFault, a.Code));
        Assert.Equal(2, ctx.Errors.UnacknowledgedCount);
    }

    [Theory]
    [InlineData((short)0)]
    [InlineData((short)1)]
    [InlineData((short)2)] // 已打开值：点「闭」后夹爪仍处于已打开，视为尚未夹紧
    [InlineData((short)5)]
    public async Task 点闭后读到其它值_继续等待_读到已夹紧值后提示(short feedback)
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = feedback;

        await ctx.Vm.GripperCloseCommand.ExecuteAsync(null);

        await Task.Delay(150);
        Assert.Equal(feedback.ToString(), ctx.Vm.GripperFeedback);
        Assert.Contains("等待反馈", ctx.Vm.GripperStatus);
        Assert.Empty(ctx.Errors.Collected);

        // 值变为已夹紧值 3 后提示已夹紧并结束等待
        ctx.Writer.ReadValues[Feedback] = Clamped;
        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪已夹紧"));
        Assert.Equal(Clamped.ToString(), ctx.Vm.GripperFeedback);
        Assert.Empty(ctx.Errors.Collected);

        // 仍然只有夹爪指令这一笔写入
        var write = Assert.Single(ctx.Writer.Writes);
        Assert.Equal((GripperAddress, PlcAddressTable.GripperCloseValue), write);
    }

    [Fact]
    public async Task 未点击按钮_反馈框常驻显示实时值_不写PLC且故障值不报警()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = Fault;

        await WaitForAsync(() => ctx.Vm.GripperFeedback == Fault.ToString());

        Assert.Empty(ctx.Writer.Writes);    // 常驻轮询只读不写
        Assert.Empty(ctx.Errors.Collected); // 未点击动作：读到故障值不报警（等待中才报警）
    }

    [Fact]
    public async Task 地址为空_点击不写入_反馈框仍常驻刷新()
    {
        var ctx = CreateVm();
        ctx.Vm.GripperAddress = "";
        ctx.Writer.ReadValues[Feedback] = Opened;

        await ctx.Vm.GripperOpenCommand.ExecuteAsync(null);

        Assert.Empty(ctx.Writer.Writes);
        await WaitForAsync(() => ctx.Vm.GripperFeedback == Opened.ToString()); // 常驻刷新不依赖点击
        Assert.Empty(ctx.Errors.Collected);
    }

    [Fact]
    public async Task 写入失败_点击后仍进入等待反馈()
    {
        var ctx = CreateVm();
        ctx.Writer.ThrowOnWrite = new InvalidOperationException("PLC 未连接");
        ctx.Writer.ReadValues[Feedback] = 1;

        await ctx.Vm.GripperOpenCommand.ExecuteAsync(null);

        // 夹爪指令写失败，但反馈框仍常驻刷新、状态栏进入等待反馈
        await WaitForAsync(() => ctx.Vm.GripperFeedback == "1");
        Assert.Contains("等待反馈", ctx.Vm.GripperStatus);
        Assert.False(ctx.Vm.IsBusy);
    }

    [Fact]
    public async Task 读取失败_提示原因并继续监听()
    {
        var ctx = CreateVm();
        ctx.Writer.ThrowOnRead = new InvalidOperationException("PLC 未连接，无法读取");

        await ctx.Vm.GripperCloseCommand.ExecuteAsync(null);

        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains($"读取 {Feedback} 失败"));
        Assert.Equal("读取失败", ctx.Vm.GripperFeedback);

        // 故障排除后继续轮询并正常处理本动作对应的「已夹紧」值
        ctx.Writer.ThrowOnRead = null;
        ctx.Writer.ReadValues[Feedback] = Clamped;
        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪已夹紧"));
        Assert.Equal(Clamped.ToString(), ctx.Vm.GripperFeedback);
    }

    [Fact]
    public async Task 再次点击_重设等待反馈目标()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = Opened;

        // 第一次点击：点开读到已打开值后提示并结束等待
        await ctx.Vm.GripperOpenCommand.ExecuteAsync(null);
        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪已打开"));

        // 第二次点击：重设等待目标（已夹紧），此时值不是已夹紧值/故障值则继续等待
        ctx.Writer.ReadValues[Feedback] = 1;
        await ctx.Vm.GripperCloseCommand.ExecuteAsync(null);
        await WaitForAsync(() => ctx.Vm.GripperFeedback == "1");
        Assert.Contains("等待反馈", ctx.Vm.GripperStatus);

        Assert.Equal(new[] { PlcAddressTable.GripperOpenValue, PlcAddressTable.GripperCloseValue }, ctx.Writer.Writes.Select(w => w.Value).ToArray());
    }
}
