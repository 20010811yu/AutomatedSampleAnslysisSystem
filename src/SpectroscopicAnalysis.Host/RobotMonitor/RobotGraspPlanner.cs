namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>运动段到位时对样品的处置（三维演示状态，不改样品档案）。</summary>
public enum SampleAction
{
    /// <summary>无。</summary>
    None,

    /// <summary>到位后样品脱离货架、随夹爪运动。</summary>
    Attach,

    /// <summary>到位后样品回到货架库位。</summary>
    Detach,
}

/// <summary>一段抓取运动：目标关节角（度）+ 目标名 + 可选到位文案 + 到位时对样品的处置。</summary>
public sealed record GraspStep(double[] Angles, string Name, string? ArrivalText, SampleAction Action);

/// <summary>一次取出/放回的完整运动序列。</summary>
public sealed record GraspSequence(IReadOnlyList<GraspStep> Steps, Vec3 ApproachWorld);

/// <summary>
/// 货架库位抓取规划。
/// 抓取姿态：工具点对准库位中心（样品中心），夹爪水平朝库位进给（工具 +X = 进给方向），两指开合面保持水平、指面朝上（工具 +Z = 世界竖直向上）。
/// 取出序列（货架为层叠式，上下层间隙仅数毫米，不能竖直拔出）：
///   进场 → 预抓取位（进给反方向 <see cref="StandOffMillimeters"/>）→ 推进到抓取位 → 夹住 → 沿进给反方向抽出货架 → 抬升 <see cref="LiftHeight"/>。
/// 放回序列为其逆过程。
/// 碰撞避让：对每组候选姿态的全部运动段做插值路径碰撞检测，在多组逆解、多个进给方向与多种进场方式之间选出第一条无碰撞序列。
/// </summary>
public static class RobotGraspPlanner
{
    /// <summary>预抓取位到库位中心的退距（mm）。</summary>
    public const double StandOffMillimeters = 150.0;

    /// <summary>抽出货架后的抬升高度（mm）。</summary>
    public const double LiftHeight = 150.0;

    /// <summary>经高位进场时工具点的高度（mm，世界坐标）。</summary>
    public const double TransitHeight = 900.0;

    /// <summary>一组抓取姿态：预抓取/抓取位关节角（度）与所选进给方向（世界坐标）。</summary>
    public sealed record GraspPlan(double[] PreGrasp, double[] Grasp, Vec3 ApproachWorld);

    /// <summary>候选进给方向（世界坐标水平单位向量，优先级从高到低）：货架A 在机器人 +X 侧取 +X，货架B 在 −Y 侧取 −Y。</summary>
    private static readonly Vec3[] Approaches =
    [
        new(1, 0, 0), new(0, -1, 0), new(-1, 0, 0), new(0, 1, 0),
    ];

    private static readonly Vec3 Up = new(0, 0, 1);

    /// <summary>
    /// 仅求姿态（不做碰撞检测）：依次尝试候选进给方向，取两段位姿均可达且落在轴限幅内、预抓取位相对当前姿态行程最小的一组；全部不可达返回 null。
    /// </summary>
    public static GraspPlan? Plan(Vec3 slotWorld, RobotBasePlacement placement, IReadOnlyList<double>? current)
    {
        GraspPlan? best = null;
        var bestTravel = double.MaxValue;

        foreach (var approach in Approaches)
        {
            var orientation = ToolOrientationFor(approach, placement);
            var pre = RobotKinematics.Inverse(PreGraspTcp(slotWorld, approach, placement), orientation, current);
            if (pre is null)
            {
                continue;
            }

            // 抓取位以预抓取位为参考解，保证两段之间腕部不翻转
            var grasp = RobotKinematics.Inverse(GraspTcp(slotWorld, placement), orientation, pre);
            if (grasp is null)
            {
                continue;
            }

            var travel = MaxTravel(pre, current);
            if (travel < bestTravel)
            {
                bestTravel = travel;
                best = new GraspPlan(pre, grasp, approach);
            }
        }

        return best;
    }

