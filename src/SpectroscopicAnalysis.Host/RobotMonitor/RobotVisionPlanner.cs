namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 视觉拍照动作规划（视觉结构：CAD 模块「视场镜件」下的 FV60 相机支架(新)002，三维监控相机 MV-CS050-10GMGC + MVL-MF1228M-8MP 镜头装在其上）。
/// 支架顶板上开有 58×58 的方孔，镜头轴线竖直穿过方孔中心向下俯视：透过方孔可见的区域即为该矩形框。
/// 动作：机器人水平夹持样品（同货架抓取姿态，被拍摄面朝上）运动到方孔中心正下方、支架之下，样品中心水平对准方孔中心（落在矩形框内）→
/// 拍照停留 → 沿工具轴退离。触发信号暂未设置：拍照停留用固定时长的停留段占位（见 <see cref="CaptureDwellSeconds"/>）。
/// 进场不能从方孔正上方竖直下降（支架与相机挡在上方）：先到支架外侧同高度的引入点，再沿工具轴水平直线进入。
/// </summary>
public static class RobotVisionPlanner
{
    /// <summary>视觉点位：支架顶板方孔中心（世界坐标 mm；方孔 X916~974 / Y239.5~297.5，顶板 Z841.6~847.6，镜头轴线穿过其中心）。样品中心在水平方向对准该点。</summary>
    public static readonly Vec3 CenterWorld = new(945.0, 268.5, 847.6);

    /// <summary>方孔边长（mm）：透过方孔可见的矩形框尺寸，样品应落在其中。</summary>
    public const double FrameSizeMillimeters = 58.0;

    /// <summary>相机支架底面高度（世界坐标 mm；支架 FV60(新) 最底面 Z779.1）。持样在其下方通过。</summary>
    public const double BracketBottomZ = 779.1;

    /// <summary>镜头最低点高度（世界坐标 mm）；样品上表面到它的距离即相机工作距离。</summary>
    public const double LensBottomZ = 852.4;

    /// <summary>拍照时样品上表面距支架底面的净空（mm）：夹爪本体与腕部在此高度上方约 45mm 内，取 80 留出余量。</summary>
    public const double ClearanceBelowBracket = 80.0;

    /// <summary>拍照时样品上表面高度（世界坐标 mm）= 支架底面 − <see cref="ClearanceBelowBracket"/>。</summary>
    public static readonly double CaptureSurfaceZ = BracketBottomZ - ClearanceBelowBracket;

    /// <summary>夹持样品在竖直方向的公称厚度（mm，货架样品 D55X8 子结构）：工具点为样品中心，位于拍摄面下方半个厚度。</summary>
    public const double SampleThickness = 65.0;

    /// <summary>生产样在竖直方向的厚度（mm：手动进料位 M01 的 SOLID 为 8，进料带待夹取位同规格）。</summary>
    public const double ProductionSampleThickness = 8.0;

    /// <summary>拍照停留时长（秒）：触发信号暂未设置，先按固定时长停留，接入信号后改为按信号结束等待。</summary>
    public const double CaptureDwellSeconds = 2.0;

    /// <summary>单段停留时长（秒）：停留段以零行程运动段实现，每段取运动时长下限 0.5s。</summary>
    public const double DwellSegmentSeconds = 0.5;

    /// <summary>拍照停留后沿工具轴反方向退离点位的距离（mm），同引入点到点位的距离。</summary>
    public const double RetreatMillimeters = 150.0;

    /// <summary>水平直线运动的途经点间距（mm）；高位过渡点高度与竖直下降途经点间距取值同货架抓取规划。</summary>
    public const double CartesianStep = 50.0;
    public const double TransitHeight = 900.0;
    public const double DescentStep = 150.0;

    private static readonly Vec3 Up = new(0, 0, 1);

