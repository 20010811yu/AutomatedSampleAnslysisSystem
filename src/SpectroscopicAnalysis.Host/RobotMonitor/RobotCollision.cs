using System.IO;

namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 场景静态障碍高度图（2.5D 栅格，世界坐标 mm）：每格记录格内几何的最高点，视为自地面起算的实心柱。
/// 数据取自三维监控的全部静态场景分件（scene_static、光谱仪、打标机、相机、传送带等）；货架区域（任一库位轴心 <see cref="RackClearRadius"/> 内的格）不计入——
/// 货架框架把库位整个罩住，按实心柱处理会让抓取姿态本身判为碰撞，货架内的避让改由"邻近已占用样品"障碍承担（进料带待夹取位 CA/CB 同理：其下的带面不计为障碍）。
/// 低于 <see cref="MinObstacleHeight"/> 的地面垫板等忽略。
/// 悬空设备（文件名含 <see cref="OverheadKeyword"/>，即激光打标机 dabiao：打标头固定在 Z≥990 的空中；
/// 或 <see cref="CameraOverheadKeyword"/> 相机支架、<see cref="SparkStandOverheadKeyword"/> 激发台压紧夹具、
/// <see cref="SparkHeadOverheadKeyword"/> 电极头组件，同理）不按实心柱处理，
/// 而是逐格记录其底面高度（<see cref="Ceiling"/>）：其正下方允许通过，只要部件顶部不高于底面——机器人持样到打标头下方打标、
/// 到激发台夹具正下方放样依赖此规则。
/// </summary>
public sealed class ObstacleHeightMap
{
    /// <summary>栅格边长（mm）。</summary>
    public const double CellMillimeters = 25.0;

    /// <summary>货架区域半径（mm，自库位轴心的水平距离）。</summary>
    public const double RackClearRadius = 90.0;

    /// <summary>低于此高度的几何不视为障碍（mm）。</summary>
    public const double MinObstacleHeight = 20.0;

    /// <summary>悬空设备分件的文件名关键字（激光打标机 dabiao：打标头固定在 Z≥990 的空中）。</summary>
    public const string OverheadKeyword = "dabiao";

    /// <summary>视觉相机支架分件的文件名关键字（camera：FV60 支架悬在 Z≥779 的空中，其下为视觉拍照点位）。</summary>
    public const string CameraOverheadKeyword = "camera";

    /// <summary>激发台压紧夹具分件的文件名关键字（spark_stand：夹具悬在激发台台面正上方 Z≥648，其下方 Z533~648 为放样空间）。</summary>
    public const string SparkStandOverheadKeyword = "spark_stand";

    /// <summary>激发台电极头组件分件的文件名关键字（spark_head：电机/轴承/电极件悬在激发台台面上方 Z≥564，其下方为台面通道）。</summary>
    public const string SparkHeadOverheadKeyword = "spark_head";

    /// <summary>无悬空障碍处的底面高度（mm）：取足够大，任何部件都不会触及。</summary>
    public const double NoCeiling = double.MaxValue;

    private readonly Dictionary<long, float> _heights;

    private readonly Dictionary<long, float> _ceilings;

    private ObstacleHeightMap(Dictionary<long, float> heights, Dictionary<long, float> ceilings)
    {
        _heights = heights;
        _ceilings = ceilings;
    }

    /// <summary>障碍格数。</summary>
    public int CellCount => _heights.Count;

    /// <summary>某点所在格的障碍高度（mm；无障碍返回 0）。</summary>
    public double Height(double x, double y)
    {
        return _heights.TryGetValue(KeyOf((int)Math.Floor(x / CellMillimeters), (int)Math.Floor(y / CellMillimeters)), out var h)
            ? h
            : 0.0;
    }

    /// <summary>某点所在格的悬空障碍底面高度（mm；该格上方无悬空设备返回 <see cref="NoCeiling"/>）。</summary>
    public double Ceiling(double x, double y)
    {
        return _ceilings.TryGetValue(KeyOf((int)Math.Floor(x / CellMillimeters), (int)Math.Floor(y / CellMillimeters)), out var z)
            ? z
            : NoCeiling;
    }

