using SpectroscopicAnalysis.Host.Compatibility;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.Ui;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 机器人三维监控 ViewModel（主控台机器人监控卡子 VM，模式同 LaserMarkingViewModel 嵌套单例）。
/// 只暴露 POCO 状态（关节角数组/动作文案），不持任何 3D/WPF 类型（开发规范 3.3）；渲染在 Robot3DViewport（纯视觉）。
/// 运动规则依据 docs/ABB IRB1200机器人运动规则图解.docx：姿态库见 RobotPoses（均在 ABB 轴限幅内）。
/// 驱动：内部 40ms 周期推进插值（缓入缓出），点击点位按钮 MoveTo 目标姿态平滑动画到位。
/// </summary>
public sealed partial class RobotAnimationViewModel : ObservableObject, IPageLifecycle
{
    /// <summary>动画推进周期（毫秒）：80ms ≈ 12.5fps——工业监控视觉足够平滑，
    /// 且关节角变化频率减半直接降低 WPF 3D 全场景重绘率（GPU 负载的主要驱动）。</summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(80);

    /// <summary>插值时长下限/上限（秒）：按最大轴角增量以 90°/s×速度百分比 折算后夹在此区间。</summary>
    private const double MinDurationSeconds = 0.5;
    private const double MaxDurationSeconds = 15.0;
    private const double BaseDegreesPerSecond = 90.0;

    /// <summary>速度档位选项（正常速度百分比，10% 步进至 150%）。</summary>
    public ObservableCollection<string> SpeedOptions { get; } =
        new(Enumerable.Range(1, 15).Select(i => $"{i * 10}%"));

    /// <summary>当前速度档位（正常速度百分比，默认 100%）。</summary>
    [ObservableProperty]
    private string _selectedSpeed = "100%";

    /// <summary>百分比标签 → 倍速系数（如 "30%" → 0.3；解析失败按 100%）。</summary>
    private static double FactorOf(string option)
    {
        var text = option.TrimEnd('%');
        return double.TryParse(text, out var pct) && pct > 0 ? pct / 100.0 : 1.0;
    }

    /// <summary>
    /// 折算插值时长：最大轴角增量 ÷（基准角速度 90°/s × 百分比系数），夹取到 [0.5, 15] 秒
    /// （10% 慢速档下 90° 约需 10s，上限保证慢速档不被截断）。
    /// </summary>
    public static double ComputeDurationSeconds(double maxDeltaDegrees, double factor)
    {
        var speed = BaseDegreesPerSecond * (factor <= 0 ? 1.0 : factor);
        return CompatMath.Clamp(maxDeltaDegrees / speed, MinDurationSeconds, MaxDurationSeconds);
    }

    private readonly IUiDispatcher _ui;
    private readonly ISctSampleRepository _samples;
    private readonly ISampleDataChangeNotifier _sampleDataChanged;
    private PeriodicTimer? _tickTimer;

    /// <summary>当前显示关节角（逐帧替换触发视口应用旋转）。</summary>
    private double[] _displayAngles = (double[])RobotPoses.Home.Clone();

    /// <summary>本次连续运动经过的途经姿态（含起点：每次开始新的一段时取当前显示角为起点，支持运动中改目标平滑转向）。</summary>
    private double[][] _waypoints = [RobotPoses.Home];

    /// <summary>本次连续运动各段（途经姿态之间）的累计时长（秒）；末位即总时长。</summary>
    private double[] _legEnds = [1];

    /// <summary>插值已推进秒数。</summary>
    private double _elapsed;

    /// <summary>目标点名称（完成即置空）。</summary>
    private string? _targetName;

    /// <summary>锁：按钮（UI 线程）与推进循环（定时器线程）切换目标时的互斥。</summary>
    private readonly object _motionLock = new();

    /// <summary>多段动作队列（抓取序列等）：当前段到位后自动推进下一段，队列为空才算整个动作完成。</summary>
    private readonly Queue<MotionSegment> _motionQueue = new();

    /// <summary>当前段到位文案（null 用默认"已到位：目标名"；取出/放回序列最后一段用"已取出：…"/"已放回：…"）。</summary>
    private string? _arrivalText;

