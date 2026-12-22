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

/// <summary>归档放置动作规划（点位与规则见 RobotArchivePlanner）的可达性与路径校验。</summary>
public sealed class RobotArchivePlannerTests
{
    private static readonly Lazy<ObstacleHeightMap> Map = new(() => ObstacleHeightMap.FromStl(
        RobotSceneAssets.Current.StaticSceneFiles
            .Select(f => Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", f.Replace('/', Path.DirectorySeparatorChar)))
            .ToArray(),
        RobotSceneAssets.Current.Slots.Values));

    [Fact]
    public void 归档盒_共六个_点位落在各自盒体开口范围内()
    {
        var boxes = RobotArchivePlanner.Boxes;
        Assert.Equal(6, boxes.Count);
        Assert.Equal([1, 2, 3, 4, 5, 6], boxes.Select(b => b.Number));
        Assert.Equal("guidanghe", boxes[0].CadLabel);   // CAD 容器 guidanghe006 下的对象名
        Assert.Equal(RobotAnimationViewModel.ArchiveBoxCount, boxes.Count);

        foreach (var box in boxes)
        {
            var halfX = RobotArchivePlanner.BoxLengthMillimeters / 2 - RobotArchivePlanner.WallThicknessMillimeters;
            var halfY = RobotArchivePlanner.BoxWidthMillimeters / 2 - RobotArchivePlanner.WallThicknessMillimeters;
            Assert.InRange(box.PointX, box.CenterWorld.X - halfX, box.CenterWorld.X + halfX);
            Assert.InRange(box.PointY, box.CenterWorld.Y - halfY, box.CenterWorld.Y + halfY);

            // 点位正上方自悬停点到高位无实心障碍（可从上方进入）
            Assert.Equal(0.0, Map.Value.Height(box.PointX, box.PointY));
            Assert.Equal(ObstacleHeightMap.NoCeiling, Map.Value.Ceiling(box.PointX, box.PointY));
        }

        // 右列点位避开 X≥800 上方的货架A/传送带机架：取开阔带中心，而不是盒体中心
        foreach (var box in boxes.Where(b => b.Number % 2 == 0))
        {
            Assert.Equal(RobotArchivePlanner.RightColumnPointX, box.PointX);
            Assert.NotEqual(box.CenterWorld.X, box.PointX);
        }

        // 左列点位 = 盒体中心
        foreach (var box in boxes.Where(b => b.Number % 2 == 1))
        {
            Assert.Equal(box.CenterWorld.X, box.PointX);
            Assert.Equal(box.CenterWorld.Y, box.PointY);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void 归档点位_从原点出发有无碰撞路径_下放到位对准点位(int number)
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        var box = RobotArchivePlanner.Box(number)!;
        var context = new CollisionContext(Map.Value, scene.Slots.Values.ToList());
        var sequence = RobotArchivePlanner.Plan(box, placement, RobotPoses.Home, context);

        Assert.True(sequence is not null, $"归档盒{number} 点位无可达的无碰撞路径");
        var steps = sequence!.Steps;
        Assert.StartsWith("归档完成：", steps[^1].ArrivalText);
        Assert.Contains("夹爪已空", steps[^1].ArrivalText);
        var dwellSteps = steps.Where(s => s.Name.Contains("放置中", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(dwellSteps);

        // 停留末位松开夹爪（放置完成不再抓取）：整个序列恰有一个 Release，落在停留段的最后一步；其余步骤均不处置样品
        var releaseIndex = steps.ToList().FindIndex(s => s.Action == SampleAction.Release);
        Assert.True(releaseIndex >= 0, "归档序列缺少松开夹爪的步骤");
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

        // 停留段全部为零行程：按播放流程衔接（上一段末帧 = 下一段起点），在归档点位的停留时长恰为 ArchiveDwellSeconds，
        // 松开动作随停留段合并保留（段到位即松开）
        var frame = (double[])RobotPoses.Home.Clone();
        var dwellChecked = false;
        foreach (var segment in RobotAnimationViewModel.GroupSteps(steps))
        {
            IReadOnlyList<double[]> waypoints = [frame, .. segment.Waypoints];
            var legEnds = RobotAnimationViewModel.ComputeLegEnds(waypoints, 1.0);
            if (segment.Name.Contains("放置中", StringComparison.Ordinal))
            {
                Assert.Equal(dwellSteps.Count, segment.Waypoints.Count);
                Assert.Equal(RobotArchivePlanner.ArchiveDwellSeconds, legEnds[^1], 6);
                Assert.Equal(SampleAction.Release, segment.Action);
                dwellChecked = true;
            }

            frame = RobotAnimationViewModel.InterpolatePath(waypoints, legEnds, legEnds[^1]);
        }

        Assert.True(dwellChecked, "归档序列缺少停留段");

        // 归档停留段：工具点水平对准点位，悬在盒口正上方（台面 + 悬停高度）；夹爪竖直（工具 Z = 世界 +Z）
        var dwell = steps.First(s => s.Name.Contains("放置中", StringComparison.Ordinal)).Angles;
        var dwellWorld = placement.ToWorld(RobotKinematics.Forward(dwell).Position);
        Assert.Equal(box.PointX, dwellWorld.X, 3);
        Assert.Equal(box.PointY, dwellWorld.Y, 3);
        Assert.Equal(RobotArchivePlanner.ToolCenterWorld(box).Z, dwellWorld.Z, 3);
        Assert.Equal(RobotArchivePlanner.PlatformSurfaceZ + RobotArchivePlanner.HoverHeight, dwellWorld.Z, 3);
        Assert.True(dwellWorld.Z > RobotArchivePlanner.RimZ, "点位在盒口上方");
        var orientationWorld = Mat3.Rz(placement.RotZDeg) * RobotKinematics.Forward(dwell).Orientation;
        Assert.Equal(1.0, Vec3.Dot(orientationWorld * new Vec3(0, 0, 1), new Vec3(0, 0, 1)), 6);

        // 腕心远离 J1 竖轴（不落入基座/机身区域）
        var wrist = RobotKinematics.TransformPoint(dwell, RobotKinematics.WristCenterHome, 0, 2);
        Assert.True(Math.Sqrt(wrist.X * wrist.X + wrist.Y * wrist.Y) >= 350.0, $"腕心距 J1 轴过近：{Math.Sqrt(wrist.X * wrist.X + wrist.Y * wrist.Y):F0}");

        // 下放段为竖直直线：悬停点与归档点位同一水平位置，相差一个退距
        var hover = steps.Last(s => s.Name.EndsWith("进场", StringComparison.Ordinal)).Angles;
        var hoverWorld = placement.ToWorld(RobotKinematics.Forward(hover).Position);
        Assert.Equal(dwellWorld.X, hoverWorld.X, 3);
        Assert.Equal(dwellWorld.Y, hoverWorld.Y, 3);
        Assert.Equal(RobotArchivePlanner.RetreatMillimeters, hoverWorld.Z - dwellWorld.Z, 3);
    }

    [Fact]
    public async Task 归档_未持样或序号无效时提示且不启动()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        Assert.False(await vm.ArchiveAsync(1));
        Assert.Contains("未持有样品", vm.CurrentActionText);
        Assert.False(await vm.ArchiveAsync(0));
        Assert.Contains("无效", vm.CurrentActionText);
        Assert.False(await vm.ArchiveAsync(RobotAnimationViewModel.ArchiveBoxCount + 1));
        Assert.Contains("无效", vm.CurrentActionText);
        Assert.False(vm.IsMoving);
        vm.StopMotionCommand.Execute(null);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task 归档_持样后下放到归档盒停留_停留结束松开样品_结束夹爪为空(int number)
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        // 先从手动进料位取出生产样
        await vm.ManualFeedCommand.ExecuteAsync(null);
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"取出未完成：{vm.CurrentActionText}");
        Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);

        Assert.True(await vm.ArchiveAsync(number), $"归档盒{number} 未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"归档盒{number} 未完成：{vm.CurrentActionText}");
        Assert.Equal($"归档完成：样品已放入归档盒{number}，夹爪已空，已回到待命位（归档），等待指令", vm.CurrentActionText);
        // 放置完成不再抓取：夹爪为空；手动进料位生产样不绑定档案，仍记为常驻（下一件样品到位即可再次夹取）
        Assert.Null(vm.CarriedSampleCode);
        Assert.Equal(string.Empty, vm.CarriedSampleLabel);
        Assert.Null(vm.CarriedSampleAngles);
        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[RobotAnimationViewModel.ManualFeedCode]);
        vm.StopMotionCommand.Execute(null);
    }

    [Fact]
    public async Task 归档_货架A的SCT样放入归档盒后_档案级联删除_三维库位腾空_归档留痕保留()
    {
        var (vm, samples, logs, errors) = CreateVmWithArchiveService("A05", "CTL-005", "CTL-005-T");
        Assert.Equal(RackSlotItem.StateNormal, vm.SlotStates["A05"]);

        // 从货架A 取出该 SCT 样（点击货架示意图库位 → 三维监控取出）
        Assert.True(await vm.GraspSlotAsync("A05", "CTL-005"), $"取出未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"取出未完成：{vm.CurrentActionText}");
        Assert.Equal("A05", vm.CarriedSampleCode);

        // 归档放置：停留结束松开夹爪，档案处置在后台完成
        Assert.True(await vm.ArchiveAsync(1), $"归档盒1 未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"归档盒1 未完成：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => samples.Store.Count == 0, TimeSpan.FromSeconds(10)), "放置后档案未级联删除");
        Assert.True(await WaitUntilAsync(() => !vm.SlotStates.ContainsKey("A05"), TimeSpan.FromSeconds(10)), "三维货架库位未腾空");

        // 放置完成不再抓取：夹爪为空；档案（含兼任孪生）已级联删除，归档留痕保留，全程无报警
        Assert.Null(vm.CarriedSampleCode);
        Assert.Equal("归档完成：样品已放入归档盒1，夹爪已空，已回到待命位（归档），等待指令", vm.CurrentActionText);
        Assert.Equal(["CTL-005"], samples.DeletedPairWithChildren);
        var trace = Assert.Single(logs.Store, l => l.OperationType == SctTaskType.Archive);
        Assert.Equal("CTL-005", trace.SampleId);
        Assert.Equal("Success", trace.ResultStatus);
        Assert.Contains("归档盒1", trace.TriggerReason);
        Assert.Empty(errors.Collected);
        vm.StopMotionCommand.Execute(null);
    }

    /// <summary>带归档处置服务的三维监控 VM：货架库位上放一对检查样 + 兼任控样孪生档案（同一物理样品）。</summary>
    private static (RobotAnimationViewModel Vm, FakeSampleRepository Samples, FakeSctOperationLogRepository Logs, FakeErrorCollector Errors)
        CreateVmWithArchiveService(string rack, string sampleId, string twinId)
    {
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample
        {
            SampleId = sampleId, SampleType = SampleType.Control, RackPosition = rack, PairSampleId = twinId,
            Status = SampleStatus.Normal, IsActive = true, CurrentThickness = 10, MinThickness = 5, MaxUsageCount = 30,
        });
        samples.Store.Add(new SctSample
        {
            SampleId = twinId, SampleType = SampleType.TypeStd, RackPosition = rack, PairSampleId = sampleId,
            Status = SampleStatus.Normal, IsActive = true, CurrentThickness = 10, MinThickness = 5, MaxUsageCount = 30,
        });
        var logs = new FakeSctOperationLogRepository();
        var errors = new FakeErrorCollector();
        var notifier = new SampleDataChangeNotifier();
        var engine = new SctStrategyEngine(new FakeSctPolicyStore(), samples, logs, errors);
        var archive = new SctSampleArchiveService(samples, logs, engine, errors, new SystemLogCollector(), notifier);
        return (new RobotAnimationViewModel(new FakeUiDispatcher(), samples, notifier, archive), samples, logs, errors);
    }