    /// <summary>由二进制 STL（世界坐标）构建；<paramref name="rackSlots"/> 为全部库位中心，用于剔除货架区域。</summary>
    public static ObstacleHeightMap FromStl(string path, IEnumerable<Vec3> rackSlots) => FromStl([path], rackSlots);

    /// <summary>由多个二进制 STL（世界坐标静态场景分件）合并构建。</summary>
    public static ObstacleHeightMap FromStl(IEnumerable<string> paths, IEnumerable<Vec3> rackSlots)
    {
        var heights = new Dictionary<long, float>();
        var ceilings = new Dictionary<long, float>();
        foreach (var path in paths)
        {
            AddStl(path, IsOverhead(path) ? ceilings : heights, IsOverhead(path));
        }

        // 剔除货架区域
        foreach (var slot in rackSlots)
        {
            var reach = RackClearRadius + CellMillimeters;
            var gx0 = (int)Math.Floor((slot.X - reach) / CellMillimeters);
            var gx1 = (int)Math.Floor((slot.X + reach) / CellMillimeters);
            var gy0 = (int)Math.Floor((slot.Y - reach) / CellMillimeters);
            var gy1 = (int)Math.Floor((slot.Y + reach) / CellMillimeters);
            for (var gx = gx0; gx <= gx1; gx++)
            {
                for (var gy = gy0; gy <= gy1; gy++)
                {
                    var centerX = (gx + 0.5) * CellMillimeters;
                    var centerY = (gy + 0.5) * CellMillimeters;
                    if (Math.Sqrt((centerX - slot.X) * (centerX - slot.X) + (centerY - slot.Y) * (centerY - slot.Y)) <= RackClearRadius)
                    {
                        heights.Remove(KeyOf(gx, gy));
                    }
                }
            }
        }

        return new ObstacleHeightMap(heights, ceilings);
    }

    /// <summary>该分件是否为悬空设备（按文件名判断）。</summary>
    private static bool IsOverhead(string path)
    {
        var file = Path.GetFileName(path);
        return file.Contains(OverheadKeyword, StringComparison.OrdinalIgnoreCase)
               || file.Contains(CameraOverheadKeyword, StringComparison.OrdinalIgnoreCase)
               || file.Contains(SparkStandOverheadKeyword, StringComparison.OrdinalIgnoreCase)
               || file.Contains(SparkHeadOverheadKeyword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>把一个 STL 的全部三角形记入高度图（保守处理：三角形 XY 包围盒覆盖到的所有格都记入该三角形的最高点；
    /// <paramref name="lowest"/> 为 true 时（悬空设备）改为记录最低点，即其在该格的底面）。</summary>
    private static void AddStl(string path, Dictionary<long, float> heights, bool lowest)
    {
        var cell = CellMillimeters;
        var bytes = File.ReadAllBytes(path);
        var triangleCount = BitConverter.ToInt32(bytes, 80);
        if (bytes.Length < 84 + triangleCount * 50)
        {
            throw new InvalidDataException($"STL 长度与三角形数不符：{path}");
        }

        for (var i = 0; i < triangleCount; i++)
        {
            var o = 84 + i * 50 + 12;
            var ax = BitConverter.ToSingle(bytes, o);
            var ay = BitConverter.ToSingle(bytes, o + 4);
            var az = BitConverter.ToSingle(bytes, o + 8);
            var bx = BitConverter.ToSingle(bytes, o + 12);
            var by = BitConverter.ToSingle(bytes, o + 16);
            var bz = BitConverter.ToSingle(bytes, o + 20);
            var cx = BitConverter.ToSingle(bytes, o + 24);
            var cy = BitConverter.ToSingle(bytes, o + 28);
            var cz = BitConverter.ToSingle(bytes, o + 32);
            var zMin = Math.Min(az, Math.Min(bz, cz));
            var zMax = Math.Max(az, Math.Max(bz, cz));
            if (zMax < MinObstacleHeight)
            {
                continue;
            }

            var level = lowest ? zMin : zMax;
            var x0 = (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx)) / cell);
            var x1 = (int)Math.Floor(Math.Max(ax, Math.Max(bx, cx)) / cell);
            var y0 = (int)Math.Floor(Math.Min(ay, Math.Min(by, cy)) / cell);
            var y1 = (int)Math.Floor(Math.Max(ay, Math.Max(by, cy)) / cell);
            for (var gx = x0; gx <= x1; gx++)
            {
                for (var gy = y0; gy <= y1; gy++)
                {
                    var key = KeyOf(gx, gy);
                    if (!heights.TryGetValue(key, out var h) || (lowest ? level < h : level > h))
                    {
                        heights[key] = level;
                    }
                }
            }
        }
    }

