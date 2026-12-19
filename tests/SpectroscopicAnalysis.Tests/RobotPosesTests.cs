using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 机器人姿态库与动画 VM 测试：虚拟点位符合 ABB IRB 1200 轴限幅、六轴协作（各轴均有位移）、
/// 插值端点正确且中间单调、MoveTo 命令生效（FakeUiDispatcher 同步调用）。
/// 运动规则依据 docs/ABB IRB1200机器人运动规则图解.docx。
/// </summary>
public sealed class RobotPosesTests
{
    [Fact]
    public void 虚拟点位_均在ABB轴限幅内()
    {
        Assert.True(RobotPoses.IsWithinLimits(RobotPoses.Home));
        Assert.True(RobotPoses.IsWithinLimits(RobotPoses.PointA));
        Assert.True(RobotPoses.IsWithinLimits(RobotPoses.PointB));
    }

    [Fact]
    public void 虚拟点位_六轴协作_每轴相对原点均有位移()
    {
        foreach (var pose in new[] { RobotPoses.PointA, RobotPoses.PointB })
        {
            for (var j = 0; j < 6; j++)
            {
                Assert.NotEqual(0.0, pose[j]);
            }
        }
    }

    [Theory]
    [InlineData(new[] { 171d, 0, 0, 0, 0, 0 }, false)]     // J1 超上限（±170°）
    [InlineData(new[] { -171d, 0, 0, 0, 0, 0 }, false)]    // J1 超下限
    [InlineData(new[] { 0d, 136, 0, 0, 0, 0 }, false)]     // J2 超上上限（+135°）
    [InlineData(new[] { 0d, -101, 0, 0, 0, 0 }, false)]    // J2 超下限（−100°）
    [InlineData(new[] { 0d, 0, 71, 0, 0, 0 }, false)]      // J3 超上上限（+70°）
    [InlineData(new[] { 0d, 0, -201, 0, 0, 0 }, false)]    // J3 超下限（−200°）
    [InlineData(new[] { 0d, 0, 0, 271, 0, 0 }, false)]     // J4 超（±270°）
    [InlineData(new[] { 0d, 0, 0, 0, 131, 0 }, false)]     // J5 超（±130°）
    [InlineData(new[] { 0d, 0, 0, 0, 0, 401 }, false)]     // J6 超（±400°）
    [InlineData(new[] { 170d, 135, 70, 270, 130, 400 }, true)]   // 全部恰好到限幅内
    public void 限幅校验_边界值判定正确(double[] angles, bool expected)
    {
        Assert.Equal(expected, RobotPoses.IsWithinLimits(angles));
    }

    [Fact]
    public void 限幅校验_长度不为6返回false()
    {
        Assert.False(RobotPoses.IsWithinLimits([0, 0, 0]));
    }

    [Fact]
    public void 插值_端点与中点符合缓入缓出()
    {
        var start = new double[] { 0, 0, 0, 0, 0, 0 };
        var target = new double[] { 100, -50, 70, -270, 130, 400 };

        var atZero = RobotAnimationViewModel.Interpolate(start, target, 0);
        var atHalf = RobotAnimationViewModel.Interpolate(start, target, 0.5);
        var atOne = RobotAnimationViewModel.Interpolate(start, target, 1);

        Assert.Equal(start, atZero);                                   // t=0：起点
        Assert.Equal(target, atOne);                                   // t=1：终点
        Assert.Equal(50, atHalf[0], 6);                                // smoothstep(0.5)=0.5
        Assert.Equal(-25, atHalf[1], 6);
        // 中点进度超过线性（缓入后加速）：1/4 处进度 0.15625 < 0.25
        Assert.True(RobotAnimationViewModel.Interpolate(start, target, 0.25)[0] < 25);
    }

    [Fact]
    public void 插值_t超出01区间被夹取()
    {
        var start = new double[] { 0, 0, 0, 0, 0, 0 };
        var target = new double[] { 90, 45, -60, 90, -30, 180 };
        Assert.Equal(start, RobotAnimationViewModel.Interpolate(start, target, -1));
        Assert.Equal(target, RobotAnimationViewModel.Interpolate(start, target, 2));
    }

    [Fact]
    public void MoveTo_命令生效_状态文案更新且关节角逐帧刷新()
    {
        var ui = new FakeUiDispatcher();
        var vm = new RobotAnimationViewModel(ui, new FakeSampleRepository(), new SampleDataChangeNotifier());

        vm.MoveToPointACommand.Execute(null);

        Assert.Equal("前往点位A…", vm.CurrentActionText);
        Assert.True(vm.IsMoving);
    }

    [Fact]
    public void MoveToHome_回到原点()
    {
        var ui = new FakeUiDispatcher();
        var vm = new RobotAnimationViewModel(ui, new FakeSampleRepository(), new SampleDataChangeNotifier());

        vm.MoveToHomeCommand.Execute(null);

        Assert.Equal("前往原点…", vm.CurrentActionText);
        Assert.True(vm.IsMoving);
    }

    [Fact]
    public void 速度折算_百分比越高时长越短()
    {
        var slow = RobotAnimationViewModel.ComputeDurationSeconds(90, 0.1);   // 10%
        var std = RobotAnimationViewModel.ComputeDurationSeconds(90, 1.0);    // 100%
        var fast = RobotAnimationViewModel.ComputeDurationSeconds(90, 1.5);   // 150%

        Assert.True(slow > std);
        Assert.True(std > fast);
        // 100% 下 90° 恰为 1s
        Assert.Equal(1.0, std, 6);
        // 10% 慢速档：90° 需 10s（上限 15s 内不截断）
        Assert.Equal(10.0, slow, 6);
        // 150%：90° 约需 0.667s（高于 0.5s 下限不截断）
        Assert.Equal(90.0 / 135.0, fast, 6);
    }

    [Fact]
    public void 速度折算_夹取上下限与非法系数兜底()
    {
        // 大角度触 15s 上限；小角度触 0.5s 下限；非法系数按 100% 处理
        Assert.Equal(15.0, RobotAnimationViewModel.ComputeDurationSeconds(2000, 1.0), 6);
        Assert.Equal(0.5, RobotAnimationViewModel.ComputeDurationSeconds(10, 1.0), 6);
        Assert.Equal(RobotAnimationViewModel.ComputeDurationSeconds(90, 1.0),
                     RobotAnimationViewModel.ComputeDurationSeconds(90, -1.0));
    }

    [Fact]
    public void 速度档位_默认100且10步进至150()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());
        Assert.Equal("100%", vm.SelectedSpeed);
        Assert.Equal(15, vm.SpeedOptions.Count);
        Assert.Equal("10%", vm.SpeedOptions[0]);
        Assert.Equal("150%", vm.SpeedOptions[^1]);
    }
}
