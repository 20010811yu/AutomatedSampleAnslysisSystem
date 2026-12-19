using SpectroscopicAnalysis.Host.Compatibility;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.Data.Repositories;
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

    /// <summary>插值起点（每次 MoveTo 时取当前显示角为起点，支持运动中改目标平滑转向）。</summary>
    private double[] _startAngles = (double[])RobotPoses.Home.Clone();

    /// <summary>插值目标（默认原点）。</summary>
    private double[] _targetAngles = (double[])RobotPoses.Home.Clone();

    /// <summary>插值已推进秒数 / 总时长。</summary>
    private double _elapsed;
    private double _duration = 1;

    /// <summary>目标点名称（完成即置空）。</summary>
    private string? _targetName;

    /// <summary>锁：按钮（UI 线程）与推进循环（定时器线程）切换目标时的互斥。</summary>
    private readonly object _motionLock = new();

    public RobotAnimationViewModel(IUiDispatcher ui, ISctSampleRepository samples,
        ISampleDataChangeNotifier sampleDataChanged)
    {
        _ui = ui;
        _samples = samples;
        _sampleDataChanged = sampleDataChanged;
        JointAngles = (double[])RobotPoses.Home.Clone();
        StartTickTimer();
        RefreshSlotStates();
        sampleDataChanged.SampleDataChanged += () => _ = Task.Run(RefreshSlotStates);
    }

    // ==================== 视图绑定状态（全部 POCO） ====================

    /// <summary>当前关节角（J1–J6，度；每帧替换新数组触发视图应用旋转）。</summary>
    [ObservableProperty]
    private double[] _jointAngles;

    /// <summary>当前动作文案（待机/前往点位A…）。</summary>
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

    /// <summary>刷新货架库位占用状态（档案查询在后台线程；结果整体替换触发视口重渲染）。</summary>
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

        _ui.Invoke(() => SlotStates = states);
    }

    /// <summary>可点击的虚拟点位名称（按钮顺序 = 点位A / 点位B / 回原点）。</summary>
    public ObservableCollection<string> Stations { get; } = ["点位A", "点位B", "回原点"];

    /// <summary>点击点位A：运动到右前高位伸展姿态（六轴协作）。</summary>
    [RelayCommand]
    private void MoveToPointA() => MoveTo(RobotPoses.PointA, "点位A");

    /// <summary>点击点位B：运动到左后低姿收拢姿态（六轴协作）。</summary>
    [RelayCommand]
    private void MoveToPointB() => MoveTo(RobotPoses.PointB, "点位B");

    /// <summary>回原点：运动到全零位。</summary>
    [RelayCommand]
    private void MoveToHome() => MoveTo(RobotPoses.Home, "原点");

    /// <summary>是否处于 A↔B 往复循环运动（到位后自动反向运动到另一端点，直至手动停止）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartLoop))]
    private bool _isLooping;

    /// <summary>是否允许点击「往复循环」（未在循环中即可启动）。</summary>
    public bool CanStartLoop => !IsLooping;

    /// <summary>启动 A↔B 往复循环：从当前显示角运动到较近的端点，到位后自动往返（速度档沿用当前选择）。</summary>
    [RelayCommand]
    private void StartLoop()
    {
        if (IsLooping)
        {
            return;
        }

        IsLooping = true;

        // 首段目标：按当前显示角与哪个端点更近决定（J1 权重即可区分 A 右前 / B 左后）
        var nearerToB = _displayAngles[0] < (RobotPoses.PointA[0] + RobotPoses.PointB[0]) / 2.0;
        MoveTo(nearerToB ? RobotPoses.PointB : RobotPoses.PointA, nearerToB ? "点位B" : "点位A");
    }

    /// <summary>停止运行：退出循环并立即停止当前运动（停在当前位置，不再有后续动作）。</summary>
    [RelayCommand]
    private void StopMotion()
    {
        IsLooping = false;
        lock (_motionLock)
        {
            _targetName = null;
        }

        CurrentActionText = "已停止";
        IsMoving = false;
    }

    /// <summary>切换运动目标：以当前显示角为起点重新插值（UI 线程调用；超限目标直接忽略）。</summary>
    private void MoveTo(double[] target, string name)
    {
        if (!RobotPoses.IsWithinLimits(target))
        {
            return;
        }

        lock (_motionLock)
        {
            _startAngles = (double[])_displayAngles.Clone();
            _targetAngles = (double[])target.Clone();
            var maxDelta = 0.0;
            for (var i = 0; i < target.Length; i++)
            {
                maxDelta = Math.Max(maxDelta, Math.Abs(target[i] - _startAngles[i]));
            }

            _duration = ComputeDurationSeconds(maxDelta, FactorOf(SelectedSpeed));
            _elapsed = 0;
            _targetName = name;
        }

        CurrentActionText = $"前往{name}…";
        IsMoving = true;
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

                    _elapsed = Math.Min(_elapsed + dt, _duration);
                    frame = Interpolate(_startAngles, _targetAngles, _elapsed / _duration);
                    if (_elapsed >= _duration)
                    {
                        arrived = _targetName;
                        _targetName = null;
                    }

                    moving = _targetName is not null;
                }

                // 插值为纯内存计算，任意线程安全；结果经 IUiDispatcher 切 UI 线程刷新（开发规范第 4 节）
                var looping = IsLooping;
                _ui.Invoke(() =>
                {
                    _displayAngles = frame;
                    JointAngles = (double[])frame.Clone();
                    if (arrived is not null)
                    {
                        if (looping && ChainLoopIfNeeded(arrived))
                        {
                            return; // 往复循环：到位即自动反向，不显示"已到位"停留态
                        }

                        CurrentActionText = $"已到位：{arrived}";
                        IsMoving = false;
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

    /// <summary>往复循环到位衔接：到达端点（点位A/点位B）时自动反向运动到另一端点（UI 线程调用）。
    /// 返回是否已衔接后续运动（是则不显示"已到位"停留态）。</summary>
    private bool ChainLoopIfNeeded(string arrivedName)
    {
        if (arrivedName == "点位A")
        {
            MoveTo(RobotPoses.PointB, "点位B");
            return true;
        }

        if (arrivedName == "点位B")
        {
            MoveTo(RobotPoses.PointA, "点位A");
            return true;
        }

        return false; // 到达其他目标（如手动点"回原点"）：不衔接，正常显示已到位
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

    /// <summary>导航进入（定时器常驻，无需重启；保留接口与主控台子 VM 模式一致）。</summary>
    public void OnNavigatedTo()
    {
    }
}
