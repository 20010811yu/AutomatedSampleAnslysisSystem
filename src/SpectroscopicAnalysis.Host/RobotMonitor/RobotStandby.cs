namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>待命位分组：每个点位属于其中一组，同组共用一个待命位。</summary>
public enum RobotStandbyGroup
{
    /// <summary>货架A（A01–A25）。</summary>
    RackA,

    /// <summary>进料带待夹取位 CA/CB 与手动进料位 M01。</summary>
    Feed,

    /// <summary>六个归档盒。</summary>
    Archive,

    /// <summary>视觉拍照点。</summary>
    Camera,

    /// <summary>货架B（B01–B32）。</summary>
    RackB,

    /// <summary>测厚点。</summary>
    Thickness,

    /// <summary>激光打标点。</summary>
    Mark,

    /// <summary>激发点位。</summary>
    Spark,

    /// <summary>废料点位（废料滑槽，接近传感器 E2E_X3D1_M1G_002 正上方）。</summary>
    Waste,
}

/// <summary>
/// 按工位分组的固定待命位（工具点位姿，机器人坐标系）。流程指令统一为：先到本组待命位 → 去具体点位完成夹取/放置 → 回到待命位等待下一个指令。
/// 位姿：工具点在基座指向该组方位锚点的水平方向上，距 J1 竖轴 <see cref="Radius"/>、高度 <see cref="Height"/>；
/// 工具姿态固定为 X = 该方向、Z = 竖直向上（同货架抓持姿态）。
/// </summary>
public sealed class RobotStandby
{
    /// <summary>待命位到 J1 竖轴的默认水平距离（mm）。</summary>
    public const double DefaultRadius = 350.0;

    /// <summary>待命位工具点的默认高度（mm，机器人坐标系）。</summary>
    public const double DefaultHeight = 850.0;

    /// <summary>经高位中转时工具点的高度（mm）与相对当前工具点的抬升量（mm），取较大者。</summary>
    public const double TransitHeight = 900.0;

    public const double TransitRise = 100.0;

    /// <summary>
    /// 各组的方位锚点（世界坐标 mm，只取水平方向）、半径与高度覆盖；货架两组的锚点运行时取全部库位中心的平均。
    /// 高度按各组点位高度由低到高取值（归档 ≈80 → 600，货架A 76–367 → 700，进料带 458–518 → 850），
    /// 全部取值经 <c>RobotStandbyTests</c> 用障碍高度图逐条验证：自身可达不碰撞、各组互通，且从任一待命位出发去任一指令点位均可规划出无碰撞序列。
    /// </summary>
    private readonly record struct Definition(string Name, Vec3? AnchorWorld, double? Radius, double? Height);

    private static readonly Dictionary<RobotStandbyGroup, Definition> Definitions =
        new()
        {
            [RobotStandbyGroup.RackA] = new("货架A", null, null, 700.0),
            [RobotStandbyGroup.Feed] = new("进料带", new Vec3(904.7, -43.3, 0), null, null),
            [RobotStandbyGroup.Archive] = new("归档", new Vec3(647.5, -52.8, 0), null, 600.0),
            [RobotStandbyGroup.Camera] = new("相机", new Vec3(945.0, 268.5, 0), null, null),
            [RobotStandbyGroup.RackB] = new("货架B", null, null, null),
            [RobotStandbyGroup.Thickness] = new("测厚", new Vec3(345.0, -215.0, 0), null, null),
            [RobotStandbyGroup.Mark] = new("激光打标", new Vec3(906.2, -327.0, 0), null, null),
            [RobotStandbyGroup.Spark] = new("激发", new Vec3(809.5, -459.7, 0), null, null),
            [RobotStandbyGroup.Waste] = new("废料", new Vec3(901.43, 254.5, 0), null, null),
        };

    private static readonly Vec3 Up = new(0, 0, 1);

    private RobotStandby(RobotStandbyGroup group, string name, Vec3 tcp, Mat3 orientation, double radius, double height)
    {
        Group = group;
        Name = name;
        Tcp = tcp;
        Orientation = orientation;
        Radius = radius;
        Height = height;
    }

    /// <summary>所属分组。</summary>
    public RobotStandbyGroup Group { get; }

    /// <summary>分组名称（用于运动段名与到位文案）。</summary>
    public string Name { get; }

    /// <summary>待命位工具点（机器人坐标系）。</summary>
    public Vec3 Tcp { get; }

    /// <summary>待命位工具姿态（机器人坐标系）。</summary>
    public Mat3 Orientation { get; }