    /// <summary>
    /// 规划视觉拍照序列（持样 → 水平夹持经引入点到方孔中心正下方并对中 → 拍照停留 → 沿工具轴退离）；
    /// <paramref name="sampleThickness"/>：所持样品竖直方向的厚度（mm），工具点（样品中心）= 拍摄面 − 厚度/2。
    /// 无可达姿态或全程无碰撞路径不可达时返回 null。各段均不做样品处置（样品始终保持被夹持）。
    /// 序列首尾均为相机组待命位（到待命位 → … → 拍照后退离 → 回到待命位）。
    /// </summary>
    public static GraspSequence? Plan(RobotBasePlacement placement, IReadOnlyList<double>? current, CollisionContext? context,
        double sampleThickness = SampleThickness)
    {
        var standby = RobotStandby.Of(RobotStandbyGroup.Camera, placement);
        var ready = standby.Pose(current, placement, context, carrying: true);
        var head = ready is null ? null : standby.Path(current, ready, placement, context, carrying: true);
        if (ready is null || head is null)
        {
            return null;
        }

        foreach (var orientation in Orientations(placement))
        {
            var tcp = CaptureTcp(placement, sampleThickness);
            foreach (var capture in Candidates(tcp, orientation, current))
            {
                var retreat = Retreat(capture, orientation, placement);
                if (retreat is null
                    || RobotCollision.PathCollides(capture, retreat, placement, context, carrying: true))
                {
                    continue;
                }

                var transit = FindPath(ready, capture, orientation, placement, context);
                var back = transit is null ? null : standby.Path(retreat, ready, placement, context, carrying: true);
                if (transit is null || back is null)
                {
                    continue;
                }

                return Build(head, standby, transit, back, retreat, placement);
            }
        }

        return null;
    }

    /// <summary>样品中心（世界坐标）是否落在方孔矩形框内：水平方向距方孔中心不超过半边长。</summary>
    public static bool IsInsideFrame(Vec3 sampleCenterWorld) =>
        Math.Abs(sampleCenterWorld.X - CenterWorld.X) <= FrameSizeMillimeters / 2
        && Math.Abs(sampleCenterWorld.Y - CenterWorld.Y) <= FrameSizeMillimeters / 2;

    /// <summary>组装运动段：到待命位 → 进场途经点（末位即拍照位）→ 拍照停留段 → 沿工具轴退离 → 回到待命位（末段带完成文案）。</summary>
    private static GraspSequence Build(IReadOnlyList<double[]> head, RobotStandby standby, IReadOnlyList<double[]> transit,
        IReadOnlyList<double[]> back, double[] retreat, RobotBasePlacement placement)
    {
        var steps = new List<GraspStep>();
        RobotGraspPlanner.AddStandby(steps, head, standby, action: "视觉拍照");
        foreach (var q in transit)
        {
            steps.Add(new GraspStep(q, "视觉拍照 进场", null, SampleAction.None));
        }

        var capture = transit[^1];
        var dwellCount = Math.Max(1, (int)Math.Ceiling(CaptureDwellSeconds / DwellSegmentSeconds));
        for (var i = 0; i < dwellCount; i++)
        {
            steps.Add(new GraspStep(capture, "视觉拍照 拍照中（等待触发信号）", null, SampleAction.None));
        }

        steps.Add(new GraspStep(retreat, $"视觉拍照 退离 {RetreatMillimeters:0}mm", null, SampleAction.None));
        RobotGraspPlanner.AddStandby(steps, back, standby, "视觉拍照完成：已退离视觉点位，样品仍在夹爪中");
        var toolDirection = Mat3.Rz(placement.RotZDeg) * (RobotKinematics.Forward(capture).Orientation * new Vec3(1, 0, 0));
        return new GraspSequence(steps, toolDirection, placement.ToWorld(RobotKinematics.Forward(capture).Position));
    }

    /// <summary>拍照位工具点（机器人坐标系）：样品中心水平对准方孔中心，高度 = 拍摄面（样品上表面）− 厚度/2。</summary>
    private static Vec3 CaptureTcp(RobotBasePlacement placement, double sampleThickness) =>
        placement.ToRobotFrame(new Vec3(CenterWorld.X, CenterWorld.Y, CaptureSurfaceZ - sampleThickness / 2));

    /// <summary>沿工具轴反方向退离 <see cref="RetreatMillimeters"/> 后的关节角（与拍照位同一姿态、同一解支）；该点同时用作进场引入点。</summary>
    private static double[]? Retreat(IReadOnlyList<double> capture, Mat3 orientation, RobotBasePlacement placement)
    {
        var pose = RobotKinematics.Forward(capture);
        return RobotKinematics.Inverse(pose.Position - orientation * new Vec3(RetreatMillimeters, 0, 0), orientation, capture);
    }

