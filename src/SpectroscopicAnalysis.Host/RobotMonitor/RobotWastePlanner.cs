namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 废料放置动作规划（废料滑槽：CAD fenxishebei-BASE-00 下的 fenxishebei-BASE-03，一条绕 Y 轴倾斜 25° 的开口 U 形钣金槽，
/// 底面为倾斜平面——沿 +X 方向下降，自 −X 端 (878.3, 541.7) 到 (1191.0, 395.9)，内宽 Y212.5~296.5；两侧壁厚 3，顶沿高出底面 52mm，顶部全程敞开）。
/// 接近传感器欧姆龙 E2E-X3D1-M1G（M18 圆柱，长 48；CAD 标签 <c>E2E_X3D1_M1G_002</c>，同型 _001 在手动进料位 M01 下方、_003 在光谱仪内）
/// 自槽底下方装入（其下为支架 fenxishebei-BASE-05），感测面与槽底齐平、沿槽底法向 (0.423, 0, 0.906) 朝上：样品落在其正上方即被检测。
/// 作用：放置不合格的样品——机器人在传感器正上方松开样品，样品落到倾斜底面后沿斜面下滑。
/// 动作：机器人水平夹持样品（同货架抓取姿态）运动到传感器正上方的废料点位 → 废料停留 → 松开夹爪（样品落入滑槽沿斜面下滑）→ 竖直提升退离。
/// 废料信号暂未设置：停留用固定时长的停留段占位（见 <see cref="WasteDwellSeconds"/>），停留结束即松开夹爪——样品落入滑槽，
/// 夹爪空手竖直提升退离、回待命位，放置完成后不再抓取（接入信号后改为按信号结束松开）。
/// 废料点位定在传感器正上方、工具点高度 = 槽底最高点 + <see cref="HoverHeight"/>（同归档盒 / 激发台规则：夹爪等效半径 45 加 5 余量）：
/// 碰撞模型把夹持样品按竖直圆柱近似，其底部悬在槽底最高点之上；实际 8mm 生产样的底面与两侧壁顶沿（Z≈586）齐平，松开后落入槽内（落差约 45mm）。
/// </summary>
public static class RobotWastePlanner
{
    /// <summary>接近传感器感测面中心（世界坐标 mm；E2E-X3D1-M1G_002 绕 Y 轴倾斜 25°，感测面在原点端、与槽底齐平）。废料点位的水平位置：样品中心对准该点。</summary>
    public static readonly Vec3 SensorFaceWorld = new(901.43, 254.50, 531.38);

    /// <summary>滑槽底面最高点（世界坐标 mm；底面 −X 端 X878.3 处）。废料点位高度以此为基准。</summary>
    public const double TroughFloorTopZ = 541.7;

    /// <summary>废料点位工具点悬在槽底最高点上方的高度（mm）：取碰撞模型的夹爪等效半径 45 再加 5 余量（同归档盒 <see cref="RobotArchivePlanner"/> / 激发台 <see cref="RobotSparkPlanner"/>）。</summary>
    public const double HoverHeight = 50.0;

    /// <summary>废料停留时长（秒）：废料信号暂未设置，先按固定时长停留，接入信号后改为按信号结束等待。</summary>
    public const double WasteDwellSeconds = 2.0;

    /// <summary>单段停留时长（秒）：停留段以零行程运动段实现，每段取运动时长下限 0.5s。</summary>
    public const double DwellSegmentSeconds = 0.5;

    /// <summary>悬停点到废料点位的竖直距离（mm）；停留后原路竖直提升同样的距离退离。</summary>
    public const double RetreatMillimeters = 150.0;

    /// <summary>竖直下放/提升的途经点间距（mm）；高位过渡点高度与竖直下降途经点间距取值同货架抓取规划。</summary>
    public const double CartesianStep = 50.0;
    public const double TransitHeight = 900.0;
    public const double DescentStep = 150.0;

    private static readonly Vec3 Up = new(0, 0, 1);

    /// <summary>废料点位工具点（世界坐标 mm，传感器正上方）：水平位置取感测面中心，高度 = 槽底最高点 + <see cref="HoverHeight"/>。</summary>
    public static readonly Vec3 ToolCenterWorld = new(SensorFaceWorld.X, SensorFaceWorld.Y, TroughFloorTopZ + HoverHeight);

