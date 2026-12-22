using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.RobotMonitor;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 机器人三维监控 ViewModel —— 废料放置动作（废料点位：废料滑槽上接近传感器 E2E_X3D1_M1G_002 的正上方，点位与规划见 <see cref="RobotWastePlanner"/>）。
/// 机器人夹着样品运动到废料点位上方的悬停点 → 竖直下放到废料点位 → 废料停留 → 竖直提升退离。仅三维演示：废料信号暂未设置，停留为固定时长；不改变样品档案。
/// </summary>
public sealed partial class RobotAnimationViewModel
{
    /// <summary>
    /// 执行废料放置动作（点击「废料放置」触发）：夹爪须已持有样品（先点击货架库位/手动进料/进料带取出）；全程做碰撞避让。
    /// 返回是否已启动（未持样 / 废料点位无可达的无碰撞路径时返回 false 并提示）。
    /// </summary>
    public async Task<bool> WastePlaceAsync()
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
            CurrentActionText = "夹爪未持有样品：请先取出样品，再放入废料滑槽";
            return false;
        }

        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement;
        if (placement is null)
        {
            CurrentActionText = "缺少机器人摆放位姿，无法到废料滑槽";
            return false;
        }

        CurrentActionText = $"正在规划废料放置（{CarriedSampleLabel}）…";

        // 碰撞环境：场景静态障碍高度图 + 货架内已占用库位的样品（携带中的样品除外）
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

        var sequence = RobotWastePlanner.Plan(placement, current, new CollisionContext(await RobotSceneAssets.ObstacleMap, neighbors));

        var started = false;
        _ui.Invoke(() =>
        {
            if (sequence is null)
            {
                CurrentActionText = "废料点位无可达的无碰撞路径，已取消";
                return;
            }

            StartWasteSequence(sequence);
            started = true;
        });
        return started;
    }

    /// <summary>启动废料放置序列（UI 线程）：首段立即执行，其余入队。各段均不处置样品（样品始终保持被夹持）。</summary>
    private void StartWasteSequence(GraspSequence sequence)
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

    /// <summary>点击「废料放置」：夹着样品到废料滑槽上接近传感器正上方的废料点位，废料停留后竖直提升退离。废料信号暂未设置，仅由按钮触发。</summary>
    [RelayCommand]
    private Task WastePlace() => WastePlaceAsync();
}
