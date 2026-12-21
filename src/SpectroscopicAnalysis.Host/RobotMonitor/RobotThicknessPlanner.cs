namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 测厚动作规划（测样品厚度的装置：CAD fenxishebei-02-02，单实体 SOLID007，80×80×20 平板）。
/// 动作：机器人夹着样品运动到测厚点位正上方 → J6 带动夹爪整体结构与夹取的样品一起旋转 180° →
/// 测量等待 → J6 回转 180° 回到原来状态（样品仍在夹爪中）。
/// 姿态首选工具竖直朝下：此时 J6 轴竖直，样品在点位正上方水平原地回转；
/// 该姿态不可达或有碰撞时退回到夹爪水平姿态（同货架抓取姿态，J6 轴水平，样品绕水平轴翻转）。
/// 测厚信号待定：测量等待用固定时长的停留段占位（见 <see cref="MeasureDwellSeconds"/>）。
/// </summary>
public static class RobotThicknessPlanner
{
    /// <summary>测厚点位（装置上表面中心，世界坐标 mm；CAD fenxishebei-02-02 包围盒 X305~385 / Y-255~-175 / Z200~220）。</summary>
    public static readonly Vec3 StationWorld = new(345, -215, 220);

    /// <summary>工具点（样品中心）悬停在点位上方的离面高度候选（mm，自低到高依次尝试）。</summary>
    public static readonly double[] HoverHeights = [100.0, 150.0, 200.0, 300.0];

    /// <summary>默认悬停离面高度（mm，即 <see cref="HoverHeights"/> 的首选值）。</summary>
    public const double HoverHeight = 100.0;

    /// <summary>J6 单次回转角度（度，绝对值）。</summary>
    public const double RotateDegrees = 180.0;

    /// <summary>测量等待时长（秒）：测厚信号待定，先按固定时长停留，接入信号后改为按信号结束等待。</summary>
    public const double MeasureDwellSeconds = 2.0;

    /// <summary>单段停留时长（秒）：停留段以零行程运动段实现，每段取运动时长下限 0.5s。</summary>
    public const double DwellSegmentSeconds = 0.5;

    /// <summary>高位下降进场时工具点的高度与竖直下降途经点间距（mm，取值同货架抓取规划）。</summary>
    public const double TransitHeight = 900.0;

    public const double DescentStep = 150.0;

    private static readonly Vec3 Up = new(0, 0, 1);

    /// <summary>
    /// 规划测厚序列（持样 → 进场到点位正上方 → J6 旋转 180° → 测量等待 → J6 回转 180°）；
    /// 无可达姿态或全程无碰撞路径不可达时返回 null。各段均不做样品处置（样品始终保持被夹持）。
    /// </summary>
    public static GraspSequence? Plan(RobotBasePlacement placement, IReadOnlyList<double>? current, CollisionContext? context)
    {
        foreach (var orientation in Orientations(placement))
        {
            foreach (var hover in HoverHeights)
            {
                var tcp = placement.ToRobotFrame(StationWorld + Up * hover);
                foreach (var approach in Candidates(tcp, orientation, current))
                {
                    // J6 旋转方向：+180° 与 −180° 终态相同，取落在 ±400° 限幅内的一侧
                    var turned = TurnJ6(approach, RotateDegrees) ?? TurnJ6(approach, -RotateDegrees);
                    if (turned is null)
                    {
                        continue;
                    }

                    var transit = FindPath(current, approach, placement, context);
                    if (transit is null
                        || RobotCollision.PathCollides(approach, turned, placement, context, carrying: true)
                        || RobotCollision.PathCollides(turned, approach, placement, context, carrying: true))
                    {
                        continue;
                    }

                    return Build(transit, approach, turned, placement);
                }
            }
        }

        return null;
    }

    /// <summary>组装运动段：进场途经点 → J6 旋转 → 测量等待停留段 → J6 回转（末段带完成文案）。</summary>
    private static GraspSequence Build(IReadOnlyList<double[]> transit, double[] hover, double[] turned, RobotBasePlacement placement)
    {
        var steps = new List<GraspStep>();
        foreach (var q in transit)
        {
            steps.Add(new GraspStep(q, "测厚 进场", null, SampleAction.None));
        }

        steps.Add(new GraspStep(turned, $"测厚 J6 旋转 {RotateDegrees:0}°", null, SampleAction.None));
        var dwellCount = Math.Max(1, (int)Math.Ceiling(MeasureDwellSeconds / DwellSegmentSeconds));
        for (var i = 0; i < dwellCount; i++)
        {
            steps.Add(new GraspStep(turned, "测厚 测量中（等待测厚信号）", null, SampleAction.None));
        }

        steps.Add(new GraspStep(hover, $"测厚 J6 回转 {RotateDegrees:0}°", "测厚完成：已回转，样品仍在夹爪中", SampleAction.None));
        var toolDirection = Mat3.Rz(placement.RotZDeg) * (RobotKinematics.Forward(hover).Orientation * new Vec3(1, 0, 0));
        return new GraspSequence(steps, toolDirection);
    }

