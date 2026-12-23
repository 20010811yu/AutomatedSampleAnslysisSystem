namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 激发台动作规划（激发台：光谱仪 fenxishebei-03-00 内，台面 = jifashenbei-001 顶板上表面 Z532.8，
/// 夹具正下方的台面开有激发口 X780~860 / Y-500~-447，样品盖在开口上，电极件 SOLID009 位于开口前缘 (809.5,-442.2)；
/// 台面正上方竖直装着压紧夹具 CAD 容器 TCL16x75S(0,DMSG-1)_AllCATPart003，底面 Z648，轴线 X809.5 / Y-477.2）。
/// 作用：样品盖在夹具正下方的激发口上（台面 Z532.8），由夹具压紧后激发分析（电极件 SOLID009 在开口前缘 Y-442.2）。
/// 动作：机器人水平夹持样品（同货架抓取姿态）运动到激发点位（夹具与电极之间的开口上方）并对中 → 激发停留 → 沿工具轴退离 → 回激发待命位。
/// 激发流程：样品放到激发点后须等「激发完成」信号再去抓取、回待命位；该信号暂未接入，
/// 暂以固定时长的停留段占位——样品放到激发点后等待 <see cref="SparkDwellSeconds"/> 秒再离开激发点（接入信号后改为按信号结束等待）。
/// 碰撞模型把夹爪近似为工具轴线上半径 45mm 的胶囊，工具点不得低于台面上方 <see cref="HoverHeight"/>，
/// 故样品下表面悬在台面上方约 45mm（薄样）；真正放到台面需要夹爪松开或翻转，待激发信号接入时再定。
/// </summary>
public static class RobotSparkPlanner
{
    /// <summary>压紧夹具轴线 Y（世界坐标 mm；夹具包围盒 X775.4~841.5 / Y-492.2~-462.2 / Z648.0~788.0，轴线 X809.5 / Y-477.2）。</summary>
    public const double ClampAxisY = -477.2;

    /// <summary>电极件 SOLID009 轴线 Y（世界坐标 mm；X802.5~816.5 / Y-449.3~-435.2 / Z563.4~599.6，轴线 X809.5 / Y-442.2）。</summary>
    public const double ElectrodeAxisY = -442.2;

    /// <summary>激发点位（世界坐标 mm）：X = 夹具与电极的公共轴线 X809.5，Y = 电极轴线与压紧夹具轴线的中点——样品中心在此处时，
    /// 前缘盖住电极、后部处于夹具之下；Z = 台面高度。样品中心在水平方向对准该点。</summary>
    public static readonly Vec3 CenterWorld = new(809.5, (ClampAxisY + ElectrodeAxisY) / 2, TableSurfaceZ);

    /// <summary>激发台台面高度（世界坐标 mm；jifashenbei-001 顶板上表面）。样品放置面。</summary>
    public const double TableSurfaceZ = 532.8;

    /// <summary>压紧夹具底面高度（世界坐标 mm）；样品及其上方的夹爪须保持在其下方。</summary>
    public const double ClampBottomZ = 648.0;

    /// <summary>工具点（样品中心）悬在台面上方的高度（mm）：取碰撞模型的夹爪等效半径 45 再加 5 余量。</summary>
    public const double HoverHeight = 50.0;

    /// <summary>激发位工具点高度（世界坐标 mm）= 台面 + <see cref="HoverHeight"/>。</summary>
    public static readonly double SparkToolZ = TableSurfaceZ + HoverHeight;

    /// <summary>激发停留时长（秒）：正式流程须等「激发完成」信号再去抓取、回待命位；该信号暂未接入，
    /// 暂按固定时长停留——样品放到激发点后等待 15 秒再离开激发点（退离、回待命位），接入信号后改为按信号结束等待。</summary>
    public const double SparkDwellSeconds = 15.0;

    /// <summary>单段停留时长（秒）：停留段以零行程运动段实现，每段取运动时长下限 0.5s。</summary>
    public const double DwellSegmentSeconds = 0.5;

    /// <summary>激发停留后沿工具轴反方向退离点位的距离（mm）。</summary>
    public const double RetreatMillimeters = 150.0;

    /// <summary>高位下降进场时工具点的高度与竖直下降途经点间距（mm，取值同货架抓取规划）。</summary>
    public const double TransitHeight = 900.0;

