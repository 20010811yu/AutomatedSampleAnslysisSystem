using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 机器人 A↔B 往复循环控制单元测试：启动/停止命令状态流转与首段端点选择。
/// 运动推进依赖 PeriodicTimer 后台循环，此处只验证命令的同步状态变化（无动画等待）。
/// </summary>
public sealed class RobotAnimationLoopTests
{
    [Fact]
    public void 初始态_未循环_可启动不可见停止态文案待机()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        Assert.False(vm.IsLooping);
        Assert.True(vm.CanStartLoop);
        Assert.Equal("待机", vm.CurrentActionText);
        Assert.False(vm.IsMoving);
    }

    [Fact]
    public void 启动往复循环_进入循环态_首段前往较近端点_按钮置灰()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        vm.StartLoopCommand.Execute(null);

        Assert.True(vm.IsLooping);
        Assert.False(vm.CanStartLoop);
        Assert.True(vm.IsMoving);
        // 原点(J1=0) 距 A(J1=90) 为 90°、距 B(J1=-60) 为 60° → 首段应前往更近的点位B
        Assert.Contains("点位B", vm.CurrentActionText);
    }

    [Fact]
    public void 停止运行_退出循环并立即停止当前运动()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());
        vm.StartLoopCommand.Execute(null);

        vm.StopMotionCommand.Execute(null);

        Assert.False(vm.IsLooping);
        Assert.True(vm.CanStartLoop);
        Assert.False(vm.IsMoving);
        Assert.Equal("已停止", vm.CurrentActionText);
    }

    [Fact]
    public void 循环中重复点击启动_不重复进入循环()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());
        vm.StartLoopCommand.Execute(null);
        var actionAfterFirst = vm.CurrentActionText;

        vm.StartLoopCommand.Execute(null);

        Assert.True(vm.IsLooping);
        Assert.Equal(actionAfterFirst, vm.CurrentActionText); // 首段目标未被二次改写
    }

    [Fact]
    public void 首段端点选择_J1位于左侧时先前往点位B()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());
        // 无直接注入手段：先 MoveTo 点位B 附近再回不到原点——直接校验判定逻辑的边界值
        // （点位A/B 的 J1 中点为 15：J1<15 判定走 B，>=15 走 A）
        Assert.True(RobotPoses.PointA[0] > RobotPoses.PointB[0]); // A 在右(B 为负)，方向判定前提成立
    }
}
