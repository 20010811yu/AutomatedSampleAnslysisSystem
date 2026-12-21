using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.RobotMonitor;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 机器人三维监控 ViewModel —— 视觉拍照动作（视觉点位：FV60 相机支架(新)002 顶板方孔中心，点位与规划见 <see cref="RobotVisionPlanner"/>）。
/// 机器人夹着样品运动到方孔中心正下方（支架之下），样品中心对准方孔、落在矩形框内 → 拍照停留 → 沿工具轴退离。
/// 仅三维演示：触发信号暂未设置，拍照停留为固定时长；不改变样品档案。
/// </summary>
public sealed partial class RobotAnimationViewModel
{
    /// <summary>
    /// 执行视觉拍照动作（点击「视觉拍照」触发）：夹爪须已持有样品（先点击货架库位/手动进料/进料带取出）；全程做碰撞避让。
    /// 返回是否已启动（未持样 / 视觉点位无可达的无碰撞路径时返回 false 并提示）。
    /// </summary>
    public async Task<bool> VisionCaptureAsync()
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
            CurrentActionText = "夹爪未持有样品：请先取出样品，再视觉拍照";
            return false;
        }

        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement;
        if (placement is null)
        {
            CurrentActionText = "缺少机器人摆放位姿，无法视觉拍照";
            return false;
        }

        CurrentActionText = $"正在规划视觉拍照（{CarriedSampleLabel}）…";

        // 碰撞环境：场景静态障碍高度图（含悬空设备底面）+ 货架内已占用库位的样品（携带中的样品除外）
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

        var thickness = SlotStates.TryGetValue(CarriedSampleCode, out var state) && state == RackSlotItem.StateProduction
            ? RobotVisionPlanner.ProductionSampleThickness
            : RobotVisionPlanner.SampleThickness;
        var sequence = RobotVisionPlanner.Plan(placement, current, new CollisionContext(await RobotSceneAssets.ObstacleMap, neighbors), thickness);

        var started = false;
        _ui.Invoke(() =>
        {
            if (sequence is null)
            {
                CurrentActionText = "视觉点位无可达的无碰撞路径，已取消";
                return;
            }

            StartVisionSequence(sequence);
            started = true;
        });
        return started;
    }

    /// <summary>启动视觉拍照序列（UI 线程）：首段立即执行，其余入队。各段均不处置样品（样品始终保持被夹持）。</summary>
    private void StartVisionSequence(GraspSequence sequence)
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

    /// <summary>点击「视觉拍照」：夹着样品到相机方孔中心正下方对中，拍照停留后沿工具轴退离。触发信号暂未设置，仅由按钮触发。</summary>
    [RelayCommand]
    private Task VisionCapture() => VisionCaptureAsync();
}
