using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 设置页相机灯手动控制单元测试：「相机灯开/关」按钮向 PLC MX200.6 写 1/0，
/// 写入失败时状态栏展示原因且不中断后续操作。
/// </summary>
public sealed class SettingsCameraLightTests
{
    private static (SettingsViewModel Vm, FakePlcCoilWriter Writer) CreateVm()
    {
        var writer = new FakePlcCoilWriter();
        var vm = new SettingsViewModel(new FakeDeviceSettingsService(), new FakeConnectionTester(), writer);
        return (vm, writer);
    }

    [Fact]
    public async Task 相机灯开_向MX2006写入1()
    {
        var (vm, writer) = CreateVm();

        await vm.CameraLightOnCommand.ExecuteAsync(null);

        var write = Assert.Single(writer.Writes);
        Assert.Equal(PlcAddressTable.AddrCameraLight, write.Address);
        Assert.True(write.Value);
        Assert.Contains("已开", vm.CameraLightStatus);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task 相机灯关_向MX2006写入0()
    {
        var (vm, writer) = CreateVm();

        await vm.CameraLightOffCommand.ExecuteAsync(null);

        var write = Assert.Single(writer.Writes);
        Assert.Equal(PlcAddressTable.AddrCameraLight, write.Address);
        Assert.False(write.Value);
        Assert.Contains("已关", vm.CameraLightStatus);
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
}
