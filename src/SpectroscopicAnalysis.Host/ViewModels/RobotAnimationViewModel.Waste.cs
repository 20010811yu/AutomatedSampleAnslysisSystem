using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.RobotMonitor;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 机器人三维监控 ViewModel —— 废料放置动作（废料点位：废料滑槽上接近传感器 E2E_X3D1_M1G_002 的正上方，点位与规划见 <see cref="RobotWastePlanner"/>）。
/// 机器人夹着样品运动到废料点位上方的悬停点 → 竖直下放到废料点位 → 废料停留 → 松开夹爪（样品落入滑槽沿斜面下滑）→ 空夹提升退离。
/// 废料信号暂未设置，停留为固定时长；放置完成后不再抓取——夹持的是货架A/B 的 SCT 样时，经归档处置服务删除其档案
/// （含级联的标准值/控制限，操作日志保留），货架示意图与三维货架对应库位随即腾空；进料位生产样不绑定档案，仅腾空夹爪。
/// </summary>
public sealed partial class RobotAnimationViewModel
{
    /// <summary>
    /// 执行废料放置动作（点击「废料放置」触发）：夹爪须已持有样品（先点击货架库位/手动进料/进料带取出）；全程做碰撞避让。
    /// 返回是否已启动（未持样 / 废料点位无可达的无碰撞路径时返回 false 并提示）。
    /// </summary>
    public async Task<bool> WastePlaceAsync()
    {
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

    /// <summary>启动废料放置序列（UI 线程）：记录放置目标（松开样品时写入归档留痕），按段播放（连续同名的途经点合并为一次连续运动，首段立即执行，其余入队）。
    /// 停留末位松开夹爪（<see cref="SampleAction.Release"/>），其后各段夹爪为空。</summary>
    private void StartWasteSequence(GraspSequence sequence)
    {
        _placementTarget = WasteTarget;
        Play(sequence.Steps);
    }

    /// <summary>废料放置的目标描述（归档留痕用）。</summary>
    public const string WasteTarget = "废料滑槽";

    /// <summary>点击「废料放置」：夹着样品到废料滑槽上接近传感器正上方的废料点位，废料停留后松开夹爪（样品落入滑槽），空夹竖直提升退离。
    /// 废料信号暂未设置，仅由按钮触发；放置完成后不再抓取。</summary>
    [RelayCommand]
    private Task WastePlace() => WastePlaceAsync();
}
