using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.SampleManager;

/// <summary>
/// SCT 样品启动自查（程序启动后一次性扫描）：需测高（厚度未知/达测高周期）与过薄禁用（报废待更换）
/// 的样品不具备分析条件，逐条进报警链路（报警面板展示，附货架号便于到架处理），不改变样品状态。
/// </summary>
public sealed class SctSampleStartupSelfCheck
{
    private readonly ISctSampleRepository _samples;
    private readonly IErrorCollector _errors;
    private readonly LoggingAlarm.ISystemLogCollector _systemLog;

    public SctSampleStartupSelfCheck(
        ISctSampleRepository samples,
        IErrorCollector errors,
        LoggingAlarm.ISystemLogCollector systemLog)
    {
        _samples = samples;
        _errors = errors;
        _systemLog = systemLog;
    }

    /// <summary>执行自查：返回待处理样品条数（0 = 全部正常）。DB 就绪后调用（EnsureCreated 之后），同步纯读。</summary>
    public int Run()
    {
        // 库刚建表可能尚无样品：GetAll 为空即直接完成（自查留痕一次，便于追溯该机制确实执行过）
        var abnormal = _samples.GetAll()
            .Where(s => s.Status is SampleStatus.NeedMeasure or SampleStatus.Disabled)
            .ToList();
        foreach (var sample in abnormal)
        {
            var rack = string.IsNullOrWhiteSpace(sample.RackPosition) ? "未登记" : sample.RackPosition!.Trim();
            // 需测高与过薄（禁用报废）分别给可行动的处置提示
            var message = sample.Status == SampleStatus.Disabled
                ? $"样品 {sample.SampleId} 过薄已禁用报废，请更换样品（货架 {rack}）"
                : $"样品 {sample.SampleId} 需测高（厚度未知或达测高周期），请先测高恢复可用（货架 {rack}）";
            _errors.Collect(ErrorCodes.SctSampleStartupCheck, message, sample.SampleId);
        }

        _systemLog.Log("应用", abnormal.Count == 0
            ? "SCT 样品启动自查完成：全部正常"
            : $"SCT 样品启动自查完成：{abnormal.Count} 条待处理（已进报警面板）");
        return abnormal.Count;
    }
}
