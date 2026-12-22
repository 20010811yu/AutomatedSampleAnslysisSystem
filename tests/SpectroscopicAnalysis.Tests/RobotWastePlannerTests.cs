using System.IO;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.SctStrategy;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.ViewModels;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>废料放置动作规划（点位与规则见 RobotWastePlanner）的可达性与路径校验。</summary>
public sealed class RobotWastePlannerTests
{
    private static readonly Lazy<ObstacleHeightMap> Map = new(() => ObstacleHeightMap.FromStl(
        RobotSceneAssets.Current.StaticSceneFiles
            .Select(f => Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", f.Replace('/', Path.DirectorySeparatorChar)))
            .ToArray(),
        RobotSceneAssets.Current.Slots.Values));

    [Fact]
    public void 废料点位_在传感器正上方_落在滑槽开口范围内_上方可停留()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        Assert.NotNull(placement);

        // 点位 = 传感器感测面正上方，高度 = 槽底最高点 + 悬停高度
        var point = RobotWastePlanner.ToolCenterWorld;
        Assert.Equal(RobotWastePlanner.SensorFaceWorld.X, point.X);
        Assert.Equal(RobotWastePlanner.SensorFaceWorld.Y, point.Y);
        Assert.Equal(RobotWastePlanner.TroughFloorTopZ + RobotWastePlanner.HoverHeight, point.Z);

        // 传感器在滑槽内：X 在底面范围内（X878.3~1191.0），Y 在两侧壁之间（Y212.5~296.5）
        Assert.InRange(RobotWastePlanner.SensorFaceWorld.X, 878.3, 1191.0);
        Assert.InRange(RobotWastePlanner.SensorFaceWorld.Y, 212.5, 296.5);

        // 该格为槽底实心柱（栅格按三角形包围盒保守记录，与槽底最高点相当）；槽顶全程敞开，上方只有相机支架的悬空底面
        Assert.InRange(Map.Value.Height(point.X, point.Y), RobotWastePlanner.TroughFloorTopZ - 5, RobotWastePlanner.TroughFloorTopZ + 5);
        Assert.True(Map.Value.Ceiling(point.X, point.Y) > point.Z + RobotCollision.SampleRadius, "点位上方净空不足");

        // 点位持样不碰撞（工具轴沿径向背向基座）；再下探 30mm 则样品圆柱触到槽底 → 碰撞
        var context = new CollisionContext(Map.Value, new List<Vec3>());
        var tcp = placement.ToRobotFrame(point);
        var radial = new Vec3(tcp.X, tcp.Y, 0).Normalized();
        var orientation = Mat3.FromColumns(radial, Vec3.Cross(new Vec3(0, 0, 1), radial), new Vec3(0, 0, 1));
        var atPoint = RobotKinematics.InverseAll(tcp, orientation).FirstOrDefault(q => !RobotCollision.Collides(q, placement, context, carrying: true));
        Assert.NotNull(atPoint);
        var lower = RobotKinematics.Inverse(new Vec3(tcp.X, tcp.Y, tcp.Z - 30), orientation, atPoint);
        Assert.NotNull(lower);
        Assert.True(RobotCollision.Collides(lower, placement, context, carrying: true));
    }

    [Fact]
    public void 废料点位_从原点出发有无碰撞路径_下放到位对准点位()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        var context = new CollisionContext(Map.Value, scene.Slots.Values.ToList());
        var sequence = RobotWastePlanner.Plan(placement, RobotPoses.Home, context);

        Assert.True(sequence is not null, $"废料点位 {RobotWastePlanner.ToolCenterWorld} 无可达的无碰撞路径");
        var steps = sequence!.Steps;
        Assert.StartsWith("废料放置完成：", steps[^1].ArrivalText);
        Assert.Contains("夹爪已空", steps[^1].ArrivalText);
        var dwellSteps = steps.Where(s => s.Name.Contains("放置中", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(dwellSteps);

        // 停留末位松开夹爪（放置完成不再抓取）：整个序列恰有一个 Release，落在停留段的最后一步；其余步骤均不处置样品
        var releaseIndex = steps.ToList().FindIndex(s => s.Action == SampleAction.Release);
        Assert.True(releaseIndex >= 0, "废料放置序列缺少松开夹爪的步骤");
        Assert.Same(dwellSteps[^1], steps[releaseIndex]);
        Assert.Contains("已松开夹爪", steps[releaseIndex].ArrivalText);
        Assert.All(steps.Where((_, i) => i != releaseIndex), s => Assert.Equal(SampleAction.None, s.Action));

        // 逐段复核：到松开为止持样、松开后空夹，全部运动段均在限幅内且无碰撞
        var from = RobotPoses.Home;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            Assert.True(RobotPoses.IsWithinLimits(step.Angles), $"段「{step.Name}」超轴限幅");
            Assert.False(RobotCollision.PathCollides(from, step.Angles, placement, context, carrying: i <= releaseIndex), $"段「{step.Name}」与障碍相交");
            from = step.Angles;
        }

        // 停留段全部为零行程：按播放流程衔接，在废料点位的停留时长恰为 WasteDwellSeconds，松开动作随停留段合并保留
        var frame = (double[])RobotPoses.Home.Clone();
        var dwellChecked = false;
        foreach (var segment in RobotAnimationViewModel.GroupSteps(steps))
        {
            IReadOnlyList<double[]> waypoints = [frame, .. segment.Waypoints];
            var legEnds = RobotAnimationViewModel.ComputeLegEnds(waypoints, 1.0);
            if (segment.Name.Contains("放置中", StringComparison.Ordinal))
            {
                Assert.Equal(dwellSteps.Count, segment.Waypoints.Count);
                Assert.Equal(RobotWastePlanner.WasteDwellSeconds, legEnds[^1], 6);
                Assert.Equal(SampleAction.Release, segment.Action);
                dwellChecked = true;
            }

            frame = RobotAnimationViewModel.InterpolatePath(waypoints, legEnds, legEnds[^1]);
        }

        Assert.True(dwellChecked, "废料放置序列缺少停留段");

        // 废料停留段：工具点水平对准传感器、悬在槽底最高点上方；夹爪竖直（工具 Z = 世界 +Z）
        var dwell = steps.First(s => s.Name.Contains("放置中", StringComparison.Ordinal)).Angles;
        var dwellWorld = placement.ToWorld(RobotKinematics.Forward(dwell).Position);
        Assert.Equal(RobotWastePlanner.SensorFaceWorld.X, dwellWorld.X, 3);
        Assert.Equal(RobotWastePlanner.SensorFaceWorld.Y, dwellWorld.Y, 3);
        Assert.Equal(RobotWastePlanner.ToolCenterWorld.Z, dwellWorld.Z, 3);
        Assert.True(dwellWorld.Z - RobotCollision.SampleRadius > RobotWastePlanner.TroughFloorTopZ, "样品底部应悬在槽底之上");
        var orientationWorld = Mat3.Rz(placement.RotZDeg) * RobotKinematics.Forward(dwell).Orientation;
        Assert.Equal(1.0, Vec3.Dot(orientationWorld * new Vec3(0, 0, 1), new Vec3(0, 0, 1)), 6);

        // 下放段为竖直直线：悬停点与废料点位同一水平位置，相差一个退距
        var hover = steps.Last(s => s.Name.EndsWith("进场", StringComparison.Ordinal)).Angles;
        var hoverWorld = placement.ToWorld(RobotKinematics.Forward(hover).Position);
        Assert.Equal(dwellWorld.X, hoverWorld.X, 3);
        Assert.Equal(dwellWorld.Y, hoverWorld.Y, 3);
        Assert.Equal(RobotWastePlanner.RetreatMillimeters, hoverWorld.Z - dwellWorld.Z, 3);
    }

