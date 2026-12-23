namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 测厚动作规划（测样品厚度的装置：CAD fenxishebei-02-02，单实体 SOLID007，80×80×20 平板）。
/// 动作：机器人水平夹持样品（同货架抓取姿态：夹指面朝上、被夹取面朝上）运动到测厚结构正上方，样品中心对准结构中心 →
/// J6 带动夹爪整体结构与夹取的样品一起翻转 180°（J6 轴水平，原夹取面转到下面）→ 测量等待 → J6 回转 180° 回到原来状态。
/// 只用水平夹持姿态：进给方向在四个水平方向中选可达且无碰撞的一组（翻转轴随进给方向而定，被夹取面翻向不变）。
/// 测厚信号待定：测量等待用固定时长的停留段占位（见 <see cref="MeasureDwellSeconds"/>）。
/// </summary>
public static class RobotThicknessPlanner
{
    /// <summary>测厚结构中心点（世界坐标 mm；CAD fenxishebei-02-02 包围盒 X305~385 / Y-255~-175 / Z200~220 的中心）。样品中心在水平方向对准该点。</summary>
    public static readonly Vec3 CenterWorld = new(345, -215, 210);

    /// <summary>测厚结构上表面高度（世界坐标 mm）；悬停离面高度自此起算。</summary>
    public const double TopSurfaceZ = 220;

    /// <summary>工具点（样品中心）悬停在上表面上方的离面高度候选（mm，自低到高依次尝试）。</summary>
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
    /// 规划测厚序列（持样到待命位 → 水平夹持进场到测厚结构正上方并对中 → J6 翻转 180° → 测量等待 → J6 回转 180° → 回到待命位）；
    /// 无可达姿态或全程无碰撞路径不可达时返回 null。各段均不做样品处置（样品始终保持被夹持）。
    /// </summary>
    public static GraspSequence? Plan(RobotBasePlacement placement, IReadOnlyList<double>? current, CollisionContext? context)
    {
        var standby = RobotStandby.Of(RobotStandbyGroup.Thickness, placement);
        var ready = standby.Pose(current, placement, context, carrying: true);
        var head = ready is null ? null : standby.Path(current, ready, placement, context, carrying: true);
        if (ready is null || head is null)
        {
            return null;
        }

        foreach (var orientation in Orientations(placement))
        {
            foreach (var hover in HoverHeights)
            {
                var tcp = HoverTcp(placement, hover);
                foreach (var approach in Candidates(tcp, orientation, current))
                {
                    // J6 旋转方向：+180° 与 −180° 终态相同，取落在 ±400° 限幅内的一侧
                    var turned = TurnJ6(approach, RotateDegrees) ?? TurnJ6(approach, -RotateDegrees);
                    if (turned is null)
                    {
                        continue;
                    }

                    var transit = FindPath(ready, approach, placement, context);
                    var back = transit is null ? null : standby.Path(approach, ready, placement, context, carrying: true);
                    if (transit is null || back is null
                        || RobotCollision.PathCollides(approach, turned, placement, context, carrying: true)
                        || RobotCollision.PathCollides(turned, approach, placement, context, carrying: true))
                    {
                        continue;
                    }

                    return Build(head, standby, transit, back, approach, turned, placement);
                }
            }
        }

        return null;
    }

    /// <summary>组装运动段：到待命位 → 进场途经点 → J6 旋转 → 测量等待停留段 → J6 回转 → 回到待命位（末段带完成文案）。</summary>
    private static GraspSequence Build(IReadOnlyList<double[]> head, RobotStandby standby, IReadOnlyList<double[]> transit,
        IReadOnlyList<double[]> back, double[] hover, double[] turned, RobotBasePlacement placement)
    {
        var steps = new List<GraspStep>();
        RobotGraspPlanner.AddStandby(steps, head, standby, action: "测厚");
        foreach (var q in transit)
        {
            steps.Add(new GraspStep(q, "测厚 进场", null, SampleAction.None));
        }

        steps.Add(new GraspStep(turned, $"测厚 J6 翻转 {RotateDegrees:0}°", null, SampleAction.None));
        var dwellCount = Math.Max(1, (int)Math.Ceiling(MeasureDwellSeconds / DwellSegmentSeconds));
        for (var i = 0; i < dwellCount; i++)
        {
            steps.Add(new GraspStep(turned, "测厚 测量中（等待测厚信号）", null, SampleAction.None));
        }

        steps.Add(new GraspStep(hover, $"测厚 J6 回转 {RotateDegrees:0}°", null, SampleAction.None));
        RobotGraspPlanner.AddStandby(steps, back, standby, "测厚完成：已回转，样品仍在夹爪中");
        var toolDirection = Mat3.Rz(placement.RotZDeg) * (RobotKinematics.Forward(hover).Orientation * new Vec3(1, 0, 0));
        return new GraspSequence(steps, toolDirection, placement.ToWorld(RobotKinematics.Forward(hover).Position));
    }

    /// <summary>J6 加上 <paramref name="delta"/> 后的新关节角；超出 J6 限幅返回 null。</summary>
    public static double[]? TurnJ6(IReadOnlyList<double> angles, double delta)
    {
        var q = angles.ToArray();
        q[5] += delta;
        return RobotPoses.IsWithinLimits(q) ? q : null;
    }

    /// <summary>悬停位工具点（机器人坐标系）：样品中心在水平方向对准测厚结构中心，高度为上表面上方的 <paramref name="hover"/>。</summary>
    private static Vec3 HoverTcp(RobotBasePlacement placement, double hover) =>
        placement.ToRobotFrame(new Vec3(CenterWorld.X, CenterWorld.Y, TopSurfaceZ + hover));

    /// <summary>水平夹持的工具姿态候选：X = 进给方向（绕测厚结构中心的四个水平方向），Z = 竖直向上（同货架抓取姿态，被夹取面朝上）。</summary>
    private static IEnumerable<Mat3> Orientations(RobotBasePlacement placement)
    {
        var center = placement.ToRobotFrame(CenterWorld);
        var radial = new Vec3(center.X, center.Y, 0).Normalized();
        var tangential = new Vec3(-radial.Y, radial.X, 0);

        // 切向优先（腕部落在测厚结构侧方、臂身不跨在结构正上方），再试指向基座 / 背向基座
        foreach (var approach in new[] { tangential, -tangential, -radial, radial })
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
    /// 进场路径（返回含终点在内的途经姿态）：待命位到目标——① 直达（关节插值全程无碰撞，持样）；
    /// ② 否则先到目标正上方的 <see cref="TransitHeight"/> 高位，再沿竖直直线细分为一串途经点下降到目标（起点已是待命位，直去高位碰撞即不可行）；
    /// 每一段都做碰撞检测。都不可行返回 null。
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
            return null;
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