    /// <summary>当前段到位时对样品的处置（取出/放回序列的夹住/松开）。</summary>
    private SampleAction _segmentAction;

    /// <summary>当前序列对应的库位号与标签（到位处置样品时使用）。</summary>
    private string? _sequenceCode;

    private string _sequenceLabel = string.Empty;

    /// <summary>当前放置序列（归档放置 / 废料放置）的目标描述（如「归档盒3」「废料滑槽」）：停留末位松开样品时交给归档处置服务写留痕。
    /// 每次启动放置序列时赋值；松开动作只会出现在放置序列内，故取值与当前序列一致。</summary>
    private string _placementTarget = string.Empty;

    /// <summary>
    /// 一段连续运动：依次经过的途经姿态（两个及以上即为一条直线 / 折线，中间途经点不停顿）+ 目标名 + 可选到位文案 + 到位时对样品的处置。
    /// 规划器把空间直线按固定间距切成多个途经点（保证夹爪沿直线走），同名的连续途经点在入队时合并为一段（见 <see cref="GroupSteps"/>）。
    /// </summary>
    public sealed record MotionSegment(IReadOnlyList<double[]> Waypoints, string Name, string? ArrivalText, SampleAction Action);

    private readonly ISctSampleArchiveService? _archive;

    private readonly Workflow.IArchiveCounterStore? _counter;

    /// <summary>PLC 进料有料标志视图（null = 未注入：纯三维演示/单元测试，进料位保持常驻生产样的旧行为）。</summary>
    private readonly IPlcFeedMaterialStatus? _feedMaterial;

    /// <summary>最近一次 PLC 进料有料状态（null = 未知：未连接/读取失败，三处进料放料位不显示样品）；
    /// 仅 UI 线程读写（PLC 事件经 IUiDispatcher 切换后赋值，档案刷新在 UI 线程赋值时取用），UI 线程内串行无竞争。</summary>
    private PlcFeedMaterialState? _feedMaterialState;

    /// <param name="archive">归档处置服务（货架A/B 的 SCT 样放置到归档位 / 废料位后级联删除档案，操作日志保留）；
    /// null = 不处置档案（纯三维演示，放置只改三维状态）。</param>
    /// <param name="counter">归档/废料放置计数存储（放入归档盒/废料滑槽时对应目标 +1）；null = 不计数。</param>
    /// <param name="feedMaterial">PLC 进料有料标志视图（连接成功后自动轮询 MB3016/3018/3020）；
    /// null = 不接入（纯三维演示/单元测试），手动进料位与进料带待夹取位保持常驻生产样。</param>
    public RobotAnimationViewModel(IUiDispatcher ui, ISctSampleRepository samples,
        ISampleDataChangeNotifier sampleDataChanged, ISctSampleArchiveService? archive = null,
        Workflow.IArchiveCounterStore? counter = null, IPlcFeedMaterialStatus? feedMaterial = null)
    {
        _ui = ui;
        _samples = samples;
        _sampleDataChanged = sampleDataChanged;
        _archive = archive;
        _counter = counter;
        _feedMaterial = feedMaterial;
        _feedMaterialState = feedMaterial?.Last;
        JointAngles = (double[])RobotPoses.Home.Clone();
        if (feedMaterial is not null)
        {
            // 有料标志变化（PLC 客户端后台线程触发）：切 UI 线程记录并按最新标志重算三处进料放料位
            feedMaterial.FeedMaterialChanged += (_, e) => _ui.Invoke(() =>
            {
                _feedMaterialState = e.State;
                SlotStates = WithFeedSlots(SlotStates);
            });
        }

        StartTickTimer();
        RefreshSlotStates();
        sampleDataChanged.SampleDataChanged += () => _ = Task.Run(RefreshSlotStates);
    }

    // ==================== 视图绑定状态（全部 POCO） ====================

    /// <summary>当前关节角（J1–J6，度；每帧替换新数组触发视图应用旋转）。</summary>
    [ObservableProperty]
    private double[] _jointAngles;

    /// <summary>当前动作文案（待机/前往…/已到位…）。</summary>
    [ObservableProperty]
    private string _currentActionText = "待机";