    /// <summary>到 J1 竖轴的水平距离（mm）。</summary>
    public double Radius { get; }

    /// <summary>工具点高度（mm）。</summary>
    public double Height { get; }

    /// <summary>待命位工具点（世界坐标）。</summary>
    public Vec3 ToolWorld(RobotBasePlacement placement) => placement.ToWorld(Tcp);

    /// <summary>按库位号取所属分组：B 开头为货架B，A 开头为货架A，CA/CB/M01 为进料带组。</summary>
    public static RobotStandbyGroup ForSlot(string positionCode) =>
        positionCode.StartsWith("B", StringComparison.Ordinal) ? RobotStandbyGroup.RackB
        : positionCode.StartsWith("A", StringComparison.Ordinal) ? RobotStandbyGroup.RackA
        : RobotStandbyGroup.Feed;

    /// <summary>分组名称。</summary>
    public static string NameOf(RobotStandbyGroup group) => Definitions[group].Name;

    /// <summary>
    /// 分组的方位锚点（世界坐标）：货架A / 货架B 取各自全部库位中心的平均（整个货架的中心），其余取定义常量。
    /// 货架无库位数据时退回世界 +X 方向。
    /// </summary>
    public static Vec3 AnchorWorld(RobotStandbyGroup group, IReadOnlyDictionary<string, Vec3>? slots)
    {
        if (group is RobotStandbyGroup.RackA or RobotStandbyGroup.RackB && slots is { Count: > 0 })
        {
            var prefix = group == RobotStandbyGroup.RackA ? "A" : "B";
            var centers = slots
                .Where(kv => kv.Key.Length == 3 && kv.Key.StartsWith(prefix, StringComparison.Ordinal) && char.IsDigit(kv.Key[1]) && char.IsDigit(kv.Key[2]))
                .Select(kv => kv.Value)
                .ToArray();
            if (centers.Length > 0)
            {
                return new Vec3(centers.Average(c => c.X), centers.Average(c => c.Y), 0);
            }
        }

        return Definitions[group].AnchorWorld ?? new Vec3(1, 0, 0);
    }

    /// <summary>取某组的待命位。<paramref name="slots"/> 缺省取 <see cref="RobotSceneAssets.Current"/> 的库位中心。</summary>
    public static RobotStandby Of(RobotStandbyGroup group, RobotBasePlacement placement, IReadOnlyDictionary<string, Vec3>? slots = null)
    {
        slots ??= RobotSceneAssets.Current.Slots;
        var definition = Definitions[group];
        var anchor = AnchorWorld(group, slots);
        var toward = new Vec3(anchor.X, anchor.Y, 0);
        // 锚点转到机器人坐标系后取水平方向（基座在机器人坐标系原点）
        var direction = Horizontal(placement.ToRobotFrame(toward)).Normalized();
        var radius = definition.Radius ?? DefaultRadius;
        var height = definition.Height ?? DefaultHeight;
        return new RobotStandby(group, definition.Name, direction * radius + Up * height, ToolOrientation(direction), radius, height);
    }

    /// <summary>水平夹持的工具姿态（机器人坐标系）：X = 进给方向，Z = 竖直向上，Y = Z×X。</summary>
    internal static Mat3 ToolOrientation(Vec3 approach) =>
        Mat3.FromColumns(approach, Vec3.Cross(Up, approach), Up);

    /// <summary>
    /// 待命位的关节角：在全部限幅内逆解中取相对 <paramref name="reference"/> 最大轴行程最小、且自身不与障碍相交的一组。
    /// 不可达或全部相交返回 null。
    /// </summary>
    public double[]? Pose(IReadOnlyList<double>? reference, RobotBasePlacement placement, CollisionContext? context, bool carrying) =>
        RobotKinematics.InverseAll(Tcp, Orientation)
            .OrderBy(q => MaxTravel(q, reference))
            .ThenBy(q => q, ArrayComparer.Instance)
            .FirstOrDefault(q => !RobotCollision.Collides(q, placement, context, carrying));