    /// <summary>规划取出序列（夹住 → 抽出 → 抬升，样品随夹爪运动）；无碰撞序列不可达时返回 null。</summary>
    public static GraspSequence? PlanPick(Vec3 slotWorld, string label, RobotBasePlacement placement,
        IReadOnlyList<double>? current, CollisionContext? context)
    {
        foreach (var approach in Approaches)
        {
            var orientation = ToolOrientationFor(approach, placement);
            var liftTcp = LiftTcp(slotWorld, approach, placement);
            foreach (var pre in Candidates(PreGraspTcp(slotWorld, approach, placement), orientation, current))
            {
                foreach (var grasp in RobotKinematics.InverseAll(GraspTcp(slotWorld, placement), orientation))
                {
                    var lift = RobotKinematics.Inverse(liftTcp, orientation, pre);
                    if (lift is null)
                    {
                        continue;
                    }

                    // 推进（未持样）与抽出（持样）都必须避开邻近样品
                    if (Hits(pre, grasp, carrying: false) || Hits(grasp, pre, carrying: true) || Hits(pre, lift, carrying: true))
                    {
                        continue;
                    }

                    var transit = FindTransit(current, pre, placement, context, carrying: false);
                    if (transit is null)
                    {
                        continue;
                    }

                    var steps = new List<GraspStep>();
                    for (var i = 0; i + 1 < transit.Count; i++)
                    {
                        steps.Add(new GraspStep(transit[i], $"抓取 {label} 进场", null, SampleAction.None));
                    }

                    steps.Add(new GraspStep(pre, $"抓取 {label} 预抓取位", null, SampleAction.None));
                    steps.Add(new GraspStep(grasp, $"抓取 {label} 抓取位", null, SampleAction.Attach));
                    steps.Add(new GraspStep(pre, $"取出 {label}", null, SampleAction.None));
                    steps.Add(new GraspStep(lift, $"取出 {label} 抬升", $"已取出：{label}", SampleAction.None));
                    return new GraspSequence(steps, approach);
                }
            }
        }

        return null;

        bool Hits(double[] a, double[] b, bool carrying) =>
            RobotCollision.PathCollides(a, b, placement, context, carrying);
    }

    /// <summary>规划放回序列（持样 → 抬升位 → 预抓取位 → 推入 → 松开 → 退出夹爪）；无碰撞序列不可达时返回 null。</summary>
    public static GraspSequence? PlanReturn(Vec3 slotWorld, string label, RobotBasePlacement placement,
        IReadOnlyList<double>? current, CollisionContext? context)
    {
        foreach (var approach in Approaches)
        {
            var orientation = ToolOrientationFor(approach, placement);
            var liftTcp = LiftTcp(slotWorld, approach, placement);
            foreach (var pre in Candidates(PreGraspTcp(slotWorld, approach, placement), orientation, current))
            {
                foreach (var grasp in RobotKinematics.InverseAll(GraspTcp(slotWorld, placement), orientation))
                {
                    var lift = RobotKinematics.Inverse(liftTcp, orientation, pre);
                    if (lift is null)
                    {
                        continue;
                    }

                    // 推入（持样）与退出（未持样）都必须避开邻近样品
                    if (Hits(pre, grasp, carrying: true) || Hits(grasp, pre, carrying: false) || Hits(lift, pre, carrying: true))
                    {
                        continue;
                    }

                    var transit = FindTransit(current, lift, placement, context, carrying: true);
                    if (transit is null)
                    {
                        continue;
                    }

                    var steps = new List<GraspStep>();
                    for (var i = 0; i + 1 < transit.Count; i++)
                    {
                        steps.Add(new GraspStep(transit[i], $"放回 {label} 进场", null, SampleAction.None));
                    }

                    steps.Add(new GraspStep(pre, $"放回 {label} 预放置位", null, SampleAction.None));
                    steps.Add(new GraspStep(grasp, $"放回 {label} 放置位", null, SampleAction.Detach));
                    steps.Add(new GraspStep(pre, $"放回 {label} 退出", $"已放回：{label}", SampleAction.None));
                    return new GraspSequence(steps, approach);
                }
            }
        }

        return null;

        bool Hits(double[] a, double[] b, bool carrying) =>
            RobotCollision.PathCollides(a, b, placement, context, carrying);
    }

