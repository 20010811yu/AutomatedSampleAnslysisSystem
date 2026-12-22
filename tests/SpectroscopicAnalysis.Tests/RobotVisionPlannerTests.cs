using System.IO;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.ViewModels;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>视觉拍照动作规划（点位与规则见 RobotVisionPlanner）的可达性与路径校验。</summary>
public sealed class RobotVisionPlannerTests
{
    private static readonly Lazy<ObstacleHeightMap> Map = new(() => ObstacleHeightMap.FromStl(
        RobotSceneAssets.Current.StaticSceneFiles
            .Select(f => Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", f.Replace('/', Path.DirectorySeparatorChar)))
            .ToArray(),
        RobotSceneAssets.Current.Slots.Values));

    [Fact]
    public void 视觉点位_样品中心对准方孔落在矩形框内_距镜头工作距离固定()
    {
        Assert.Equal(58.0, RobotVisionPlanner.FrameSizeMillimeters, 6);
        Assert.Equal(779.1, RobotVisionPlanner.BracketBottomZ, 3);
        Assert.Equal(RobotVisionPlanner.BracketBottomZ - RobotVisionPlanner.ClearanceBelowBracket, RobotVisionPlanner.CaptureSurfaceZ, 6);

        // 样品中心（水平）对准方孔中心 → 落在矩形框内；偏出半边长则不在
        Assert.True(RobotVisionPlanner.IsInsideFrame(new Vec3(RobotVisionPlanner.CenterWorld.X, RobotVisionPlanner.CenterWorld.Y, 0)));
        Assert.True(RobotVisionPlanner.IsInsideFrame(new Vec3(RobotVisionPlanner.CenterWorld.X + 28, RobotVisionPlanner.CenterWorld.Y - 29, 0)));
        Assert.False(RobotVisionPlanner.IsInsideFrame(new Vec3(RobotVisionPlanner.CenterWorld.X + 30, RobotVisionPlanner.CenterWorld.Y, 0)));
    }

    [Fact]
    public void 视觉点位_从原点出发有无碰撞路径_拍照位在方孔中心正下方且在支架之下()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        Assert.NotNull(placement);

        var context = new CollisionContext(Map.Value, scene.Slots.Values.ToList());
        var sequence = RobotVisionPlanner.Plan(placement, RobotPoses.Home, context, RobotVisionPlanner.ProductionSampleThickness);

        Assert.True(sequence is not null, $"视觉点位 {RobotVisionPlanner.CenterWorld} 无可达的无碰撞路径");
        var steps = sequence!.Steps;
        Assert.StartsWith("视觉拍照完成：", steps[^1].ArrivalText);
        Assert.Contains(steps, s => s.Name.Contains("拍照中", StringComparison.Ordinal));
        Assert.DoesNotContain(steps, s => s.Action != SampleAction.None);

        // 逐段复核（持样）：全部运动段均在轴限幅内且无碰撞
        var from = RobotPoses.Home;
        foreach (var step in steps)
        {
            Assert.True(RobotPoses.IsWithinLimits(step.Angles), $"段「{step.Name}」超轴限幅");
            Assert.False(RobotCollision.PathCollides(from, step.Angles, placement, context, carrying: true), $"段「{step.Name}」与障碍相交");
            from = step.Angles;
        }

        // 拍照停留段：工具点（样品中心）水平对准方孔中心，上表面 = 拍摄面；夹爪竖直（被拍摄面朝上）
        var capture = steps.First(s => s.Name.Contains("拍照中", StringComparison.Ordinal)).Angles;
        var captureWorld = placement.ToWorld(RobotKinematics.Forward(capture).Position);
        Assert.Equal(RobotVisionPlanner.CenterWorld.X, captureWorld.X, 3);
        Assert.Equal(RobotVisionPlanner.CenterWorld.Y, captureWorld.Y, 3);
        Assert.Equal(RobotVisionPlanner.CaptureSurfaceZ - RobotVisionPlanner.ProductionSampleThickness / 2, captureWorld.Z, 3);
        Assert.True(RobotVisionPlanner.IsInsideFrame(captureWorld), "样品中心应落在矩形框内");
        var orientationWorld = Mat3.Rz(placement.RotZDeg) * RobotKinematics.Forward(capture).Orientation;
        Assert.Equal(1.0, Vec3.Dot(orientationWorld * new Vec3(0, 0, 1), new Vec3(0, 0, 1)), 6);

        // 相机工作距离：镜头最低点到样品上表面
        Assert.Equal(153.3, RobotVisionPlanner.LensBottomZ - RobotVisionPlanner.CaptureSurfaceZ, 3);

        // 退离段（之后是回到待命位）：沿工具轴反方向水平退离
        var retreatWorld = placement.ToWorld(RobotKinematics.Forward(steps.Last(s => s.Name.Contains("退离", StringComparison.Ordinal)).Angles).Position);
        Assert.Equal(RobotVisionPlanner.RetreatMillimeters, (retreatWorld - captureWorld).Length, 3);
        Assert.Equal(captureWorld.Z, retreatWorld.Z, 3);
    }