    /// <summary>J6 加上 <paramref name="delta"/> 后的新关节角；超出 J6 限幅返回 null。</summary>
    public static double[]? TurnJ6(IReadOnlyList<double> angles, double delta)
    {
        var q = angles.ToArray();
        q[5] += delta;
        return RobotPoses.IsWithinLimits(q) ? q : null;
    }

    /// <summary>工具姿态候选（优先级从高到低）：竖直朝下 × 四个周向 → 水平 × 四个进给方向。</summary>
    private static IEnumerable<Mat3> Orientations(RobotBasePlacement placement)
    {
        var station = placement.ToRobotFrame(StationWorld);
        var radial = new Vec3(station.X, station.Y, 0).Normalized();
        var tangential = new Vec3(-radial.Y, radial.X, 0);
        var downs = new[] { -radial, radial, tangential, -tangential };

        // 工具竖直朝下：X = 世界 −Z，Z（夹指上方）取水平周向
        foreach (var down in downs)
        {
            var x = new Vec3(0, 0, -1);
            yield return Mat3.FromColumns(x, Vec3.Cross(down, x), down);
        }

        // 水平姿态：X = 进给方向，Z = 竖直向上（同货架抓取姿态）
        foreach (var approach in downs)
        {
            yield return Mat3.FromColumns(approach, Vec3.Cross(Up, approach), Up);
        }
    }

    private static IEnumerable<double[]> Candidates(Vec3 tcp, Mat3 orientation, IReadOnlyList<double>? current) =>
        RobotKinematics.InverseAll(tcp, orientation).OrderBy(q => MaxTravel(q, current));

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

    /// <summary>
    /// 进场路径（返回含终点在内的途经姿态）：① 直达（关节插值全程无碰撞，持样）；
    /// ② 否则先到目标正上方的 <see cref="TransitHeight"/> 高位，再沿竖直直线细分为一串途经点下降到目标（直去高位碰撞时，
    /// 先收臂到目标方位上的待命位再去高位）；每一段都做碰撞检测。都不可行返回 null。
    /// </summary>
    private static IReadOnlyList<double[]>? FindPath(IReadOnlyList<double>? current, double[] target,
        RobotBasePlacement placement, CollisionContext? context)
    {
        if (current is not { Count: 6 })
        {
            return [target];
        }

        var from = current.ToArray();
        if (!RobotCollision.PathCollides(from, target, placement, context, carrying: true))
        {
            return [target];
        }

        var pose = RobotKinematics.Forward(target);
        var highTcp = new Vec3(pose.Position.X, pose.Position.Y, Math.Max(TransitHeight, pose.Position.Z));

        // 自下而上逐点求逆解，保持与目标同一解支
        var lead = new List<double[]>();
        var previous = target;
        var descent = Math.Max(1, (int)Math.Ceiling((highTcp.Z - pose.Position.Z) / DescentStep));
        for (var k = descent - 1; k >= 1; k--)
        {
            var q = RobotKinematics.Inverse(highTcp + (pose.Position - highTcp) * ((double)k / descent), pose.Orientation, previous);
            if (q is null)
            {
                return null;
            }

            lead.Insert(0, q);
            previous = q;
        }

        var high = RobotKinematics.Inverse(highTcp, pose.Orientation, previous);
        if (high is null)
        {
            return null;
        }

        lead.Insert(0, high);
        if (RobotCollision.PathCollides(from, high, placement, context, carrying: true))
        {
            // 待命位：在目标方位上把臂收回（工具点靠近 J1 竖轴、保持高位），两个高位姿态之间的关节插值远离设备
            var toward = new Vec3(pose.Position.X, pose.Position.Y, 0).Normalized();
            var ready = RobotKinematics.Inverse(toward * RobotGraspPlanner.ReadyRadius + Up * RobotGraspPlanner.ReadyHeight, pose.Orientation, from);
            if (ready is null || RobotCollision.PathCollides(from, ready, placement, context, carrying: true))
            {
                return null;
            }

            lead.Insert(0, ready);
        }

        // 逐段复核
        var start = from;
        foreach (var q in lead)
        {
            if (RobotCollision.PathCollides(start, q, placement, context, carrying: true))
            {
                return null;
            }

            start = q;
        }

        return lead;
    }
}
