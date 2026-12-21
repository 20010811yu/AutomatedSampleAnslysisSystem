using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 设置页相机灯手动控制单元测试：相机灯 = MB3001（INT），「开」写 1、「关」写 0，
/// 写入失败时状态栏展示原因且不中断后续操作。
/// </summary>
public sealed class SettingsCameraLightTests
{
    private const string LightAddress = "MB3001";

    private static (SettingsViewModel Vm, FakePlcMbInt16Access Writer) CreateVm()
    {
        var writer = new FakePlcMbInt16Access();
        var vm = new SettingsViewModel(new FakeDeviceSettingsService(), new FakeConnectionTester(), writer, new FakeErrorCollector());
        return (vm, writer);
    }

    [Fact]
    public async Task 相机灯开_向MB3001写入INT1()
    {
        var (vm, writer) = CreateVm();

        await vm.CameraLightOnCommand.ExecuteAsync(null);

        var write = Assert.Single(writer.Writes);
        Assert.Equal(PlcAddressTable.AddrCameraLight, write.Address);
        Assert.Equal(LightAddress, write.Address);
        Assert.Equal((short)1, write.Value);
        Assert.Contains("已开", vm.CameraLightStatus);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 相机灯关_向MB3001写入INT0()
    {
        var (vm, writer) = CreateVm();

        await vm.CameraLightOffCommand.ExecuteAsync(null);

        var write = Assert.Single(writer.Writes);
        Assert.Equal(PlcAddressTable.AddrCameraLight, write.Address);
        Assert.Equal((short)0, write.Value);
        Assert.Contains("已关", vm.CameraLightStatus);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 写入失败_状态栏展示原因且忙碌态复位()
    {
        var (vm, writer) = CreateVm();
        writer.ThrowOnWrite = new InvalidOperationException("PLC 未连接，无法写入");

        await vm.CameraLightOnCommand.ExecuteAsync(null);

        Assert.Empty(writer.Writes);
        // 状态栏展示假件抛出的异常原文（PLC 未连接），忙碌态复位
        Assert.Contains("PLC 未连接", vm.CameraLightStatus);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 开关交替_写入地址与值序列正确()
    {
        var (vm, writer) = CreateVm();

        await vm.CameraLightOnCommand.ExecuteAsync(null);
        await vm.CameraLightOffCommand.ExecuteAsync(null);
        await vm.CameraLightOnCommand.ExecuteAsync(null);

        Assert.Equal(3, writer.Writes.Count);
        Assert.All(writer.Writes, w => Assert.Equal(LightAddress, w.Address));
        Assert.Equal(new[] { (short)1, (short)0, (short)1 }, writer.Writes.Select(w => w.Value).ToArray());
    }
}
