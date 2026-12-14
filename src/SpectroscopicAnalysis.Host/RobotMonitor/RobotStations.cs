namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>
/// 虚拟工位定义：场景标记坐标（装配位姿世界系 mm）+ 对应关节姿态组。
/// 姿态由 <see cref="RobotKinematics.SolveReach"/> 按标记坐标精确反解（误差 < 0.001mm），
/// Work 落在标记点、Transit 悬停在标记正上方 140mm。
/// </summary>
/// <param name="Name">工位名（按钮文案）。</param>
/// <param name="Transit">接近姿态：法兰悬停在标记正上方 140mm（过渡/完成停留位）。</param>
/// <param name="Work">工作姿态：法兰落到标记（抓取/放置/压下语义）。</param>
/// <param name="DwellSeconds">工作位驻留时长（作业语义的停顿）。</param>
/// <param name="MarkerX">标记 X（mm）。</param>
/// <param name="MarkerY">标记 Y（mm）。</param>
/// <param name="MarkerZ">标记 Z（mm，法兰对位点高度）。</param>
/// <param name="Pre">预接近姿态（可选）：货位类点位水平插入路径起点（货位外侧），避免关节插值直穿货架。</param>
public sealed record StationPoint(
    string Name,
    RobotPose Transit,
    RobotPose Work,
    double DwellSeconds,
    double MarkerX,
    double MarkerY,
    double MarkerZ,
    RobotPose? Pre = null);

/// <summary>
/// 机器人虚拟工位库：按钮名 → 场景坐标 + 姿态组。
/// 布局围绕机器人（面向 +X）按方位角展开：抓取位 / SCT放置位 / 光谱仪位 / 归档位 / 铣削位；
/// 半径与高度按臂展 FK 可达域取值（570-640mm，300-560mm）。
/// 工作/接近姿态在静态初始化时由标记坐标经 IK 精确解算（seed 取 fk_tool 网格搜索的历史近似值，
/// 用于锁定肘部构型分支），保证法兰盘精确落在标记上（<see cref="RobotKinematics"/>）。
/// </summary>
public static class RobotStations
{
    /// <summary>演示动作角速度上限（度/秒）：单段运动时长 = 最大关节差 / 速度，再夹取 [0.8, 2.5] 秒。</summary>
    public const double DegreesPerSecond = 45.0;
    public const double MinMoveSeconds = 0.8;
    public const double MaxMoveSeconds = 2.5;

    /// <summary>接近位悬停高度（抓取点正上方，mm；串联链可达域限制下取 90，仍高于 U 形挡块 63mm）。</summary>
    public const double TransitHoverHeight = 90.0;

    /// <summary>点位定义（顺序即界面按钮顺序）。姿态解算失败的工位抛异常（布局改动必须重新确认可达性，不允许静默错位）。</summary>
    public static readonly IReadOnlyList<StationPoint> Points = BuildPoints();

    /// <summary>按名称取工位（未登记返回 false，调用方记录日志忽略）。</summary>
    public static bool TryGet(string name, out StationPoint point)
    {
        foreach (var p in Points)
        {
            if (string.Equals(p.Name, name, StringComparison.Ordinal))
            {
                point = p;
                return true;
            }
        }

        point = Points[0];
        return false;
    }

    /// <summary>按关节角差计算单段运动时长（秒，夹取到 [MinMoveSeconds, MaxMoveSeconds]）。</summary>
    public static double MoveDuration(in RobotPose from, in RobotPose to)
    {
        var seconds = from.MaxDelta(to) / DegreesPerSecond;
        return Math.Clamp(seconds, MinMoveSeconds, MaxMoveSeconds);
    }

