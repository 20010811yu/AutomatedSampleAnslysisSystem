using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.ViewModels;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 运动播放的连续性：规划器把空间直线切成的途经点在入队时合并为一段连续运动，整条路径只在起点和终点缓入缓出，
/// 途经点处不停顿；取放序列抽出后直接回待命位，不再有单独的抬升。
/// </summary>
public sealed class RobotMotionContinuityTests
{
    private const double Tolerance = 1e-9;

    private static double[][] Line(double[] start, int count, double step)
    {
        var points = new List<double[]> { start };
        for (var k = 1; k <= count; k++)
        {
            points.Add(new[] { start[0] + step * k, start[1], start[2], start[3], start[4], start[5] });
        }

        return points.ToArray();
    }

    [Fact]
    public void 合并运动段_连续同名且无到位动作的途经点并为一段_到位文案与处置取末位()
    {
        double[][] q =
        [
            [0, 0, 0, 0, 0, 0], [1, 0, 0, 0, 0, 0], [2, 0, 0, 0, 0, 0], [3, 0, 0, 0, 0, 0], [4, 0, 0, 0, 0, 0],
        ];
        var steps = new List<GraspStep>
        {
            new(q[0], "进场", null, SampleAction.None),
            new(q[1], "进场", null, SampleAction.None),
            new(q[2], "进场", null, SampleAction.None),
            new(q[3], "推进", null, SampleAction.None),
            new(q[4], "抓取位", "已夹住", SampleAction.Attach),
        };

        var segments = RobotAnimationViewModel.GroupSteps(steps);

        // 进场（3 个途经点）→ 推进（更名，自成一段）→ 抓取位（带到位动作）
        Assert.Equal(3, segments.Count);
        Assert.Equal("进场", segments[0].Name);
        Assert.Equal(new[] { q[0], q[1], q[2] }, segments[0].Waypoints);
        Assert.Null(segments[0].ArrivalText);
        Assert.Equal(SampleAction.None, segments[0].Action);
        Assert.Equal("推进", segments[1].Name);
        Assert.Equal(new[] { q[3] }, segments[1].Waypoints);
        Assert.Equal("抓取位", segments[2].Name);
        Assert.Equal(new[] { q[4] }, segments[2].Waypoints);
        Assert.Equal("已夹住", segments[2].ArrivalText);
        Assert.Equal(SampleAction.Attach, segments[2].Action);
    }

    [Fact]
    public void 合并运动段_带到位动作的段不与其后的同名段合并()
    {
        double[][] q = [[0, 0, 0, 0, 0, 0], [1, 0, 0, 0, 0, 0], [2, 0, 0, 0, 0, 0]];
        var steps = new List<GraspStep>
        {
            new(q[0], "下降", "到位", SampleAction.None),
            new(q[1], "下降", null, SampleAction.None),
            new(q[2], "下降", null, SampleAction.None),
        };

        var segments = RobotAnimationViewModel.GroupSteps(steps);

        Assert.Equal(2, segments.Count);
        Assert.Single(segments[0].Waypoints);
        Assert.Equal("到位", segments[0].ArrivalText);
        Assert.Equal(new[] { q[1], q[2] }, segments[1].Waypoints);
    }

    [Fact]
    public void 合并运动段_停留段的零行程段并为一段_时长按段数累计()
    {
        double[] q = [10, 20, 30, 40, 50, 60];
        var steps = Enumerable.Range(0, 6).Select(_ => new GraspStep(q, "激发中", null, SampleAction.None)).ToList();

        var segments = RobotAnimationViewModel.GroupSteps(steps);

        var segment = Assert.Single(segments);
        Assert.Equal(6, segment.Waypoints.Count);
        var legEnds = RobotAnimationViewModel.ComputeLegEnds([q, .. segment.Waypoints], 1.0);
        Assert.Equal(6 * 0.5, legEnds[^1], 6);
    }

