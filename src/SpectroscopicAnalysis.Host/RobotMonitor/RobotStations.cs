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
/// 布局收拢在机器人正前方中线（|y|≈0，半径 480-620mm，高度 300-560mm），
/// 底座 J1 被限幅在 ±5° 内近固定（<see cref="RobotKinematics.J1LimitDeg"/>），
/// 侧向/高低差异由大臂/小臂姿态协助补偿；限幅外点位自动丢弃（<see cref="FailedPoints"/>）。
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

    /// <summary>构建时被丢弃的点位名（含原因，供启动日志输出）。
    /// 必须最先声明：静态初始化按声明序执行，BuildPoints（Points 初始化）会写入本列表。</summary>
    private static readonly List<string> _failedPoints = [];

    /// <summary>点位定义（顺序即界面按钮顺序）。限幅/可达域外的点位解算失败自动丢弃（记入
    /// <see cref="FailedPoints"/>，不阻断启动）；布局改动导致大量丢弃时才需要人工确认。</summary>
    public static readonly IReadOnlyList<StationPoint> Points = BuildPoints();

    /// <summary>构建时被丢弃的点位名（含原因，供启动日志输出）。</summary>
    public static IReadOnlyList<string> FailedPoints { get; } = _failedPoints;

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
        // 腕部装饰角暂撤：±5° 底座限幅下装饰角的侧向分量需 J1 超限补偿（0,0 才可解），
        // 主视觉姿态由 J2/J3/J5 承担；恢复装饰角需同步放宽 J1LimitDeg
        const double wristJ4 = 0.0;
        const double wristJ6 = 0.0;

        // 标记坐标为布局真值；seed 为腕部弯曲构型初值（仅作 IK 迭代起点）。
        // 全部收拢在正前方中线（|y|≈0、半径 480-620，底座 J1 限幅 ±5° 近固定，见 RobotKinematics.J1LimitDeg）：
        // 侧向超出 ±5° 可达域（≈46mm）的点位解算失败自动丢弃（FailedPoints）。
        (string Name, double Mx, double My, double Mz, double Dwell)[] defs =
        [
            ("原点", 0.0, 0.0, 0.0, 0.0),
            ("抓取位", 490, 0, 320, 0.8),
            ("铣削位", 560, 0, 430, 1.0),
            ("光谱仪位", 615, 0, 500, 1.2),
            ("SCT放置位", 600, 0, 560, 1.2),
            ("归档位", 510, 0, 301, 0.8),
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

            if (SolveStation(name, mx, my, mz, dwell, wristJ4, wristJ6) is not { } st)
            {
                _failedPoints.Add($"{name}（工位 ({mx:F0},{my:F0},{mz:F0}) 超出底座限幅可达域）");
                continue;
            }

            points.Add(st);
        }

        // 货架货位点（货架 1 A01–E05 / 货架 2 P01–P25，坐标见 RackLayout）：
        // 抓取语义同工位，另解算预接近姿态（货位外侧水平插入路径起点，避免穿模）
        foreach (var slot in RackLayout.Slots())
        {
            if (SolveStation(slot.Name, slot.X, slot.Y, slot.Z, 0.8, wristJ4, wristJ6,
                    preX: slot.PreX, preY: slot.PreY, preZ: slot.PreZ) is not { } slotPoint)
            {
                _failedPoints.Add($"{slot.Name}（货位 ({slot.X:F0},{slot.Y:F0},{slot.Z:F0}) 超出底座限幅可达域）");
                continue;
            }

            points.Add(slotPoint);
        }

        return points;
    }

    /// <summary>解算单个点位的工作/接近（/预接近）姿态：标记真值 → IK 精确反解，失败返回 null（调用方丢弃并记录）。
    /// 多模板 seed 全部求解并按构型代价择优（拒绝大臂甩背/翻越头顶等坏分支）；Transit/Pre 以 Work 已解
    /// 分支为锚点（与锚点关节距离计入代价），同一作业 gesture 内保持分支连续，段间不绕圈。</summary>
    private static StationPoint? SolveStation(string name, double mx, double my, double mz, double dwell,
        double wristJ4, double wristJ6, double? preX = null, double? preY = null, double? preZ = null)
    {
        // 构型硬约束：超出即视为坏分支（合法解但视觉叠折穿模），按不可达丢弃
        static bool IsBadBranch(in RobotPose p) =>
            p.J2 < -25 || p.J2 > 125 ||          // 大臂甩背 / 翻越头顶
            Math.Abs(p.J3) > 160 ||              // 肘部多圈
            p.J5 < -55 || p.J5 > 115;            // 腕翻转

        // 构型合理度代价：偏离自然弯曲构型越远越大（软惩罚，同分支内择优），叠加与锚点的关节距离
        static double BranchCost(in RobotPose p, in RobotPose anchor)
        {
            var cost =
                3.0 * SquaredClamp(-p.J2 - 20)      // J2 低于 -20（大臂朝后甩）重罚
                + 3.0 * SquaredClamp(p.J2 - 120)    // J2 高于 120（大臂翻越头顶）重罚
                + SquaredClamp(Math.Abs(p.J3) - 150)
                + 2.0 * SquaredClamp(-p.J5 - 50)    // J5 低于 -50（腕翻转）罚
                + 0.001 * (p.J2 * p.J2 + p.J3 * p.J3 + p.J5 * p.J5);
            if (anchor != default)
            {
                var d = anchor.MaxDelta(p);
                cost += 0.01 * d * d;              // 同一 gesture 内保持分支连续
            }

            return cost;
        }

        static double SquaredClamp(double excess) => Math.Max(0, excess) * Math.Max(0, excess);

        RobotPose? SolvePose(double px, double py, double pz, in RobotPose anchor)
        {
            // 链式 seed：优先沿用 Work 已解分支（附近姿态同构型，段间不绕圈）
            RobotPose[] seeds = anchor == default
                ? [new(0, 35, 20, 0, 75, 0), new(0, 60, -30, 0, 60, 0), new(0, 100, -60, 0, 50, 0), new(0, 80, -60, 0, 90, 0)]
                : [anchor, new(0, 35, 20, 0, 75, 0), new(0, 100, -60, 0, 50, 0), new(0, 80, -60, 0, 90, 0)];
            RobotPose? best = null;
            var bestCost = double.MaxValue;
            foreach (var seed in seeds)
            {
                var p = RobotKinematics.SolveReach(px, py, pz, seed, j4: wristJ4, j6: wristJ6);
                if (p is null || IsBadBranch(p.Value))
                {
                    continue;   // 坏分支按不可达丢弃，不参与择优
                }

                var cost = BranchCost(p.Value, anchor);
                if (cost < bestCost)
                {
                    bestCost = cost;
                    best = p.Value;
                }
            }

            return best;
        }

        if (SolvePose(mx, my, mz, default) is not { } work)
        {
            return null;
        }

        if (SolvePose(mx, my, mz + TransitHoverHeight, work) is not { } transit)
        {
            return null;
        }

        RobotPose? pre = null;
        if (preX.HasValue && SolvePose(preX.Value, preY!.Value, preZ!.Value, work) is { } preSolved)
        {
            pre = preSolved;
        }

        return new StationPoint(name, transit, work, dwell, mx, my, mz, pre);
    }
}
