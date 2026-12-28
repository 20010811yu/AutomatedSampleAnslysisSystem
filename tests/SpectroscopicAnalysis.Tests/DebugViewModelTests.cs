using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>调试页容器（光谱仪/机器人切换）ViewModel 测试。</summary>
public class DebugViewModelTests
{
    private static DebugViewModel Create()
    {
        var spectrometer = new SpectrometerDebugViewModel(
            new FakeGnrOesClient(), new FakeDeviceSettingsService(), new FakeConnectionTester(),
            new SpectroscopicAnalysis.Host.DeviceInterface.Gnr.GnrConnectionOptions(), new FakeUiDispatcher(),
            new FakeGnrHeartbeatControl());
        var robot = new AbbRobotDebugViewModel(
            new FakeAbbRobotServer(), new FakeDeviceSettingsService(),
            new SpectroscopicAnalysis.Host.DeviceInterface.Abb.AbbConnectionOptions(), new FakeUiDispatcher());
        return new DebugViewModel(spectrometer, robot);
    }

    [Fact]
    public void 构造后_默认选光谱仪面板()
    {
        var vm = Create();

        Assert.Same(vm.Spectrometer, vm.SelectedPanel);
        Assert.True(vm.IsSpectrometerSelected);
        Assert.False(vm.IsRobotSelected);
    }

    [Fact]
    public void 切换机器人_选中面板与高亮标志联动()
    {
        var vm = Create();

        vm.ShowRobotCommand.Execute(null);

        Assert.Same(vm.Robot, vm.SelectedPanel);
        Assert.True(vm.IsRobotSelected);
        Assert.False(vm.IsSpectrometerSelected);

        vm.ShowSpectrometerCommand.Execute(null);

        Assert.Same(vm.Spectrometer, vm.SelectedPanel);
        Assert.True(vm.IsSpectrometerSelected);
    }
}
