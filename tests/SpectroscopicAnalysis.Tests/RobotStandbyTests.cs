using System.IO;
using SpectroscopicAnalysis.Host.RobotMonitor;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 按工位分组的固定待命位（分组、方位与高度见 RobotStandby）的验证：
/// 待命位自身可达且不碰撞、各组互通，且从原点或任一待命位出发去任一指令点位（其余各组待命位、全部库位、归档盒与各工位）
/// 都能规划出全程无碰撞的序列——保证机器人在任一待命位等待时，下一个指令无论是什么都能执行。
/// </summary>
public sealed class RobotStandbyTests
{
    /// <summary>按真实几何不可达的库位（腕心落入基座立柱，见 RobotKinematicsTests），不计入。</summary>
    private const string UnreachableSlot = "B30";

    private static readonly Lazy<ObstacleHeightMap> Map = new(() => ObstacleHeightMap.FromStl(
        RobotSceneAssets.Current.StaticSceneFiles
            .Select(f => Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", f.Replace('/', Path.DirectorySeparatorChar)))
            .ToArray(),
        RobotSceneAssets.Current.Slots.Values));

    private static readonly RobotStandbyGroup[] Groups = (RobotStandbyGroup[])Enum.GetValues(typeof(RobotStandbyGroup));

    private static RobotScene Scene => RobotSceneAssets.Current;

    private static RobotBasePlacement Placement => Scene.Placement!;

    /// <summary>邻近已占用样品：货架指令排除目标库位本身，其余指令取全部库位（最保守）。</summary>
    private static CollisionContext Context(string? excluding = null) =>
        new(Map.Value, Scene.Slots.Where(kv => kv.Key != excluding).Select(kv => kv.Value).ToList());

    /// <summary>一条指令：名称、起始是否持样、规划所用的碰撞环境（逐段复核用同一环境）与以给定起始姿态规划序列。</summary>
    private sealed record Command(string Name, bool StartsCarrying, CollisionContext Context, Func<IReadOnlyList<double>?, GraspSequence?> Plan);

    private static IEnumerable<Command> Commands()
    {
        foreach (var code in Scene.Slots.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (code == UnreachableSlot)
            {
                continue;
            }

            var slot = Scene.Slots[code];
            var context = Context(code);
            yield return new Command($"取出 {code}", false, context, from => RobotGraspPlanner.PlanPick(slot, code, code, Placement, from, context, Scene.Slots));
            yield return new Command($"放回 {code}", true, context, from => RobotGraspPlanner.PlanReturn(slot, code, code, Placement, from, context, Scene.Slots));
        }

        foreach (var box in RobotArchivePlanner.Boxes)
        {
            var context = Context();
            yield return new Command($"归档盒{box.Number}", true, context, from => RobotArchivePlanner.Plan(box, Placement, from, context));
        }

        var all = Context();
        yield return new Command("激发", true, all, from => RobotSparkPlanner.Plan(Placement, from, all));
        yield return new Command("测厚", true, all, from => RobotThicknessPlanner.Plan(Placement, from, all));
        yield return new Command("激光打标", true, all, from => RobotMarkPlanner.Plan(Placement, from, all));
        yield return new Command("视觉拍照", true, all, from => RobotVisionPlanner.Plan(Placement, from, all));
        yield return new Command("废料放置", true, all, from => RobotWastePlanner.Plan(Placement, from, all));
    }

    [Fact]
    public void 分组_货架待命位的方位取整个货架的中心_其余按库位号归组()
    {
        var slots = Scene.Slots;
        foreach (var (group, prefix) in new[] { (RobotStandbyGroup.RackA, "A"), (RobotStandbyGroup.RackB, "B") })
        {
            var centers = slots.Where(kv => kv.Key.Length == 3 && kv.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(kv => kv.Value).ToList();
            var anchor = RobotStandby.AnchorWorld(group, slots);
            Assert.Equal(centers.Average(c => c.X), anchor.X, 6);
            Assert.Equal(centers.Average(c => c.Y), anchor.Y, 6);
        }

        Assert.Equal(RobotStandbyGroup.RackA, RobotStandby.ForSlot("A01"));
        Assert.Equal(RobotStandbyGroup.RackA, RobotStandby.ForSlot("A25"));
        Assert.Equal(RobotStandbyGroup.RackB, RobotStandby.ForSlot("B01"));
        Assert.Equal(RobotStandbyGroup.RackB, RobotStandby.ForSlot("B32"));
        Assert.Equal(RobotStandbyGroup.Feed, RobotStandby.ForSlot("CA"));
        Assert.Equal(RobotStandbyGroup.Feed, RobotStandby.ForSlot("CB"));
        Assert.Equal(RobotStandbyGroup.Feed, RobotStandby.ForSlot("M01"));
    }

    [Fact]
    public void 待命位_各组自身可达不碰撞_自原点可达_工具竖直朝向本组方位()
    {
        var context = Context();
        foreach (var group in Groups)
        {
            var standby = RobotStandby.Of(group, Placement, Scene.Slots);
            var pose = standby.Pose(RobotPoses.Home, Placement, context, carrying: true);
            Assert.True(pose is not null, $"{standby.Name} 待命位不可达或与障碍相交");

            var tool = RobotKinematics.Forward(pose!).Position;
            Assert.Equal(standby.Tcp.X, tool.X, 3);
            Assert.Equal(standby.Tcp.Y, tool.Y, 3);
            Assert.Equal(standby.Tcp.Z, tool.Z, 3);
            Assert.Equal(standby.Radius, Math.Sqrt(tool.X * tool.X + tool.Y * tool.Y), 3);
            Assert.True(RobotPoses.IsWithinLimits(pose!));
            Assert.False(RobotCollision.Collides(pose!, Placement, context, carrying: false), $"{standby.Name} 待命位（空爪）与障碍相交");

            // 工具 Z 轴竖直向上；工具 X 轴水平指向本组方位（世界坐标）
            var orientation = Mat3.Rz(Placement.RotZDeg) * RobotKinematics.Forward(pose!).Orientation;
            Assert.Equal(1.0, Vec3.Dot(orientation * new Vec3(0, 0, 1), new Vec3(0, 0, 1)), 6);
            var anchor = RobotStandby.AnchorWorld(group, Scene.Slots);
            var toward = new Vec3(anchor.X - Placement.Position.X, anchor.Y - Placement.Position.Y, 0).Normalized();
            Assert.Equal(1.0, Vec3.Dot(orientation * new Vec3(1, 0, 0), toward), 6);

            // 自原点可达（空爪 / 持样）
            Assert.NotNull(standby.Path(RobotPoses.Home, pose!, Placement, context, carrying: false));
            Assert.NotNull(standby.Path(RobotPoses.Home, pose!, Placement, context, carrying: true));
        }
    }

    [Fact]
    public void 待命位_任意两组之间双向直达无碰撞()
    {
        var context = Context();
        var poses = Groups.ToDictionary(g => g, g => RobotStandby.Of(g, Placement, Scene.Slots).Pose(RobotPoses.Home, Placement, context, carrying: true)!);
        foreach (var a in Groups)
        {
            foreach (var b in Groups.Where(g => g != a))
            {
                var from = RobotStandby.Of(a, Placement, Scene.Slots).Pose(poses[b], Placement, context, carrying: true)!;
                Assert.False(RobotCollision.PathCollides(from, poses[b], Placement, context, carrying: true),
                    $"{RobotStandby.NameOf(a)} → {RobotStandby.NameOf(b)} 持样直达与障碍相交");
                Assert.False(RobotCollision.PathCollides(from, poses[b], Placement, context, carrying: false),
                    $"{RobotStandby.NameOf(a)} → {RobotStandby.NameOf(b)} 空爪直达与障碍相交");
            }
        }
    }

    [Fact]
    public void 任一待命位出发_任一指令均可规划出无碰撞序列()
    {
        // 起始姿态：原点 + 九个待命位
        var context = Context();
        var sources = new List<(string Name, double[] Pose)> { ("原点", RobotPoses.Home) };
        foreach (var group in Groups)
        {
            sources.Add((RobotStandby.NameOf(group), RobotStandby.Of(group, Placement, Scene.Slots).Pose(RobotPoses.Home, Placement, context, carrying: true)!));
        }

        foreach (var (source, from) in sources)
        {
            foreach (var command in Commands())
            {
                var sequence = command.Plan(from);
                Assert.True(sequence is not null, $"自「{source}」出发执行「{command.Name}」无可达的无碰撞路径");
                AssertSegmentsClear(sequence!, command, $"自「{source}」执行「{command.Name}」");
            }
        }
    }

    [Fact]
    public void 任意中途姿态出发_任一指令均可规划出无碰撞序列()
    {
        // 起始状态（模拟运动中途停止后下达新指令）：手动点位 A/B（空爪），以及取出 A13 / 放回 B16 / 归档盒2 / 激发 / 测厚 / 激光打标 / 废料放置序列的途经姿态。
        // 中途状态按实际处理：取出——夹住后持样且 A13 已空；放回——松开前持样且 B16 为空，松开后空爪且 B16 已放回；其余各序列全程持样。
        var sources = new List<(string Name, double[] Pose, bool Carrying, string? EmptySlot)>
        {
            ("点位A", RobotPoses.PointA, false, null),
            ("点位B", RobotPoses.PointB, false, null),
        };
        var pick = RobotGraspPlanner.PlanPick(Scene.Slots["A13"], "A13", "A13", Placement, RobotPoses.Home, Context("A13"), Scene.Slots)!;
        var put = RobotGraspPlanner.PlanReturn(Scene.Slots["B16"], "B16", "B16", Placement, RobotPoses.Home, Context("B16"), Scene.Slots)!;
        var holding = new (string Name, GraspSequence Sequence)[]
        {
            ("归档盒2", RobotArchivePlanner.Plan(RobotArchivePlanner.Box(2)!, Placement, RobotPoses.Home, Context())!),
            ("激发", RobotSparkPlanner.Plan(Placement, RobotPoses.Home, Context())!),
            ("测厚", RobotThicknessPlanner.Plan(Placement, RobotPoses.Home, Context())!),
            ("激光打标", RobotMarkPlanner.Plan(Placement, RobotPoses.Home, Context())!),
            ("废料放置", RobotWastePlanner.Plan(Placement, RobotPoses.Home, Context())!),
        };
        var pickAttach = pick.Steps.ToList().FindIndex(s => s.Action == SampleAction.Attach);
        var putDetach = put.Steps.ToList().FindIndex(s => s.Action == SampleAction.Detach);
        for (var i = 2; i < pick.Steps.Count - 1; i += 3)
        {
            var carried = i >= pickAttach;
            sources.Add(($"取出 A13 第{i}段", pick.Steps[i].Angles, carried, carried ? "A13" : null));
        }

        for (var i = 2; i < put.Steps.Count - 1; i += 3)
        {
            var detached = i >= putDetach;
            sources.Add(($"放回 B16 第{i}段", put.Steps[i].Angles, !detached, detached ? null : "B16"));
        }

        foreach (var (name, sequence) in holding)
        {
            for (var i = 2; i < sequence.Steps.Count - 1; i += 4)
            {
                sources.Add(($"{name} 第{i}段", sequence.Steps[i].Angles, true, null));
            }
        }

        // 指令：每类点位取代表（覆盖九个分组）；空爪只下发取出，持样只下发放回与各工位动作（同界面的持样检查）
        var targets = new[] { "A13", "A25", "B16", "B32", "CA", "M01" };
        foreach (var (source, from, carrying, empty) in sources)
        {
            // 邻近样品：全部已占用库位，去掉指令目标与中途状态里已空出的库位
            CollisionContext ContextOf(params string[] excluding) =>
                new(Map.Value, Scene.Slots.Where(kv => kv.Key != empty && !excluding.Contains(kv.Key)).Select(kv => kv.Value).ToList());
            var commands = new List<Command>();
            foreach (var code in targets)
            {
                var slot = Scene.Slots[code];
                if (empty == code)
                {
                    continue;
                }

                if (carrying)
                {
                    var ctx = ContextOf(code);
                    commands.Add(new Command($"放回 {code}", true, ctx, f => RobotGraspPlanner.PlanReturn(slot, code, code, Placement, f, ctx, Scene.Slots)));
                }
                else
                {
                    var ctx = ContextOf(code);
                    commands.Add(new Command($"取出 {code}", false, ctx, f => RobotGraspPlanner.PlanPick(slot, code, code, Placement, f, ctx, Scene.Slots)));
                }
            }

            if (carrying)
            {
                var context = ContextOf();
                var box = RobotArchivePlanner.Box(4)!;
                commands.Add(new Command("归档盒4", true, context, f => RobotArchivePlanner.Plan(box, Placement, f, context)));
                commands.Add(new Command("激发", true, context, f => RobotSparkPlanner.Plan(Placement, f, context)));
                commands.Add(new Command("测厚", true, context, f => RobotThicknessPlanner.Plan(Placement, f, context)));
                commands.Add(new Command("激光打标", true, context, f => RobotMarkPlanner.Plan(Placement, f, context)));
                commands.Add(new Command("视觉拍照", true, context, f => RobotVisionPlanner.Plan(Placement, f, context)));
                commands.Add(new Command("废料放置", true, context, f => RobotWastePlanner.Plan(Placement, f, context)));
            }

            foreach (var command in commands)
            {
                var sequence = command.Plan(from);
                Assert.True(sequence is not null, $"自「{source}」出发执行「{command.Name}」无可达的无碰撞路径");
                AssertSegmentsClear(sequence!, command, $"自「{source}」执行「{command.Name}」", from);
            }
        }
    }

    [Fact]
    public void 序列_首尾均为本组待命位_末段到位文案为等待指令()
    {
        var context = Context();
        var checks = new (string Command, RobotStandbyGroup Group, Func<GraspSequence?> Plan, string Prefix)[]
        {
            ("取出 A13", RobotStandbyGroup.RackA, () => RobotGraspPlanner.PlanPick(Scene.Slots["A13"], "A13", "A13", Placement, RobotPoses.Home, Context("A13"), Scene.Slots), "已取出：A13"),
            ("放回 B16", RobotStandbyGroup.RackB, () => RobotGraspPlanner.PlanReturn(Scene.Slots["B16"], "B16", "B16", Placement, RobotPoses.Home, Context("B16"), Scene.Slots), "已放回：B16"),
            ("进料带A夹取", RobotStandbyGroup.Feed, () => RobotGraspPlanner.PlanPick(Scene.Slots["CA"], "CA", "CA", Placement, RobotPoses.Home, Context("CA"), Scene.Slots), "已取出：CA"),
            ("归档盒2", RobotStandbyGroup.Archive, () => RobotArchivePlanner.Plan(RobotArchivePlanner.Box(2)!, Placement, RobotPoses.Home, Context()), "归档完成：已离开归档盒2，样品仍在夹爪中"),
            ("激发", RobotStandbyGroup.Spark, () => RobotSparkPlanner.Plan(Placement, RobotPoses.Home, Context()), "激发完成：已退离激发台，样品仍在夹爪中"),
            ("测厚", RobotStandbyGroup.Thickness, () => RobotThicknessPlanner.Plan(Placement, RobotPoses.Home, Context()), "测厚完成：已回转，样品仍在夹爪中"),
            ("激光打标", RobotStandbyGroup.Mark, () => RobotMarkPlanner.Plan(Placement, RobotPoses.Home, Context()), "打标完成：已退离打标位，样品仍在夹爪中"),
            ("视觉拍照", RobotStandbyGroup.Camera, () => RobotVisionPlanner.Plan(Placement, RobotPoses.Home, Context()), "视觉拍照完成：已退离视觉点位，样品仍在夹爪中"),
            ("废料放置", RobotStandbyGroup.Waste, () => RobotWastePlanner.Plan(Placement, RobotPoses.Home, Context()), "废料放置完成：已离开废料滑槽，样品仍在夹爪中"),
        };

        foreach (var (name, group, plan, prefix) in checks)
        {
            var standby = RobotStandby.Of(group, Placement, Scene.Slots);
            var sequence = plan();
            Assert.True(sequence is not null, $"「{name}」无可达的无碰撞路径");
            var steps = sequence!.Steps;

            var expected = RobotKinematics.Forward(standby.Pose(null, Placement, null, carrying: true)!);
            var first = RobotKinematics.Forward(steps[0].Angles);
            var last = RobotKinematics.Forward(steps[^1].Angles);
            Assert.Equal(expected.Position.X, first.Position.X, 3);
            Assert.Equal(expected.Position.Y, first.Position.Y, 3);
            Assert.Equal(expected.Position.Z, first.Position.Z, 3);
            Assert.Equal(expected.Position.X, last.Position.X, 3);
            Assert.Equal(expected.Position.Y, last.Position.Y, 3);
            Assert.Equal(expected.Position.Z, last.Position.Z, 3);

            var name0 = $"待命位（{standby.Name}）";
            Assert.EndsWith(name0, steps[0].Name);
            Assert.StartsWith(name0, steps[^1].Name);
            Assert.Equal($"{prefix}，已回到待命位（{standby.Name}），等待指令", steps[^1].ArrivalText);
        }
    }

    /// <summary>逐段复核：全部运动段均在限幅内且无碰撞（夹住之后持样、松开之后空爪）。</summary>
    private static void AssertSegmentsClear(GraspSequence sequence, Command command, string what, IReadOnlyList<double>? from = null)
    {
        var context = command.Context;
        var carrying = command.StartsCarrying;
        var start = from ?? RobotPoses.Home;
        foreach (var step in sequence.Steps)
        {
            Assert.True(RobotPoses.IsWithinLimits(step.Angles), $"{what}：段「{step.Name}」超轴限幅");

            var after = step.Action switch
            {
                SampleAction.Attach => true,
                SampleAction.Detach => false,
                _ => carrying,
            };
            Assert.False(RobotCollision.PathCollides(start, step.Angles, Placement, context, after),
                $"{what}：段「{step.Name}」与障碍相交");
            carrying = after;
            start = step.Angles;
        }
    }
}