    /// <summary>是否运动中（按钮区文案与状态展示用）。</summary>
    [ObservableProperty]
    private bool _isMoving;

    /// <summary>货架库位占用状态（三维监控 D55X8 子结构渲染驱动）：key=库位号（货架A A01–A25 /
    /// 货架B B01–B32），value=RackSlotItem 状态常量；字典中不存在的库位=空位（视图隐藏对应子结构）。
    /// 数据源与主控台货架卡一致（SCT 样品 RackPosition），经 SampleDataChanged 事件联动刷新。</summary>
    [ObservableProperty]
    private Dictionary<string, string> _slotStates = new();

    /// <summary>夹爪当前携带的样品所在库位号（null = 未持样）。取出序列在抓取位到位时置位，放回序列在放置位到位时清空，
    /// 归档 / 废料放置序列在停留末位松开时清空（样品留在放置点，货架库位腾空）；
    /// 取出 / 放回仅三维演示状态——样品档案与库位占用不变；放置到归档位 / 废料位会经归档处置服务删除货架A/B 上 SCT 样的档案。</summary>
    [ObservableProperty]
    private string? _carriedSampleCode;

    /// <summary>携带中样品的标签（库位号（样品号））。</summary>
    [ObservableProperty]
    private string _carriedSampleLabel = string.Empty;

    /// <summary>携带中样品被夹住时的关节角（度）：视口据此把该库位的世界坐标模型换算到 J6 节点下，随腕部一起运动。</summary>
    [ObservableProperty]
    private double[]? _carriedSampleAngles;

    /// <summary>当前指令的活动工位（null = 无）：视口据此把该工位的遮挡分件临时半透明（rig.json display.ghost），
    /// 让机器人在设备内部的动作看得见。指令启动序列时置位，整条序列完成/停止/新指令进入时清空。</summary>
    [ObservableProperty]
    private RobotStandbyGroup? _activeStation;

    /// <summary>刷新货架库位占用状态（档案查询在后台线程；结果整体替换触发视口重渲染）。
    /// 手动进料位 <see cref="ManualFeedCode"/> 与进料带待夹取位 <see cref="FeedACode"/> / <see cref="FeedBCode"/> 不绑定样品档案，
    /// 由 PLC 进料有料标志实时驱动（有料=常驻生产样，无料/未知=不显示）；在 UI 线程赋值时套用最新标志，
    /// 后台刷新期间刚到的新标志不会被旧快照覆盖。未注入标志（纯三维演示）时保持常驻生产样。</summary>
    public void RefreshSlotStates()
    {
        var states = new Dictionary<string, string>();
        foreach (var s in _samples.GetAll())
        {
            if (string.IsNullOrEmpty(s.RackPosition))
            {
                continue;
            }

            var (state, _) = RackSlotItem.StateFor(s);
            states.TryAdd(s.RackPosition, state);
        }

        _ui.Invoke(() => SlotStates = WithFeedSlots(states));
    }

    /// <summary>按 PLC 进料有料标志重算三处进料放料位（手动进料位 <see cref="ManualFeedCode"/>、进料带A <see cref="FeedACode"/>、
    /// 进料带B <see cref="FeedBCode"/>）的占用：有料=生产样（视口挂载样品），无料/未知（null）=不记（字典无该键，视口摘除隐藏）；
    /// 其余货架库位原样保留。UI 线程调用（返回新字典整体替换触发视口重渲染）。</summary>
    private Dictionary<string, string> WithFeedSlots(Dictionary<string, string> states)
    {
        var result = new Dictionary<string, string>(states);
        result.Remove(ManualFeedCode);
        result.Remove(FeedACode);
        result.Remove(FeedBCode);

        var state = _feedMaterialState;
        if (_feedMaterial is null)
        {
            // 未接入 PLC 标志：保持既有常驻生产样（纯三维演示，下一件样品到位即可再次夹取）
            result.TryAdd(ManualFeedCode, RackSlotItem.StateProduction);
            result.TryAdd(FeedACode, RackSlotItem.StateProduction);
            result.TryAdd(FeedBCode, RackSlotItem.StateProduction);
        }
        else if (state is not null)
        {
            if (state.ManualFeed)
            {
                result.TryAdd(ManualFeedCode, RackSlotItem.StateProduction);
            }

            if (state.FeedBeltA)
            {
                result.TryAdd(FeedACode, RackSlotItem.StateProduction);
            }

            if (state.FeedBeltB)
            {
                result.TryAdd(FeedBCode, RackSlotItem.StateProduction);
            }
        }

        return result;
    }

