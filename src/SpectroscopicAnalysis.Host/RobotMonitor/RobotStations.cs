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
/// 布局收拢在机器人正前方小扇形（|y|≤45，半径 480-620mm，高度 300-560mm），
/// 底座 J1 被限幅在 ±15° 内近固定，方位/高低差异由大臂/小臂/腕部姿态协助补偿（<see cref="RobotKinematics.J1LimitDeg"/>）。
/// 工作/接近姿态在静态初始化时由标记坐标经 IK 精确解算（seed 取腕部弯曲构型，
/// 锁定肘部构型分支），保证法兰盘精确落在标记上（<see cref="RobotKinematics"/>）。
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

        // 标记坐标为布局真值；seed 为腕部弯曲构型初值（仅作 IK 迭代起点）。
        // 全部收拢在正前方小扇形（|y|≤45、半径 480-620，底座 J1 限幅 ±15°，见 RobotKinematics.J1LimitDeg）：
        // 方位差异由大臂/小臂/腕部姿态协助补偿，底座近固定。
        (string Name, double Mx, double My, double Mz, double Dwell)[] defs =
        [
            ("原点", 0.0, 0.0, 0.0, 0.0),
            ("抓取位", 490, -45, 320, 0.8),
            ("铣削位", 560, 45, 430, 1.0),
            ("光谱仪位", 615, -30, 500, 1.2),
            ("SCT放置位", 600, 45, 560, 1.2),
            ("归档位", 510, 20, 301, 0.8),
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
    /// 各姿态独立按 (15,30)→(8,20)→(0,0) 装饰角降级尝试（个别角落姿态满装饰角会把 J1 顶到限幅边界不收敛）；
    /// 不同姿态装饰角不同时，段间插值对 J4/J6 平滑过渡，无跳变。</summary>
    private static StationPoint SolveStation(string name, double mx, double my, double mz, double dwell,
        double wristJ4, double wristJ6, double? preX = null, double? preY = null, double? preZ = null)
    {
        RobotPose? SolvePose(double px, double py, double pz)
        {
            foreach (var (j4, j6) in new[] { (wristJ4, wristJ6), (8.0, 20.0), (0.0, 0.0) })
            {
                var seed = new RobotPose(0, 35, 20, j4, 75, j6);
                var p = RobotKinematics.SolveReach(px, py, pz, seed, j4: j4, j6: j6);
                if (p is not null)
                {
                    return p.Value;
                }
            }

            return null;
        }

        var work = SolvePose(mx, my, mz)
            ?? throw new InvalidOperationException($"点位「{name}」工作姿态反解失败：({mx:F0},{my:F0},{mz:F0}) 超出可达域");
        var transit = SolvePose(mx, my, mz + TransitHoverHeight)
            ?? throw new InvalidOperationException($"点位「{name}」接近姿态反解失败：({mx:F0},{my:F0},{mz + TransitHoverHeight:F0}) 超出可达域");
        RobotPose? pre = null;
        if (preX.HasValue)
        {
            pre = SolvePose(preX.Value, preY!.Value, preZ!.Value)
                ?? throw new InvalidOperationException($"点位「{name}」预接近姿态反解失败：({preX.Value:F0},{preY.Value:F0}) 超出可达域");
        }

        return new StationPoint(name, transit, work, dwell, mx, my, mz, pre);
    }
}
