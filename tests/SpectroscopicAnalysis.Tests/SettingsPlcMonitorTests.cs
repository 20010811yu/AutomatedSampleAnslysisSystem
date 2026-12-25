using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 设置页 PLC 地址实时监听单元测试：固定三行，每行点击按钮后按输入框中的 MB 地址轮询读取 INT 并显示；
/// 地址为空时不发起读取；再次点击停止；三行互不影响。全程只读，不向 PLC 写入任何数据。
/// </summary>
public sealed class SettingsPlcMonitorTests
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    private static (SettingsViewModel Vm, FakePlcMbInt16Access Plc, FakePlcMxBoolAccess Mx) CreateVm()
    {
        var plc = new FakePlcMbInt16Access();
        var mx = new FakePlcMxBoolAccess();
        var vm = new SettingsViewModel(new FakeDeviceSettingsService(), new FakeConnectionTester(), plc, new FakeErrorCollector(), mx,
            mbMonitorPollInterval: PollInterval);
        return (vm, plc, mx);
    }

    /// <summary>轮询等待条件满足（后台轮询与测试线程并发）。</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "等待条件超时");
            await Task.Delay(PollInterval);
        }
    }

    [Fact]
    public void 默认三行且未监听()
    {
        var (vm, _, _) = CreateVm();

        Assert.Equal(4, vm.MbMonitors.Count);
        Assert.All(vm.MbMonitors, m =>
        {
            Assert.False(m.IsListening);
            Assert.Equal("开始监听", m.ListenCaption);
            Assert.True(m.IsAddressEditable);
        });
    }

    [Fact]
    public async Task 点击监听_读取输入框地址并显示INT值()
    {
        var (vm, plc, _) = CreateVm();
        plc.ReadValues["MB3008"] = 1;
        var row = vm.MbMonitors[0];
        row.Address = "  MB3008 ";

        row.ToggleListenCommand.Execute(null);

        await WaitUntilAsync(() => row.Value == "1");
        Assert.True(row.IsListening);
        Assert.False(row.IsAddressEditable);
        Assert.Equal("停止监听", row.ListenCaption);

        // 值变化后跟随刷新
        plc.ReadValues["MB3008"] = -7;
        await WaitUntilAsync(() => row.Value == "-7");
    }

    [Fact]
    public async Task 地址为空_不读取并提示()
    {
        var (vm, plc, _) = CreateVm();
        var row = vm.MbMonitors[1];
        row.Address = "   ";

        row.ToggleListenCommand.Execute(null);
        await Task.Delay(TimeSpan.FromMilliseconds(PollInterval.TotalMilliseconds * 5));

        Assert.Equal("请先填写地址", row.Value);
        Assert.False(row.IsListening);
        Assert.False(row.ToggleListenCommand.CanExecute(null));
    }

    [Fact]
    public async Task 再次点击_停止监听且数值保留()
    {
        var (vm, plc, _) = CreateVm();
        plc.ReadValues["MB100"] = 42;
        var row = vm.MbMonitors[2];
        row.Address = "MB100";
        row.ToggleListenCommand.Execute(null);
        await WaitUntilAsync(() => row.Value == "42");

        row.ToggleListenCommand.Execute(null);
        plc.ReadValues["MB100"] = 43;
        await Task.Delay(TimeSpan.FromMilliseconds(PollInterval.TotalMilliseconds * 10));

        Assert.False(row.IsListening);
        Assert.True(row.IsAddressEditable);
        Assert.Equal("42", row.Value);
    }

    [Fact]
    public async Task 读取失败_显示原因并继续轮询()
    {
        var (vm, plc, _) = CreateVm();
        var row = vm.MbMonitors[0];
        row.Address = "MB200";
        plc.ThrowOnRead = new InvalidOperationException("PLC 未连接，无法读取");

        row.ToggleListenCommand.Execute(null);
        await WaitUntilAsync(() => row.Value.Contains("PLC 未连接"));
        Assert.True(row.IsListening);

        plc.ThrowOnRead = null;
        plc.ReadValues["MB200"] = 5;
        await WaitUntilAsync(() => row.Value == "5");
    }

    [Fact]
    public async Task 三行独立监听各自地址()
    {
        var (vm, plc, _) = CreateVm();
        plc.ReadValues["MB1"] = 11;
        plc.ReadValues["MB2"] = 22;
        plc.ReadValues["MB3"] = 33;
        for (var i = 0; i < 3; i++)
        {
            vm.MbMonitors[i].Address = $"MB{i + 1}";
            vm.MbMonitors[i].ToggleListenCommand.Execute(null);
        }

        // 末行为 MX（BOOL），不在此监听
        var mbRows = vm.MbMonitors.Take(3).ToList();
        await WaitUntilAsync(() => mbRows.All(m => m.Value.Length > 0));
        await WaitUntilAsync(() => mbRows.Select(m => m.Value).SequenceEqual(new[] { "11", "22", "33" }));
        Assert.All(mbRows, m => Assert.True(m.IsListening));
        Assert.False(vm.MbMonitors[3].IsListening);
        Assert.Empty(plc.Writes);
    }
}

/// <summary>
/// 设置页地址监听 MX 行单元测试：末行为 MX 位地址（BOOL），点击按钮后轮询读取并显示 1 / 0；只读，不向 PLC 写入。
/// </summary>
public sealed class SettingsMxMonitorTests
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    [Fact]
    public async Task MX行_读取输入框地址并显示BOOL值()
    {
        var plc = new FakePlcMbInt16Access();
        var mx = new FakePlcMxBoolAccess();
        var vm = new SettingsViewModel(new FakeDeviceSettingsService(), new FakeConnectionTester(), plc, new FakeErrorCollector(), mx,
            mbMonitorPollInterval: PollInterval);

        Assert.Equal(4, vm.MbMonitors.Count);
        var row = vm.MbMonitors[3];
        Assert.Contains("MX", row.AddressToolTip);

        row.Address = " MX200.6 ";
        row.ToggleListenCommand.Execute(null);
        await Task.Delay(TimeSpan.FromMilliseconds(PollInterval.TotalMilliseconds * 5));
        Assert.Equal("0", row.Value);

        mx.ReadValues["MX200.6"] = true;
        await Task.Delay(TimeSpan.FromMilliseconds(PollInterval.TotalMilliseconds * 5));
        Assert.Equal("1", row.Value);

        row.ToggleListenCommand.Execute(null);
        Assert.False(row.IsListening);
        Assert.Contains("MX200.6", mx.Reads);
        Assert.Empty(plc.Writes);
    }
}