    /// <summary>手动进料位库位号（slots.json M01：放在 fenxishebei-BASE-04-1 平板上的生产样 SOLID）；进给方向与货架A 一致（世界 +X）。
    /// 编码与生产样档案进料位（ProductionFeedPosition.Manual）同一套，注册的进料位可直接对上位。</summary>
    public const string ManualFeedCode = Data.Models.ProductionFeedPosition.Manual;

    /// <summary>手动进料位上的样品标签（动作文案用）。</summary>
    public const string ManualFeedLabel = "生产样";

    /// <summary>
    /// 点击「手动进料」：夹爪前往手动进料位执行取出（进场 → 预抓取位 → 推进夹住 → 抽出 → 抬升，生产样随夹爪运动）；
    /// 已持有该生产样时再点为放回。抓取流程与货架库位一致。
    /// </summary>
    [RelayCommand]
    private Task ManualFeed() => GraspSlotAsync(ManualFeedCode, ManualFeedLabel);

    /// <summary>进料带A 待夹取位库位号（slots.json CA：传送带A 上的生产样，CAD 对象 \X2\4EA754C1\X0\）；进给方向与货架A 一致（世界 +X）。</summary>
    public const string FeedACode = Data.Models.ProductionFeedPosition.BeltA;

    /// <summary>进料带B 待夹取位库位号（slots.json CB：传送带B 上的生产样，CAD 对象 Symmetry of \X2\4EA754C1\X0\，A 的镜像）。</summary>
    public const string FeedBCode = Data.Models.ProductionFeedPosition.BeltB;

    /// <summary>进料带待夹取位库位号（CA / CB）：占用由 PLC 进料有料标志实时驱动（有料=生产样）。</summary>
    public static readonly string[] FeedCodes = [FeedACode, FeedBCode];

    /// <summary>进料带A / B 上的样品标签（动作文案用）。</summary>
    public const string FeedALabel = "进料带A生产样";
    public const string FeedBLabel = "进料带B生产样";

    /// <summary>
    /// 点击「进料带A夹取」/「进料带B夹取」：夹爪前往对应传送带上的待夹取位执行取出（流程同手动进料）；
    /// 已持有该样品时再点为放回。夹取信号暂未设置，仅由按钮触发。
    /// </summary>
    [RelayCommand]
    private Task FeedA() => GraspSlotAsync(FeedACode, FeedALabel);

    [RelayCommand]
    private Task FeedB() => GraspSlotAsync(FeedBCode, FeedBLabel);

    /// <summary>回原点：运动到全零位。</summary>
    [RelayCommand]
    private void MoveToHome()
    {
        ClearMotionQueue();
        ActiveStation = null;
        MoveTo(RobotPoses.Home, "原点");
    }

    /// <summary>清空多段动作队列（手动点位/停止时丢弃未执行的后续段）。</summary>
    private void ClearMotionQueue()
    {
        lock (_motionLock)
        {
            _motionQueue.Clear();
        }
    }

    /// <summary>各指令入口共用：立即停止当前运动并丢弃未执行的后续段（新指令自停止位置重新规划），
    /// 同时清空活动工位（新指令规划成功后再置位）。</summary>
    private void CancelCurrentMotion()
    {
        lock (_motionLock)
        {
            _targetName = null;
            _motionQueue.Clear();
        }

        IsMoving = false;
        ActiveStation = null;
    }

