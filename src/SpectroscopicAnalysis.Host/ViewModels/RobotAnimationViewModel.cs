using SpectroscopicAnalysis.Host.Compatibility;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.RobotMonitor;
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
    /// <summary>动画推进周期（秒）：40ms ≈ 25fps，动画平滑且 CPU 开销极低。</summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(40);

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

    public RobotAnimationViewModel(IUiDispatcher ui)
    {
        _ui = ui;
        JointAngles = (double[])RobotPoses.Home.Clone();
        StartTickTimer();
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
                _ui.Invoke(() =>
                {
                    _displayAngles = frame;
                    JointAngles = (double[])frame.Clone();
                    if (arrived is not null)
                    {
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
