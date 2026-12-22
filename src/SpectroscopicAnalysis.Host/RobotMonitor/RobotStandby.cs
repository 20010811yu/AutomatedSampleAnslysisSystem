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
    /// <summary>高位姿态的工具点高度（mm，机器人坐标系）：退出设备旁低位时升到的高度、寻路时各待命位正上方高位的高度。</summary>
    public const double TransitHeight = 900.0;

    /// <summary>
    /// 各组的方位锚点（世界坐标 mm，只取水平方向）与待命位的半径 / 高度；货架两组的锚点运行时取全部库位中心的平均。
    /// 待命位设在各自点位的近旁（见各组注释里的"到点位平均距离"，mm），取值由标定扫描在 50mm 网格上选出：
    /// 在"自身可达不碰撞、从本待命位出发去任一指令点位均可规划、从其余待命位出发来本组任一点位均可规划、与其余各组待命位之间可达"
    /// 全部满足的组合里取到本组点位平均距离最小的一组；结果由 <c>RobotStandbyTests</c> 用障碍高度图逐条复核并锁定距离上限。
    /// </summary>
    private readonly record struct Definition(string Name, Vec3? AnchorWorld, double Radius, double Height);

    private static readonly Dictionary<RobotStandbyGroup, Definition> Definitions =
        new()
        {
            // 货架A 76–367：正对货架中心、货架开口前、中下层高度（到点位平均 218）
            [RobotStandbyGroup.RackA] = new("货架A", null, 650.0, 300.0),
            // 进料带 458–518：传送带待夹取位前上方，再低会碰到传送带机架（169）
            [RobotStandbyGroup.Feed] = new("进料带", new Vec3(904.7, -43.3, 0), 750.0, 600.0),
            // 归档盒口 ≈80：台面上方（腕壳须留在台面之上）（294）
            [RobotStandbyGroup.Archive] = new("归档", new Vec3(647.5, -52.8, 0), 550.0, 300.0),
            // 相机方孔下拍照位 ≈764：支架底面（779）之下、方孔外侧（48）
            [RobotStandbyGroup.Camera] = new("相机", new Vec3(945.0, 268.5, 0), 850.0, 700.0),
            // 货架B 75–585：正对货架中心、货架开口前、中层高度（239）
            [RobotStandbyGroup.RackB] = new("货架B", null, 500.0, 450.0),
            // 测厚点上方：点位贴近基座，低位会碰到测厚结构（244）
            [RobotStandbyGroup.Thickness] = new("测厚", new Vec3(345.0, -215.0, 0), 400.0, 550.0),
            // 打标头（底面 990）正下方、打标位（≈826）上方（65）
            [RobotStandbyGroup.Mark] = new("激光打标", new Vec3(906.2, -327.0, 0), 800.0, 850.0),
            // 激发台（工具点 ≈583）前、台面上方（89）
            [RobotStandbyGroup.Spark] = new("激发", new Vec3(809.5, -459.7, 0), 750.0, 600.0),
            // 废料点位（工具点 ≈592）前下方、传送带A 机架外侧（182）
            [RobotStandbyGroup.Waste] = new("废料", new Vec3(901.43, 254.5, 0), 650.0, 600.0),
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
        var radius = definition.Radius;
        var height = definition.Height;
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
    /// 自 <paramref name="from"/> 到待命位 <paramref name="to"/>（本待命位的关节角）的路径（含终点）。机器人停在任意姿态（手动点位、运动中途停止）时都能回到待命位。
    /// 在"安全节点"之间寻路：起点、原点、九个分组的待命位，以及低于 <see cref="TransitHeight"/> 的各待命位正上方高位处的姿态；
    /// 两节点之间为一段关节插值运动，无碰撞才连通；由待命位正上方的高位还可改为沿竖直直线下降进入（工具点逐点逆解、每段碰撞检测）。
    /// 取关节总行程最小的路线（先找 1～2 跳的，没有时最多 <see cref="MaxHops"/> 跳）。
    /// 停在货架等设备旁的低位、从该姿态连不到任何节点时先退出：沿工具轴反方向退开 <see cref="ExitRetreat"/>（或原地），竖直升到 <see cref="TransitHeight"/> 高位后重新寻路。
    /// 各段均无碰撞才采用；都不可行返回 null。
    /// </summary>
    public IReadOnlyList<double[]>? Path(IReadOnlyList<double>? from, double[] to, RobotBasePlacement placement, CollisionContext? context, bool carrying)
    {
        if (from is not { Count: 6 })
        {
            return [to];
        }

        var start = from.ToArray();
        if (Route(start, to, placement, context, carrying) is { } route)
        {
            return route;
        }

        // 退出：停在货架等设备内 / 旁的低位时，先沿工具轴反方向退开 ExitRetreat（退开后即可直接寻路，如先回本组待命位），
        // 不行再竖直升到 TransitHeight 高位后寻路；不退开只抬升作为后补（抬升目标高于当前工具点才需要）
        var pose = RobotKinematics.Forward(start);
        if (pose.Position.Z >= TransitHeight - 1e-6)
        {
            return null;
        }

        foreach (var retreat in new[] { ExitRetreat, 0.0 })
        {
            var exit = new List<double[]>();
            var previous = start;
            if (retreat > 0)
            {
                if (RobotGraspPlanner.Line(previous, pose.Position - pose.Orientation * new Vec3(retreat, 0, 0), pose.Orientation, placement, context, carrying) is not { } back)
                {
                    continue;
                }

                exit.AddRange(back);
                previous = back[^1];
                if (Route(previous, to, placement, context, carrying) is { } tail)
                {
                    exit.AddRange(tail);
                    return exit;
                }
            }

            var fromTcp = RobotKinematics.Forward(previous).Position;
            if (RobotGraspPlanner.Line(previous, new Vec3(fromTcp.X, fromTcp.Y, TransitHeight), pose.Orientation, placement, context, carrying) is not { } up)
            {
                continue;
            }

            exit.AddRange(up);
            if (Route(up[^1], to, placement, context, carrying) is { } raised)
            {
                exit.AddRange(raised);
                return exit;
            }
        }

        return null;
    }

    /// <summary>退出时沿工具轴反方向退开的距离（mm）。</summary>
    public const double ExitRetreat = 150.0;

    /// <summary>寻路最多经过的运动段数（跳数）。</summary>
    public const int MaxHops = 5;

    /// <summary>全部待命位分组。</summary>
    private static readonly RobotStandbyGroup[] AllGroups = (RobotStandbyGroup[])Enum.GetValues(typeof(RobotStandbyGroup));

    /// <summary>寻路节点：一个关节姿态，及其对应的待命位（起点与原点为 null）。</summary>
    private readonly record struct Node(double[] Pose, RobotStandby? Standby);

    /// <summary>
    /// 在安全节点之间寻路（含终点）：节点 = 起点、终点（本待命位）、原点、其余各分组待命位、以及各待命位正上方高位处的姿态（低于 <see cref="TransitHeight"/> 的待命位才有，
    /// 以对应待命位姿态为参考解，竖直下降时落在同一解支）。节点间关节插值无碰撞才连通；由正上方高位到待命位还可沿竖直直线下降。
    /// 逐步加深：先取"起点 → 任一节点 → 终点"里关节总行程最小的一条；没有时再按跳数（上限 <see cref="MaxHops"/>）、其次关节总行程求最短路。不可行返回 null。
    /// </summary>
    private IReadOnlyList<double[]>? Route(double[] start, double[] to, RobotBasePlacement placement, CollisionContext? context, bool carrying)
    {
        if (!RobotCollision.PathCollides(start, to, placement, context, carrying))
        {
            return [to];
        }

        var nodes = new List<Node> { new(start, null), new(to, this), new(RobotPoses.Home, null) };
        foreach (var group in AllGroups.Where(g => g != Group))
        {
            var standby = Of(group, placement);
            if (standby.Pose(start, placement, context, carrying) is { } pose)
            {
                nodes.Add(new Node(pose, standby));
            }
        }

        // 正上方高位 → 所在待命位节点的下标
        var below = new Dictionary<int, int>();
        for (int i = 1, standbyCount = nodes.Count; i < standbyCount; i++)
        {
            var (pose, standby) = nodes[i];
            if (standby is null || standby.Tcp.Z >= TransitHeight - 1e-6)
            {
                continue;
            }

            if (RobotKinematics.Inverse(new Vec3(standby.Tcp.X, standby.Tcp.Y, TransitHeight), standby.Orientation, pose) is not { } above
                || RobotCollision.Collides(above, placement, context, carrying))
            {
                continue;
            }

            below[nodes.Count] = i;
            nodes.Add(new Node(above, standby));
        }

        // 节点 i → j 的运动段途经姿态（含终点）：关节插值直达；由待命位正上方高位到该待命位时可为竖直下降。不可行为 null；求过即缓存。
        var edges = new Dictionary<(int, int), IReadOnlyList<double[]>?>();
        IReadOnlyList<double[]>? Edge(int i, int j)
        {
            if (edges.TryGetValue((i, j), out var known))
            {
                return known;
            }

            IReadOnlyList<double[]>? edge = null;
            var (a, b) = (nodes[i], nodes[j]);
            if (!RobotCollision.PathCollides(a.Pose, b.Pose, placement, context, carrying))
            {
                edge = [b.Pose];
            }
            else if (below.TryGetValue(i, out var target) && target == j
                && RobotGraspPlanner.Line(a.Pose, b.Standby!.Tcp, b.Standby.Orientation, placement, context, carrying) is { } line)
            {
                line[^1] = b.Pose;
                edge = line;
            }

            edges[(i, j)] = edge;
            return edge;
        }

        // 逐步加深：绝大多数路线 1～2 跳即可——先在"起点 → 任一节点 → 终点"里取关节总行程最小的一条
        var count = nodes.Count;
        var via = -1;
        var viaCost = double.MaxValue;
        for (var n = 1; n < count; n++)
        {
            if (n == 1 || Edge(0, n) is null || Edge(n, 1) is null)
            {
                continue;
            }

            var cost = Travel(start, nodes[n].Pose) + Travel(nodes[n].Pose, to);
            if (cost < viaCost)
            {
                viaCost = cost;
                via = n;
            }
        }

        if (via >= 0)
        {
            return [.. Edge(0, via)!, .. Edge(via, 1)!];
        }

        // 3 跳及以上：最短路（跳数优先、其次关节总行程），上限 MaxHops；边已缓存的直接复用
        var best = new (int Hops, double Cost)?[count];
        var done = new bool[count];
        var previousNode = new int[count];
        var previousEdge = new IReadOnlyList<double[]>?[count];
        best[0] = (0, 0.0);
        while (true)
        {
            var current = -1;
            for (var i = 0; i < count; i++)
            {
                if (!done[i] && best[i] is { } candidate && (current < 0 || Less(candidate, best[current]!.Value)))
                {
                    current = i;
                }
            }

            if (current < 0)
            {
                return null;
            }

            if (current == 1)
            {
                break;
            }

            done[current] = true;
            var (hops, cost) = best[current]!.Value;
            if (hops < MaxHops)
            {
                for (var j = 0; j < count; j++)
                {
                    if (done[j] || Edge(current, j) is not { } edge)
                    {
                        continue;
                    }

                    var next = (hops + 1, cost + Travel(nodes[current].Pose, nodes[j].Pose));
                    if (best[j] is { } known && !Less(next, known))
                    {
                        continue;
                    }

                    best[j] = next;
                    previousNode[j] = current;
                    previousEdge[j] = edge;
                }
            }
        }

        var steps = new List<double[]>();
        for (var i = 1; i != 0; i = previousNode[i])
        {
            steps.InsertRange(0, previousEdge[i]!);
        }

        return steps;

        static bool Less((int Hops, double Cost) a, (int Hops, double Cost) b) => a.Hops != b.Hops ? a.Hops < b.Hops : a.Cost < b.Cost;
    }

    /// <summary>两姿态间各关节行程（度，归一后）之和。</summary>
    private static double Travel(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        var travel = 0.0;
        for (var i = 0; i < 6; i++)
        {
            travel += Math.Abs(RobotKinematics.NormalizeDegrees(b[i] - a[i]));
        }

        return travel;
    }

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