    /// <summary>
    /// 进场路径（返回含终点在内的途经姿态）：依次尝试 直达 / 经 <see cref="TransitHeight"/> 高位再竖直下降 / 经原点姿态，
    /// 取第一条全程无碰撞者；都不可行返回 null。
    /// </summary>
    private static IReadOnlyList<double[]>? FindTransit(IReadOnlyList<double>? current, double[] target,
        RobotBasePlacement placement, CollisionContext? context, bool carrying)
    {
        if (current is not { Count: 6 })
        {
            return [target];
        }

        var from = current.ToArray();
        if (!RobotCollision.PathCollides(from, target, placement, context, carrying))
        {
            return [target];
        }

        var targetPose = RobotKinematics.Forward(target);
        var highTcp = new Vec3(targetPose.Position.X, targetPose.Position.Y, TransitHeight);
        var high = RobotKinematics.Inverse(highTcp, targetPose.Orientation, from);
        if (high is not null
            && !RobotCollision.PathCollides(from, high, placement, context, carrying)
            && !RobotCollision.PathCollides(high, target, placement, context, carrying))
        {
            return [high, target];
        }

        var home = RobotPoses.Home;
        if (!RobotCollision.PathCollides(from, home, placement, context, carrying)
            && !RobotCollision.PathCollides(home, target, placement, context, carrying))
        {
            return [home, target];
        }

        return null;
    }

    private static IEnumerable<double[]> Candidates(Vec3 tcp, Mat3 orientation, IReadOnlyList<double>? current) =>
        RobotKinematics.InverseAll(tcp, orientation)
            .OrderBy(q => MaxTravel(q, current))
            .ThenBy(q => q, ArrayComparer.Instance);

    private static double MaxTravel(IReadOnlyList<double> q, IReadOnlyList<double>? reference)
    {
        if (reference is not { Count: 6 })
        {
            return 0.0;
        }

        var travel = 0.0;
        for (var i = 0; i < 6; i++)
        {
            travel = Math.Max(travel, Math.Abs(RobotKinematics.NormalizeDegrees(q[i] - reference[i])));
        }

        return travel;
    }

    private static Mat3 ToolOrientationFor(Vec3 approach, RobotBasePlacement placement) =>
        // 工具坐标系：X=进给方向，Z=竖直向上，Y=Z×X（右手系）
        placement.ToRobotFrame(Mat3.FromColumns(approach, Vec3.Cross(Up, approach), Up));

    private static Vec3 GraspTcp(Vec3 slotWorld, RobotBasePlacement placement) => placement.ToRobotFrame(slotWorld);

    private static Vec3 PreGraspTcp(Vec3 slotWorld, Vec3 approach, RobotBasePlacement placement) =>
        placement.ToRobotFrame(slotWorld - approach * StandOffMillimeters);

    private static Vec3 LiftTcp(Vec3 slotWorld, Vec3 approach, RobotBasePlacement placement) =>
        placement.ToRobotFrame(slotWorld - approach * StandOffMillimeters + Up * LiftHeight);

    /// <summary>关节角字典序比较（仅用于候选排序稳定）。</summary>
    private sealed class ArrayComparer : IComparer<double[]>
    {
        public static readonly ArrayComparer Instance = new();

        public int Compare(double[]? x, double[]? y)
        {
            for (var i = 0; i < 6; i++)
            {
                var c = x![i].CompareTo(y![i]);
                if (c != 0)
                {
                    return c;
                }
            }

            return 0;
        }
    }
}