    /// <summary>
    /// 自 <paramref name="from"/> 到待命位 <paramref name="to"/>（本待命位的关节角）的路径（含终点）。机器人停在任意姿态（手动点位、运动中途停止）时都能回到待命位：
    /// 先按关节插值寻路——直达；否则依次经 ① 当前工具点正上方的高位（<see cref="TransitHeight"/> 与当前高度 + <see cref="TransitRise"/> 的较大者）、
    /// ② 本组方位上更远处（半径 500 / 650）的同高度高位姿态、③ 原点姿态、④ 其余分组的待命位（各待命位之间两两互通）中转；
    /// 都不行（停在货架等设备旁的低位，关节插值会扫到设备）时改为先退出：沿工具轴反方向退开 <see cref="ExitRetreat"/>，再竖直升到高位（工具点沿空间直线、逐点逆解），
    /// 然后从高位按关节插值去待命位。各段均无碰撞才采用；都不可行返回 null。
    /// </summary>
    public IReadOnlyList<double[]>? Path(IReadOnlyList<double>? from, double[] to, RobotBasePlacement placement, CollisionContext? context, bool carrying)
    {
        if (from is not { Count: 6 })
        {
            return [to];
        }

        var start = from.ToArray();
        var joint = JointPath(start, to, placement, context, carrying);
        if (joint is not null)
        {
            return joint;
        }

        // 退出：先退开再抬升 / 直接抬升（抬升目标高于当前工具点才需要）
        var pose = RobotKinematics.Forward(start);
        if (pose.Position.Z < TransitHeight - 1e-6)
        {
            foreach (var retreat in new[] { ExitRetreat, 0.0 })
            {
                var exit = new List<double[]>();
                var previous = start;
                if (retreat > 0)
                {
                    var back = RobotGraspPlanner.Line(previous, pose.Position - pose.Orientation * new Vec3(retreat, 0, 0), pose.Orientation, placement, context, carrying);
                    if (back is null)
                    {
                        continue;
                    }

                    exit.AddRange(back);
                    previous = back[^1];
                }

                var fromTcp = RobotKinematics.Forward(previous).Position;
                var up = RobotGraspPlanner.Line(previous, new Vec3(fromTcp.X, fromTcp.Y, TransitHeight), pose.Orientation, placement, context, carrying);
                if (up is null)
                {
                    continue;
                }

                exit.AddRange(up);
                var tail = JointPath(up[^1], to, placement, context, carrying);
                if (tail is not null)
                {
                    exit.AddRange(tail);
                    return exit;
                }
            }
        }

        return null;
    }

    /// <summary>退出时沿工具轴反方向退开的距离（mm）。</summary>
    public const double ExitRetreat = 150.0;

    /// <summary>按关节插值寻路（含终点）：直达，或经高位 / 原点 / 其余分组待命位中转。不可行返回 null。</summary>
    private IReadOnlyList<double[]>? JointPath(double[] start, double[] to, RobotBasePlacement placement, CollisionContext? context, bool carrying)
    {
        if (!RobotCollision.PathCollides(start, to, placement, context, carrying))
        {
            return [to];
        }

        var pose = RobotKinematics.Forward(start);
        var direction = new Vec3(Tcp.X, Tcp.Y, 0).Normalized();
        var highZ = Math.Max(TransitHeight, pose.Position.Z + TransitRise);
        var mids = new List<Vec3>
        {
            new(pose.Position.X, pose.Position.Y, highZ),
        };
        mids.AddRange(TransitRadii.Select(radius => direction * radius + Up * highZ));

        // 高位中转：先按起始姿态、再按待命位姿态（腕部折向不同，任一可行即可）
        foreach (var midTcp in mids)
        {
            foreach (var orientation in new[] { pose.Orientation, Orientation })
            {
                var mid = RobotKinematics.Inverse(midTcp, orientation, start);
                if (mid is not null && Via(start, mid, to, placement, context, carrying))
                {
                    return [mid, to];
                }
            }
        }

        var home = RobotPoses.Home;
        if (Via(start, home, to, placement, context, carrying))
        {
            return [home, to];
        }

        // 经其余分组的待命位中转（各待命位之间两两互通）：手臂伸向某一侧时，先直达同侧的待命位再转过去
        foreach (var other in Enum.GetValues(typeof(RobotStandbyGroup)).Cast<RobotStandbyGroup>().Where(g => g != Group))
        {
            var stop = Of(other, placement).Pose(start, placement, context, carrying);
            if (stop is not null && Via(start, stop, to, placement, context, carrying))
            {
                return [stop, to];
            }
        }

        return null;
    }

    /// <summary>高位中转可选的中间半径（mm，自小到大）：在本组方位上、待命位更远处的高位姿态。</summary>
    private static readonly double[] TransitRadii = [500.0, 650.0];

    private static bool Via(double[] start, double[] mid, double[] to, RobotBasePlacement placement, CollisionContext? context, bool carrying) =>
        !RobotCollision.PathCollides(start, mid, placement, context, carrying)
        && !RobotCollision.PathCollides(mid, to, placement, context, carrying);

    private static Vec3 Horizontal(Vec3 v) => new(v.X, v.Y, 0);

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
