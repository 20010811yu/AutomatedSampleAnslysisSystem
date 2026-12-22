using SpectroscopicAnalysis.Host.RobotMonitor;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 测厚动作规划测试：从零位可规划出测厚序列；序列结构为「进场 → J6 旋转 180° → 测量等待 → J6 回转」，
/// 悬停位工具点在测厚点位正上方，回转后关节角与旋转前完全一致（样品仍在夹爪中），全部运动段落在轴限幅内。
/// </summary>
public sealed class RobotThicknessPlannerTests
{
    private const double Tolerance = 1e-6;

    /// <summary>场景中的机器人摆放位姿（rig.json basePlacement）。</summary>
    private static readonly RobotBasePlacement Placement = new(new Vec3(110, 0, 0), 330);

    /// <summary>J6 翻转段的下标：序列中名称含「翻转」的那一段（其前一段即测厚悬停位，之后为测量等待、J6 回转与回到待命位）。</summary>
    private static int TurnIndex(GraspSequence sequence)
    {
        var index = sequence.Steps.ToList().FindIndex(s => s.Name.Contains("翻转", StringComparison.Ordinal));
        Assert.True(index >= 1, "序列中应有 J6 旋转段");
        return index;
    }

    [Fact]
    public void 测厚规划_从零位可达且各段均在轴限幅内()
    {
        var sequence = RobotThicknessPlanner.Plan(Placement, RobotPoses.Home, null);

        Assert.NotNull(sequence);
        Assert.All(sequence!.Steps, step => Assert.True(RobotPoses.IsWithinLimits(step.Angles)));
    }

    [Fact]
    public void 测厚规划_悬停位在点位正上方且回转后恢复旋转前关节角()
    {
        var sequence = RobotThicknessPlanner.Plan(Placement, RobotPoses.Home, null)!;
        var turn = TurnIndex(sequence);
        Assert.True(turn >= 1, "序列中应有 J6 旋转段");

        var hover = sequence.Steps[turn - 1].Angles;
        var turned = sequence.Steps[turn].Angles;
        // J6 回转段（之后是回到待命位）
        var final = sequence.Steps.Last(s => s.Name.Contains("回转", StringComparison.Ordinal)).Angles;

        // J6 恰好转 180°（±180° 终态相同），回转后与旋转前完全一致
        var delta = Math.Abs(RobotKinematics.NormalizeDegrees(turned[5] - hover[5]));
        Assert.Equal(RobotThicknessPlanner.RotateDegrees, delta, 3);
        Assert.Equal(hover, final);

        // 悬停位：样品水平夹持（工具 Z 轴 = 夹指上方 = 竖直向上，被夹取面朝上），样品中心对准测厚结构中心，
        // 高度为上表面上方的悬停离面高度候选之一
        var hoverPose = RobotKinematics.Forward(hover);
        var hoverTcp = Placement.ToWorld(hoverPose.Position);
        Assert.True(Math.Abs((hoverPose.Orientation * new Vec3(0, 0, 1)).Z - 1) < 1e-9, "悬停位工具 Z 轴应竖直向上");
        Assert.Equal(RobotThicknessPlanner.CenterWorld.X, hoverTcp.X, 6);
        Assert.Equal(RobotThicknessPlanner.CenterWorld.Y, hoverTcp.Y, 6);
        Assert.Contains(RobotThicknessPlanner.HoverHeights, h => Math.Abs(h - (hoverTcp.Z - RobotThicknessPlanner.TopSurfaceZ)) < 1e-3);

        // 翻转 180°：工具 Z 轴转为竖直向下（被夹取面转到下面）；样品中心仍在结构中心的竖直线上，且始终高于上表面
        var turnedPose = RobotKinematics.Forward(turned);
        var turnedTcp = Placement.ToWorld(turnedPose.Position);
        Assert.True(Math.Abs((turnedPose.Orientation * new Vec3(0, 0, 1)).Z + 1) < 1e-9, "翻转后工具 Z 轴应竖直向下");
        Assert.Equal(hoverTcp.X, turnedTcp.X, 6);
        Assert.Equal(hoverTcp.Y, turnedTcp.Y, 6);
        Assert.True(turnedTcp.Z > RobotThicknessPlanner.TopSurfaceZ + 20, $"翻转后工具点高度 {turnedTcp.Z:F1}");
    }

