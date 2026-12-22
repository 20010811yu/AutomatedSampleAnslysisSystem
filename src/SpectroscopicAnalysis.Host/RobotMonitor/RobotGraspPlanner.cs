namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>运动段到位时对样品的处置（三维演示状态，不改样品档案）。</summary>
public enum SampleAction
{
    /// <summary>无。</summary>
    None,

    /// <summary>到位后样品脱离货架、随夹爪运动。</summary>
    Attach,

    /// <summary>到位后样品回到货架库位。</summary>
    Detach,
}

/// <summary>一段抓取运动：目标关节角（度）+ 目标名 + 可选到位文案 + 到位时对样品的处置。</summary>
public sealed record GraspStep(double[] Angles, string Name, string? ArrivalText, SampleAction Action);

/// <summary>一次取出/放回的完整运动序列。</summary>
public sealed record GraspSequence(IReadOnlyList<GraspStep> Steps, Vec3 ApproachWorld);

/// <summary>
/// 货架库位抓取规划。
/// 抓取姿态：工具点对准库位中心（样品中心），夹爪水平朝库位进给（工具 +X = 进给方向），两指开合面保持水平、指面朝上（工具 +Z = 世界竖直向上）。
/// 进给方向正对货架开口：货架A、手动进料位 M01 与进料带待夹取位 CA/CB 取世界 +X，货架B 取世界 −Y；该方向无碰撞/不可达时才尝试其他方向。
/// 取出序列（货架为层叠式，上下层间隙仅数毫米，不能竖直拔出）：
///   进场 → 预抓取位（进给反方向 <see cref="StandOffMillimeters"/>）→ 推进到抓取位 → 夹住 → 沿进给反方向抽出货架 → 抬升 <see cref="LiftHeight"/>。
/// 放回序列为其逆过程。
/// 碰撞避让：对每组候选姿态的全部运动段做插值路径碰撞检测，在多组逆解、多个进给方向与多种进场方式之间选出第一条无碰撞序列。
/// </summary>
public static class RobotGraspPlanner
{
    /// <summary>预抓取位到库位中心的退距候选（mm，自远到近依次尝试）</summary>
    public static readonly double[] StandOffDistances = [150.0, 100.0, 75.0, 50.0];

    /// <summary>默认退距（mm，即 <see cref="StandOffDistances"/> 的首选值）</summary>
    public const double StandOffMillimeters = 150.0;

    /// <summary>抽出货架后的抬升高度候选（mm，自小到大依次尝试）：贴近机器人基座的库位在最小高度上腕心会落入臂无法折回的区域，改用更高的抬升位。</summary>
    public static readonly double[] LiftHeights = [150.0, 300.0, 450.0];

    /// <summary>默认抬升高度（mm，即 <see cref="LiftHeights"/> 的首选值）。</summary>
    public const double LiftHeight = 150.0;

    /// <summary>经高位进场时工具点的高度（mm，世界坐标）。</summary>
    public const double TransitHeight = 900.0;

    /// <summary>推进/抽出/抬升等贴近样品的直线运动途经点间距（mm）</summary>
    public const double CartesianStep = 50.0;

    /// <summary>竖直下降时途经点间距（mm）：足够密使关节插值贴近空间直线，又不至于把运动切得过碎。</summary>
    public const double DescentStep = 150.0;

    /// <summary>目标贴近基座时，下降点相对目标沿进给反方向或两侧平移的距离候选（mm，自小到大）</summary>
    public static readonly double[] LeadInDistances = [150.0, 300.0, 450.0];

    /// <summary>一组抓取姿态：预抓取/抓取位关节角（度）与所选进给方向（世界坐标）。</summary>
    public sealed record GraspPlan(double[] PreGrasp, double[] Grasp, Vec3 ApproachWorld);

    /// <summary>货架A、手动进料位 M01 与进料带待夹取位 CA/CB 的候选进给方向（世界坐标水平单位向量，优先级从高到低）：正对货架开口取 +X，无碰撞/不可达时再尝试其他方向。</summary>
    private static readonly Vec3[] ApproachesA =
    [
        new(1, 0, 0), new(0, -1, 0), new(-1, 0, 0), new(0, 1, 0),
    ];