    /// <summary>
    /// 夹爪对指定货架库位执行取出或放回（点击货架示意图库位触发），全程做碰撞避让：
    /// 未持样时为取出——进场 → 预抓取位 → 推进到抓取位夹住 → 沿进给反方向抽出货架 → 抬升，此后样品随夹爪运动（货架A 正对 +X 进给、货架B 正对 −Y 进给）；
    /// 夹爪正持有该库位的样品时为放回——逆过程，样品回到货架。夹爪已持有别的样品时拒绝并提示。
    /// 仅三维演示：不改变样品档案与库位占用。返回是否已启动（库位无坐标 / 超出可达范围 / 无碰撞路径不可达时返回 false 并提示）。
    /// </summary>
    public async Task<bool> GraspSlotAsync(string positionCode, string? sampleId)
    {
        CancelCurrentMotion();

        var scene = RobotSceneAssets.Current;
        if (scene.Placement is null || !scene.Slots.TryGetValue(positionCode, out var slotWorld))
        {
            CurrentActionText = $"库位 {positionCode} 缺少三维坐标，无法抓取";
            return false;
        }

        var carried = CarriedSampleCode;
        if (carried is not null && carried != positionCode)
        {
            CurrentActionText = $"夹爪已持有 {CarriedSampleLabel}，点击其原库位 {carried} 可放回";
            return false;
        }

        var puttingBack = carried is not null;
        var label = puttingBack ? CarriedSampleLabel : string.IsNullOrEmpty(sampleId) ? positionCode : $"{positionCode}（{sampleId}）";
        CurrentActionText = puttingBack ? $"正在规划放回 {label}…" : $"正在规划抓取 {label}…";

        // 碰撞环境：场景静态障碍高度图 + 货架内其余已占用库位的样品（目标与携带中的样品除外）
        var neighbors = new List<Vec3>();
        foreach (var code in SlotStates.Keys)
        {
            if (code != positionCode && code != carried && scene.Slots.TryGetValue(code, out var p))
            {
                neighbors.Add(p);
            }
        }

        var map = await RobotSceneAssets.ObstacleMap;
        var context = new CollisionContext(map, neighbors);

        double[] current;
        lock (_motionLock)
        {
            current = (double[])_displayAngles.Clone();
        }

        var sequence = puttingBack
            ? RobotGraspPlanner.PlanReturn(slotWorld, positionCode, label, scene.Placement, current, context)
            : RobotGraspPlanner.PlanPick(slotWorld, positionCode, label, scene.Placement, current, context);

        var started = false;
        _ui.Invoke(() =>
        {
            if (sequence is null)
            {
                CurrentActionText = $"库位 {positionCode} 无可达的无碰撞路径，已取消";
                return;
            }

            StartSequence(sequence, positionCode, label);
            started = true;
        });
        return started;
    }

    /// <summary>启动抓取序列（UI 线程）：记录库位号与标签供到位时处置样品，再按段播放（首段立即执行，其余入队）。</summary>
    private void StartSequence(GraspSequence sequence, string positionCode, string label)
    {
        _sequenceCode = positionCode;
        _sequenceLabel = label;
        PlaySequence(sequence, RobotStandby.ForSlot(positionCode));
    }

    /// <summary>启动一条指令序列（UI 线程）：记录活动工位（视口把该工位的遮挡分件半透明），再按段播放。</summary>
    private void PlaySequence(GraspSequence sequence, RobotStandbyGroup? station)
    {
        ActiveStation = station;
        Play(sequence.Steps);
    }

    /// <summary>
    /// 按段播放一个动作序列（UI 线程）：连续同名且不带到位文案 / 样品处置的途经点合并为一段连续运动（整条直线或折线只在首尾缓入缓出，
    /// 途经点处不停顿）；首段立即执行，其余入队。
    /// </summary>
    private void Play(IReadOnlyList<GraspStep> steps)
    {
        var segments = GroupSteps(steps);
        lock (_motionLock)
        {
            foreach (var segment in segments.Skip(1))
            {
                _motionQueue.Enqueue(segment);
            }
        }

        MoveThrough(segments[0]);
    }