    [Fact]
    public void 测厚规划_序列含测量等待停留段且末段带完成文案()
    {
        var sequence = RobotThicknessPlanner.Plan(Placement, RobotPoses.Home, null)!;
        var turn = TurnIndex(sequence);
        var back = sequence.Steps.ToList().FindIndex(s => s.Name.Contains("回转", StringComparison.Ordinal));
        Assert.True(back > turn, "序列中应有 J6 回转段");

        // 旋转段之后、回转段之前全部是与旋转段同姿态的停留段
        for (var i = turn + 1; i < back; i++)
        {
            Assert.Contains("测量中", sequence.Steps[i].Name);
            Assert.Equal(sequence.Steps[turn].Angles, sequence.Steps[i].Angles);
        }

        Assert.True(back - turn - 1 >= 1, "至少应有一段测量等待");

        // 末段：回转后回到测厚组待命位，到位文案带完成前缀与等待指令
        Assert.NotNull(sequence.Steps[^1].ArrivalText);
        Assert.StartsWith("测厚完成：", sequence.Steps[^1].ArrivalText);
        Assert.Contains("待命位（测厚）", sequence.Steps[^1].ArrivalText);
    }

    [Fact]
    public async Task 测厚规划_真实场景障碍下从零位可达且进场各段无碰撞()
    {
        // 场景资产随测试输出复制；资产缺失时障碍图为 null，退化为无碰撞环境
        var context = new CollisionContext(await RobotSceneAssets.ObstacleMap, []);
        var placement = RobotSceneAssets.Current.Placement;
        Assert.NotNull(placement);

        var sequence = RobotThicknessPlanner.Plan(placement, RobotPoses.Home, context);

        Assert.NotNull(sequence);
        var from = (IReadOnlyList<double>)RobotPoses.Home;
        foreach (var step in sequence!.Steps)
        {
            Assert.False(RobotCollision.PathCollides(from, step.Angles, placement!, context, carrying: true), step.Name);
            from = step.Angles;
        }
    }

    [Fact]
    public async Task 测厚规划_自右前高位姿态出发在真实障碍下取首选悬停高度()
    {
        var context = new CollisionContext(await RobotSceneAssets.ObstacleMap, []);
        var placement = RobotSceneAssets.Current.Placement;
        Assert.NotNull(placement);

        // 起始取一个远离原点的右前高位空爪姿态，验证规划不依赖起点在原点
        double[] rightFrontHigh = [90, 45, -60, 90, -30, 180];
        var sequence = RobotThicknessPlanner.Plan(placement, rightFrontHigh, context);

        Assert.NotNull(sequence);
        var hoverTcp = placement!.ToWorld(RobotKinematics.Forward(sequence!.Steps[TurnIndex(sequence) - 1].Angles).Position);
        Assert.Equal(RobotThicknessPlanner.TopSurfaceZ + RobotThicknessPlanner.HoverHeight, hoverTcp.Z, 3);
    }

    [Fact]
    public void J6回转_优先取落在限幅内的一侧()
    {
        double[] angles = [0, 0, 0, 0, 0, 250];

        Assert.Null(RobotThicknessPlanner.TurnJ6(angles, 180));   // 250 + 180 = 430 超出 ±400°
        Assert.Equal(70, RobotThicknessPlanner.TurnJ6(angles, -180)![5], Tolerance);
    }

    [Fact]
    public void J6回转_不修改入参关节角()
    {
        double[] angles = [10, 20, -30, 40, -50, 60];

        _ = RobotThicknessPlanner.TurnJ6(angles, 180);

        Assert.Equal(60, angles[5], Tolerance);
    }
}
