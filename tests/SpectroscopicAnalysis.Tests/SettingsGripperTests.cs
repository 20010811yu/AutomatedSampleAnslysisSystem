using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 设置页机器人夹爪手动控制单元测试：MB 地址与「开」「闭」写入值均取 PlcAddressTable（plc-addresses.json，默认地址 MB3003 / 开 4 / 闭 5），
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
    public async Task 地址默认MB3003_不修改即可直接下发()
    {
        var (vm, writer) = CreateVm();

        await vm.GripperOpenCommand.ExecuteAsync(null);

        var write = Assert.Single(writer.Writes);
        Assert.Equal(PlcAddressTable.AddrGripperCommand, write.Address);
        Assert.Equal("MB3003", write.Address);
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
/// 设置页夹爪反馈监听单元测试：点击夹爪开/闭后开始轮询 MB3012（INT）。
/// 读到 2 为夹爪到位、读到 4 为夹爪故障（报警 4008 上报警面板），两者均停止轮询；其它值持续监听。
/// 全程只读，不向 PLC 写入任何数据。
/// </summary>
public sealed class SettingsGripperFeedbackTests
{
    private static string Feedback => PlcAddressTable.AddrGripperFeedback; // plc-addresses.json 默认 MB3012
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
    public async Task 读到2_显示到位并停止监听_不报警不写PLC()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = 2;

        await ctx.Vm.GripperOpenCommand.ExecuteAsync(null);

        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪到位"));
        Assert.Equal("2", ctx.Vm.GripperFeedback);
        Assert.Empty(ctx.Errors.Collected);

        // 全程只有夹爪指令这一笔写入
        var write = Assert.Single(ctx.Writer.Writes);
        Assert.Equal((GripperAddress, PlcAddressTable.GripperOpenValue), write);

        // 已停止监听：MB3012 改成 4（故障值）后界面与报警均不再变化
        ctx.Writer.ReadValues[Feedback] = 4;
        await Task.Delay(100);
        Assert.Equal("2", ctx.Vm.GripperFeedback);
        Assert.Empty(ctx.Errors.Collected);
        Assert.False(ctx.Vm.IsBusy);
    }

    [Fact]
    public async Task 读到4_报警面板产生夹爪故障报警并停止监听()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = 4;

        await ctx.Vm.GripperCloseCommand.ExecuteAsync(null);

        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪故障"));
        Assert.Equal("4", ctx.Vm.GripperFeedback);

        // 报警链路：错误码 4008，消息含反馈地址与故障值
        var alarm = Assert.Single(ctx.Errors.Collected);
        Assert.Equal(ErrorCodes.PlcGripperFault, alarm.Code);
        Assert.Equal(4008, alarm.Code);
        Assert.Contains("夹爪故障", alarm.Message);
        Assert.Contains(Feedback, alarm.Message);
        Assert.Equal(1, ctx.Errors.UnacknowledgedCount);

        // 全程只有夹爪指令这一笔写入
        var write = Assert.Single(ctx.Writer.Writes);
        Assert.Equal((GripperAddress, PlcAddressTable.GripperCloseValue), write);

        // 已停止监听：MB3012 改值后不再产生新报警
        ctx.Writer.ReadValues[Feedback] = 4;
        await Task.Delay(100);
        Assert.Single(ctx.Errors.Collected);
        Assert.False(ctx.Vm.IsBusy);
    }

    [Fact]
    public async Task 故障后再次点击且故障仍在_产生新报警()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = 4;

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
    [InlineData((short)3)]
    [InlineData((short)5)]
    public async Task 读到其它值_持续监听_到位后停止(short feedback)
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = feedback;

        await ctx.Vm.GripperCloseCommand.ExecuteAsync(null);

        await Task.Delay(150);
        Assert.Equal(feedback.ToString(), ctx.Vm.GripperFeedback);
        Assert.Contains("正在监听", ctx.Vm.GripperStatus);
        Assert.Empty(ctx.Errors.Collected);

        // 值变为到位值 2 后停止监听，显示到位
        ctx.Writer.ReadValues[Feedback] = 2;
        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪到位"));
        Assert.Equal("2", ctx.Vm.GripperFeedback);
        Assert.Empty(ctx.Errors.Collected);

        // 仍然只有夹爪指令这一笔写入
        var write = Assert.Single(ctx.Writer.Writes);
        Assert.Equal((GripperAddress, PlcAddressTable.GripperCloseValue), write);
    }

    [Fact]
    public async Task 未点击按钮_不监听()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = 4;

        await Task.Delay(100);

        Assert.Empty(ctx.Writer.Writes);
        Assert.Equal(string.Empty, ctx.Vm.GripperFeedback);
        Assert.Empty(ctx.Errors.Collected);
    }

    [Fact]
    public async Task 地址为空_点击后不监听()
    {
        var ctx = CreateVm();
        ctx.Vm.GripperAddress = "";
        ctx.Writer.ReadValues[Feedback] = 2;

        await ctx.Vm.GripperOpenCommand.ExecuteAsync(null);
        await Task.Delay(100);

        Assert.Empty(ctx.Writer.Writes);
        Assert.Equal(string.Empty, ctx.Vm.GripperFeedback);
    }

    [Fact]
    public async Task 写入失败_点击后仍开始监听()
    {
        var ctx = CreateVm();
        ctx.Writer.ThrowOnWrite = new InvalidOperationException("PLC 未连接");
        ctx.Writer.ReadValues[Feedback] = 1;

        await ctx.Vm.GripperOpenCommand.ExecuteAsync(null);

        // 夹爪指令写失败，但反馈仍在被轮询并显示
        await WaitForAsync(() => ctx.Vm.GripperFeedback == "1");
        Assert.Contains("正在监听", ctx.Vm.GripperStatus);
        Assert.False(ctx.Vm.IsBusy);
    }

    [Fact]
    public async Task 读取失败_提示原因并继续监听()
    {
        var ctx = CreateVm();
        ctx.Writer.ThrowOnRead = new InvalidOperationException("PLC 未连接，无法读取");

        await ctx.Vm.GripperCloseCommand.ExecuteAsync(null);

        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("读取 MB3012 失败"));
        Assert.Equal("读取失败", ctx.Vm.GripperFeedback);

        // 故障排除后继续轮询并正常处理到位值
        ctx.Writer.ThrowOnRead = null;
        ctx.Writer.ReadValues[Feedback] = 2;
        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪到位"));
        Assert.Equal("2", ctx.Vm.GripperFeedback);
    }

    [Fact]
    public async Task 再次点击_重启监听()
    {
        var ctx = CreateVm();
        ctx.Writer.ReadValues[Feedback] = 2;

        // 第一轮：到位后停止
        await ctx.Vm.GripperOpenCommand.ExecuteAsync(null);
        await WaitForAsync(() => ctx.Vm.GripperStatus.Contains("夹爪到位"));

        // 第二次点击：重新开始监听，此时值不是 2/4 则持续监听
        ctx.Writer.ReadValues[Feedback] = 1;
        await ctx.Vm.GripperCloseCommand.ExecuteAsync(null);
        await WaitForAsync(() => ctx.Vm.GripperFeedback == "1");
        Assert.Contains("正在监听", ctx.Vm.GripperStatus);

        Assert.Equal(new[] { PlcAddressTable.GripperOpenValue, PlcAddressTable.GripperCloseValue }, ctx.Writer.Writes.Select(w => w.Value).ToArray());
    }
}