    /// <summary>
    /// 把动作序列的运动段合并为连续运动段：从一段起，后续各段若与它同名、且无到位文案与样品处置，则并入同一段（途经姿态依次排列）；
    /// 到位文案与样品处置取该段最后一个运动段的。停留段（零行程、同名）同样并为一段，时长按途经点数累计。
    /// </summary>
    public static IReadOnlyList<MotionSegment> GroupSteps(IReadOnlyList<GraspStep> steps)
    {
        var segments = new List<MotionSegment>();
        foreach (var step in steps)
        {
            if (segments.Count > 0
                && segments[^1].Name == step.Name
                && segments[^1].ArrivalText is null
                && segments[^1].Action == SampleAction.None)
            {
                segments[^1] = segments[^1] with
                {
                    Waypoints = [.. segments[^1].Waypoints, step.Angles],
                    ArrivalText = step.ArrivalText,
                    Action = step.Action,
                };
                continue;
            }

            segments.Add(new MotionSegment([step.Angles], step.Name, step.ArrivalText, step.Action));
        }

        return segments;
    }

    /// <summary>停止运行：立即停止当前运动（停在当前位置，不再有后续动作）。清空活动工位（遮挡分件复原不透明）。</summary>
    [RelayCommand]
    private void StopMotion()
    {
        lock (_motionLock)
        {
            _targetName = null;
            _motionQueue.Clear();
        }

        CurrentActionText = "已停止";
        IsMoving = false;
        ActiveStation = null;
    }

    /// <summary>运动到单个目标（UI 线程调用；超限目标直接忽略）。</summary>
    private void MoveTo(double[] target, string name, string? arrivalText = null, SampleAction action = SampleAction.None) =>
        MoveThrough(new MotionSegment([target], name, arrivalText, action));

    /// <summary>开始一段连续运动（UI 线程调用）：以当前显示角为起点依次经过各途经姿态；任一途经姿态超限则整段忽略。</summary>
    private void MoveThrough(MotionSegment segment)
    {
        if (segment.Waypoints.Any(q => !RobotPoses.IsWithinLimits(q)))
        {
            return;
        }

        lock (_motionLock)
        {
            _waypoints = [_displayAngles, .. segment.Waypoints];
            _legEnds = ComputeLegEnds(_waypoints, FactorOf(SelectedSpeed));
            _elapsed = 0;
            _targetName = segment.Name;
            _arrivalText = segment.ArrivalText;
            _segmentAction = segment.Action;
        }

        CurrentActionText = $"前往{segment.Name}…";
        IsMoving = true;
    }

    /// <summary>
    /// 连续运动各段的累计时长（秒）：每段按两端途经姿态的最大轴角增量 ÷（基准角速度 90°/s × 百分比系数）折算，上限 <see cref="MaxDurationSeconds"/>；
    /// 途经点之间的短段不设时长下限（否则切成小段的直线会被拖成一步步爬行）；零行程段（停留）取时长下限 <see cref="MinDurationSeconds"/>。
    /// </summary>
    public static double[] ComputeLegEnds(IReadOnlyList<double[]> waypoints, double factor)
    {
        var speed = BaseDegreesPerSecond * (factor <= 0 ? 1.0 : factor);
        var legEnds = new double[waypoints.Count - 1];
        var total = 0.0;
        for (var k = 1; k < waypoints.Count; k++)
        {
            var maxDelta = MaxDelta(waypoints[k - 1], waypoints[k]);
            total += maxDelta <= 0 ? MinDurationSeconds : Math.Min(maxDelta / speed, MaxDurationSeconds);
            legEnds[k - 1] = total;
        }

        // 整段过短时按比例放慢到时长下限（各段速度一致，且缓入缓出可见）；以末位为总时长
        if (total < MinDurationSeconds && legEnds.Length > 0)
        {
            var scale = MinDurationSeconds / total;
            for (var k = 0; k < legEnds.Length; k++)
            {
                legEnds[k] *= scale;
            }
        }

        return legEnds;
    }

    private static double MaxDelta(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        var maxDelta = 0.0;
        for (var i = 0; i < a.Count; i++)
        {
            maxDelta = Math.Max(maxDelta, Math.Abs(b[i] - a[i]));
        }

        return maxDelta;
    }

    // ==================== 动画推进循环 ====================

    /// <summary>启动推进定时器（单例常驻；重复调用防重启）。</summary>
    private void StartTickTimer()
    {
        if (_tickTimer is not null)
        {
            return;
        }

        _tickTimer = new PeriodicTimer(TickInterval);
        _ = RunTickTimerAsync(_tickTimer);
    }

