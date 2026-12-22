using System.IO;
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
        Assert.Equal(60, scene.Slots.Count);   // 货架A 25 + 货架B 32 + 手动进料位 M01 + 进料带待夹取位 CA/CB

        foreach (var (code, slotWorld) in scene.Slots.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            var plan = RobotGraspPlanner.Plan(slotWorld, code, scene.Placement!, RobotPoses.Home);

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

        var a = RobotGraspPlanner.Plan(scene.Slots["A13"], "A13", scene.Placement!, RobotPoses.Home);
        Assert.Equal(new Vec3(1, 0, 0), a!.ApproachWorld);

        // 货架B（CAD 编号 B10 = 第 3 层第 2 列 X=120）：标准退距 150mm 下正对方向无逆解，演示序列缩短退距后仍正对开口进给
        var b = RobotGraspPlanner.PlanPick(scene.Slots["B10"], "B10", "B10", scene.Placement!, RobotPoses.Home, ContextWith());
        Assert.Equal(new Vec3(0, -1, 0), Assert.IsType<GraspSequence>(b).ApproachWorld);
    }

    [Fact]
    public void 取出规划_货架A正对正X进给_货架B正对负Y进给()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;

        // 邻位样品为空：侧面进给本可无碰撞，演示序列仍应正对货架开口
        foreach (var code in new[] { "A13", "A25", RobotAnimationViewModel.ManualFeedCode,
                     RobotAnimationViewModel.FeedACode, RobotAnimationViewModel.FeedBCode })
        {
            var pick = RobotGraspPlanner.PlanPick(scene.Slots[code], code, code, placement, RobotPoses.Home, ContextWith());
            Assert.Equal(new Vec3(1, 0, 0), Assert.IsType<GraspSequence>(pick).ApproachWorld);
        }

        foreach (var code in new[] { "B01", "B10", "B32" })
        {
            var pick = RobotGraspPlanner.PlanPick(scene.Slots[code], code, code, placement, RobotPoses.Home, ContextWith());
            Assert.Equal(new Vec3(0, -1, 0), Assert.IsType<GraspSequence>(pick).ApproachWorld);
        }
    }

    [Fact]
    public async Task 取出库位_夹住后抽离抬升_样品随夹爪_再点原库位放回()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier())
        {
            SelectedSpeed = "150%",
        };
        var scene = RobotSceneAssets.Current;
        var slot = scene.Slots["A12"];

        // 取出
        Assert.True(await vm.GraspSlotAsync("A12", "TS-AL9985"));
        Assert.True(vm.IsMoving);
        var arrived = await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90));
        Assert.True(arrived, $"取出未在时限内完成：{vm.CurrentActionText}");
        Assert.Equal("已取出：A12（TS-AL9985），已回到待命位（货架A），等待指令", vm.CurrentActionText);

        // 携带状态：夹住时的关节角对应的工具点 = 库位中心；当前已离开库位、停在货架A 的待命位
        Assert.Equal("A12", vm.CarriedSampleCode);
        var graspTcp = scene.Placement!.ToWorld(RobotKinematics.Forward(vm.CarriedSampleAngles!).Position);
        Assert.Equal(slot.X, graspTcp.X, 3);
        Assert.Equal(slot.Y, graspTcp.Y, 3);
        Assert.Equal(slot.Z, graspTcp.Z, 3);
        var nowTcp = scene.Placement!.ToWorld(RobotKinematics.Forward(vm.JointAngles).Position);
        var standbyTcp = RobotStandby.Of(RobotStandbyGroup.RackA, scene.Placement, scene.Slots).ToolWorld(scene.Placement);
        Assert.Equal(standbyTcp.X, nowTcp.X, 3);
        Assert.Equal(standbyTcp.Y, nowTcp.Y, 3);
        Assert.Equal(standbyTcp.Z, nowTcp.Z, 3);
        Assert.True((nowTcp - slot).Length > 100, $"取出后应离开库位回到待命位，距库位 {(nowTcp - slot).Length:F0}mm");

        // 持样时点别的库位：拒绝
        Assert.False(await vm.GraspSlotAsync("A13", "TS-X"));
        Assert.Contains("已持有", vm.CurrentActionText);

        // 再点原库位：放回
        Assert.True(await vm.GraspSlotAsync("A12", "TS-AL9985"));
        arrived = await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90));
        Assert.True(arrived, $"放回未在时限内完成：{vm.CurrentActionText}");
        Assert.Equal("已放回：A12（TS-AL9985），已回到待命位（货架A），等待指令", vm.CurrentActionText);
        Assert.Null(vm.CarriedSampleCode);
        Assert.Null(vm.CarriedSampleAngles);
        vm.StopMotionCommand.Execute(null);
    }

    [Fact]
    public async Task 手动进料_按钮取出生产样再点放回_流程与货架库位一致()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());
        var scene = RobotSceneAssets.Current;
        var slot = scene.Slots[RobotAnimationViewModel.ManualFeedCode];

        // 手动进料位不绑定样品档案，但常驻为生产样（其余货架样品抓取时它作为邻近障碍）
        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[RobotAnimationViewModel.ManualFeedCode]);

        await vm.ManualFeedCommand.ExecuteAsync(null);
        Assert.True(vm.IsMoving, $"手动进料未启动：{vm.CurrentActionText}");
        Assert.Equal("已取出：M01（生产样），已回到待命位（进料带），等待指令", await WaitAndGetTextAsync(vm));
        Assert.Equal(RobotAnimationViewModel.ManualFeedCode, vm.CarriedSampleCode);
        var graspTcp = scene.Placement!.ToWorld(RobotKinematics.Forward(vm.CarriedSampleAngles!).Position);
        Assert.Equal(slot.X, graspTcp.X, 3);
        Assert.Equal(slot.Y, graspTcp.Y, 3);
        Assert.Equal(slot.Z, graspTcp.Z, 3);

        // 再点：放回手动进料位
        await vm.ManualFeedCommand.ExecuteAsync(null);
        Assert.True(vm.IsMoving, $"放回未启动：{vm.CurrentActionText}");
        Assert.Equal("已放回：M01（生产样），已回到待命位（进料带），等待指令", await WaitAndGetTextAsync(vm));
        Assert.Null(vm.CarriedSampleCode);
        vm.StopMotionCommand.Execute(null);
    }

    [Theory]
    [InlineData(RobotAnimationViewModel.FeedACode, "进料带A生产样")]
    [InlineData(RobotAnimationViewModel.FeedBCode, "进料带B生产样")]
    public async Task 进料带夹取_按钮取出生产样再点放回_流程与手动进料一致(string code, string name)
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());
        var scene = RobotSceneAssets.Current;
        var slot = scene.Slots[code];

        // 进料带待夹取位不绑定样品档案，但常驻为生产样
        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[code]);

        var command = code == RobotAnimationViewModel.FeedACode ? vm.FeedACommand : vm.FeedBCommand;
        await command.ExecuteAsync(null);
        Assert.True(vm.IsMoving, $"{name} 未启动：{vm.CurrentActionText}");
        Assert.Equal($"已取出：{code}（{name}），已回到待命位（进料带），等待指令", await WaitAndGetTextAsync(vm));
        Assert.Equal(code, vm.CarriedSampleCode);
        var graspTcp = scene.Placement!.ToWorld(RobotKinematics.Forward(vm.CarriedSampleAngles!).Position);
        Assert.Equal(slot.X, graspTcp.X, 3);
        Assert.Equal(slot.Y, graspTcp.Y, 3);
        Assert.Equal(slot.Z, graspTcp.Z, 3);

        // 再点：放回原位
        await command.ExecuteAsync(null);
        Assert.True(vm.IsMoving, $"放回未启动：{vm.CurrentActionText}");
        Assert.Equal($"已放回：{code}（{name}），已回到待命位（进料带），等待指令", await WaitAndGetTextAsync(vm));
        Assert.Null(vm.CarriedSampleCode);
        vm.StopMotionCommand.Execute(null);
    }

    private static async Task<string> WaitAndGetTextAsync(RobotAnimationViewModel vm)
    {
        Assert.True(await WaitUntilAsync(() => !vm.IsMoving, TimeSpan.FromSeconds(90)), $"未在时限内完成：{vm.CurrentActionText}");
        return vm.CurrentActionText;
    }

    [Fact]
    public async Task 抓取库位_库位无三维坐标时提示且不启动()
    {
        var vm = new RobotAnimationViewModel(new FakeUiDispatcher(), new FakeSampleRepository(), new SampleDataChangeNotifier());

        Assert.False(await vm.GraspSlotAsync("Z99", null));
        Assert.Contains("缺少三维坐标", vm.CurrentActionText);
        Assert.False(vm.IsMoving);
        vm.StopMotionCommand.Execute(null);
    }

    // ==================== 碰撞模型与避让规划 ====================

    private static readonly Lazy<ObstacleHeightMap> Map = new(() => ObstacleHeightMap.FromStl(
        RobotSceneAssets.Current.StaticSceneFiles
            .Select(f => Path.Combine(AppContext.BaseDirectory, "Assets", "Robot", f.Replace('/', Path.DirectorySeparatorChar)))
            .ToArray(),
        RobotSceneAssets.Current.Slots.Values));

    private static CollisionContext ContextWith(params Vec3[] neighbors) => new(Map.Value, neighbors);

    [Fact]
    public void 障碍高度图_含场景障碍_货架区域不计入()
    {
        var map = Map.Value;
        var scene = RobotSceneAssets.Current;

        Assert.True(map.CellCount > 1000);
        Assert.Equal(0.0, map.Height(scene.Slots["A13"].X, scene.Slots["A13"].Y));   // 货架A 库位处：留给抓取
        Assert.Equal(0.0, map.Height(scene.Slots["B10"].X, scene.Slots["B10"].Y));   // 货架B 库位处
        Assert.True(map.Height(800, -500) > 300, "光谱仪壳体应为障碍");                  // 场景实体
    }

    [Fact]
    public void 碰撞检测_原点姿态不碰撞()
    {
        var placement = RobotSceneAssets.Current.Placement!;

        Assert.False(RobotCollision.Collides(RobotPoses.Home, placement, ContextWith(), carrying: false));
    }

    [Fact]
    public void 碰撞检测_腕部伸入光谱仪壳体判碰撞()
    {
        var placement = RobotSceneAssets.Current.Placement!;

        // 工具点放到光谱仪壳体内部（世界坐标 700,-450,400），夹爪朝 +X
        var orientation = placement.ToRobotFrame(Mat3.FromColumns(new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1)));
        var q = RobotKinematics.Inverse(placement.ToRobotFrame(new Vec3(700, -450, 400)), orientation, RobotPoses.Home);

        Assert.NotNull(q);
        Assert.True(RobotCollision.Collides(q!, placement, ContextWith(), carrying: false));
    }

    [Fact]
    public void 碰撞检测_夹持的样品不得扫过邻近样品()
    {
        var placement = RobotSceneAssets.Current.Placement!;

        // 夹爪停在 A13 的抓取位并持样，A11/A14（同层相邻列，间距 100mm）为障碍：不碰撞
        var scene = RobotSceneAssets.Current;
        var plan = RobotGraspPlanner.Plan(scene.Slots["A13"], "A13", placement, RobotPoses.Home)!;
        Assert.False(RobotCollision.Collides(plan.Grasp, placement, ContextWith(scene.Slots["A11"], scene.Slots["A14"]), carrying: true));

        // 把 J1 稍转一下使样品横扫向 A12：应判碰撞
        var swept = (double[])plan.Grasp.Clone();
        swept[0] -= 8;
        Assert.True(RobotCollision.Collides(swept, placement, ContextWith(scene.Slots["A11"], scene.Slots["A14"]), carrying: true));
    }

    [Fact]
    public void 取出规划_全部库位在其余样品全占满时仍有无碰撞序列()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;

        // B30（货架B 最底层、紧邻机器人基座的一列 X=120；CAD 编号 D55X8-B30，第 8 层第 2 列）：
        // 水平夹持时腕心落在基座立柱轮廓内（离 J1 竖轴约 140–210mm、高度低于立柱顶），
        // 按真实几何不可达——规划应返回 null，而不是给出一条穿过机器人本体的路径
        var blocked = RobotGraspPlanner.PlanPick(scene.Slots["B30"], "B30", "B30", placement, RobotPoses.Home,
            new CollisionContext(Map.Value, scene.Slots.Where(s => s.Key != "B30").Select(s => s.Value).ToList()));
        Assert.Null(blocked);

        foreach (var (code, slotWorld) in scene.Slots.OrderBy(s => s.Key, StringComparer.Ordinal).Where(s => s.Key != "B30"))
        {
            var others = scene.Slots.Where(s => s.Key != code).Select(s => s.Value).ToList();
            var sequence = RobotGraspPlanner.PlanPick(slotWorld, code, code, placement, RobotPoses.Home, new CollisionContext(Map.Value, others));

            Assert.True(sequence is not null, $"库位 {code} 无无碰撞取出序列");
            if (code.StartsWith("B", StringComparison.Ordinal))
            {
                Assert.True(new Vec3(0, -1, 0).Equals(sequence!.ApproachWorld), $"库位 {code} 未正对货架开口进给，实际 {sequence.ApproachWorld}");
            }
            else
            {
                Assert.True(new Vec3(1, 0, 0).Equals(sequence!.ApproachWorld), $"库位 {code} 未正对 +X 进给，实际 {sequence.ApproachWorld}");
            }
            var steps = sequence!.Steps;
            Assert.Single(steps, s => s.Action == SampleAction.Attach);
            Assert.StartsWith("已取出：", steps[^1].ArrivalText);

            // 逐段复核：进场（未持样）→ … 夹住后的各段（持样）均无碰撞
            var carrying = false;
            var from = RobotPoses.Home;
            foreach (var step in steps)
            {
                Assert.False(RobotCollision.PathCollides(from, step.Angles, placement, new CollisionContext(Map.Value, others), carrying),
                    $"库位 {code} 段「{step.Name}」与障碍相交");
                if (step.Action == SampleAction.Attach)
                {
                    carrying = true;
                }

                from = step.Angles;
            }

            Assert.True(carrying, $"库位 {code} 序列未包含夹住动作");
        }
    }

    [Fact]
    public void 放回规划_从取出终态出发可原路放回()
    {
        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement!;
        var slot = scene.Slots["A21"];

        var pick = RobotGraspPlanner.PlanPick(slot, "A21", "A21", placement, RobotPoses.Home, ContextWith())!;
        var put = RobotGraspPlanner.PlanReturn(slot, "A21", "A21", placement, pick.Steps[^1].Angles, ContextWith());

        Assert.NotNull(put);
        Assert.Equal(SampleAction.Detach, Assert.Single(put!.Steps, s => s.Action == SampleAction.Detach).Action);
        Assert.StartsWith("已放回：", put.Steps[^1].ArrivalText);
    }

    [Fact]
    public void 携带样品偏移矩阵_夹住姿态下不动_随关节链运动后落在新工具点()
    {
        // 与视口 CarriedSampleOffset 同构：偏移 = J6 内容系→世界系变换（J6 最先、J1 最后、再整体摆放）的逆
        var placement = RobotSceneAssets.Current.Placement!;
        var q0 = RobotGraspPlanner.Plan(RobotSceneAssets.Current.Slots["A13"], "A13", placement, RobotPoses.Home)!.Grasp;
        var q1 = RobotPoses.Home;
        Matrix3D Chain(double[] q)
        {
            var m = Matrix3D.Identity;
            for (var i = 5; i >= 0; i--)
            {
                var pivot = RobotKinematics.Pivots[i];
                var axis = RobotKinematics.Axes[i];
                m.Append(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(axis.X, axis.Y, axis.Z), q[i]), pivot.X, pivot.Y, pivot.Z).Value);
            }

            m.Append(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), placement.RotZDeg), 0, 0, 0).Value);
            m.Append(new TranslateTransform3D(placement.Position.X, placement.Position.Y, placement.Position.Z).Value);
            return m;
        }

        var offset = Chain(q0);
        offset.Invert();
        var slot = RobotSceneAssets.Current.Slots["A13"];
        var p0 = new Point3D(slot.X, slot.Y, slot.Z);

        var atGrasp = p0 * offset * Chain(q0);
        Assert.Equal(slot.X, atGrasp.X, 3);
        Assert.Equal(slot.Y, atGrasp.Y, 3);
        Assert.Equal(slot.Z, atGrasp.Z, 3);

        var moved = p0 * offset * Chain(q1);
        var tcp = placement.ToWorld(RobotKinematics.Forward(q1).Position);
        Assert.Equal(tcp.X, moved.X, 3);
        Assert.Equal(tcp.Y, moved.Y, 3);
        Assert.Equal(tcp.Z, moved.Z, 3);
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