    [Fact]
    public async Task 废料放置_未持样时提示且不启动()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        Assert.False(await vm.WastePlaceAsync());
        Assert.Contains("未持有样品", vm.CurrentActionText);
        Assert.False(vm.IsMoving);
        vm.StopMotionCommand.Execute(null);
    }

    [Fact]
    public async Task 废料放置_持样后下放到废料点位停留_停留结束松开样品_结束夹爪为空()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        // 先从手动进料位取出生产样
        await vm.ManualFeedCommand.ExecuteAsync(null);
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"取出未完成：{vm.CurrentActionText}");
        Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);

        await vm.WastePlaceCommand.ExecuteAsync(null);
        Assert.True(vm.IsMoving, $"废料放置未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"废料放置未完成：{vm.CurrentActionText}");
        Assert.Equal("废料放置完成：样品已放入废料滑槽，夹爪已空，已回到待命位（废料），等待指令", vm.CurrentActionText);
        // 放置完成不再抓取：夹爪为空；手动进料位生产样不绑定档案，仍记为常驻
        Assert.Null(vm.CarriedSampleCode);
        Assert.Null(vm.CarriedSampleAngles);
        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[RobotAnimationViewModel.ManualFeedCode]);
        vm.StopMotionCommand.Execute(null);
    }

    [Fact]
    public async Task 废料放置_货架B的SCT样放入废料滑槽后_档案级联删除_三维库位腾空_归档留痕保留()
    {
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample
        {
            SampleId = "TS-ZL104S", SampleType = SampleType.TypeStd, RackPosition = "B12",
            Status = SampleStatus.Disabled, IsActive = false, CurrentThickness = 4, MinThickness = 5, MaxUsageCount = 30,
        });
        var logs = new FakeSctOperationLogRepository();
        var errors = new FakeErrorCollector();
        var notifier = new SampleDataChangeNotifier();
        var engine = new SctStrategyEngine(new FakeSctPolicyStore(), samples, logs, errors);
        var archive = new SctSampleArchiveService(samples, logs, engine, errors, new SystemLogCollector(), notifier);
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), samples, notifier, archive);
        Assert.Equal(RackSlotItem.StateDisabled, vm.SlotStates["B12"]);

        // 从货架B 取出该过薄禁用的控样，放到废料滑槽（不合格样品的处置路径）
        Assert.True(await vm.GraspSlotAsync("B12", "TS-ZL104S"), $"取出未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"取出未完成：{vm.CurrentActionText}");
        Assert.Equal("B12", vm.CarriedSampleCode);
        Assert.True(await vm.WastePlaceAsync(), $"废料放置未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"废料放置未完成：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => samples.Store.Count == 0, TimeSpan.FromSeconds(10)), "放置后档案未级联删除");
        Assert.True(await WaitUntilAsync(() => !vm.SlotStates.ContainsKey("B12"), TimeSpan.FromSeconds(10)), "三维货架库位未腾空");

        Assert.Null(vm.CarriedSampleCode);
        Assert.Equal("废料放置完成：样品已放入废料滑槽，夹爪已空，已回到待命位（废料），等待指令", vm.CurrentActionText);
        Assert.Equal(["TS-ZL104S"], samples.DeletedPairWithChildren);
        var trace = Assert.Single(logs.Store, l => l.OperationType == SctTaskType.Archive);
        Assert.Equal("TS-ZL104S", trace.SampleId);
        Assert.Contains(RobotAnimationViewModel.WasteTarget, trace.TriggerReason);
        Assert.Empty(errors.Collected);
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
