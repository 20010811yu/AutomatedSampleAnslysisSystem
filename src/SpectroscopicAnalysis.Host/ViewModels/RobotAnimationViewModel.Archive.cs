using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.RobotMonitor;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// 机器人三维监控 ViewModel —— 归档放置动作（归档盒：CAD 容器 guidanghe006 下的六个开口托盘，点位与规划见 <see cref="RobotArchivePlanner"/>）。
/// 机器人夹着样品运动到归档盒口正上方悬停 → 竖直下放到归档点位 → 归档停留 → 竖直提升退离。仅三维演示：归档信号暂未设置，停留为固定时长，样品始终在夹爪中；不改变样品档案。
/// </summary>
public sealed partial class RobotAnimationViewModel
{
    /// <summary>归档盒数量（下拉框选项「归档盒1」~「归档盒N」）。</summary>
    public static int ArchiveBoxCount => RobotArchivePlanner.Boxes.Count;

    /// <summary>
    /// 执行归档放置动作（点击「归档盒N」触发）：夹爪须已持有样品（先点击货架库位/手动进料/进料带取出）；全程做碰撞避让。
    /// 返回是否已启动（序号无效 / 未持样 / 归档点位无可达的无碰撞路径时返回 false 并提示）。
    /// </summary>
    public async Task<bool> ArchiveAsync(int boxNumber)
    {
        IsLooping = false;

        // 立即停止当前运动并丢弃未执行的后续段（重新从停止位置规划）
        lock (_motionLock)
        {
            _targetName = null;
            _motionQueue.Clear();
        }

        IsMoving = false;

        var box = RobotArchivePlanner.Box(boxNumber);
        if (box is null)
        {
            CurrentActionText = $"归档盒序号 {boxNumber} 无效（应为 1~{ArchiveBoxCount}）";
            return false;
        }

        if (CarriedSampleCode is null)
        {
            CurrentActionText = $"夹爪未持有样品：请先取出样品，再放入归档盒{box.Number}";
            return false;
        }

        var scene = RobotSceneAssets.Current;
        var placement = scene.Placement;
        if (placement is null)
        {
            CurrentActionText = "缺少机器人摆放位姿，无法归档放置";
            return false;
        }

        CurrentActionText = $"正在规划放入归档盒{box.Number}（{CarriedSampleLabel}）…";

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

        var sequence = RobotArchivePlanner.Plan(box, placement, current, new CollisionContext(await RobotSceneAssets.ObstacleMap, neighbors));

        var started = false;
        _ui.Invoke(() =>
        {
            if (sequence is null)
            {
                CurrentActionText = $"归档盒{box.Number} 点位无可达的无碰撞路径，已取消";
                return;
            }

            StartArchiveSequence(sequence);
            started = true;
        });
        return started;
    }

    /// <summary>启动归档放置序列（UI 线程）：首段立即执行，其余入队。各段均不处置样品（样品始终保持被夹持）。</summary>
    private void StartArchiveSequence(GraspSequence sequence)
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

    /// <summary>归档盒下拉框选项（「归档盒1」~「归档盒N」，N = <see cref="ArchiveBoxCount"/>）。</summary>
    public ObservableCollection<string> ArchiveBoxOptions { get; } =
        new(Enumerable.Range(1, ArchiveBoxCount).Select(i => $"{ArchiveOptionPrefix}{i}"));

    /// <summary>下拉框当前选中的归档盒（「归档盒N」）。</summary>
    public const string ArchiveOptionPrefix = "归档盒";

    /// <summary>下拉框选中的归档盒（默认归档盒1）。</summary>
    [ObservableProperty]
    private string _selectedArchiveBox = $"{ArchiveOptionPrefix}1";

    /// <summary>点击「归档放置」：夹着样品到下拉框选中的归档盒口正上方的归档点位，归档停留后竖直提升退离。归档信号暂未设置，仅由按钮触发。</summary>
    [RelayCommand]
    private Task Archive() => ArchiveAsync(SelectedArchiveNumber);

    /// <summary>下拉框选中项对应的归档盒序号（选项格式不符时为 0，<see cref="ArchiveAsync"/> 按“序号无效”提示）。</summary>
    private int SelectedArchiveNumber =>
        SelectedArchiveBox.StartsWith(ArchiveOptionPrefix, StringComparison.Ordinal)
        && int.TryParse(SelectedArchiveBox[ArchiveOptionPrefix.Length..], out var number) ? number : 0;
}