    [Fact]
    public void 插值到终点_末帧逐位等于末位途经姿态_后续停留段不因浮点尾差被按有行程计时()
    {
        // a + (b − a) 的浮点结果可与 b 相差 1ulp（本例 137.56699999999998 ≠ 137.567）：到位帧若取插值算式的结果，
        // 作为下一段起点时零行程段会被当成有行程（时长≈0），停留总时长少算一个单位
        double[] a = [-169.261, 0, 0, 0, 0, 0];
        double[] b = [137.567, 0, 0, 0, 0, 0];
        Assert.NotEqual(b[0], a[0] + (b[0] - a[0]));

        // 到位帧 = 末位途经姿态本身（超时夹在终点亦然）
        var legEnds = RobotAnimationViewModel.ComputeLegEnds([a, b], 1.0);
        var arrived = RobotAnimationViewModel.InterpolatePath([a, b], legEnds, legEnds[^1]);
        Assert.Equal(b, arrived);
        Assert.Equal(b, RobotAnimationViewModel.InterpolatePath([a, b], legEnds, 99));

        // 以到位帧为起点的停留段：每程仍为零行程、取时长下限（2 程 = 1s，而不是 0.5s）
        var dwell = RobotAnimationViewModel.ComputeLegEnds([arrived, b, b], 1.0);
        Assert.Equal(2 * 0.5, dwell[^1], 9);
    }

    [Fact]
    public void 连续运动_依次经过每个途经姿态_整条路径首尾缓入缓出_途经点处不停顿()
    {
        // 一条 4 段的直线（每段 30°），匀速段时长 30/90 秒
        var waypoints = Line([0, 0, 0, 0, 0, 0], 4, 30.0);
        var legEnds = RobotAnimationViewModel.ComputeLegEnds(waypoints, 1.0);
        var leg = 30.0 / 90.0;
        Assert.Equal(4 * leg, legEnds[^1], 9);
        for (var k = 0; k < legEnds.Length; k++)
        {
            Assert.Equal(leg * (k + 1), legEnds[k], 9);
        }

        // 起终点：超时夹在终点，负时间夹在起点
        Assert.Equal(waypoints[^1], RobotAnimationViewModel.InterpolatePath(waypoints, legEnds, 99));
        Assert.Equal(waypoints[0], RobotAnimationViewModel.InterpolatePath(waypoints, legEnds, -1));

        // 整条路径只在首尾缓入缓出：按等间隔采样，每步位移在中段保持稳定，两端明显变小
        var total = legEnds[^1];
        const int samples = 2000;
        var frames = new double[samples + 1][];
        for (var i = 0; i <= samples; i++)
        {
            frames[i] = RobotAnimationViewModel.InterpolatePath(waypoints, legEnds, total * i / samples);
        }

        var steps = new double[samples];
        for (var i = 0; i < samples; i++)
        {
            steps[i] = Math.Abs(frames[i + 1][0] - frames[i][0]);
        }

        var middle = steps.Skip((int)(samples * 0.45)).Take((int)(samples * 0.1)).ToList();
        var middleMedian = middle.OrderBy(v => v).ToList()[middle.Count / 2];

        // 途经点处不停顿：跨过第 1~3 个途经姿态（J1 = 30/60/90）的那一步位移不低于中段中位值的一半
        foreach (var value in new[] { 30.0, 60.0, 90.0 })
        {
            var i = Enumerable.Range(0, samples).First(k => frames[k][0] <= value && value < frames[k + 1][0]);
            Assert.True(steps[i] > 0.5 * middleMedian, $"经过 J1={value} 的途经姿态时每步位移 {steps[i]:F4}，中段 {middleMedian:F4}（应为同一量级，不得停顿）");
        }

        // 首尾缓入缓出：起点、终点处每步位移不足中段中位值的 1%
        Assert.True(steps[0] < 0.01 * middleMedian, $"起点每步位移 {steps[0]:F5}，中段 {middleMedian:F4}");
        Assert.True(steps[^1] < 0.01 * middleMedian, $"终点每步位移 {steps[^1]:F5}，中段 {middleMedian:F4}");

        // 精确经过每个途经姿态（J1 二分求经过时刻，六轴均应等于该途经姿态）
        foreach (var waypoint in waypoints)
        {
            double lo = 0, hi = total;
            for (var _ = 0; _ < 100; _++)
            {
                var mid = (lo + hi) / 2;
                if (RobotAnimationViewModel.InterpolatePath(waypoints, legEnds, mid)[0] < waypoint[0])
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            Assert.True(RobotAnimationViewModel.InterpolatePath(waypoints, legEnds, hi).Zip(waypoint, (a, b) => Math.Abs(a - b)).All(v => v < 1e-6));
        }

        // 单个途经姿态时与单段插值等价
        var single = Line([0, 0, 0, 0, 0, 0], 1, 30.0);
        var singleEnds = RobotAnimationViewModel.ComputeLegEnds(single, 1.0);
        for (var t = 0.0; t <= 1.0; t += 0.1)
        {
            Assert.Equal(RobotAnimationViewModel.Interpolate(single[0], single[1], t), RobotAnimationViewModel.InterpolatePath(single, singleEnds, t * singleEnds[^1]));
        }
    }

    [Fact]
    public void 连续运动_段时长_零行程取下限_过短运动整段取下限()
    {
        var ends = RobotAnimationViewModel.ComputeLegEnds([[0, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0]], 1.0);
        Assert.Equal(1.0, ends[^1], 9);

        // 三个各 1° 的短段：不设每段下限，整段按比例放慢到 0.5s 下限
        var shortLine = Line([0, 0, 0, 0, 0, 0], 3, 1.0);
        var shortEnds = RobotAnimationViewModel.ComputeLegEnds(shortLine, 1.0);
        Assert.Equal(0.5, shortEnds[^1], 9);
        Assert.Equal(shortEnds[^1] / 3, shortEnds[0], 6);
        Assert.Equal(shortEnds[^1] * 2 / 3, shortEnds[1], 6);
    }

    [Fact]
    public void 取放序列_抽出后直接回待命位_不再单独抬升()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        var pick = RobotGraspPlanner.PlanPick(scene.Slots["A13"], "A13", "A13", placement, RobotPoses.Home, null, scene.Slots);
        var put = RobotGraspPlanner.PlanReturn(scene.Slots["A13"], "A13", "A13", placement, RobotPoses.Home, null, scene.Slots);

        Assert.NotNull(pick);
        Assert.NotNull(put);
        Assert.DoesNotContain(pick!.Steps, s => s.Name.Contains("抬升", StringComparison.Ordinal));
        Assert.DoesNotContain(put!.Steps, s => s.Name.Contains("抬升", StringComparison.Ordinal));
        Assert.Contains(pick.Steps, s => s.Action == SampleAction.Attach);
        Assert.Contains(put.Steps, s => s.Action == SampleAction.Detach);

        // 抽出（取出）/ 退出（放回）之后紧接回到待命位
        var pullEnd = pick.Steps.ToList().FindLastIndex(s => s.Name.StartsWith("取出 A13", StringComparison.Ordinal));
        Assert.StartsWith("待命位（货架A）", pick.Steps[pullEnd + 1].Name);
        var exitEnd = put.Steps.ToList().FindLastIndex(s => s.Name.Contains("退出", StringComparison.Ordinal));
        Assert.StartsWith("待命位（货架A）", put.Steps[exitEnd + 1].Name);
    }