    private async Task RunTickTimerAsync(PeriodicTimer timer)
    {
        // 用实际间隔推进（系统繁忙掉帧时不拖慢动作时长）
        var last = DateTime.UtcNow;
        try
        {
            while (await timer.WaitForNextTickAsync())
            {
                var now = DateTime.UtcNow;
                var dt = (now - last).TotalSeconds;
                last = now;

                string? arrived = null;
                double[] frame;
                bool moving;
                lock (_motionLock)
                {
                    if (_targetName is null)
                    {
                        continue;
                    }

                    _elapsed = Math.Min(_elapsed + dt, _legEnds[^1]);
                    frame = InterpolatePath(_waypoints, _legEnds, _elapsed);
                    if (_elapsed >= _legEnds[^1])
                    {
                        arrived = _targetName;
                        _targetName = null;
                    }

                    moving = _targetName is not null;
                }

                // 插值为纯内存计算，任意线程安全；结果经 IUiDispatcher 切 UI 线程刷新（开发规范第 4 节）
                string? arrivalText;
                SampleAction action;
                lock (_motionLock)
                {
                    arrivalText = _arrivalText;
                    action = _segmentAction;
                }

                    _ui.Invoke(() =>
                    {
                        _displayAngles = frame;
                        JointAngles = (double[])frame.Clone();
                        if (arrived is not null)
                        {
                            ApplySampleAction(action, frame);
                            if (ChainQueuedSegment())
                            {
                                return; // 多段动作（抓取序列）：到位即推进下一段
                            }

                            CurrentActionText = arrivalText ?? $"已到位：{arrived}";
                            IsMoving = false;
                            ActiveStation = null;   // 整条序列完成：活动工位半透明复原
                        }
                        else if (moving)
                        {
                            IsMoving = true;
                        }
                    });
            }
        }
        catch (OperationCanceledException)
        {
            // 宿主关闭取消定时器，属正常关闭路径
        }
    }

    /// <summary>多段动作衔接：当前段到位且队列中还有后续段时，出队并以其为新的运动目标（UI 线程调用）。
    /// 返回是否已衔接（是则由新段继续驱动状态文案与运动标志）。</summary>
    private bool ChainQueuedSegment()
    {
        MotionSegment? next;
        lock (_motionLock)
        {
            next = _motionQueue.Count > 0 ? _motionQueue.Dequeue() : null;
        }

        if (next is null)
        {
            return false;
        }

        MoveThrough(next);
        return true;
    }

    /// <summary>运动段到位时处置样品（UI 线程调用）：夹住 = 记录携带中的样品与其被夹住时的关节角（视口据此让样品随 J6 运动、
    /// 并隐藏货架原位的样品）；放回 = 清除携带状态（样品回到货架库位）；放置 = 夹爪松开、样品留在放置点且库位腾空（见 <see cref="ReleaseCarriedSample"/>）。
    /// 夹住/放回仅三维演示状态，不改样品档案；放置会经归档处置服务删除货架A/B 上 SCT 样的档案。</summary>
    private void ApplySampleAction(SampleAction action, double[] frame)
    {
        if (action == SampleAction.Attach && _sequenceCode is not null)
        {
            CarriedSampleAngles = (double[])frame.Clone();
            CarriedSampleLabel = _sequenceLabel;
            CarriedSampleCode = _sequenceCode;   // 最后赋值：视口收到通知时其余属性已就绪
        }
        else if (action == SampleAction.Detach)
        {
            ClearCarriedSample();
        }
        else if (action == SampleAction.Release)
        {
            ReleaseCarriedSample();
        }
    }

    /// <summary>清除携带状态（UI 线程调用；视口收到 <see cref="CarriedSampleCode"/> 变化后按 <see cref="SlotStates"/> 重新挂回库位样品）。</summary>
    private void ClearCarriedSample()
    {
        CarriedSampleCode = null;
        CarriedSampleLabel = string.Empty;
        CarriedSampleAngles = null;
    }