    /// <summary>
    /// 构建工位定义：Work = IK(标记)，Transit = IK(标记上方 140mm)。
    /// seed 取腕部弯曲构型（锁定肘部构型分支，避免反解翻转臂型导致路径突变）；
    /// 全部工位（含基础工位与货位）都给 J4/J6 装饰角，腕部三轴在串联链下汇聚于法兰附近，
    /// 装饰角由其余四轴迭代补偿——所有关节都参与姿态变换且落点精确。
    /// </summary>
    private static IReadOnlyList<StationPoint> BuildPoints()
    {
        // 腕部装饰角：J4 腕回转、J6 法兰旋转（视觉姿态），落点由 IK 补偿保证
        const double wristJ4 = 15.0;
        const double wristJ6 = 30.0;

        // 标记坐标为布局真值；seed 为腕部弯曲构型初值（仅作 IK 迭代起点）
        (string Name, double Mx, double My, double Mz, double Dwell)[] defs =
        [
            ("原点", 0.0, 0.0, 0.0, 0.0),
            ("抓取位", 489, -327, 320, 0.8),
            ("铣削位", 432, 369, 430, 1.0),
            ("光谱仪位", 552, 92, 500, 1.2),
            ("SCT放置位", 621, -128, 560, 1.2),
            ("归档位", 547, 249, 301, 0.8),
        ];

        var points = new List<StationPoint>(defs.Length + 50);
        foreach (var (name, mx, my, mz, dwell) in defs)
        {
            // 原点无作业语义（BuildStationGesture 以零标记判定），直接用机械零位
            if (mx == 0 && my == 0 && mz == 0)
            {
                points.Add(new StationPoint(name, RobotPose.Home, RobotPose.Home, dwell, mx, my, mz));
                continue;
            }

            points.Add(SolveStation(name, mx, my, mz, dwell, wristJ4, wristJ6));
        }

        // 货架货位点（货架 1 A01–E05 / 货架 2 P01–P25，坐标见 RackLayout）：
        // 抓取语义同工位，另解算预接近姿态（货位外侧水平插入路径起点，避免穿模）
        foreach (var slot in RackLayout.Slots())
        {
            points.Add(SolveStation(slot.Name, slot.X, slot.Y, slot.Z, 0.8, wristJ4, wristJ6,
                preX: slot.PreX, preY: slot.PreY, preZ: slot.PreZ));
        }

        return points;
    }

    /// <summary>解算单个点位的工作/接近（/预接近）姿态：标记真值 → IK 精确反解，不可达即抛异常拒绝静默错位。
    /// 腕部装饰角按 (15,30)→(8,20)→(0,0) 降级尝试——个别点位（如 y=0 附近低层）在满装饰角下不可达，
    /// 此时以零装饰角保证到点精度优先（该点腕部 J4/J6 不参与变换）。</summary>
    private static StationPoint SolveStation(string name, double mx, double my, double mz, double dwell,
        double wristJ4, double wristJ6, double? preX = null, double? preY = null, double? preZ = null)
    {
        // 各姿态独立用通用种子解算（链式用上一姿态作 seed 会锁死坏分支导致不收敛）
        foreach (var (j4, j6) in new[] { (wristJ4, wristJ6), (8.0, 20.0), (0.0, 0.0) })
        {
            var seed = new RobotPose(0, 35, 20, j4, 75, j6);
            var work = RobotKinematics.SolveReach(mx, my, mz, seed, j4: j4, j6: j6);
            if (work is null)
            {
                continue;
            }

            var transit = RobotKinematics.SolveReach(mx, my, mz + TransitHoverHeight, seed, j4: j4, j6: j6);
            if (transit is null)
            {
                continue;
            }

            var workOk = work.Value;
            var transitOk = transit.Value;
            RobotPose? pre = null;
            if (preX.HasValue)
            {
                var p = RobotKinematics.SolveReach(preX.Value, preY!.Value, preZ!.Value, seed, j4: j4, j6: j6);
                if (p is null)
                {
                    continue;
                }

                pre = p.Value;
            }

            return new StationPoint(name, transitOk, workOk, dwell, mx, my, mz, pre);
        }

        throw new InvalidOperationException($"点位「{name}」姿态反解失败：({mx:F0},{my:F0},{mz:F0}) 超出可达域");
    }
}
