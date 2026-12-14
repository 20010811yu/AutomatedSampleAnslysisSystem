using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.Workflow;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 机器人三维监控 ViewModel（主控台机器人监控卡子 VM，模式同 LaserMarkingViewModel 嵌套单例）。
/// 只暴露 POCO 状态（关节角数组/动作文案），不持任何 3D/WPF 类型（开发规范 3.3）；渲染在 Robot3DViewport（纯视觉）。
/// 驱动：① 编排器 StateChanged → 状态动作序列（经 IUiDispatcher 切 UI 线程）；② 点位按钮 MoveTo；
/// 内部 40ms 周期推进规划器（插值刷新关节角，Watch 视觉帧率约 25fps）。
/// </summary>
public sealed partial class RobotAnimationViewModel : ObservableObject, IPageLifecycle
{
    /// <summary>动画推进周期（秒）：40ms ≈ 25fps，演示动画足够平滑且 CPU 开销极低。</summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(40);

    private readonly IWorkflowOrchestrator _orchestrator;
    private readonly IUiDispatcher _ui;
    private readonly RobotMotionPlanner _planner = new();
    private PeriodicTimer? _tickTimer;

    public RobotAnimationViewModel(IWorkflowOrchestrator orchestrator, IUiDispatcher ui)
    {
        _orchestrator = orchestrator;
        _ui = ui;
        // 工作流状态变化即时编排（事件可能在任意线程，经 IUiDispatcher 切回 UI；同状态由规划器幂等吸收）
        _orchestrator.StateChanged += (_, e) => _ui.Invoke(() => _planner.ApplyWorkflowState(e.Snapshot.TaskState));
        // Stations 后台填充：RobotStations 类初始化（56 点位 IK 解算预热）较重，构造期在 UI 线程
        // 直接读 Points 会触发阻塞式静态构造，拖慢窗口显示（App.OnStartup 已改为后台预热）
        _ = Task.Run(async () =>
        {
            var names = RobotStations.Points.Select(p => p.Name).ToList();
            _ui.Invoke(() =>
            {
                foreach (var name in names)
                {
                    Stations.Add(name);
                }
            });
        });

        StartTickTimer();
    }

    // ==================== 视图绑定状态（全部 POCO） ====================

    /// <summary>当前关节角（J1–J6，度；每帧替换新数组触发视图应用旋转）。</summary>
    [ObservableProperty]
    private double[] _jointAngles = [0, 0, 0, 0, 0, 0];

    /// <summary>当前动作文案（待机/抓取/放置激发/异常停止等）。</summary>
    [ObservableProperty]
    private string _currentActionText = "待机";

    /// <summary>是否运动中（驱动动作徽章绿/灰切换）。</summary>
    [ObservableProperty]
    private bool _isMoving;

    /// <summary>当前作业工位名（场景标记高亮用；原点/空闲为 null）。</summary>
    [ObservableProperty]
    private string? _activeStationName;

    /// <summary>可点击的演示点位名称（按钮顺序 = 点位库定义顺序）。</summary>
    public ObservableCollection<string> Stations { get; } = new();

    /// <summary>点击点位按钮：手动移动到该点位（未知点位由规划器忽略）。</summary>
    [RelayCommand]
    private void MoveToPoint(string? station)
    {
        if (station is not null)
        {
            _planner.MoveTo(station);
        }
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
                // 推进与读取为纯内存计算，任意线程安全（单写者即本循环）；
                // 结果经 IUiDispatcher 切 UI 线程刷新可绑定属性（开发规范第 4 节）
                _planner.Advance(dt);
                var pose = _planner.Current;
                var action = _planner.CurrentAction;
                var moving = _planner.IsMoving;
                var station = _planner.CurrentStationName;
                _ui.Invoke(() =>
                {
                    JointAngles = [pose.J1, pose.J2, pose.J3, pose.J4, pose.J5, pose.J6];
                    CurrentActionText = action;
                    IsMoving = moving;
                    ActiveStationName = station;
                });
            }
        }
        catch (OperationCanceledException)
        {
            // 宿主关闭取消定时器，属正常关闭路径
        }
    }

    /// <summary>导航进入（定时器常驻，无需重启；保留接口与主控台子 VM 模式一致）。</summary>
    public void OnNavigatedTo()
    {
    }
}
