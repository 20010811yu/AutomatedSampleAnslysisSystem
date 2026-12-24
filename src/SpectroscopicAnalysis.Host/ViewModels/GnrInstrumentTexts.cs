using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>
/// GNR 协议枚举中文描述（协议表 1-1/1-2/1-3）：调试页状态展示与主控台三维监控 GNR 卡共用。
/// 纯文本映射，不含 WPF 类型（开发规范 3.3）。
/// </summary>
public static class GnrInstrumentTexts
{
    /// <summary>仪器状态中文描述（100 响应 ID_STATUS）。</summary>
    public static string DescribeStatus(GnrInstrumentStatus status) => status switch
    {
        GnrInstrumentStatus.Invalid => "无效",
        GnrInstrumentStatus.NotReady => "未就绪",
        GnrInstrumentStatus.ReadyWaitingSample => "就绪（等待放置样品）",
        GnrInstrumentStatus.Processing => "处理中（火花激发）",
        GnrInstrumentStatus.ReadyNewCycle => "就绪（可开始新流程）",
        _ => $"未知（{(int)status}）",
    };

    /// <summary>流程类型中文描述（100 响应 ID_CYCLE）。</summary>
    public static string DescribeCycleType(GnrCycleType cycle) => cycle switch
    {
        GnrCycleType.Undefined => "未定义",
        GnrCycleType.Analysis => "分析",
        GnrCycleType.Standardization => "标准化",
        GnrCycleType.ControlCheck => "控样检查",
        _ => $"未知（{(int)cycle}）",
    };

    /// <summary>错误信息中文描述（100 响应 ERROR_INFO）。</summary>
    public static string DescribeErrorInfo(GnrSparkErrorInfo error) => error switch
    {
        GnrSparkErrorInfo.Invalid => "无效",
        GnrSparkErrorInfo.NoError => "无错误",
        GnrSparkErrorInfo.SparkInterrupted => "火花激发中断",
        GnrSparkErrorInfo.SparkAbnormal => "火花异常",
        _ => $"未知（{(int)error}）",
    };
}
