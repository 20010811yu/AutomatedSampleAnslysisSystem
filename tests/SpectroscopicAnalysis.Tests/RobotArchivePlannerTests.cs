using System.IO;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.SampleManager;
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
        Assert.Contains(steps, s => s.Name.Contains("放置中", StringComparison.Ordinal));
        Assert.DoesNotContain(steps, s => s.Action != SampleAction.None);

        // 逐段复核（持样）：全部运动段均在限幅内且无碰撞
        var from = RobotPoses.Home;
        foreach (var step in steps)
        {
            Assert.True(RobotPoses.IsWithinLimits(step.Angles), $"段「{step.Name}」超轴限幅");
            Assert.False(RobotCollision.PathCollides(from, step.Angles, placement, context, carrying: true), $"段「{step.Name}」与障碍相交");
            from = step.Angles;
        }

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
    public async Task 归档_持样后下放到归档盒停留_结束仍在夹爪中(int number)
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        // 先从手动进料位取出生产样
        await vm.ManualFeedCommand.ExecuteAsync(null);
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"取出未完成：{vm.CurrentActionText}");
        Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);

        Assert.True(await vm.ArchiveAsync(number), $"归档盒{number} 未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"归档盒{number} 未完成：{vm.CurrentActionText}");
        Assert.Equal($"归档完成：已离开归档盒{number}，样品仍在夹爪中，已回到待命位（归档），等待指令", vm.CurrentActionText);
        Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);
        vm.StopMotionCommand.Execute(null);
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

        // 末位完整走一遍：选中归档盒6 → 到位停留后提升退离
        vm.SelectedArchiveBox = "归档盒6";
        Assert.True(await vm.ArchiveAsync(6), $"归档盒6 未启动：{vm.CurrentActionText}");
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"归档盒6 未完成：{vm.CurrentActionText}");
        Assert.Equal("归档完成：已离开归档盒6，样品仍在夹爪中，已回到待命位（归档），等待指令", vm.CurrentActionText);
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
