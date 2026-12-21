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

    /// <summary>旋转段下标：序列中 J6 相对前一段变化超过 90° 的那一段。</summary>
    private static int TurnIndex(GraspSequence sequence)
    {
        for (var i = 1; i < sequence.Steps.Count; i++)
        {
            if (Math.Abs(sequence.Steps[i].Angles[5] - sequence.Steps[i - 1].Angles[5]) > 90)
            {
                return i;
            }
        }

        return -1;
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
        var final = sequence.Steps[^1].Angles;

        // J6 恰好转 180°（±180° 终态相同），回转后与旋转前完全一致
        var delta = Math.Abs(RobotKinematics.NormalizeDegrees(turned[5] - hover[5]));
        Assert.Equal(RobotThicknessPlanner.RotateDegrees, delta, 3);
        Assert.Equal(hover, final);

        // 悬停位工具点在测厚点位正上方，高度取悬停离面高度候选之一
        var hoverTcp = Placement.ToWorld(RobotKinematics.Forward(hover).Position);
        Assert.Equal(RobotThicknessPlanner.StationWorld.X, hoverTcp.X, 6);
        Assert.Equal(RobotThicknessPlanner.StationWorld.Y, hoverTcp.Y, 6);
        Assert.Contains(RobotThicknessPlanner.HoverHeights, h => Math.Abs(h - (hoverTcp.Z - RobotThicknessPlanner.StationWorld.Z)) < 1e-3);

        // 旋转过程中样品中心（工具点）始终高于测厚装置上表面
        var turnedTcp = Placement.ToWorld(RobotKinematics.Forward(turned).Position);
        Assert.True(turnedTcp.Z > RobotThicknessPlanner.StationWorld.Z + 20, $"旋转后工具点高度 {turnedTcp.Z:F1}");
    }

    [Fact]
    public void 测厚规划_序列含测量等待停留段且末段带完成文案()
    {
        var sequence = RobotThicknessPlanner.Plan(Placement, RobotPoses.Home, null)!;
        var turn = TurnIndex(sequence);

        // 旋转段之后、回转段之前全部是与旋转段同姿态的停留段
        for (var i = turn + 1; i < sequence.Steps.Count - 1; i++)
        {
            Assert.Contains("测量中", sequence.Steps[i].Name);
            Assert.Equal(sequence.Steps[turn].Angles, sequence.Steps[i].Angles);
        }

        Assert.True(sequence.Steps.Count - 2 - turn >= 1, "至少应有一段测量等待");
        Assert.NotNull(sequence.Steps[^1].ArrivalText);
        Assert.Contains("回转", sequence.Steps[^1].ArrivalText);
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
