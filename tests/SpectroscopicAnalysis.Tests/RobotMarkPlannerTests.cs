using System.IO;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.ViewModels;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>激光打标动作规划（点位与规则见 RobotMarkPlanner）的可达性与路径校验。</summary>
public sealed class RobotMarkPlannerTests
{
    private static readonly Lazy<ObstacleHeightMap> Map = new(() => ObstacleHeightMap.FromStl(
        RobotSceneAssets.Current.StaticSceneFiles
            .Select(f => Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", f.Replace('/', Path.DirectorySeparatorChar)))
            .ToArray(),
        RobotSceneAssets.Current.Slots.Values));

    [Fact]
    public void 打标点位_打标面距打标头焦距164_从原点出发有无碰撞路径()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        Assert.NotNull(placement);

        // 打标面 = 样品上表面；工具点为样品中心，再下沉半个厚度
        Assert.Equal(RobotMarkPlanner.BottomZ - 164.0, RobotMarkPlanner.MarkSurfaceZ, 6);
        var tcpWorld = new Vec3(RobotMarkPlanner.CenterWorld.X, RobotMarkPlanner.CenterWorld.Y,
            RobotMarkPlanner.MarkSurfaceZ - RobotMarkPlanner.SampleThickness / 2);
        var context = new CollisionContext(Map.Value, scene.Slots.Values.ToList());
        var sequence = RobotMarkPlanner.Plan(placement, RobotPoses.Home, context);

        Assert.True(sequence is not null, $"打标点位 {tcpWorld} 无可达的无碰撞路径");
        var steps = sequence!.Steps;
        Assert.StartsWith("打标完成：", steps[^1].ArrivalText);
        Assert.Contains(steps, s => s.Name.Contains("打标中", StringComparison.Ordinal));
        Assert.DoesNotContain(steps, s => s.Action != SampleAction.None);

        // 逐段复核（持样）：全部运动段均在限幅内且无碰撞
        var from = RobotPoses.Home;
        foreach (var step in steps)
        {
            Assert.True(RobotPoses.IsWithinLimits(step.Angles), $"段「{step.Name}」超轴限幅");
            Assert.False(RobotCollision.PathCollides(from, step.Angles, placement, context, carrying: true), $"段「{step.Name}」与障碍相交");
            from = step.Angles;
        }

        // 打标停留段：工具点（样品中心）水平对准 scanner+lens 中心、位于打标面下方半个厚度；夹爪竖直（被打标面朝上）
        var hover = steps.First(s => s.Name.Contains("打标中", StringComparison.Ordinal)).Angles;
        var hoverWorld = placement.ToWorld(RobotKinematics.Forward(hover).Position);
        Assert.Equal(RobotMarkPlanner.CenterWorld.X, hoverWorld.X, 3);
        Assert.Equal(RobotMarkPlanner.CenterWorld.Y, hoverWorld.Y, 3);
        Assert.Equal(tcpWorld.Z, hoverWorld.Z, 3);
        var orientationWorld = Mat3.Rz(placement.RotZDeg) * RobotKinematics.Forward(hover).Orientation;
        Assert.Equal(1.0, Vec3.Dot(orientationWorld * new Vec3(0, 0, 1), new Vec3(0, 0, 1)), 6);
    }

    [Fact]
    public void 悬空障碍_打标机下方可通过_其余设备不受影响()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;

        // 打标头正下方：不再记为实心柱（实心柱高度 0），但底面高度 = 打标机最低点
        Assert.Equal(0.0, Map.Value.Height(RobotMarkPlanner.CenterWorld.X, RobotMarkPlanner.CenterWorld.Y));
        // 栅格 25mm 一格，取格内最低点：与打标机最低点（990.1）相差不超过一格内的高差
        Assert.InRange(Map.Value.Ceiling(RobotMarkPlanner.CenterWorld.X, RobotMarkPlanner.CenterWorld.Y), RobotMarkPlanner.BottomZ, RobotMarkPlanner.BottomZ + 10);
        Assert.Equal(ObstacleHeightMap.NoCeiling, Map.Value.Ceiling(345, -215));   // 测厚结构处上方无悬空设备