    private static long KeyOf(int gx, int gy) => ((long)gx << 32) | (uint)gy;
}

/// <summary>碰撞检测环境：场景静态障碍高度图（null = 无障碍数据，不做检测）+ 货架内需避让的样品中心（世界坐标）。</summary>
public sealed record CollisionContext(ObstacleHeightMap? Map, IReadOnlyList<Vec3> NeighborSamples);

/// <summary>
/// 机器人碰撞模型：大臂/小臂/腕部按"沿轴线的采样点 + 等效半径"的胶囊链近似，夹持的样品按竖直圆柱近似；
/// 障碍为场景高度图（实心柱 + 悬空设备底面）与货架内样品（竖直圆柱）。全部为保守的简化模型，用于三维演示中的路径筛选。
/// </summary>
public static class RobotCollision
{
    /// <summary>大臂等效半径（mm）。</summary>
    public const double UpperArmRadius = 85.0;

    /// <summary>小臂等效半径（mm）。</summary>
    public const double ForearmRadius = 75.0;

    /// <summary>腕壳后端（J4 回转的管状腕壳后端面中心，零位机器人坐标系）；随 J1–J4 运动。</summary>
    private static readonly Vec3 WristShellRearHome = new(289, 0, 889);

    /// <summary>腕壳（腕心后方 160mm 的管状壳体）等效半径（mm）：壳体截面半径 58–72，取偏松的 60。</summary>
    public const double WristShellRadius = 60.0;

    /// <summary>腕部/夹爪本体等效半径（mm）。</summary>
    public const double WristRadius = 45.0;

    /// <summary>夹指尖端等效半径（mm）：夹指沿厚度方向仅 ±4mm，粗略按细杆处理以免误判贴近的上下层样品。</summary>
    public const double FingerRadius = 10.0;

    /// <summary>工具点起视为夹指段的长度（mm）。</summary>
    public const double FingerLength = 60.0;

    /// <summary>样品半径（mm）：库位模型约 65mm 见方、层距 72.7mm，按 34mm 计恰好不与上下层样品相交。</summary>
    public const double SampleRadius = 34.0;

    private const double PointSpacing = 50.0;

    /// <summary>零位肩点（J2 轴心）、肘点（J3 轴心）、腕心。</summary>
    private static readonly Vec3 ShoulderHome = new(0, 0, 400);

    private static readonly Vec3 ElbowHome = new(20, 0, 880);

    private static readonly Vec3 WristHome = RobotKinematics.WristCenterHome;

    /// <summary>单个姿态是否与障碍相交。</summary>
    public static bool Collides(IReadOnlyList<double> angles, RobotBasePlacement placement, CollisionContext? context, bool carrying)
    {
        if (context is null || (context.Map is null && context.NeighborSamples.Count == 0))
        {
            return false;
        }

        var shoulder = placement.ToWorld(RobotKinematics.TransformPoint(angles, ShoulderHome, 0, 0));
        var elbow = placement.ToWorld(RobotKinematics.TransformPoint(angles, ElbowHome, 0, 1));
        var wrist = placement.ToWorld(RobotKinematics.TransformPoint(angles, WristHome, 0, 2));
        var shellRear = placement.ToWorld(RobotKinematics.TransformPoint(angles, WristShellRearHome, 0, 3));
        var tool = placement.ToWorld(RobotKinematics.Forward(angles).Position);

        return SegmentHits(shoulder, elbow, UpperArmRadius, context)
               || SegmentHits(elbow, wrist, ForearmRadius, context)
               || SegmentHits(shellRear, wrist, WristShellRadius, context)
               || SegmentHits(wrist, tool, WristRadius, context, thinNearEnd: true, tool)
               || (carrying && SampleHits(tool, context));
    }