    /// <summary>
    /// 放置到位（归档盒 / 废料滑槽，UI 线程调用）：夹爪松开，样品留在放置点，此后不再抓取。
    /// 货架A/B 的库位须「先」从占用表移除「再」清除携带状态——视口在携带状态清除时会按占用表把样品挂回库位，
    /// 顺序颠倒会让已放入归档位的样品在原库位闪现；随后在后台线程经归档处置服务删除该 SCT 样档案（含级联的标准值/控制限，
    /// 操作日志保留），处置完成发布的样品数据变更会让货架示意图与本三维货架按档案现状再刷一轮。
    /// 手动进料位 / 进料带待夹取位的生产样不绑定档案：只清除携带状态，占用仍由 PLC 进料有料标志驱动
    /// （标志仍报有料则原位重新显示，下一件样品到位即可再次夹取）。
    /// 最后按 <see cref="_placementTarget"/> 经计数存储 +1（各归档盒/废料滑槽当前盒内数，生产监控面板展示）。
    /// </summary>
    private void ReleaseCarriedSample()
    {
        var code = CarriedSampleCode;
        if (code is null)
        {
            return;
        }

        var placed = RackDirectory.AllPositions.Contains(code);
        if (placed)
        {
            var states = new Dictionary<string, string>(SlotStates);
            states.Remove(code);
            SlotStates = states;
        }

        ClearCarriedSample();

        if (placed && _archive is not null)
        {
            _ = _archive.ArchivePlacedAsync(code, _placementTarget);   // 服务内部后台执行并自行上报失败，不等待
        }

        // 放置计数（三维演示路径）：目标键与工作流一致（「归档盒N」/「废料滑槽」）；进料位生产样放入同样计数
        if (!string.IsNullOrEmpty(_placementTarget))
        {
            _counter?.RecordPlacement(_placementTarget);
        }
    }

    /// <summary>
    /// 缓入缓出插值（smoothstep）：t=0 返回起点、t=1 返回终点，中间单调平滑；
    /// 各轴按同一进度系数同步运动，整体呈现协调的多关节联动。
    /// </summary>
    public static double[] Interpolate(double[] start, double[] target, double t)
    {
        var clamped = CompatMath.Clamp(t, 0, 1);
        var eased = clamped * clamped * (3 - 2 * clamped);
        var result = new double[start.Length];
        for (var i = 0; i < start.Length; i++)
        {
            result[i] = start[i] + (target[i] - start[i]) * eased;
        }

        return result;
    }

    /// <summary>
    /// 连续运动插值（经过多个途经姿态）：整体进度按缓入缓出（smoothstep）推进并折算为沿路径的时间 τ；
    /// τ 落在第 k 段就在第 k−1、k 两个途经姿态之间**线性**插值——缓动只作用于整条路径，段内不再缓动，途经姿态处才不会停顿。
    /// 单个途经姿态时与 <see cref="Interpolate"/> 等价。
    /// 已到终点（elapsed ≥ 总时长）时末帧直接取末位途经姿态本身，与规划点位逐位相等。
    /// </summary>
    public static double[] InterpolatePath(IReadOnlyList<double[]> waypoints, IReadOnlyList<double> legEnds, double elapsed)
    {
        var total = legEnds[^1];
        var clamped = CompatMath.Clamp(elapsed / total, 0, 1);
        if (clamped >= 1)
        {
            // 不能沿用 start + (target − start) × 1：其浮点结果可与 target 相差 1ulp，该帧作为下一段的起点时，
            // 零行程停留段会被按有行程计时（≈0s），停留总时长少算一个单位（如 15s → 14.5s）
            return (double[])waypoints[^1].Clone();
        }

        var tau = clamped * clamped * (3 - 2 * clamped) * total;

        var k = 1;
        while (k < legEnds.Count && tau > legEnds[k - 1])
        {
            k++;
        }

        var legStart = k > 1 ? legEnds[k - 2] : 0.0;
        var t = CompatMath.Clamp((tau - legStart) / Math.Max(legEnds[k - 1] - legStart, 1e-9), 0, 1);
        var start = waypoints[k - 1];
        var target = waypoints[k];
        var result = new double[start.Length];
        for (var i = 0; i < start.Length; i++)
        {
            result[i] = start[i] + (target[i] - start[i]) * t;
        }

        return result;
    }

    /// <summary>导航进入（定时器常驻，无需重启；保留接口与主控台子 VM 模式一致）。</summary>
    public void OnNavigatedTo()
    {
    }
}
