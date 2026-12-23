namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 激光打标动作规划（激光打标点位：CAD 激光打标机 dabiao 的 scanner+lens 组件，JG+SL+1064 激光器 + HousingSAPZ11A 转接座 + 10mm 光束扩束镜片）。
/// 动作：机器人水平夹持样品（同货架抓取姿态，被标记面朝上）运动到 scanner+lens 正下方并对中 → 打标停留 → 沿工具轴退离打标位。
/// 打标信号暂未设置：打标停留用固定时长的停留段占位（见 <see cref="MarkDwellSeconds"/>），接入信号后改为按信号结束等待。
/// </summary>
public static class RobotMarkPlanner
{
    /// <summary>激光打标点位 scanner+lens 的中心（世界坐标 mm；CAD 容器包围盒 X854.8~957.6 / Y-386.2~-267.8 / Z990.1~1121.5）。样品中心在水平方向对准该点。</summary>
    public static readonly Vec3 CenterWorld = new(906.2, -327.0, 1055.8);

    /// <summary>scanner+lens 底面高度（世界坐标 mm）；打标装置固定不动，样品上表面保持在其正下方 <see cref="FocusDistance"/> 处。</summary>
    public const double BottomZ = 990.1;

    /// <summary>对焦焦距（mm）：打标头（scanner+lens 底面）到样品被打标表面的距离，用户给定。</summary>
    public const double FocusDistance = 164.0;

    /// <summary>样品上表面高度（世界坐标 mm）= scanner+lens 底面 − <see cref="FocusDistance"/>。</summary>
    public static readonly double MarkSurfaceZ = BottomZ - FocusDistance;

    /// <summary>夹持样品在竖直方向的公称厚度（mm，货架样品 D55X8 子结构）：工具点为样品中心，位于打标面下方半个厚度。</summary>
    public const double SampleThickness = 65.0;

    /// <summary>生产样在竖直方向的厚度（mm：手动进料位 M01 的 SOLID 为 8，进料带待夹取位同规格）。</summary>
    public const double ProductionSampleThickness = 8.0;

    /// <summary>打标停留时长（秒）：打标信号暂未设置，先按固定时长停留，接入信号后改为按信号结束等待。</summary>
    public const double MarkDwellSeconds = 3.0;

    /// <summary>单段停留时长（秒）：停留段以零行程运动段实现，每段取运动时长下限 0.5s。</summary>
    public const double DwellSegmentSeconds = 0.5;

    /// <summary>打标停留后沿工具轴反方向退离打标位的距离（mm）。</summary>
    public const double RetreatMillimeters = 150.0;

    /// <summary>高位下降进场时工具点的高度与竖直下降途经点间距（mm，取值同货架抓取规划）。</summary>
    public const double TransitHeight = 900.0;

    public const double DescentStep = 150.0;

    private static readonly Vec3 Up = new(0, 0, 1);

    /// <summary>
    /// 规划打标序列（持样 → 水平夹持进场到 scanner+lens 正下方并对中 → 打标停留 → 沿工具轴退离）；
    /// <paramref name="sampleThickness"/>：所持样品竖直方向的厚度（mm），工具点（样品中心）= 打标面 − 厚度/2。
    /// 无可达姿态或全程无碰撞路径不可达时返回 null。各段均不做样品处置（样品始终保持被夹持）。
    /// 序列首尾均为激光打标组待命位（到待命位 → … → 打标后退离 → 回到待命位）。
    /// </summary>
    public static GraspSequence? Plan(RobotBasePlacement placement, IReadOnlyList<double>? current, CollisionContext? context,
        double sampleThickness = SampleThickness)
    {
        var standby = RobotStandby.Of(RobotStandbyGroup.Mark, placement);
        var ready = standby.Pose(current, placement, context, carrying: true);
        var head = ready is null ? null : standby.Path(current, ready, placement, context, carrying: true);
        if (ready is null || head is null)
        {
            return null;
        }

        foreach (var orientation in Orientations(placement))
        {
            var tcp = HoverTcp(placement, sampleThickness);
            foreach (var approach in Candidates(tcp, orientation, current))
            {
                    var retreat = Retreat(approach, orientation, placement);
                    if (retreat is null
                        || RobotCollision.PathCollides(approach, retreat, placement, context, carrying: true))
                    {
                        continue;
                    }

                    var transit = FindPath(ready, approach, placement, context);
                    var back = transit is null ? null : standby.Path(retreat, ready, placement, context, carrying: true);
                    if (transit is null || back is null)
                    {
                        continue;
                    }

                    return Build(head, standby, transit, back, approach, retreat, placement);
            }
        }

        return null;
    }

