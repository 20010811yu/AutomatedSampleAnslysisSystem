using System.Windows.Media.Media3D;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.ViewModels;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 机器人运动学与货架抓取规划测试：正运动学与三维视口的 WPF 嵌套旋转变换链一致、逆解可还原任意位姿、
/// 全部货架库位均可规划出限幅内的"预抓取→抓取"两段姿态，且抓取位工具点精确落在库位中心。
/// </summary>
public sealed class RobotKinematicsTests
{
    private const double Tolerance = 1e-6;

    /// <summary>按三维视口的做法组装嵌套 RotateTransform3D（J6 最内层 → J1 最外层）并变换点。</summary>
    private static Point3D ViewportTransform(double[] q, Point3D p)
    {
        var result = p;
        for (var i = 5; i >= 0; i--)
        {
            var pivot = RobotKinematics.Pivots[i];
            var transform = new RotateTransform3D(
                new AxisAngleRotation3D(new Vector3D(RobotKinematics.Axes[i].X, RobotKinematics.Axes[i].Y, RobotKinematics.Axes[i].Z), q[i]),
                pivot.X, pivot.Y, pivot.Z);
            result = transform.Transform(result);
        }

        return result;
    }

    [Fact]
    public void 正运动学_零位时工具点与姿态均为零位值()
    {
        var pose = RobotKinematics.Forward(RobotPoses.Home);

        Assert.Equal(RobotKinematics.ToolCenterHome, pose.Position);
        Assert.True(pose.Orientation.Equals(Mat3.Identity));
    }

    [Theory]
    [InlineData(new[] { 0d, 0, 0, 0, 0, 0 })]
    [InlineData(new[] { 90d, 45, -60, 90, -30, 180 })]
    [InlineData(new[] { -60d, -40, 50, -135, 60, -90 })]
    [InlineData(new[] { 41.2, 35.0, -57.9, 120.5, 41.7, -75.3 })]
    [InlineData(new[] { -50d, 20, -110, -200, 95, 300 })]
    public void 正运动学_与视口WPF嵌套旋转变换链一致(double[] q)
    {
        var pose = RobotKinematics.Forward(q);

        // 位置：工具点经 WPF 变换链后的落点
        var tcp = RobotKinematics.ToolCenterHome;
        var byWpf = ViewportTransform(q, new Point3D(tcp.X, tcp.Y, tcp.Z));
        Assert.Equal(pose.Position.X, byWpf.X, 6);
        Assert.Equal(pose.Position.Y, byWpf.Y, 6);
        Assert.Equal(pose.Position.Z, byWpf.Z, 6);

        // 姿态：三个单位轴向量经 WPF 变换链后的方向 = 旋转矩阵的三个列向量
        foreach (var (axis, col) in new[] { (new Vec3(1, 0, 0), 0), (new Vec3(0, 1, 0), 1), (new Vec3(0, 0, 1), 2) })
        {
            var tip = ViewportTransform(q, new Point3D(tcp.X + axis.X, tcp.Y + axis.Y, tcp.Z + axis.Z));
            var dir = new Vec3(tip.X - byWpf.X, tip.Y - byWpf.Y, tip.Z - byWpf.Z);
            Assert.Equal(pose.Orientation[0, col], dir.X, 6);
            Assert.Equal(pose.Orientation[1, col], dir.Y, 6);
            Assert.Equal(pose.Orientation[2, col], dir.Z, 6);
        }
    }

    [Theory]
    [InlineData(new[] { 0d, 0, 0, 0, 0, 0 })]
    [InlineData(new[] { 90d, 45, -60, 90, -30, 180 })]
    [InlineData(new[] { -60d, -40, 50, -135, 60, -90 })]
    [InlineData(new[] { 41.2, 35.0, -57.9, 120.5, 41.7, -75.3 })]
    [InlineData(new[] { 120d, 60, -100, -80, 110, 40 })]
    [InlineData(new[] { -140d, 10, -30, 200, -120, -200 })]
    public void 逆运动学_还原任意限幅内位姿(double[] q)
    {
        var target = RobotKinematics.Forward(q);

        var solution = RobotKinematics.Inverse(target.Position, target.Orientation, RobotPoses.Home);

        Assert.NotNull(solution);
        Assert.True(RobotPoses.IsWithinLimits(solution!));
        var actual = RobotKinematics.Forward(solution!);
        Assert.Equal(target.Position.X, actual.Position.X, 6);
        Assert.Equal(target.Position.Y, actual.Position.Y, 6);
        Assert.Equal(target.Position.Z, actual.Position.Z, 6);
        Assert.True(target.Orientation.Equals(actual.Orientation));
    }