    /// <summary>水平夹持的工具姿态候选：X = 进给方向（绕方孔中心的四个水平方向），Z = 竖直向上（同货架抓持姿态，被拍摄面朝上）。</summary>
    private static IEnumerable<Mat3> Orientations(RobotBasePlacement placement)
    {
        var center = placement.ToRobotFrame(CenterWorld);
        var radial = new Vec3(center.X, center.Y, 0).Normalized();
        var tangential = new Vec3(-radial.Y, radial.X, 0);

        // 背向基座优先（工具轴沿径向朝外，引入点落在基座一侧的支架外），再试切向 / 指向基座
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
    /// 进场路径（返回含终点在内的途经姿态）：待命位到引入点，再自引入点沿工具轴反方向水平直线进入（逐点逆解、每段碰撞检测）；
    /// 待命位到引入点：① 直达（关节插值全程无碰撞，持样）；② 否则先到引入点正上方的高位过渡点，再沿竖直直线细分下降。都不可行返回 null。
    /// </summary>
    private static IReadOnlyList<double[]>? FindPath(IReadOnlyList<double>? current, double[] target, Mat3 orientation,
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

        // 引入点 = 退离位；引入点到拍照位的水平直线（不含引入点、含拍照位）
        var pose = RobotKinematics.Forward(target);
        var lead = RobotKinematics.Inverse(pose.Position - orientation * new Vec3(RetreatMillimeters, 0, 0), orientation, target);
        if (lead is null)
        {
            return null;
        }

        var tail = Line(lead, pose.Position, orientation, placement, context);
        if (tail is null)
        {
            return null;
        }

        var head = FindPath(current, lead, placement, context, carrying: true);
        return head is null ? null : head.Concat(tail).ToArray();
    }

    /// <summary>当前姿态到 <paramref name="target"/> 的路径（含终点；同激光打标 <see cref="RobotMarkPlanner"/> 的进场规则）：
    /// 直达，或经目标正上方的 <see cref="TransitHeight"/> 高位竖直下降（起点已是待命位，直去高位碰撞即不可行）。不可行返回 null。</summary>
    private static IReadOnlyList<double[]>? FindPath(IReadOnlyList<double>? current, double[] target,
        RobotBasePlacement placement, CollisionContext? context, bool carrying)
    {
        var from = current!.ToArray();
        if (!RobotCollision.PathCollides(from, target, placement, context, carrying))
        {
            return [target];
        }

        var pose = RobotKinematics.Forward(target);
        var highTcp = new Vec3(pose.Position.X, pose.Position.Y, Math.Max(TransitHeight, pose.Position.Z));

        // 自目标起逐点求逆解，保持与目标同一解支
        var lead = new List<double[]> { target };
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
        if (RobotCollision.PathCollides(from, high, placement, context, carrying))
        {
            return null;
        }

        // 逐段复核
        var start = from;
        foreach (var q in lead)
        {
            if (RobotCollision.PathCollides(start, q, placement, context, carrying))
            {
                return null;
            }

            start = q;
        }

        return lead;
    }

    /// <summary>工具点自 <paramref name="from"/> 位姿沿空间直线到 <paramref name="toTcp"/>（姿态不变）的途经姿态（不含起点、含终点）；
    /// 按 <see cref="CartesianStep"/> 细分逐点求逆解（同解支），每段做碰撞检测，任一段碰撞或不可达返回 null。</summary>
    private static List<double[]>? Line(double[] from, Vec3 toTcp, Mat3 orientation, RobotBasePlacement placement, CollisionContext? context)
    {
        var fromTcp = RobotKinematics.Forward(from).Position;
        var count = Math.Max(1, (int)Math.Ceiling((toTcp - fromTcp).Length / CartesianStep));
        var points = new List<double[]>();
        var previous = from;
        for (var k = 1; k <= count; k++)
        {
            var q = RobotKinematics.Inverse(fromTcp + (toTcp - fromTcp) * ((double)k / count), orientation, previous);
            if (q is null || RobotCollision.PathCollides(previous, q, placement, context, carrying: true))
            {
                return null;
            }

            points.Add(q);
            previous = q;
        }

        return points;
    }
}