    /// <summary>组装运动段：到待命位 → 进场途经点 → 打标停留段 → 沿工具轴退离 → 回到待命位（末段带完成文案）。</summary>
    private static GraspSequence Build(IReadOnlyList<double[]> head, RobotStandby standby, IReadOnlyList<double[]> transit,
        IReadOnlyList<double[]> back, double[] hover, double[] retreat, RobotBasePlacement placement)
    {
        var steps = new List<GraspStep>();
        RobotGraspPlanner.AddStandby(steps, head, standby, action: "激光打标");
        foreach (var q in transit)
        {
            steps.Add(new GraspStep(q, "激光打标 进场", null, SampleAction.None));
        }

        var dwellCount = Math.Max(1, (int)Math.Ceiling(MarkDwellSeconds / DwellSegmentSeconds));
        for (var i = 0; i < dwellCount; i++)
        {
            steps.Add(new GraspStep(hover, "激光打标 打标中（等待打标信号）", null, SampleAction.None));
        }

        steps.Add(new GraspStep(retreat, $"激光打标 退离 {RetreatMillimeters:0}mm", null, SampleAction.None));
        RobotGraspPlanner.AddStandby(steps, back, standby, "打标完成：已退离打标位，样品仍在夹爪中");
        var toolDirection = Mat3.Rz(placement.RotZDeg) * (RobotKinematics.Forward(hover).Orientation * new Vec3(1, 0, 0));
        return new GraspSequence(steps, toolDirection, placement.ToWorld(RobotKinematics.Forward(hover).Position));
    }

    /// <summary>打标位工具点（机器人坐标系）：样品中心在水平方向对准打标点位中心，高度 = 打标面（样品上表面）− 厚度/2。</summary>
    private static Vec3 HoverTcp(RobotBasePlacement placement, double sampleThickness) =>
        placement.ToRobotFrame(new Vec3(CenterWorld.X, CenterWorld.Y, MarkSurfaceZ - sampleThickness / 2));

    /// <summary>沿工具轴反方向退离 <see cref="RetreatMillimeters"/> 后的关节角（与悬停位同一姿态、同一解支）。</summary>
    private static double[]? Retreat(IReadOnlyList<double> hover, Mat3 orientation, RobotBasePlacement placement)
    {
        var pose = RobotKinematics.Forward(hover);
        return RobotKinematics.Inverse(pose.Position - orientation * new Vec3(RetreatMillimeters, 0, 0), orientation, hover);
    }

    /// <summary>水平夹持的工具姿态候选：X = 进给方向（绕打标点位中心的四个水平方向），Z = 竖直向上（同货架抓取姿态，被标记面朝上）。</summary>
    private static IEnumerable<Mat3> Orientations(RobotBasePlacement placement)
    {
        var center = placement.ToRobotFrame(CenterWorld);
        var radial = new Vec3(center.X, center.Y, 0).Normalized();
        var tangential = new Vec3(-radial.Y, radial.X, 0);

        // 背向基座优先（工具轴沿径向朝外，腕部最靠近基座——打标点位远、位高高，其余方向多超出可达范围），再试切向 / 指向基座
        foreach (var approach in new[] { radial, tangential, -tangential, -radial })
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
    /// 进场路径（返回含终点在内的途经姿态；同测厚动作 <see cref="RobotThicknessPlanner"/> 的进场规则）：
    /// ① 直达（关节插值全程无碰撞，持样）；
    /// ② 否则先到目标正上方/正下方的高位过渡点，再沿竖直直线细分为一串途经点到达目标（起点已是待命位，直去高位碰撞即不可行）；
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
        var highTcp = new Vec3(pose.Position.X, pose.Position.Y, TransitHeight);

        // 自目标起逐点求逆解，保持与目标同一解支
        var lead = new List<double[]>();
        var previous = target;
        var descent = Math.Max(1, (int)Math.Ceiling(Math.Abs(highTcp.Z - pose.Position.Z) / DescentStep));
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