    [Fact]
    public void 逆运动学_超出臂长返回null()
    {
        var far = new Vec3(5000, 0, 500);

        Assert.Null(RobotKinematics.Inverse(far, Mat3.Identity, RobotPoses.Home));
    }

    [Fact]
    public void 逆运动学_贴近竖轴的位姿无有效臂形返回null()
    {
        // 腕心落在肩部正上方极近处（两连杆无法折叠到位）
        Assert.Null(RobotKinematics.Inverse(new Vec3(0, 0, 1200), Mat3.Rx(90), RobotPoses.Home));
    }

    [Fact]
    public void 抓取规划_全部货架库位均可达且工具点对准库位中心()
    {
        var scene = RobotSceneAssets.Current;

        Assert.NotNull(scene.Placement);
        Assert.Equal(57, scene.Slots.Count);

        foreach (var (code, slotWorld) in scene.Slots.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            var plan = RobotGraspPlanner.Plan(slotWorld, scene.Placement!, RobotPoses.Home);

            Assert.True(plan is not null, $"库位 {code} 无可达抓取解");
            Assert.True(RobotPoses.IsWithinLimits(plan!.PreGrasp), $"库位 {code} 预抓取位超轴限幅");
            Assert.True(RobotPoses.IsWithinLimits(plan.Grasp), $"库位 {code} 抓取位超轴限幅");

            // 抓取位：工具点 = 库位中心；夹爪竖直（工具 Z = 世界 +Z）、沿进给方向水平朝向库位
            var grasp = RobotKinematics.Forward(plan.Grasp);
            var graspWorld = scene.Placement!.ToWorld(grasp.Position);
            Assert.Equal(slotWorld.X, graspWorld.X, 6);
            Assert.Equal(slotWorld.Y, graspWorld.Y, 6);
            Assert.Equal(slotWorld.Z, graspWorld.Z, 6);
            var orientationWorld = Mat3.Rz(scene.Placement.RotZDeg) * grasp.Orientation;
            Assert.Equal(1.0, Vec3.Dot(orientationWorld * new Vec3(0, 0, 1), new Vec3(0, 0, 1)), 9);
            Assert.Equal(1.0, Vec3.Dot(orientationWorld * new Vec3(1, 0, 0), plan.ApproachWorld), 9);

            // 预抓取位：沿进给反方向退让，姿态与抓取位相同
            var pre = RobotKinematics.Forward(plan.PreGrasp);
            var preWorld = scene.Placement!.ToWorld(pre.Position);
            var back = slotWorld - plan.ApproachWorld * RobotGraspPlanner.StandOffMillimeters;
            Assert.Equal(back.X, preWorld.X, 6);
            Assert.Equal(back.Y, preWorld.Y, 6);
            Assert.Equal(back.Z, preWorld.Z, 6);
            Assert.True(pre.Orientation.Equals(grasp.Orientation));
        }
    }

    [Fact]
    public void 抓取规划_货架A沿世界正X进给_货架B沿世界负Y进给()
    {
        var scene = RobotSceneAssets.Current;

        var a = RobotGraspPlanner.Plan(scene.Slots["A13"], scene.Placement!, RobotPoses.Home);
        var b = RobotGraspPlanner.Plan(scene.Slots["B10"], scene.Placement!, RobotPoses.Home);

        Assert.Equal(new Vec3(1, 0, 0), a!.ApproachWorld);
        Assert.Equal(new Vec3(0, -1, 0), b!.ApproachWorld);
    }

    [Fact]
    public async Task 抓取库位_经预抓取位推进到抓取位并停留()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier())
        {
            SelectedSpeed = "150%",
        };
        var scene = RobotSceneAssets.Current;
        var slot = scene.Slots["A12"];

        Assert.True(vm.GraspSlot("A12", "TS-AL9985"));
        Assert.True(vm.IsMoving);
        Assert.Contains("预抓取位", vm.CurrentActionText);

        var arrived = await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(40));
        Assert.True(arrived, $"未在时限内到位：{vm.CurrentActionText}");

        Assert.Equal("已抓取：A12（TS-AL9985）", vm.CurrentActionText);
        var tcpWorld = scene.Placement!.ToWorld(RobotKinematics.Forward(vm.JointAngles).Position);
        Assert.Equal(slot.X, tcpWorld.X, 3);
        Assert.Equal(slot.Y, tcpWorld.Y, 3);
        Assert.Equal(slot.Z, tcpWorld.Z, 3);
        vm.StopMotionCommand.Execute(null);
    }

    [Fact]
    public void 抓取库位_库位无三维坐标时提示且不启动()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        Assert.False(vm.GraspSlot("Z99", null));
        Assert.Contains("缺少三维坐标", vm.CurrentActionText);
        Assert.False(vm.IsMoving);
        vm.StopMotionCommand.Execute(null);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50);
        }

        return condition();
    }
}
