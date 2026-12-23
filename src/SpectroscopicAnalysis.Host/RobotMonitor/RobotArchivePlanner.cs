namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 归档盒（CAD 1218.FCStd 容器 guidanghe006 下的 guidanghe / guidanghe001~005，共 6 个）：样品完成全流程后的放置位置。
/// 盒体为开口托盘，几何在 scene_static.stl 内（场景灰）。
/// </summary>
/// <param name="Number">归档盒序号（1~6，按钮「归档盒N」）。</param>
/// <param name="CadLabel">CAD 对象名。</param>
/// <param name="CenterWorld">盒体外包围盒中心（世界坐标 mm）。</param>
/// <param name="PointX">归档点位 X（世界坐标 mm）。</param>
/// <param name="PointY">归档点位 Y（世界坐标 mm）。</param>
public sealed record ArchiveBox(int Number, string CadLabel, Vec3 CenterWorld, double PointX, double PointY);

/// <summary>
/// 归档放置动作规划（归档盒：见 <see cref="ArchiveBox"/>；300×200×120 开口托盘，壁厚 3，内底面 Z−200、沿口 Z−83，埋在台面之下的基座结构内，盒口上方无盖板）。
/// 动作：机器人水平夹持样品（同货架抓取姿态）运动到归档点位正上方的悬停点 → 竖直下放到归档点位（盒口正上方）→ 归档停留 → 松开夹爪（样品落入归档盒）→ 竖直提升退离。
/// 归档点位定在盒口正上方而非盒内：机器人基座面（Z0）与台面同高，水平夹持时腕壳（半径 60）必须留在台面之上，样品伸不进沿口低于台面 113mm 的盒内；
/// 工具点高度 = 台面板上表面 + <see cref="HoverHeight"/>（同激发台规则：夹爪等效半径 45 加 5 余量）。
/// 归档信号暂未设置：停留用固定时长的停留段占位（见 <see cref="ArchiveDwellSeconds"/>），停留结束即松开夹爪——样品自盒口上方落入盒内，
/// 夹爪空手竖直提升退离、回待命位，放置完成后不再抓取（接入信号后改为按信号结束松开）。
/// 点位：左列（1/3/5）取盒体中心；右列（2/4/6）的盒体 X≥800 部分上方是货架A 与传送带机架，只有 X700~800 一条能从上方进入，点位取其中心。
/// </summary>
public static class RobotArchivePlanner
{
    /// <summary>盒体外廓长 × 宽 × 高（mm）。</summary>
    public const double BoxLengthMillimeters = 300.0;
    public const double BoxWidthMillimeters = 200.0;
    public const double BoxHeightMillimeters = 120.0;

    /// <summary>盒壁厚度（mm）。</summary>
    public const double WallThicknessMillimeters = 3.0;

    /// <summary>盒内底面高度（世界坐标 mm）。</summary>
    public const double FloorZ = -200.0;

    /// <summary>盒沿口高度（世界坐标 mm）。</summary>
    public const double RimZ = -83.0;

    /// <summary>右列归档盒的点位 X（世界坐标 mm）：盒内 X703~1000 中仅 X700~800 上方无结构（X≥800 起为货架A 与 Z≥34 的机架立柱）。</summary>
    public const double RightColumnPointX = 750.0;

    /// <summary>归档盒四周台面板的上表面高度（世界坐标 mm，CAD 台面板 Z0~30）。</summary>
    public const double PlatformSurfaceZ = 30.0;

    /// <summary>归档点位工具点悬在台面上方的高度（mm）：取碰撞模型的夹爪等效半径 45 再加 5 余量（同激发台 <see cref="RobotSparkPlanner"/>）。</summary>
    public const double HoverHeight = 50.0;

    /// <summary>归档停留时长（秒）：归档信号暂未设置，先按固定时长停留，接入信号后改为按信号结束等待。</summary>
    public const double ArchiveDwellSeconds = 2.0;

    /// <summary>单段停留时长（秒）：停留段以零行程运动段实现，每段取运动时长下限 0.5s。</summary>
    public const double DwellSegmentSeconds = 0.5;

    /// <summary>悬停点到归档点位的竖直距离（mm）；停留后原路竖直提升同样的距离退离。</summary>
    public const double RetreatMillimeters = 150.0;

    /// <summary>竖直下放/提升的途经点间距（mm）；高位过渡点高度与竖直下降途经点间距取值同货架抓取规划。</summary>
    public const double CartesianStep = 50.0;
    public const double TransitHeight = 900.0;
    public const double DescentStep = 150.0;

    private static readonly Vec3 Up = new(0, 0, 1);

    /// <summary>六个归档盒（CAD 对象顺序：自 −Y 向 +Y 三行，每行左 X395~695 / 右 X700~1000）。</summary>
    public static readonly IReadOnlyList<ArchiveBox> Boxes =
    [
        new(1, "guidanghe", new Vec3(545.0, -260.8, -143.0), 545.0, -260.8),
        new(2, "guidanghe001", new Vec3(850.0, -260.8, -143.0), RightColumnPointX, -260.8),
        new(3, "guidanghe002", new Vec3(545.0, -52.8, -143.0), 545.0, -52.8),
        new(4, "guidanghe003", new Vec3(850.0, -52.8, -143.0), RightColumnPointX, -52.8),
        new(5, "guidanghe004", new Vec3(545.0, 155.2, -143.0), 545.0, 155.2),
        new(6, "guidanghe005", new Vec3(850.0, 155.2, -143.0), RightColumnPointX, 155.2),
    ];

    /// <summary>按序号取归档盒（1~6；越界返回 null）。</summary>
    public static ArchiveBox? Box(int number) =>
        number >= 1 && number <= Boxes.Count ? Boxes[number - 1] : null;

