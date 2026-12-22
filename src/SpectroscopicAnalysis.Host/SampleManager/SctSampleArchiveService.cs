using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.SctStrategy;

namespace SpectroscopicAnalysis.Host.SampleManager;

/// <summary>
/// SCT 样归档处置服务实现（规则见 <see cref="ISctSampleArchiveService"/>）：复用样品档案页手动删除的同一套级联语义
/// （<see cref="ISctSampleRepository.DeletePairWithChildren"/>：本体 + 兼任孪生 + 双方标准值 / 控制限，单事务；操作日志保留），
/// 差别仅在触发源——这里是机器人放置到位后的自动处置，不弹窗确认。
/// </summary>
public sealed class SctSampleArchiveService : ISctSampleArchiveService
{
    private readonly ISctSampleRepository _samples;
    private readonly ISctOperationLogRepository _logs;
    private readonly ISctStrategyEngine _engine;
    private readonly IErrorCollector _errors;
    private readonly ISystemLogCollector _systemLog;
    private readonly ISampleDataChangeNotifier _sampleDataChanged;

    public SctSampleArchiveService(
        ISctSampleRepository samples,
        ISctOperationLogRepository logs,
        ISctStrategyEngine engine,
        IErrorCollector errors,
        ISystemLogCollector systemLog,
        ISampleDataChangeNotifier sampleDataChanged)
    {
        _samples = samples;
        _logs = logs;
        _engine = engine;
        _errors = errors;
        _systemLog = systemLog;
        _sampleDataChanged = sampleDataChanged;
    }

    /// <inheritdoc />
    public async Task<string?> ArchivePlacedAsync(string rackPosition, string placementTarget)
    {
        if (string.IsNullOrWhiteSpace(rackPosition))
        {
            throw new ArgumentException("货架库位号不能为空", nameof(rackPosition));
        }

        if (string.IsNullOrWhiteSpace(placementTarget))
        {
            throw new ArgumentException("放置位描述不能为空", nameof(placementTarget));
        }

        string? sampleId = null;
        try
        {
            sampleId = await Task.Run(() => DisposeCore(rackPosition.Trim(), placementTarget)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 档案删除之外的意外异常（如队列联动）：同样不得逃逸到调用方（VM 侧为后台触发、不等待结果），走统一错误链
            _errors.Collect(ErrorCodes.UnhandledException, $"样品放置到{placementTarget}后的档案处置异常", sampleId, ex);
        }

        // 库位有 SCT 样才发布变更通知：删除成功 → 货架示意图 / 三维货架对应库位腾空；删除失败 → 各台账按档案现状重载（报警面板同步提示人工处理）
        if (sampleId is not null)
        {
            _sampleDataChanged.NotifySampleDataChanged();
        }

        return sampleId;
    }

    /// <summary>处置核心（后台线程）：查库位样 → 级联删除 → 队列联动 → 留痕。返回被处置的样品编号（库位无 SCT 样为 null）。</summary>
    private string? DisposeCore(string rackPosition, string placementTarget)
    {
        var sample = _samples.GetAll().FirstOrDefault(s =>
            string.Equals(s.RackPosition?.Trim(), rackPosition, StringComparison.Ordinal));
        if (sample is null)
        {
            return null;   // 该库位无 SCT 样：空位，或手动进料位 / 进料带位等不绑定档案的生产样
        }

        var sampleId = sample.SampleId;
        var pairId = sample.PairSampleId;
        var typeText = SampleType.DisplayNames.TryGetValue(sample.SampleType, out var displayName) ? displayName : "SCT 样";
        var twinText = string.IsNullOrEmpty(pairId) ? string.Empty : $"（兼任孪生 {pairId} 一并删除）";
        try
        {
            // 单事务级联删除本体 + 兼任孪生（同一物理样品双角色档案）及双方的标准值、控制限；
            // SCT_OperationLog 故意无外键，该样品的历史日志全部保留
            _samples.DeletePairWithChildren(sampleId);
        }
        catch (Exception ex)
        {
            // 档案删除失败：样品已离开货架、不会再抓取，残留档案须人工到样品档案页删除——走统一错误链并写失败留痕
            _errors.Collect(ErrorCodes.SampleDeleteFailed,
                $"样品 {sampleId} 已放置到{placementTarget}，档案删除失败，请到样品档案页手动删除（标准值/控制限随之级联）", sampleId, ex);
            WriteTrace(sampleId, $"放置到位（{placementTarget}）：{typeText}档案删除失败，待人工到样品档案页删除", "Fail");
            return sampleId;
        }

        // 队列联动：档案已删，本体与孪生排队中的关联任务一并移除（置已取消留痕；执行中/已终结不受影响）
        _engine.RemoveQueuedTasksBySample(sampleId);
        if (!string.IsNullOrEmpty(pairId))
        {
            _engine.RemoveQueuedTasksBySample(pairId);
        }

        WriteTrace(sampleId, $"放置到位（{placementTarget}）：{typeText}档案及级联的标准值/控制限已删除{twinText}，操作日志保留", "Success");
        _systemLog.Log("设备操作",
            $"归档放置（样品 {sampleId}）：已放入{placementTarget}，档案及级联的标准值/控制限已删除，操作日志保留");
        return sampleId;
    }

    /// <summary>归档留痕（一动作一行；SCT_OperationLog 无外键，样品删除后仍可按样品编号追溯）：操作类型 Archive，触发原因写明放置位与处置结果。</summary>
    private void WriteTrace(string sampleId, string reason, string resultStatus)
    {
        try
        {
            var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            _logs.Insert(new SctOperationLog
            {
                SampleId = sampleId,
                OperationType = SctTaskType.Archive,
                TriggerReason = reason,
                StartTime = now,
                OperationTime = now,
                ResultStatus = resultStatus,
            });
        }
        catch (Exception ex)
        {
            // 留痕写库失败不阻断处置主流程，但必须进错误链（禁止吞异常）
            _errors.Collect(ErrorCodes.SctSampleMaintainFailed, "归档留痕写入失败", sampleId, ex);
        }
    }
}