    [Fact]
    public async Task 归档放置_未选有效归档盒时提示且不启动()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());
        Assert.Equal(6, vm.ArchiveBoxOptions.Count);
        Assert.Equal("归档盒1", vm.SelectedArchiveBox);

        await vm.ManualFeedCommand.ExecuteAsync(null);
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"取出未完成：{vm.CurrentActionText}");

        vm.SelectedArchiveBox = "归档盒X";
        await vm.ArchiveCommand.ExecuteAsync(null);
        Assert.False(vm.IsMoving);
        Assert.Contains("无效", vm.CurrentActionText);
        vm.StopMotionCommand.Execute(null);
    }

    [Fact]
    public async Task 归档放置_下拉框选中第几个归档盒_按钮就运动到哪个归档盒()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        // 先从手动进料位取出生产样
        await vm.ManualFeedCommand.ExecuteAsync(null);
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"取出未完成：{vm.CurrentActionText}");
        Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);

        // 逐个选择归档盒1~6，启动后立即停止（只验证下拉选中项驱动目标归档盒，不等待全程）
        foreach (var option in vm.ArchiveBoxOptions)
        {
            vm.SelectedArchiveBox = option;
            await vm.ArchiveCommand.ExecuteAsync(null);
            Assert.True(vm.IsMoving, $"{option} 未启动：{vm.CurrentActionText}");
            Assert.Contains($"{option}：", vm.CurrentActionText);
            vm.StopMotionCommand.Execute(null);
            Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);
        }

        // 末位完整走一遍：选中归档盒6 → 到位停留后松开样品、空夹提升退离
        vm.SelectedArchiveBox = "归档盒6";
        Assert.True(await vm.ArchiveAsync(6), $"归档盒6 未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"归档盒6 未完成：{vm.CurrentActionText}");
        Assert.Equal("归档完成：样品已放入归档盒6，夹爪已空，已回到待命位（归档），等待指令", vm.CurrentActionText);
        Assert.Null(vm.CarriedSampleCode);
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