    /// <summary>两姿态间按运动引擎同样的缓入缓出插值采样，是否有任一采样姿态与障碍相交。</summary>
    public static bool PathCollides(IReadOnlyList<double> from, IReadOnlyList<double> to, RobotBasePlacement placement,
        CollisionContext? context, bool carrying)
    {
        if (context is null)
        {
            return false;
        }

        var maxDelta = 0.0;
        for (var i = 0; i < 6; i++)
        {
            maxDelta = Math.Max(maxDelta, Math.Abs(to[i] - from[i]));
        }

        var samples = Math.Max(12, Math.Min(160, (int)Math.Ceiling(maxDelta / 2.5)));
        for (var k = 0; k <= samples; k++)
        {
            var t = (double)k / samples;
            var eased = t * t * (3 - 2 * t);
            var q = new double[6];
            for (var i = 0; i < 6; i++)
            {
                q[i] = from[i] + (to[i] - from[i]) * eased;
            }

            if (Collides(q, placement, context, carrying))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SegmentHits(Vec3 a, Vec3 b, double radius, CollisionContext context, bool thinNearEnd = false, Vec3? tool = null)
    {
        var length = (b - a).Length;
        var count = Math.Max(1, (int)Math.Ceiling(length / PointSpacing));
        for (var k = 0; k <= count; k++)
        {
            var p = a + (b - a) * ((double)k / count);
            var r = radius;
            if (thinNearEnd && tool is not null && (p - tool.Value).Length < FingerLength)
            {
                r = FingerRadius;
            }

            if (PointHits(p, r, context))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>点到样品圆柱（半径与半高均为 SampleRadius）表面的距离：径向、竖向超出圆柱的部分求模（在圆柱表面上为 0）。</summary>
    private static double CylinderDistance(Vec3 p, Vec3 slot, double radius, double halfHeight)
    {
        var radial = Math.Sqrt((p.X - slot.X) * (p.X - slot.X) + (p.Y - slot.Y) * (p.Y - slot.Y));
        var radialExcess = Math.Max(radial - radius, 0.0);
        var verticalExcess = Math.Max(Math.Abs(p.Z - slot.Z) - halfHeight, 0.0);
        return Math.Sqrt(radialExcess * radialExcess + verticalExcess * verticalExcess);
    }

    private static bool PointHits(Vec3 p, double radius, CollisionContext context)
    {
        // 实心柱：部件底部低于障碍顶；悬空设备：部件顶部高于其底面
        if (context.Map is not null
            && (p.Z - radius < context.Map.Height(p.X, p.Y) || p.Z + radius > context.Map.Ceiling(p.X, p.Y)))
        {
            return true;
        }

        foreach (var slot in context.NeighborSamples)
        {
            if (CylinderDistance(p, slot, SampleRadius, SampleRadius) < radius)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 夹持的样品（中心在工具点，同样按竖直圆柱近似）与任一邻近样品相交。
    /// 层叠式货架上下层样品间隙仅数毫米，按球体近似会误判与正上/正下层样品相交，故两圆柱分别取半径与半高。
    /// </summary>
    private static bool SampleHits(Vec3 tool, CollisionContext context)
    {
        if (context.Map is not null
            && (tool.Z - SampleRadius < context.Map.Height(tool.X, tool.Y)
                || tool.Z + SampleRadius > context.Map.Ceiling(tool.X, tool.Y)))
        {
            return true;
        }

        foreach (var slot in context.NeighborSamples)
        {
            if (CylinderDistance(tool, slot, 2 * SampleRadius, 2 * SampleRadius) <= 0.0)
            {
                return true;
            }
        }

        return false;
    }
}