    /// <summary>
    /// 规划废料放置序列（持样到待命位 → 悬停点 → 竖直下放到废料点位 → 废料停留 → 松开夹爪 → 竖直提升退离 → 回到待命位）；
    /// 无可达姿态或全程无碰撞路径不可达时返回 null。停留末位松开夹爪（<see cref="SampleAction.Release"/>，样品落入滑槽），其后各段夹爪为空。
    /// </summary>
    public static GraspSequence? Plan(RobotBasePlacement placement, IReadOnlyList<double>? current, CollisionContext? context)
    {
        var standby = RobotStandby.Of(RobotStandbyGroup.Waste, placement);
        var ready = standby.Pose(current, placement, context, carrying: true);
        var head = ready is null ? null : standby.Path(current, ready, placement, context, carrying: true);
        if (ready is null || head is null)
        {
            return null;
        }

        var tcp = placement.ToRobotFrame(ToolCenterWorld);
        foreach (var orientation in Orientations(placement))
        {
            foreach (var hover in Candidates(tcp + orientation * (Up * RetreatMillimeters), orientation, current))
            {
                var down = Line(hover, tcp, orientation, placement, context);
                if (down is null)
                {
                    continue;
                }

                // 该候选姿态进场或回待命位不可行时继续试下一候选 / 下一姿态；
                // 回待命位时样品已松开落入滑槽，按空夹爪寻路
                var transit = FindPath(ready, hover, placement, context);
                var back = transit is null ? null : standby.Path(hover, ready, placement, context, carrying: false);
                if (transit is not null && back is not null)
                {
                    return Build(head, standby, transit, back, down, orientation, placement);
                }
            }
        }

        return null;
    }

    /// <summary>组装运动段：到待命位 → 进场途经点（末位即悬停点）→ 竖直下放（末位即废料点位）→ 废料停留段（末位松开夹爪，样品落入滑槽）→ 竖直提升退离 → 回到待命位（末段带完成文案）。</summary>
    private static GraspSequence Build(IReadOnlyList<double[]> head, RobotStandby standby, IReadOnlyList<double[]> transit,
        IReadOnlyList<double[]> back, List<double[]> down, Mat3 orientation, RobotBasePlacement placement)
    {
        const string name = "废料放置";
        var steps = new List<GraspStep>();
        RobotGraspPlanner.AddStandby(steps, head, standby, action: name);
        foreach (var q in transit)
        {
            steps.Add(new GraspStep(q, $"{name} 进场", null, SampleAction.None));
        }

        // 下放含末位（废料点位）：停留段全部为零行程，在废料点位的停留时长恰为 WasteDwellSeconds
        foreach (var q in down)
        {
            steps.Add(new GraspStep(q, $"{name} 下放", null, SampleAction.None));
        }

        // 停留末位到位即松开夹爪：样品留在传感器正上方落入滑槽，此后夹爪为空、不再抓取
        var dwellCount = Math.Max(1, (int)Math.Ceiling(WasteDwellSeconds / DwellSegmentSeconds));
        for (var i = 0; i < dwellCount; i++)
        {
            var last = i == dwellCount - 1;
            steps.Add(new GraspStep(down[^1], $"{name} 放置中（等待废料信号）",
                last ? $"{name}：已松开夹爪，样品放入废料滑槽" : null,
                last ? SampleAction.Release : SampleAction.None));
        }

        // 提升 = 下放途经点逆序回到悬停点（夹爪已空）
        for (var i = down.Count - 2; i >= 0; i--)
        {
            steps.Add(new GraspStep(down[i], $"{name} 提升 {RetreatMillimeters:0}mm", null, SampleAction.None));
        }

        steps.Add(new GraspStep(transit[^1], $"{name} 提升 {RetreatMillimeters:0}mm", null, SampleAction.None));
        RobotGraspPlanner.AddStandby(steps, back, standby, "废料放置完成：样品已放入废料滑槽，夹爪已空");
        return new GraspSequence(steps, Mat3.Rz(placement.RotZDeg) * (orientation * new Vec3(1, 0, 0)), ToolCenterWorld);
    }

    /// <summary>水平夹持的工具姿态候选：X = 进给方向（绕点位的四个水平方向），Z = 竖直向上（同货架抓持姿态）。
    /// 背向基座优先（腕部落在基座一侧），再试切向 / 指向基座。</summary>
    private static IEnumerable<Mat3> Orientations(RobotBasePlacement placement)
    {
        var center = placement.ToRobotFrame(new Vec3(SensorFaceWorld.X, SensorFaceWorld.Y, 0));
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

    /// <summary>工具点自悬停点沿空间竖直直线到废料点位（姿态不变）的途经姿态（不含悬停点、含废料点位）；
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