    /// <summary>归档点位工具点（世界坐标 mm，盒口正上方）：水平位置取点位，高度 = 台面 + <see cref="HoverHeight"/>。</summary>
    public static Vec3 ToolCenterWorld(ArchiveBox box) => new(box.PointX, box.PointY, PlatformSurfaceZ + HoverHeight);

    /// <summary>
    /// 规划归档放置序列（持样到待命位 → 悬停点 → 竖直下放到归档点位 → 归档停留 → 松开夹爪 → 竖直提升退离 → 回到待命位）；
    /// 无可达姿态或全程无碰撞路径不可达时返回 null。停留末位松开夹爪（<see cref="SampleAction.Release"/>，样品落入归档盒），其后各段夹爪为空。
    /// </summary>
    public static GraspSequence? Plan(ArchiveBox box, RobotBasePlacement placement, IReadOnlyList<double>? current, CollisionContext? context)
    {
        var standby = RobotStandby.Of(RobotStandbyGroup.Archive, placement);
        var ready = standby.Pose(current, placement, context, carrying: true);
        var head = ready is null ? null : standby.Path(current, ready, placement, context, carrying: true);
        if (ready is null || head is null)
        {
            return null;
        }

        var tcp = placement.ToRobotFrame(ToolCenterWorld(box));
        foreach (var orientation in Orientations(box, placement))
        {
            foreach (var hover in Candidates(tcp + orientation * (Up * RetreatMillimeters), orientation, current))
            {
                var down = Line(hover, tcp, orientation, placement, context);
                if (down is null)
                {
                    continue;
                }

                // 该候选姿态进场或回待命位不可行时继续试下一候选 / 下一姿态；
                // 回待命位时样品已松开在归档盒内，按空夹爪寻路
                var transit = FindPath(ready, hover, placement, context);
                var back = transit is null ? null : standby.Path(hover, ready, placement, context, carrying: false);
                if (transit is not null && back is not null)
                {
                    return Build(box, head, standby, transit, back, down, orientation, placement);
                }
            }
        }

        return null;
    }

    /// <summary>组装运动段：到待命位 → 进场途经点（末位即悬停点）→ 竖直下放（末位即归档点位）→ 归档停留段（末位松开夹爪，样品落入归档盒）→ 竖直提升退离 → 回到待命位（末段带完成文案）。</summary>
    private static GraspSequence Build(ArchiveBox box, IReadOnlyList<double[]> head, RobotStandby standby, IReadOnlyList<double[]> transit,
        IReadOnlyList<double[]> back, List<double[]> down, Mat3 orientation, RobotBasePlacement placement)
    {
        var name = $"归档盒{box.Number}";
        var steps = new List<GraspStep>();
        RobotGraspPlanner.AddStandby(steps, head, standby, action: name);
        foreach (var q in transit)
        {
            steps.Add(new GraspStep(q, $"{name} 进场", null, SampleAction.None));
        }

        // 下放含末位（归档点位）：停留段全部为零行程，在归档点位的停留时长恰为 ArchiveDwellSeconds
        foreach (var q in down)
        {
            steps.Add(new GraspStep(q, $"{name} 下放", null, SampleAction.None));
        }

        // 停留末位到位即松开夹爪：样品留在盒口上方落入归档盒，此后夹爪为空、不再抓取
        var dwellCount = Math.Max(1, (int)Math.Ceiling(ArchiveDwellSeconds / DwellSegmentSeconds));
        for (var i = 0; i < dwellCount; i++)
        {
            var last = i == dwellCount - 1;
            steps.Add(new GraspStep(down[^1], $"{name} 放置中（等待归档信号）",
                last ? $"{name}：已松开夹爪，样品放入{name}" : null,
                last ? SampleAction.Release : SampleAction.None));
        }

        // 提升 = 下放途经点逆序回到悬停点（夹爪已空）
        for (var i = down.Count - 2; i >= 0; i--)
        {
            steps.Add(new GraspStep(down[i], $"{name} 提升 {RetreatMillimeters:0}mm", null, SampleAction.None));
        }

        steps.Add(new GraspStep(transit[^1], $"{name} 提升 {RetreatMillimeters:0}mm", null, SampleAction.None));
        RobotGraspPlanner.AddStandby(steps, back, standby, $"归档完成：样品已放入{name}，夹爪已空");
        return new GraspSequence(steps, Mat3.Rz(placement.RotZDeg) * (orientation * new Vec3(1, 0, 0)), ToolCenterWorld(box));
    }

    /// <summary>水平夹持的工具姿态候选：X = 进给方向（绕点位的四个水平方向），Z = 竖直向上（同货架抓持姿态）。
    /// 背向基座优先（腕部落在基座一侧），再试切向 / 指向基座。</summary>
    private static IEnumerable<Mat3> Orientations(ArchiveBox box, RobotBasePlacement placement)
    {
        var center = placement.ToRobotFrame(new Vec3(box.PointX, box.PointY, 0));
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
    /// 待命位到悬停点的进场路径（返回含终点在内的途经姿态）：① 直达（关节插值全程无碰撞，持样）；
    /// ② 否则先到悬停点正上方的 <see cref="TransitHeight"/> 高位，再沿竖直直线细分下降（起点已是待命位，直去高位碰撞即不可行）。
    /// 都不可行返回 null。
    /// </summary>
    private static IReadOnlyList<double[]>? FindPath(IReadOnlyList<double>? current, double[] target, RobotBasePlacement placement, CollisionContext? context)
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

        // 自悬停点起逐点求逆解，保持与悬停点同一解支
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

    /// <summary>工具点自悬停点沿空间竖直直线到归档点位（姿态不变）的途经姿态（不含悬停点、含归档点位）；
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
