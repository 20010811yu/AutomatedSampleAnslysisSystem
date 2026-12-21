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

    /// <summary>推进/抽出/抬升等贴近样品的直线运动途经点间距（mm）</summary>
    public const double CartesianStep = 50.0;

    /// <summary>竖直下降时途经点间距（mm）：足够密使关节插值贴近空间直线，又不至于把运动切得过碎。</summary>
    public const double DescentStep = 150.0;

    /// <summary>目标贴近基座时，下降点相对目标沿进给反方向或两侧平移的距离（mm）</summary>
    public const double LeadInMillimeters = 300.0;

    /// <summary>待命位的工具点高度（mm，世界坐标）与到 J1 竖轴的水平距离（mm）。</summary>
    public const double ReadyHeight = 850.0;

    public const double ReadyRadius = 350.0;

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

    /// <summary>
    /// 规划取出序列（夹住 → 抽出 → 抬升，样品随夹爪运动）；无碰撞序列不可达时返回 null。
    /// 推进/抽出/抬升均为工具点沿空间直线的运动（细分途经点），避免关节插值的下坠扫到上下层样品。
    /// </summary>
    public static GraspSequence? PlanPick(Vec3 slotWorld, string label, RobotBasePlacement placement,
        IReadOnlyList<double>? current, CollisionContext? context)
    {
        foreach (var approach in Approaches)
        {
            var orientation = ToolOrientationFor(approach, placement);
            foreach (var pre in Candidates(PreGraspTcp(slotWorld, approach, placement), orientation, current))
            {
                var push = Line(pre, GraspTcp(slotWorld, placement), orientation, placement, context, carrying: false);
                var pull = push is null ? null : Line(push[^1], PreGraspTcp(slotWorld, approach, placement), orientation, placement, context, carrying: true);
                var lift = pull is null ? null : Line(pull[^1], LiftTcp(slotWorld, approach, placement), orientation, placement, context, carrying: true);
                if (push is null || pull is null || lift is null)
                {
                    continue;
                }

                var transit = FindTransit(current, pre, placement, context, carrying: false);
                if (transit is null)
                {
                    continue;
                }

                var steps = new List<GraspStep>();
                AddTransit(steps, transit, $"抓取 {label} 进场");
                for (var i = 0; i + 1 < push.Count; i++)
                {
                    steps.Add(new GraspStep(push[i], $"抓取 {label} 推进", null, SampleAction.None));
                }

                steps.Add(new GraspStep(push[^1], $"抓取 {label} 抓取位", null, SampleAction.Attach));
                for (var i = 0; i + 1 < pull.Count; i++)
                {
                    steps.Add(new GraspStep(pull[i], $"取出 {label}", null, SampleAction.None));
                }

                steps.Add(new GraspStep(pull[^1], $"取出 {label}", null, SampleAction.None));
                for (var i = 0; i + 1 < lift.Count; i++)
                {
                    steps.Add(new GraspStep(lift[i], $"取出 {label} 抬升", null, SampleAction.None));
                }

                steps.Add(new GraspStep(lift[^1], $"取出 {label} 抬升", $"已取出：{label}", SampleAction.None));
                return new GraspSequence(steps, approach);
            }
        }

        return null;
    }

    /// <summary>规划放回序列（持样 → 抬升位 → 预放置位 → 推入 → 松开 → 退出）；无碰撞序列不可达时返回 null。</summary>
    public static GraspSequence? PlanReturn(Vec3 slotWorld, string label, RobotBasePlacement placement,
        IReadOnlyList<double>? current, CollisionContext? context)
    {
        foreach (var approach in Approaches)
        {
            var orientation = ToolOrientationFor(approach, placement);
            var preTcp = PreGraspTcp(slotWorld, approach, placement);
            var liftTcp = LiftTcp(slotWorld, approach, placement);
            foreach (var pre in Candidates(preTcp, orientation, current))
            {
                // 自预放置位出发求抬升直线，放回时逆向经过（同一组途经点）
                var up = Line(pre, liftTcp, orientation, placement, context, carrying: true);
                var push = Line(pre, GraspTcp(slotWorld, placement), orientation, placement, context, carrying: true);
                var pull = push is null ? null : Line(push[^1], preTcp, orientation, placement, context, carrying: false);
                if (up is null || push is null || pull is null)
                {
                    continue;
                }

                var transit = FindTransit(current, up[^1], placement, context, carrying: true);
                if (transit is null)
                {
                    continue;
                }

                var steps = new List<GraspStep>();
                AddTransit(steps, transit, $"放回 {label} 进场");
                for (var i = up.Count - 1; i >= 0; i--)
                {
                    steps.Add(new GraspStep(up[i], $"放回 {label} 下降", null, SampleAction.None));
                }

                for (var i = 0; i + 1 < push.Count; i++)
                {
                    steps.Add(new GraspStep(push[i], $"放回 {label} 推入", null, SampleAction.None));
                }

                steps.Add(new GraspStep(push[^1], $"放回 {label} 放置位", null, SampleAction.Detach));
                for (var i = 0; i + 1 < pull.Count; i++)
                {
                    steps.Add(new GraspStep(pull[i], $"放回 {label} 退出", null, SampleAction.None));
                }

                steps.Add(new GraspStep(pull[^1], $"放回 {label} 退出", $"已放回：{label}", SampleAction.None));
                return new GraspSequence(steps, approach);
            }
        }

        return null;
    }

    /// <summary>进场途经点（末位即预抓取/抬升位）记为无名到达文案的进场段。</summary>
    private static void AddTransit(List<GraspStep> steps, IReadOnlyList<double[]> transit, string name)
    {
        for (var i = 0; i < transit.Count; i++)
        {
            steps.Add(new GraspStep(transit[i], name, null, SampleAction.None));
        }
    }

    /// <summary>
    /// 工具点自 <paramref name="from"/> 位姿沿空间直线到 <paramref name="toTcp"/>（姿态不变）的途经姿态（不含起点、含终点）；
    /// 途经点按 <see cref="CartesianStep"/> 细分、逐点求逆解（以上一点为参考保持同一解支），每段做碰撞检测，任一段碰撞或不可达返回 null。
    /// </summary>
    private static List<double[]>? Line(double[] from, Vec3 toTcp, Mat3 orientation, RobotBasePlacement placement,
        CollisionContext? context, bool carrying)
    {
        var fromTcp = RobotKinematics.Forward(from).Position;
        var count = Math.Max(1, (int)Math.Ceiling((toTcp - fromTcp).Length / CartesianStep));
        var points = new List<double[]>();
        var previous = from;
        for (var k = 1; k <= count; k++)
        {
            var tcp = fromTcp + (toTcp - fromTcp) * ((double)k / count);
            var q = RobotKinematics.Inverse(tcp, orientation, previous);
            if (q is null || RobotCollision.PathCollides(previous, q, placement, context, carrying))
            {
                return null;
            }

            points.Add(q);
            previous = q;
        }

        return points;
    }

    /// <summary>
    /// 进场路径（返回含终点在内的途经姿态，最后一个元素即 <paramref name="target"/>）。
    /// 关节空间的直线插值并不对应空间直线（两姿态间插值时工具点会向外甩动、下坠），所以进场不能只在关节空间试几个点：
    /// ① 直达（关节插值全程无碰撞）；
    /// ② 否则到目标正上方的 <see cref="TransitHeight"/> 高位（直接过去会碰撞时，先收臂到目标方位上的待命位再去高位），
    ///    再沿竖直直线细分为一串途经点下降到目标——每一段都做碰撞检测；
    /// ③ 目标贴近机器人基座时（腕心离 J1 竖轴过近，竖直下降会经过臂无法折叠到的区域），改为在水平偏离目标
    ///    <see cref="LeadInMillimeters"/> 的位置下降，再沿水平直线进入目标。
    /// 都不可行返回 null。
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

        // 下降点候选：目标正上方 → 沿进给反方向后退 → 沿工具 Y 轴向两侧平移
        var targetOrientation = RobotKinematics.Forward(target).Orientation;
        var toolX = Horizontal(targetOrientation * new Vec3(1, 0, 0));
        var toolY = Horizontal(targetOrientation * new Vec3(0, 1, 0));
        foreach (var offset in new[] { Vec3.Zero, -(toolX * LeadInMillimeters), toolY * LeadInMillimeters, -(toolY * LeadInMillimeters) })
        {
            if (FindDescend(from, target, offset, placement, context, carrying) is { } path)
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>向量的水平分量。</summary>
    private static Vec3 Horizontal(Vec3 v) => new(v.X, v.Y, 0);

    /// <summary>经高位下降进场（见 <see cref="FindTransit"/> ②③），<paramref name="offset"/> 为下降点相对目标的水平偏移（机器人坐标系；零向量即目标正上方）。</summary>
    private static IReadOnlyList<double[]>? FindDescend(double[] from, double[] target, Vec3 offset,
        RobotBasePlacement placement, CollisionContext? context, bool carrying)
    {
        var targetPose = RobotKinematics.Forward(target);
        var lead = new List<double[]>();      // 下降及之前的途径（不含目标）
        IReadOnlyList<double[]>? tail = [];    // 水平进入目标的途经（含目标）
        var anchor = target;
        var anchorTcp = targetPose.Position;
        if (offset.Length > 1e-6)
        {
            anchorTcp = targetPose.Position + offset;
            anchor = RobotKinematics.Inverse(anchorTcp, targetPose.Orientation, target);
            if (anchor is null)
            {
                return null;
            }

            tail = Line(anchor, targetPose.Position, targetPose.Orientation, placement, context, carrying);
            if (tail is null)
            {
                return null;
            }
        }

        var highTcp = new Vec3(anchorTcp.X, anchorTcp.Y, Math.Max(TransitHeight, anchorTcp.Z));
        var leadPose = RobotKinematics.Forward(anchor);

        // 竖直下降：按空间直线细分，途经点自下而上逐个求逆解（以下一点为参考，保持与下降点同一解支——
        // 腕部两组解之间的关节插值会经过 J5≈0 的奇异位形，夹爪大幅甩动）
        var descent = Math.Max(1, (int)Math.Ceiling((highTcp.Z - anchorTcp.Z) / DescentStep));
        var previous = anchor;
        for (var k = descent - 1; k >= 1; k--)
        {
            var tcp = highTcp + (anchorTcp - highTcp) * ((double)k / descent);
            var q = RobotKinematics.Inverse(tcp, leadPose.Orientation, previous);
            if (q is null)
            {
                return null;
            }

            lead.Insert(0, q);
            previous = q;
        }

        var high = RobotKinematics.Inverse(highTcp, leadPose.Orientation, previous);
        if (high is null)
        {
            return null;
        }

        lead.Insert(0, high);
        if (RobotCollision.PathCollides(from, high, placement, context, carrying))
        {
            // 待命位：在目标方位上把臂收回（工具点靠近 J1 竖轴、保持高位），两个高位姿态之间的关节插值远离货架与设备
            var toward = new Vec3(anchorTcp.X, anchorTcp.Y, 0).Normalized();
            var ready = RobotKinematics.Inverse(toward * ReadyRadius + Up * ReadyHeight, leadPose.Orientation, from);
            if (ready is null
                || RobotCollision.PathCollides(from, ready, placement, context, carrying)
                || RobotCollision.PathCollides(ready, high, placement, context, carrying))
            {
                return null;
            }

            lead.Insert(0, ready);
        }

        // 逐段复核（含水平进入目标的各段）
        var start = from;
        foreach (var q in lead.Concat(tail!))
        {
            if (RobotCollision.PathCollides(start, q, placement, context, carrying))
            {
                return null;
            }

            start = q;
        }

        lead.AddRange(tail!);
        return lead;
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