    [Fact]
    public void 各动作序列_每条直线或折线的途经点同名_可合并为一段连续运动()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        var context = new CollisionContext(null, []);
        var sequences = new (string Name, GraspSequence? Sequence)[]
        {
            ("取出 A13", RobotGraspPlanner.PlanPick(scene.Slots["A13"], "A13", "A13", placement, RobotPoses.Home, context, scene.Slots)),
            ("放回 B16", RobotGraspPlanner.PlanReturn(scene.Slots["B16"], "B16", "B16", placement, RobotPoses.Home, context, scene.Slots)),
            ("归档盒2", RobotArchivePlanner.Plan(RobotArchivePlanner.Box(2)!, placement, RobotPoses.Home, context)),
            ("激发", RobotSparkPlanner.Plan(placement, RobotPoses.Home, context)),
            ("测厚", RobotThicknessPlanner.Plan(placement, RobotPoses.Home, context)),
            ("激光打标", RobotMarkPlanner.Plan(placement, RobotPoses.Home, context)),
            ("视觉拍照", RobotVisionPlanner.Plan(placement, RobotPoses.Home, context)),
            ("废料放置", RobotWastePlanner.Plan(placement, RobotPoses.Home, context)),
        };

        foreach (var (name, sequence) in sequences)
        {
            Assert.True(sequence is not null, $"「{name}」无可达的无碰撞路径");
            var steps = sequence!.Steps;

            // 合并不改变途经姿态序列，也不丢失到位文案与样品处置
            var merged = RobotAnimationViewModel.GroupSteps(steps);
            Assert.Equal(steps.Select(s => s.Angles).ToList(), merged.SelectMany(s => s.Waypoints).ToList());
            Assert.Equal(steps[^1].ArrivalText, merged[^1].ArrivalText);
            Assert.Equal(steps.Where(s => s.Action != SampleAction.None).Select(s => s.Action).ToList(),
                merged.Where(s => s.Action != SampleAction.None).Select(s => s.Action).ToList());

            // 至少有一处合并（直线被切成途经点）
            Assert.True(merged.Count < steps.Count, $"「{name}」没有可合并的途经点");
            Assert.True(merged[^1].Name.StartsWith("待命位（", StringComparison.Ordinal), $"「{name}」末段应为回到待命位");
        }
    }

    [Fact]
    public void 各动作序列_目标点为对应工位作业点_取出放回为库位中心()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        var context = new CollisionContext(null, []);

        // 取出/放回：目标点 = 库位中心（slots.json）
        var pick = RobotGraspPlanner.PlanPick(scene.Slots["A13"], "A13", "A13", placement, RobotPoses.Home, context, scene.Slots)!;
        var put = RobotGraspPlanner.PlanReturn(scene.Slots["B16"], "B16", "B16", placement, RobotPoses.Home, context, scene.Slots)!;
        AssertVec3(scene.Slots["A13"], pick.TargetWorld, 1e-6);
        AssertVec3(scene.Slots["B16"], put.TargetWorld, 1e-6);

        // 各工位：目标点 = 规划器点位（工具点世界坐标）
        var spark = RobotSparkPlanner.Plan(placement, RobotPoses.Home, context)!;
        AssertVec3(new Vec3(RobotSparkPlanner.CenterWorld.X, RobotSparkPlanner.CenterWorld.Y, RobotSparkPlanner.SparkToolZ), spark.TargetWorld, 1e-6);

        var archive = RobotArchivePlanner.Plan(RobotArchivePlanner.Box(2)!, placement, RobotPoses.Home, context)!;
        AssertVec3(RobotArchivePlanner.ToolCenterWorld(RobotArchivePlanner.Box(2)!), archive.TargetWorld, 1e-6);

        var waste = RobotWastePlanner.Plan(placement, RobotPoses.Home, context)!;
        AssertVec3(RobotWastePlanner.ToolCenterWorld, waste.TargetWorld, 1e-6);

        // 测厚 / 打标 / 视觉：目标点 = 悬停位工具点（世界坐标 = 点位 XY、按样品厚度折算的 Z）
        var thickness = RobotThicknessPlanner.Plan(placement, RobotPoses.Home, context)!;
        Assert.NotNull(thickness.TargetWorld);
        var mark = RobotMarkPlanner.Plan(placement, RobotPoses.Home, context)!;
        AssertVec3(new Vec3(RobotMarkPlanner.CenterWorld.X, RobotMarkPlanner.CenterWorld.Y, RobotMarkPlanner.MarkSurfaceZ - RobotMarkPlanner.SampleThickness / 2), mark.TargetWorld, 1e-6);
        var vision = RobotVisionPlanner.Plan(placement, RobotPoses.Home, context)!;
        AssertVec3(new Vec3(RobotVisionPlanner.CenterWorld.X, RobotVisionPlanner.CenterWorld.Y, RobotVisionPlanner.CaptureSurfaceZ - RobotVisionPlanner.SampleThickness / 2), vision.TargetWorld, 1e-6);
    }

    private static void AssertVec3(Vec3 expected, Vec3? actual, double tolerance)
    {
        Assert.NotNull(actual);
        Assert.True(Math.Abs(expected.X - actual!.Value.X) <= tolerance && Math.Abs(expected.Y - actual.Value.Y) <= tolerance
            && Math.Abs(expected.Z - actual.Value.Z) <= tolerance,
            $"目标点 ({actual.Value.X},{actual.Value.Y},{actual.Value.Z}) 应为 ({expected.X},{expected.Y},{expected.Z})");
    }
}