    public const double DescentStep = 150.0;

    /// <summary>水平直线运动的途经点间距（mm）。</summary>
    public const double CartesianStep = 50.0;

    private static readonly Vec3 Up = new(0, 0, 1);

    /// <summary>
    /// 规划激发序列（持样 → 水平夹持经引入点到夹具正下方、台面上方并对中 → 激发停留 → 沿工具轴退离）。
    /// 进场：引入点 = 激发位沿工具轴反方向 150mm（夹具在 Y≥-492 一侧有实体，工具轴朝台面开口方向水平进入）；
    /// 待命位到引入点：直达，或经引入点正上方高位竖直下降。
    /// 序列首尾均为激发组待命位（到待命位 → … → 激发后退离 → 回到待命位）。
    /// 无可达姿态或全程无碰撞路径不可达时返回 null。各段均不做样品处置（样品始终保持被夹持）。
    /// </summary>
    public static GraspSequence? Plan(RobotBasePlacement placement, IReadOnlyList<double>? current, CollisionContext? context)
    {
        var standby = RobotStandby.Of(RobotStandbyGroup.Spark, placement);
        var ready = standby.Pose(current, placement, context, carrying: true);
        var head = ready is null ? null : standby.Path(current, ready, placement, context, carrying: true);
        if (ready is null || head is null)
        {
            return null;
        }

        var tcp = SparkTcp(placement);
        foreach (var orientation in Orientations(placement))
        {
            foreach (var approach in Candidates(tcp, orientation, current))
            {
                var retreat = Retreat(approach, orientation, placement);
                if (retreat is null
                    || RobotCollision.PathCollides(approach, retreat, placement, context, carrying: true))
                {
                    continue;
                }

                var transit = FindPath(ready, retreat, placement, context);
                var back = transit is null ? null : standby.Path(retreat, ready, placement, context, carrying: true);
                if (transit is null || back is null)
                {
                    continue;
                }

                // 停留位取进场段的末位途经点本身（同一数组）：它由引入点逆推回激发点求得，与 approach 仅相差浮点尾差，
                // 若停留段另用 approach，首程会被当成有行程（时长≈0），停留总时长少算 0.5s
                return Build(head, standby, transit, back, transit[^1], placement);
            }
        }

        return null;
    }

    /// <summary>组装运动段：到待命位 → 进场途经点（引入点之后到激发位）→ 激发停留段 → 沿工具轴退离 → 回到待命位（末段带完成文案）。</summary>
    private static GraspSequence Build(IReadOnlyList<double[]> head, RobotStandby standby, IReadOnlyList<double[]> transit,
        IReadOnlyList<double[]> back, double[] spark, RobotBasePlacement placement)
    {
        var steps = new List<GraspStep>();
        RobotGraspPlanner.AddStandby(steps, head, standby, action: "激发");
        foreach (var q in transit)
        {
            steps.Add(new GraspStep(q, "激发 进场", null, SampleAction.None));
        }

        var dwellCount = Math.Max(1, (int)Math.Ceiling(SparkDwellSeconds / DwellSegmentSeconds));
        for (var i = 0; i < dwellCount; i++)
        {
            steps.Add(new GraspStep(spark, $"激发 激发中（激发完成信号暂未接入，固定等待 {SparkDwellSeconds:0}s）", null, SampleAction.None));
        }

        var pose = RobotKinematics.Forward(spark);
        var orientation = pose.Orientation;
        var retreat = RobotKinematics.Inverse(pose.Position - orientation * new Vec3(RetreatMillimeters, 0, 0), orientation, spark)!;
        steps.Add(new GraspStep(retreat, $"激发 退离 {RetreatMillimeters:0}mm", null, SampleAction.None));
        RobotGraspPlanner.AddStandby(steps, back, standby, "激发完成：已退离激发台，样品仍在夹爪中");
        return new GraspSequence(steps, Mat3.Rz(placement.RotZDeg) * (orientation * new Vec3(1, 0, 0)), placement.ToWorld(pose.Position));
    }

    /// <summary>激发位工具点（机器人坐标系）：样品中心水平对准夹具轴线，高度 = 台面 + <see cref="HoverHeight"/>。</summary>
    private static Vec3 SparkTcp(RobotBasePlacement placement) =>
        placement.ToRobotFrame(new Vec3(CenterWorld.X, CenterWorld.Y, SparkToolZ));

