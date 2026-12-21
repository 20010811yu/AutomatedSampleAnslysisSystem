namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 货架库位抓取规划：由库位世界坐标求"预抓取位 → 抓取位"两组关节角。
/// 抓取姿态：工具点对准库位中心（样品中心），夹爪水平朝库位进给（工具 +X = 进给方向），两指开合面保持水平、指面朝上（工具 +Z = 世界竖直向上）；
/// 预抓取位在进给反方向后退 <see cref="StandOffMillimeters"/>，姿态与抓取位相同，两段之间为沿进给轴的直线逼近。
/// </summary>
public static class RobotGraspPlanner
{
    /// <summary>预抓取位到库位中心的退距（mm）。</summary>
    public const double StandOffMillimeters = 150.0;

    /// <summary>一组抓取规划：预抓取/抓取位关节角（度）与所选进给方向（世界坐标）。</summary>
    public sealed record GraspPlan(double[] PreGrasp, double[] Grasp, Vec3 ApproachWorld);

    /// <summary>候选进给方向（世界坐标水平单位向量，优先级从高到低）：货架在机器人 +X 侧时取 +X，在 −Y 侧时取 −Y。</summary>
    private static readonly Vec3[] Approaches =
    [
        new(1, 0, 0), new(0, -1, 0), new(-1, 0, 0), new(0, 1, 0),
    ];

    private static readonly Vec3 Up = new(0, 0, 1);

    /// <summary>
    /// 规划抓取：依次尝试候选进给方向，取两段位姿均可达且落在轴限幅内、预抓取位相对当前姿态行程最小的一组；全部不可达返回 null。
    /// </summary>
    public static GraspPlan? Plan(Vec3 slotWorld, RobotBasePlacement placement, IReadOnlyList<double>? current)
    {
        GraspPlan? best = null;
        var bestTravel = double.MaxValue;

        foreach (var approach in Approaches)
        {
            // 工具坐标系：X=进给方向，Z=竖直向上，Y=Z×X（右手系）
            var orientation = placement.ToRobotFrame(Mat3.FromColumns(approach, Vec3.Cross(Up, approach), Up));
            var pre = RobotKinematics.Inverse(placement.ToRobotFrame(slotWorld - approach * StandOffMillimeters), orientation, current);
            if (pre is null)
            {
                continue;
            }

            // 抓取位以预抓取位为参考解，保证两段之间腕部不翻转
            var grasp = RobotKinematics.Inverse(placement.ToRobotFrame(slotWorld), orientation, pre);
            if (grasp is null)
            {
                continue;
            }

            var travel = 0.0;
            if (current is { Count: 6 })
            {
                for (var i = 0; i < 6; i++)
                {
                    travel = Math.Max(travel, Math.Abs(RobotKinematics.NormalizeDegrees(pre[i] - current[i])));
                }
            }

            if (travel < bestTravel)
            {
                bestTravel = travel;
                best = new GraspPlan(pre, grasp, approach);
            }
        }

        return best;
    }
}