    /// <summary>货架B 的候选进给方向（世界坐标水平单位向量，优先级从高到低）：正对货架开口取 −Y，无碰撞/不可达时再尝试其他方向。</summary>
    private static readonly Vec3[] ApproachesB =
    [
        new(0, -1, 0), new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0),
    ];

    /// <summary>按库位号取候选进给方向：B 开头为货架B，其余（货架A、手动进料位 M01、进料带待夹取位 CA/CB）正对 +X。</summary>
    private static Vec3[] ApproachesFor(string positionCode) =>
        positionCode.StartsWith("B", StringComparison.Ordinal) ? ApproachesB : ApproachesA;

    private static readonly Vec3 Up = new(0, 0, 1);

    /// <summary>
    /// 仅求姿态（不做碰撞检测）：货架的正对方向（<see cref="ApproachesFor"/> 的首选）两段位姿均可达且落在轴限幅内时即采用
    /// （逆解取预抓取位相对当前姿态行程最小的一支）；否则依次尝试后续方向，取行程最小的一组；全部不可达返回 null。
    /// 与 <see cref="PlanPick"/> / <see cref="PlanReturn"/> 的演示序列一致（正对方向优先）。
    /// </summary>
    public static GraspPlan? Plan(Vec3 slotWorld, string positionCode, RobotBasePlacement placement, IReadOnlyList<double>? current)
    {
        GraspPlan? best = null;
        var bestTravel = double.MaxValue;
        var primary = true;

        foreach (var approach in ApproachesFor(positionCode))
        {
            var orientation = ToolOrientationFor(approach, placement);
            var found = false;
            foreach (var pre in Candidates(PreGraspTcp(slotWorld, approach, placement, StandOffMillimeters), orientation, current))
            {
                // 抓取位以预抓取位为参考解，保证两段之间腕部不翻转
                var grasp = RobotKinematics.Inverse(GraspTcp(slotWorld, placement), orientation, pre);
                if (grasp is null)
                {
                    continue;
                }

                found = true;
                if (primary)
                {
                    return new GraspPlan(pre, grasp, approach);
                }

                var travel = MaxTravel(pre, current);
                if (travel < bestTravel)
                {
                    bestTravel = travel;
                    best = new GraspPlan(pre, grasp, approach);
                }

                break;
            }

            if (!found)
            {
                primary = false;
            }
        }

        return best;
    }

    /// <summary>
    /// <summary>
    /// 规划取出序列（到待命位 → 进场 → 夹住 → 抽出 → 抬升 → 回到待命位，样品随夹爪运动）；无碰撞序列不可达时返回 null。
    /// 推进/抽出/抬升均为工具点沿空间直线的运动（细分途经点），避免关节插值的下坠扫到上下层样品。
    /// <paramref name="slots"/>：全部库位中心（货架待命位的方位取整个货架的中心），缺省取 <see cref="RobotSceneAssets.Current"/>。
    /// </summary>
    public static GraspSequence? PlanPick(Vec3 slotWorld, string positionCode, string label, RobotBasePlacement placement,
        IReadOnlyList<double>? current, CollisionContext? context, IReadOnlyDictionary<string, Vec3>? slots = null)
    {
        var standby = RobotStandby.Of(RobotStandby.ForSlot(positionCode), placement, slots);
        var ready = standby.Pose(current, placement, context, carrying: false);
        var head = ready is null ? null : standby.Path(current, ready, placement, context, carrying: false);
        if (ready is null || head is null)
        {
            return null;
        }

        foreach (var core in Cores(slotWorld, positionCode, placement, current, context, pushCarrying: false))
        {
            foreach (var liftHeight in LiftHeights)
            {
                var liftTcp = LiftTcp(slotWorld, core, liftHeight);
                var lift = Line(core.Pull[^1], liftTcp, core.Orientation, placement, context, carrying: true);
                var transit = lift is null ? null : FindTransit(ready, core.Pre, placement, context, carrying: false);
                var back = lift is null || transit is null ? null : standby.Path(lift[^1], ready, placement, context, carrying: true);
                if (lift is null || transit is null || back is null)
                {
                    continue;
                }

                var steps = new List<GraspStep>();
                AddStandby(steps, head, standby, action: $"取出 {label}");
                AddTransit(steps, transit, $"抓取 {label} 进场");
                AddLine(steps, core.Push, $"抓取 {label} 推进", $"抓取 {label} 抓取位", null, SampleAction.Attach);
                AddLine(steps, core.Pull, $"取出 {label}", $"取出 {label}", null, SampleAction.None);
                AddLine(steps, lift, $"取出 {label} 抬升", $"取出 {label} 抬升", null, SampleAction.None);
                AddStandby(steps, back, standby, $"已取出：{label}");
                return new GraspSequence(steps, core.Approach);
            }
        }

        return null;
    }

    /// <summary>规划放回序列（持样到待命位 → 抬升位 → 预放置位 → 推入 → 松开 → 退出 → 抬升 → 回到待命位）；无碰撞序列不可达时返回 null。</summary>
    public static GraspSequence? PlanReturn(Vec3 slotWorld, string positionCode, string label, RobotBasePlacement placement,
        IReadOnlyList<double>? current, CollisionContext? context, IReadOnlyDictionary<string, Vec3>? slots = null)
    {
        var standby = RobotStandby.Of(RobotStandby.ForSlot(positionCode), placement, slots);
        var ready = standby.Pose(current, placement, context, carrying: true);
        var head = ready is null ? null : standby.Path(current, ready, placement, context, carrying: true);
        if (ready is null || head is null)
        {
            return null;
        }

        foreach (var core in Cores(slotWorld, positionCode, placement, current, context, pushCarrying: true))
        {
            foreach (var liftHeight in LiftHeights)
            {
                // 自预放置位出发求抬升直线，放回时逆向经过（同一组途经点）
                var up = Line(core.Pre, LiftTcp(slotWorld, core, liftHeight), core.Orientation, placement, context, carrying: true);
                var transit = up is null ? null : FindTransit(ready, up[^1], placement, context, carrying: true);
                // 放回后空爪沿取出时的抬升直线升回抬升位（低位直接回待命位会扫到货架结构），再回待命位
                var back = up is null || transit is null ? null : standby.Path(up[^1], ready, placement, context, carrying: false);
                if (up is null || transit is null || back is null)
                {
                    continue;
                }

                return BuildReturn(label, head, transit, up, core, standby, back);
            }
        }

        return null;
    }

    /// <summary>一组可用的抓取核心运动：进给方向、预抓取位及其到抓取位的推进 / 抽出直线（各自全程无碰撞）。</summary>
    private sealed record GraspCore(Vec3 Approach, Mat3 Orientation, double[] Pre, Vec3 PreTcp, List<double[]> Push, List<double[]> Pull);

    /// <summary>
    /// 枚举抓取核心运动：进给方向（按货架排序，见 <see cref="ApproachesFor"/>）× 预抓取退距（<see cref="StandOffDistances"/>，自远到近）× 预抓取位逆解分支。
    /// 贴近机器人基座的库位在标准退距上腕心会落入基座/臂身区域而不可达，退距取小才够得着（夹指仍沿库位轴直线进入）。
    /// <paramref name="pushCarrying"/>：推进段是否持样（放回时持样推入）。
    /// </summary>
    private static IEnumerable<GraspCore> Cores(Vec3 slotWorld, string positionCode, RobotBasePlacement placement, IReadOnlyList<double>? current,
        CollisionContext? context, bool pushCarrying)
    {
        foreach (var approach in ApproachesFor(positionCode))
        {
            var orientation = ToolOrientationFor(approach, placement);
            foreach (var standOff in StandOffDistances)
            {
                var preTcp = PreGraspTcp(slotWorld, approach, placement, standOff);
                foreach (var pre in Candidates(preTcp, orientation, current))
                {
                    var push = Line(pre, GraspTcp(slotWorld, placement), orientation, placement, context, carrying: pushCarrying);
                    var pull = push is null ? null : Line(push[^1], preTcp, orientation, placement, context, carrying: !pushCarrying);
                    if (push is null || pull is null)
                    {
                        continue;
                    }

                    yield return new GraspCore(approach, orientation, pre, preTcp, push, pull);
                }
            }
        }
    }

    /// <summary>把一条直线运动的途经姿态记为运动段：途经点用 <paramref name="name"/>，末位用 <paramref name="lastName"/>（可带到达文案与样品处置）。</summary>
    private static void AddLine(List<GraspStep> steps, List<double[]> line, string name, string lastName, string? arrival, SampleAction action)
    {
        for (var i = 0; i + 1 < line.Count; i++)
        {
            steps.Add(new GraspStep(line[i], name, null, SampleAction.None));
        }

        steps.Add(new GraspStep(line[^1], lastName, arrival, action));
    }

    /// <summary>组装放回序列步骤：到待命位 → 进场 → 沿抬升直线逆向下降 → 推入 → 松开 → 退出 → 沿抬升直线升回抬升位 → 回到待命位。</summary>
    private static GraspSequence BuildReturn(string label, IReadOnlyList<double[]> head, IReadOnlyList<double[]> transit, List<double[]> up,
        GraspCore core, RobotStandby standby, IReadOnlyList<double[]> back)
    {
        var steps = new List<GraspStep>();
        AddStandby(steps, head, standby, action: $"放回 {label}");
        AddTransit(steps, transit, $"放回 {label} 进场");
        for (var i = up.Count - 1; i >= 0; i--)
        {
            steps.Add(new GraspStep(up[i], $"放回 {label} 下降", null, SampleAction.None));
        }

        // 抬升直线不含起点：补上末位（预放置位），推入自此开始——否则首段推入自预放置位上方斜向落入，未经碰撞检查
        steps.Add(new GraspStep(core.Pre, $"放回 {label} 下降", null, SampleAction.None));

        AddLine(steps, core.Push, $"放回 {label} 推入", $"放回 {label} 放置位", null, SampleAction.Detach);
        AddLine(steps, core.Pull, $"放回 {label} 退出", $"放回 {label} 退出", null, SampleAction.None);
        AddLine(steps, up, $"放回 {label} 抬升", $"放回 {label} 抬升", null, SampleAction.None);
        AddStandby(steps, back, standby, $"已放回：{label}");
        return new GraspSequence(steps, core.Approach);
    }

    /// <summary>待命位路径记为运动段：段名为「待命位（组名）」，序列首段带动作名（「&lt;动作&gt;：待命位（组名）」，点击后即时可见要去哪个点位）；
    /// 末位在 <paramref name="prefix"/> 非空时带到达文案「&lt;前置&gt;，已回到待命位（组名），等待指令」。</summary>
    internal static void AddStandby(List<GraspStep> steps, IReadOnlyList<double[]> path, RobotStandby standby, string? prefix = null, string? action = null)
    {
        var name = action is null ? $"待命位（{standby.Name}）" : $"{action}：待命位（{standby.Name}）";
        for (var i = 0; i + 1 < path.Count; i++)
        {
            steps.Add(new GraspStep(path[i], name, null, SampleAction.None));
        }

        steps.Add(new GraspStep(path[^1], name, prefix is null ? null : $"{prefix}，已回到待命位（{standby.Name}），等待指令", SampleAction.None));
    }

    /// <summary>进场途经点（末位即预抓取/抬升位）记为无名到达文案的进场段。</summary>
    private static void AddTransit(List<GraspStep> steps, IReadOnlyList<double[]> transit, string name)
    {
        for (var i = 0; i < transit.Count; i++)
        {
            steps.Add(new GraspStep(transit[i], name, null, SampleAction.None));
        }
    }

    /// <summary>
    /// 工具点自 <paramref name="from"/> 位姿沿空间直线到 <paramref name="toTcp"/>（姿态不变）的途经姿态（不含起点、含终点）；
    /// 途经点按 <see cref="CartesianStep"/> 细分、逐点求逆解（以上一点为参考保持同一解支），每段做碰撞检测，任一段碰撞或不可达返回 null。
    /// </summary>
    internal static List<double[]>? Line(double[] from, Vec3 toTcp, Mat3 orientation, RobotBasePlacement placement,
        CollisionContext? context, bool carrying)
    {
        var fromTcp = RobotKinematics.Forward(from).Position;
        var count = Math.Max(1, (int)Math.Ceiling((toTcp - fromTcp).Length / CartesianStep));
        var points = new List<double[]>();
        var previous = from;
        for (var k = 1; k <= count; k++)
        {
            var tcp = fromTcp + (toTcp - fromTcp) * ((double)k / count);
            var q = RobotKinematics.Inverse(tcp, orientation, previous);
            if (q is null || RobotCollision.PathCollides(previous, q, placement, context, carrying))
            {
                return null;
            }

            points.Add(q);
            previous = q;
        }

        return points;
    }

    /// <summary>
    /// 进场路径（返回含终点在内的途经姿态，最后一个元素即 <paramref name="target"/>）。
    /// 关节空间的直线插值并不对应空间直线（两姿态间插值时工具点会向外甩动、下坠），所以进场不能只在关节空间试几个点：
    /// ① 直达（关节插值全程无碰撞）；
    /// ② 否则到目标正上方的 <see cref="TransitHeight"/> 高位（进场起点为待命位：靠近 J1 竖轴的高位收臂点），
    ///    再沿竖直直线细分为一串途经点下降到目标——每一段都做碰撞检测；
    /// ③ 目标贴近机器人基座时（腕心离 J1 竖轴过近，竖直下降会经过臂无法折叠到的区域），改为在水平偏离目标
    ///    <see cref="LeadInDistances"/> 的位置下降，再沿水平直线进入目标；
    /// ④ 仍不行时经"入口点"斜线进入：入口点在目标上方并侧移（见 <see cref="EntryOffsets"/>），先按 ②③ 到入口点，
    ///    再沿空间直线斜向下进入目标——腕心在进入过程中逐渐离开基座竖轴，避开不可达区域。
    /// 都不可行返回 null。
    /// </summary>
    private static IReadOnlyList<double[]>? FindTransit(IReadOnlyList<double>? current, double[] target,
        RobotBasePlacement placement, CollisionContext? context, bool carrying)
    {
        if (current is not { Count: 6 })
        {
            return [target];
        }

        var from = current.ToArray();
        if (!RobotCollision.PathCollides(from, target, placement, context, carrying))
        {
            return [target];
        }

        // 下降点候选：目标正上方 → 沿工具 Y 轴向两侧平移 / 沿进给反方向后退（近 → 远，交替）
        var targetOrientation = RobotKinematics.Forward(target).Orientation;
        var toolX = Horizontal(targetOrientation * new Vec3(1, 0, 0));
        var toolY = Horizontal(targetOrientation * new Vec3(0, 1, 0));
        var offsets = new List<Vec3> { Vec3.Zero };
        foreach (var distance in LeadInDistances)
        {
            offsets.Add(toolY * distance);
            offsets.Add(-(toolY * distance));
            offsets.Add(-(toolX * distance));
        }

        foreach (var offset in offsets)
        {
            if (FindDescend(from, target, offset, placement, context, carrying) is { } path)
            {
                return path;
            }
        }

        // 入口点：目标上方 + 侧移，与目标同一解支且到目标的直线可达无碰撞
        var targetPose = RobotKinematics.Forward(target);
        foreach (var (side, rise) in EntryOffsets)
        {
            var entryTcp = targetPose.Position + toolY * side + Up * rise;
            var entry = RobotKinematics.Inverse(entryTcp, targetOrientation, target);
            if (entry is null)
            {
                continue;
            }

            var tail = Line(entry, targetPose.Position, targetOrientation, placement, context, carrying);
            if (tail is null)
            {
                continue;
            }

            foreach (var offset in offsets)
            {
                if (FindDescend(from, entry, offset, placement, context, carrying) is { } lead)
                {
                    return lead.Concat(tail).ToArray();
                }
            }
        }

        return null;
    }

    /// <summary>入口点相对目标的偏移（机器人坐标系；侧移沿工具 Y 轴取正负两侧，mm）。</summary>
    private static readonly (double Side, double Rise)[] EntryOffsets =
    [
        (0.0, EntryRiseMillimeters), (0.0, 2 * EntryRiseMillimeters),
        (EntrySideMillimeters, EntryRiseMillimeters), (-EntrySideMillimeters, EntryRiseMillimeters),
        (2 * EntrySideMillimeters, 2 * EntryRiseMillimeters), (-2 * EntrySideMillimeters, 2 * EntryRiseMillimeters),
    ];

    /// <summary>入口点相对目标的高度（mm）。</summary>
    private const double EntryRiseMillimeters = 100.0;

    /// <summary>入口点相对目标的侧移（mm）。</summary>
    private const double EntrySideMillimeters = 150.0;

    /// <summary>向量的水平分量。</summary>
    private static Vec3 Horizontal(Vec3 v) => new(v.X, v.Y, 0);

    /// <summary>经高位下降进场（见 <see cref="FindTransit"/> ②③），<paramref name="offset"/> 为下降点相对目标的水平偏移（机器人坐标系；零向量即目标正上方）。</summary>
    private static IReadOnlyList<double[]>? FindDescend(double[] from, double[] target, Vec3 offset,
        RobotBasePlacement placement, CollisionContext? context, bool carrying)
    {
        var targetPose = RobotKinematics.Forward(target);
        var lead = new List<double[]>();      // 下降及之前的途径（不含目标）
        IReadOnlyList<double[]>? tail = [];    // 水平进入目标的途经（含目标）
        var anchor = target;
        var anchorTcp = targetPose.Position;
        if (offset.Length > 1e-6)
        {
            anchorTcp = targetPose.Position + offset;
            anchor = RobotKinematics.Inverse(anchorTcp, targetPose.Orientation, target);
            if (anchor is null)
            {
                return null;
            }

            tail = Line(anchor, targetPose.Position, targetPose.Orientation, placement, context, carrying);
            if (tail is null)
            {
                return null;
            }
        }

        var highTcp = new Vec3(anchorTcp.X, anchorTcp.Y, Math.Max(TransitHeight, anchorTcp.Z));
        var leadPose = RobotKinematics.Forward(anchor);

        // 竖直下降：按空间直线细分，途经点自下而上逐个求逆解（以下一点为参考，保持与下降点同一解支——
        // 腕部两组解之间的关节插值会经过 J5≈0 的奇异位形，夹爪大幅甩动）
        var descent = Math.Max(1, (int)Math.Ceiling((highTcp.Z - anchorTcp.Z) / DescentStep));
        var previous = anchor;
        for (var k = descent - 1; k >= 1; k--)
        {
            var tcp = highTcp + (anchorTcp - highTcp) * ((double)k / descent);
            var q = RobotKinematics.Inverse(tcp, leadPose.Orientation, previous);
            if (q is null)
            {
                return null;
            }

            lead.Insert(0, q);
            previous = q;
        }

        var high = RobotKinematics.Inverse(highTcp, leadPose.Orientation, previous);
        if (high is null)
        {
            return null;
        }

        lead.Insert(0, high);

        // 起点已是本组待命位，直去高位碰撞即不可行
        if (RobotCollision.PathCollides(from, high, placement, context, carrying))
        {
            return null;
        }

        // 逐段复核（含水平进入目标的各段）
        var start = from;
        foreach (var q in lead.Concat(tail!))
        {
            if (RobotCollision.PathCollides(start, q, placement, context, carrying))
            {
                return null;
            }

            start = q;
        }

        lead.AddRange(tail!);
        return lead;
    }


    private static IEnumerable<double[]> Candidates(Vec3 tcp, Mat3 orientation, IReadOnlyList<double>? current) =>
        RobotKinematics.InverseAll(tcp, orientation)
            .OrderBy(q => MaxTravel(q, current))
            .ThenBy(q => q, ArrayComparer.Instance);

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

    internal static Mat3 ToolOrientationFor(Vec3 approach, RobotBasePlacement placement) =>
        // 工具坐标系：X=进给方向，Z=竖直向上，Y=Z×X（右手系）
        placement.ToRobotFrame(RobotStandby.ToolOrientation(approach));

    private static Vec3 GraspTcp(Vec3 slotWorld, RobotBasePlacement placement) => placement.ToRobotFrame(slotWorld);

    private static Vec3 PreGraspTcp(Vec3 slotWorld, Vec3 approach, RobotBasePlacement placement, double standOff) =>
        placement.ToRobotFrame(slotWorld - approach * standOff);

    /// <summary>抬升位工具点（机器人坐标系）：预抓取位竖直上升 <paramref name="height"/>（竖直即工具 Z 轴，抓取姿态下与世界 +Z 一致）。</summary>
    private static Vec3 LiftTcp(Vec3 slotWorld, GraspCore core, double height) =>
        core.PreTcp + core.Orientation * (Up * height);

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