    /// <summary>沿工具轴反方向退离 <see cref="RetreatMillimeters"/> 后的关节角（与激发位同一姿态、同一解支）；该点同时用作进场引入点。</summary>
    private static double[]? Retreat(IReadOnlyList<double> spark, Mat3 orientation, RobotBasePlacement placement)
    {
        var pose = RobotKinematics.Forward(spark);
        return RobotKinematics.Inverse(pose.Position - orientation * new Vec3(RetreatMillimeters, 0, 0), orientation, spark);
    }

    /// <summary>水平夹持的工具姿态候选：X = 进给方向（绕夹具轴线的四个水平方向），Z = 竖直向上（同货架抓持姿态）。
    /// 背向基座优先（腕部落在基座一侧、伸入台面最浅），再试切向 / 指向基座。</summary>
    private static IEnumerable<Mat3> Orientations(RobotBasePlacement placement)
    {
        var center = placement.ToRobotFrame(CenterWorld);
        var radial = new Vec3(center.X, center.Y, 0).Normalized();
        var tangential = new Vec3(-radial.Y, radial.X, 0);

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
    /// 进场路径（返回含终点在内的途经姿态）：待命位到引入点——① 直达（关节插值全程无碰撞，持样）；
    /// ② 否则先到引入点正上方的 <see cref="TransitHeight"/> 高位，再沿竖直直线细分下降（起点已是待命位，直去高位碰撞即不可行）；
    /// 最后自引入点沿工具轴水平直线进入激发位（逐点逆解、每段碰撞检测）。都不可行返回 null。
    /// </summary>
    private static IReadOnlyList<double[]>? FindPath(IReadOnlyList<double>? current, double[] lead, RobotBasePlacement placement, CollisionContext? context)
    {
        if (current is not { Count: 6 })
        {
            return [lead, .. Line(lead, placement, context)];
        }

        var from = current.ToArray();
        var pose = RobotKinematics.Forward(lead);
        var orientation = pose.Orientation;
        IReadOnlyList<double[]>? head;
        if (!RobotCollision.PathCollides(from, lead, placement, context, carrying: true))
        {
            head = [lead];
        }
        else
        {
            var highTcp = new Vec3(pose.Position.X, pose.Position.Y, TransitHeight);
            var descent = Math.Max(1, (int)Math.Ceiling((highTcp.Z - pose.Position.Z) / DescentStep));
            var steps = new List<double[]>();
            var previous = lead;
            for (var k = descent - 1; k >= 1; k--)
            {
                var q = RobotKinematics.Inverse(highTcp + (pose.Position - highTcp) * ((double)k / descent), orientation, previous);
                if (q is null)
                {
                    return null;
                }

                steps.Insert(0, q);
                previous = q;
            }

            var high = RobotKinematics.Inverse(highTcp, orientation, previous);
            if (high is null)
            {
                return null;
            }

            steps.Insert(0, high);
            if (RobotCollision.PathCollides(from, high, placement, context, carrying: true))
            {
                return null;
            }

            var start = from;
            foreach (var q in steps)
            {
                if (RobotCollision.PathCollides(start, q, placement, context, carrying: true))
                {
                    return null;
                }

                start = q;
            }

            head = steps;
        }

        var tail = Line(lead, placement, context);
        return tail is null ? null : [.. head, .. tail];
    }

    /// <summary>自引入点沿工具轴水平直线进入激发位（不含引入点、含激发位）：按 <see cref="CartesianStep"/> 细分逐点求逆解（同解支），
    /// 每段做碰撞检测，任一段碰撞或不可达返回空。</summary>
    private static List<double[]>? Line(double[] lead, RobotBasePlacement placement, CollisionContext? context)
    {
        var pose = RobotKinematics.Forward(lead);
        var orientation = pose.Orientation;
        var toTcp = pose.Position + orientation * new Vec3(RetreatMillimeters, 0, 0);
        var count = Math.Max(1, (int)Math.Ceiling(RetreatMillimeters / CartesianStep));
        var points = new List<double[]>();
        var previous = lead;
        for (var k = 1; k <= count; k++)
        {
            var q = RobotKinematics.Inverse(pose.Position + (toTcp - pose.Position) * ((double)k / count), orientation, previous);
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