        // 打标位姿态：持样不碰撞；工具点抬高到顶入打标机（样品上表面高过底面）→ 碰撞
        var context = new CollisionContext(Map.Value, new List<Vec3>());
        var tcp = placement.ToRobotFrame(new Vec3(RobotMarkPlanner.CenterWorld.X, RobotMarkPlanner.CenterWorld.Y,
            RobotMarkPlanner.MarkSurfaceZ - RobotMarkPlanner.SampleThickness / 2));
        var radial = new Vec3(tcp.X, tcp.Y, 0).Normalized();
        var orientation = Mat3.FromColumns(radial, Vec3.Cross(new Vec3(0, 0, 1), radial), new Vec3(0, 0, 1));
        var atMark = RobotKinematics.InverseAll(tcp, orientation).First(q => !RobotCollision.Collides(q, placement, context, carrying: true));
        Assert.False(RobotCollision.Collides(atMark, placement, context, carrying: true));

        // 打标位：样品上表面 = 打标面（距打标头底面 164mm），样品近似圆柱的顶部仍在悬空障碍底面之下
        var toolWorld = placement.ToWorld(RobotKinematics.Forward(atMark).Position);
        Assert.Equal(RobotMarkPlanner.MarkSurfaceZ, toolWorld.Z + RobotMarkPlanner.SampleThickness / 2, 3);
        Assert.True(toolWorld.Z + RobotCollision.SampleRadius < Map.Value.Ceiling(toolWorld.X, toolWorld.Y));

        // 悬空规则对无悬空设备处无影响：测厚位上方的原点姿态工具点远低于"无上限"
        Assert.False(RobotCollision.Collides(RobotPoses.Home, placement, context, carrying: true));

        // 其余静态设备仍按实心柱处理（不受悬空规则影响）
        Assert.True(Map.Value.Height(800, -500) > 300, "光谱仪壳体应为障碍");
    }

    [Fact]
    public async Task 激光打标_未持样时提示且不启动()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        Assert.False(await vm.LaserMarkAsync());
        Assert.Contains("未持有样品", vm.CurrentActionText);
        Assert.False(vm.IsMoving);
        vm.StopMotionCommand.Execute(null);
    }

    [Fact]
    public async Task 激光打标_持样后到打标头下方对焦停留_结束仍在夹爪中()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());
        var scene = RobotSceneAssets.Current;

        // 先从手动进料位取出生产样（厚度 8mm）
        await vm.ManualFeedCommand.ExecuteAsync(null);
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"取出未完成：{vm.CurrentActionText}");
        Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);

        await vm.LaserMarkCommand.ExecuteAsync(null);
        Assert.True(vm.IsMoving, $"激光打标未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"激光打标未完成：{vm.CurrentActionText}");
        Assert.Equal("打标完成：已退离打标位，样品仍在夹爪中，已回到待命位（激光打标），等待指令", vm.CurrentActionText);

        // 样品仍在夹爪中；打标停留段的工具点高度 = 打标面 − 生产样半个厚度（对焦 164mm）
        Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);
        var plan = RobotMarkPlanner.Plan(scene.Placement!, RobotPoses.Home,
            new CollisionContext(Map.Value, new List<Vec3>()), RobotMarkPlanner.ProductionSampleThickness)!;
        var hover = plan.Steps.First(s => s.Name.Contains("打标中", StringComparison.Ordinal)).Angles;
        var hoverWorld = scene.Placement!.ToWorld(RobotKinematics.Forward(hover).Position);
        Assert.Equal(RobotMarkPlanner.MarkSurfaceZ - RobotMarkPlanner.ProductionSampleThickness / 2, hoverWorld.Z, 3);
        vm.StopMotionCommand.Execute(null);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(50);
        }

        return true;
    }
}