    [Fact]
    public void 悬空碰撞_相机支架下方可透过_其余设备不受影响()
    {
        var placement = RobotSceneAssets.Current.Placement!;

        // 方孔中心：相机支架按悬空设备处理——不记入实心柱，仅记底面（支架最底面 779.1）；实心柱为其下真实的滑道面
        Assert.InRange(Map.Value.Height(RobotVisionPlanner.CenterWorld.X, RobotVisionPlanner.CenterWorld.Y), 450.0, 650.0);
        Assert.InRange(Map.Value.Ceiling(RobotVisionPlanner.CenterWorld.X, RobotVisionPlanner.CenterWorld.Y),
            RobotVisionPlanner.BracketBottomZ - 1, RobotVisionPlanner.BracketBottomZ + 30);

        // 拍照位：持样不碰撞；样品近似圆柱夹在滑道面与悬空底面之间
        var context = new CollisionContext(Map.Value, new List<Vec3>());
        var sequence = RobotVisionPlanner.Plan(placement, RobotPoses.Home, context)!;
        var capture = sequence.Steps.First(s => s.Name.Contains("拍照中", StringComparison.Ordinal)).Angles;
        Assert.False(RobotCollision.Collides(capture, placement, context, carrying: true));
        var toolWorld = placement.ToWorld(RobotKinematics.Forward(capture).Position);
        Assert.True(toolWorld.Z + RobotCollision.SampleRadius < Map.Value.Ceiling(toolWorld.X, toolWorld.Y));
        Assert.True(toolWorld.Z - RobotCollision.SampleRadius > Map.Value.Height(toolWorld.X, toolWorld.Y));

        // 抬高到支架内（顶入支架）→ 碰撞
        var lifted = placement.ToRobotFrame(toolWorld + new Vec3(0, 0, 120));
        var radial = new Vec3(lifted.X, lifted.Y, 0).Normalized();
        var orientation = Mat3.FromColumns(radial, Vec3.Cross(new Vec3(0, 0, 1), radial), new Vec3(0, 0, 1));
        foreach (var q in RobotKinematics.InverseAll(lifted, orientation))
        {
            Assert.True(RobotCollision.Collides(q, placement, context, carrying: true), "顶入相机支架应判碰撞");
        }

        // 其余静态设备仍按实心柱处理（不受悬空规则影响）；测厚结构处上方无悬空设备
        Assert.True(Map.Value.Height(800, -500) > 300, "光谱仪壳体应为障碍");
        Assert.Equal(ObstacleHeightMap.NoCeiling, Map.Value.Ceiling(345, -215));
    }

    [Fact]
    public async Task 视觉拍照_未持样时提示且不启动()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        Assert.False(await vm.VisionCaptureAsync());
        Assert.Contains("未持有样品", vm.CurrentActionText);
        Assert.False(vm.IsMoving);
        vm.StopMotionCommand.Execute(null);
    }

    [Fact]
    public async Task 视觉拍照_持样后到方孔中心正下方拍照停留_结束仍在夹爪中()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());
        var scene = RobotSceneAssets.Current;

        // 先从进料带A取出生产样（厚度 8mm）
        await vm.FeedACommand.ExecuteAsync(null);
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"取出未完成：{vm.CurrentActionText}");
        Assert.Equal(RobotAnimationViewModel.FeedACode, vm.CarriedSampleCode);

        await vm.VisionCaptureCommand.ExecuteAsync(null);
        Assert.True(vm.IsMoving, $"视觉拍照未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"视觉拍照未完成：{vm.CurrentActionText}");
        Assert.Equal("视觉拍照完成：已退离视觉点位，样品仍在夹爪中，已回到待命位（相机），等待指令", vm.CurrentActionText);

        // 拍照停留段的工具点 = 方孔中心正下方，上表面 = 拍摄面
        Assert.Equal(RobotAnimationViewModel.FeedACode, vm.CarriedSampleCode);
        var plan = RobotVisionPlanner.Plan(scene.Placement!, RobotPoses.Home,
            new CollisionContext(Map.Value, new List<Vec3>()), RobotVisionPlanner.ProductionSampleThickness)!;
        var capture = plan.Steps.First(s => s.Name.Contains("拍照中", StringComparison.Ordinal)).Angles;
        var captureWorld = scene.Placement!.ToWorld(RobotKinematics.Forward(capture).Position);
        Assert.Equal(RobotVisionPlanner.CaptureSurfaceZ - RobotVisionPlanner.ProductionSampleThickness / 2, captureWorld.Z, 3);
        Assert.True(RobotVisionPlanner.IsInsideFrame(captureWorld));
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
