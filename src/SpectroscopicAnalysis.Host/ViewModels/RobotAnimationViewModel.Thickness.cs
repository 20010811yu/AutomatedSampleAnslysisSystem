using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.RobotMonitor;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 机器人三维监控 ViewModel —— 测厚动作（测样品厚度的装置：CAD fenxishebei-02-02，点位与规划见 <see cref="RobotThicknessPlanner"/>）。
/// 机器人夹着样品运动到测厚点位正上方 → 水平夹持样品到测厚结构正上方并对中 → J6 带动夹爪整体结构与样品翻转 180°（被夹取面转到下面）→ 测量等待 → J6 回转 180° 回到原来状态。
/// 仅三维演示：测厚信号待定，测量等待为固定时长停留；不改变样品档案。
/// </summary>
public sealed partial class RobotAnimationViewModel
{
    /// <summary>
    /// 执行测厚动作（点击「测厚」触发）：夹爪须已持有样品（先点击货架库位取出）；全程做碰撞避让。
    /// 返回是否已启动（未持样 / 测厚点位无可达的无碰撞路径时返回 false 并提示）。
    /// </summary>
    public async Task<bool> MeasureThicknessAsync()
    {
        IsLooping = false;

        // 立即停止当前运动并丢弃未执行的后续段（重新从停止位置规划）
        lock (_motionLock)
        {
            _targetName = null;
            _motionQueue.Clear();
        }

        IsMoving = false;

        if (CarriedSampleCode is null)
        {
            CurrentActionText = "夹爪未持有样品：请先点击货架库位取出样品，再测厚";
            return false;
        }

        var placement = RobotSceneAssets.Current.Placement;
        if (placement is null)
        {
            CurrentActionText = "缺少机器人摆放位姿，无法测厚";
            return false;
        }

        CurrentActionText = $"正在规划测厚（{CarriedSampleLabel}）…";

        // 碰撞环境：场景静态障碍高度图 + 货架内已占用库位的样品（携带中的样品除外）
        var scene = RobotSceneAssets.Current;
        var neighbors = new List<Vec3>();
        foreach (var code in SlotStates.Keys)
        {
            if (code != CarriedSampleCode && scene.Slots.TryGetValue(code, out var p))
            {
                neighbors.Add(p);
            }
        }

        double[] current;
        lock (_motionLock)
        {
            current = (double[])_displayAngles.Clone();
        }

        var sequence = RobotThicknessPlanner.Plan(placement, current, new CollisionContext(await RobotSceneAssets.ObstacleMap, neighbors));

        var started = false;
        _ui.Invoke(() =>
        {
            if (sequence is null)
            {
                CurrentActionText = "测厚点位无可达的无碰撞路径，已取消";
                return;
            }

            StartThicknessSequence(sequence);
            started = true;
        });
        return started;
    }

    /// <summary>启动测厚序列（UI 线程）：首段立即执行，其余入队。各段均不处置样品（样品始终保持被夹持）。</summary>
    private void StartThicknessSequence(GraspSequence sequence)
    {
        lock (_motionLock)
        {
            foreach (var step in sequence.Steps.Skip(1))
            {
                _motionQueue.Enqueue(new MotionSegment(step.Angles, step.Name, step.ArrivalText, SampleAction.None));
            }
        }

        var first = sequence.Steps[0];
        MoveTo(first.Angles, first.Name, first.ArrivalText, SampleAction.None);
    }

    /// <summary>点击「测厚」：水平夹着样品到测厚结构正上方并对中，J6 翻转 180°，测量等待后回转。</summary>
    [RelayCommand]
    private Task MeasureThickness() => MeasureThicknessAsync();
}
