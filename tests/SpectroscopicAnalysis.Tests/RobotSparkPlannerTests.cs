using System.IO;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.ViewModels;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>激发台动作规划（点位与规则见 RobotSparkPlanner）的可达性与路径校验。</summary>
public sealed class RobotSparkPlannerTests
{
    private static readonly Lazy<ObstacleHeightMap> Map = new(() => ObstacleHeightMap.FromStl(
        RobotSceneAssets.Current.StaticSceneFiles
            .Select(f => Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", f.Replace('/', Path.DirectorySeparatorChar)))
            .ToArray(),
        RobotSceneAssets.Current.Slots.Values));

    [Fact]
    public void 激发点位_夹具按悬空设备计入_台面到夹具底面之间可通过()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        Assert.NotNull(placement);
        Assert.Contains("scene/spark_stand.stl", scene.StaticSceneFiles);

        // 点位在电极与夹具之间：该格台面仍为实心柱（栅格按三角形包围盒保守记录，可略高于台面），夹具只记底面高度
        Assert.InRange(Map.Value.Height(RobotSparkPlanner.CenterWorld.X, RobotSparkPlanner.CenterWorld.Y),
            RobotSparkPlanner.TableSurfaceZ - 5, RobotSparkPlanner.TableSurfaceZ + 5);
        Assert.InRange(Map.Value.Ceiling(RobotSparkPlanner.CenterWorld.X, RobotSparkPlanner.CenterWorld.Y),
            RobotSparkPlanner.ClampBottomZ, RobotSparkPlanner.ClampBottomZ + 10);

        // 夹具轴线正下方是台面上的激发口（无台面，开口下方为激发腔）：该格无实心台面，上方底面即夹具底面
        Assert.True(Map.Value.Height(RobotSparkPlanner.CenterWorld.X, RobotSparkPlanner.ClampAxisY) < RobotSparkPlanner.TableSurfaceZ - 50);
        Assert.InRange(Map.Value.Ceiling(RobotSparkPlanner.CenterWorld.X, RobotSparkPlanner.ClampAxisY),
            RobotSparkPlanner.ClampBottomZ, RobotSparkPlanner.ClampBottomZ + 10);

        // 工具点在台面与夹具之间：持样不碰撞；抬到顶入夹具 → 碰撞
        var context = new CollisionContext(Map.Value, new List<Vec3>());
        var tcp = placement.ToRobotFrame(new Vec3(RobotSparkPlanner.CenterWorld.X, RobotSparkPlanner.CenterWorld.Y, RobotSparkPlanner.SparkToolZ));
        var radial = new Vec3(tcp.X, tcp.Y, 0).Normalized();
        var orientation = Mat3.FromColumns(radial, Vec3.Cross(new Vec3(0, 0, 1), radial), new Vec3(0, 0, 1));
        var atStand = RobotKinematics.InverseAll(tcp, orientation).First(q => !RobotCollision.Collides(q, placement, context, carrying: true));
        Assert.False(RobotCollision.Collides(atStand, placement, context, carrying: true));
        var intoClamp = RobotKinematics.Inverse(new Vec3(tcp.X, tcp.Y, RobotSparkPlanner.ClampBottomZ - 20), orientation, atStand);
        Assert.NotNull(intoClamp);
        Assert.True(RobotCollision.Collides(intoClamp, placement, context, carrying: true));
    }

    [Fact]
    public void 激发点位_从原点出发有无碰撞路径_到位对中激发点位()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        var context = new CollisionContext(Map.Value, scene.Slots.Values.ToList());
        var sequence = RobotSparkPlanner.Plan(placement, RobotPoses.Home, context);

        Assert.True(sequence is not null, $"激发点位 {RobotSparkPlanner.CenterWorld} 无可达的无碰撞路径");
        var steps = sequence!.Steps;
        Assert.StartsWith("激发完成：", steps[^1].ArrivalText);
        Assert.Contains(steps, s => s.Name.Contains("激发中", StringComparison.Ordinal));
        Assert.DoesNotContain(steps, s => s.Action != SampleAction.None);

        // 逐段复核（持样）：全部运动段均在限幅内且无碰撞
        var from = RobotPoses.Home;
        foreach (var step in steps)
        {
            Assert.True(RobotPoses.IsWithinLimits(step.Angles), $"段「{step.Name}」超轴限幅");
            Assert.False(RobotCollision.PathCollides(from, step.Angles, placement, context, carrying: true), $"段「{step.Name}」与障碍相交");
            from = step.Angles;
        }

        // 激发停留段：工具点水平对准夹具轴线、位于台面上方与夹具底面之间；夹爪竖直
        var spark = steps.First(s => s.Name.Contains("激发中", StringComparison.Ordinal)).Angles;
        var sparkWorld = placement.ToWorld(RobotKinematics.Forward(spark).Position);
        Assert.Equal(RobotSparkPlanner.CenterWorld.X, sparkWorld.X, 3);
        Assert.Equal(RobotSparkPlanner.CenterWorld.Y, sparkWorld.Y, 3);
        Assert.Equal(RobotSparkPlanner.SparkToolZ, sparkWorld.Z, 3);
        Assert.InRange(sparkWorld.Z, RobotSparkPlanner.TableSurfaceZ, RobotSparkPlanner.ClampBottomZ);
        var orientationWorld = Mat3.Rz(placement.RotZDeg) * RobotKinematics.Forward(spark).Orientation;
        Assert.Equal(1.0, Vec3.Dot(orientationWorld * new Vec3(0, 0, 1), new Vec3(0, 0, 1)), 6);
    }

    [Fact]
    public void 激发停留_样品放到激发点后固定等待15秒再退离()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        var context = new CollisionContext(Map.Value, scene.Slots.Values.ToList());
        var sequence = RobotSparkPlanner.Plan(placement, RobotPoses.Home, context);
        Assert.True(sequence is not null, $"激发点位 {RobotSparkPlanner.CenterWorld} 无可达的无碰撞路径");

        // 「激发完成」信号暂未接入：停留段文案标明固定等待，段数 = 停留时长 ÷ 单段时长
        const string dwellKey = "激发中";
        var dwell = sequence!.Steps.Where(s => s.Name.Contains(dwellKey, StringComparison.Ordinal)).ToList();
        var expectedCount = Math.Max(1, (int)Math.Ceiling(RobotSparkPlanner.SparkDwellSeconds / RobotSparkPlanner.DwellSegmentSeconds));
        Assert.Equal(15.0, RobotSparkPlanner.SparkDwellSeconds, 6);
        Assert.Equal(expectedCount, dwell.Count);
        Assert.Contains("固定等待 15s", dwell[0].Name, StringComparison.Ordinal);

        // 按播放流程逐段衔接（上一段末帧 = 插值到其总时长，作为下一段起点）：停留段并为一段，总时长 = 段数 × 单段时长 = 15s
        var frame = (double[])RobotPoses.Home.Clone();
        var dwellChecked = false;
        foreach (var segment in RobotAnimationViewModel.GroupSteps(sequence.Steps))
        {
            IReadOnlyList<double[]> waypoints = [frame, .. segment.Waypoints];
            var legEnds = RobotAnimationViewModel.ComputeLegEnds(waypoints, 1.0);
            if (segment.Name.Contains(dwellKey, StringComparison.Ordinal))
            {
                Assert.Equal(expectedCount, segment.Waypoints.Count);
                Assert.Equal(RobotSparkPlanner.SparkDwellSeconds, legEnds[^1], 6);
                dwellChecked = true;
            }

            frame = RobotAnimationViewModel.InterpolatePath(waypoints, legEnds, legEnds[^1]);
        }

        Assert.True(dwellChecked, "激发序列缺少停留段");
    }

    [Fact]
    public async Task 激发_未持样时提示且不启动()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        Assert.False(await vm.SparkStandAsync());
        Assert.Contains("未持有样品", vm.CurrentActionText);
        Assert.False(vm.IsMoving);
        vm.StopMotionCommand.Execute(null);
    }

    [Fact]
    public async Task 激发_持样后到激发点位停留_结束仍在夹爪中()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        // 先从手动进料位取出生产样
        await vm.ManualFeedCommand.ExecuteAsync(null);
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"取出未完成：{vm.CurrentActionText}");
        Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);

        await vm.SparkStandCommand.ExecuteAsync(null);
        Assert.True(vm.IsMoving, $"激发未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"激发未完成：{vm.CurrentActionText}");
        Assert.Equal("激发完成：已退离激发台，样品仍在夹爪中，已回到待命位（激发），等待指令", vm.CurrentActionText);
        Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);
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
