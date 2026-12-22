namespace SpectroscopicAnalysis.Host.SampleManager;

/// <summary>
/// SCT 样归档处置服务抽象（任务清单第四节第 8 条「归档管理：归档盒放置指令、更新样品档案与轨迹日志」）：
/// 机器人把货架A / 货架B 上的 SCT 样放置到归档位（归档盒）或废料位（废料滑槽）后，样品离开货架、不再抓取——
/// 服务负责其档案收尾：级联删除档案与标准值 / 控制限（操作日志保留并补记归档留痕）、移除其排队任务、
/// 发布样品数据变更通知（货架示意图 / 三维货架对应库位即时腾空）。UI 层（三维监控 VM）仅依赖本接口（MVVM 分层）。
/// </summary>
public interface ISctSampleArchiveService
{
    /// <summary>
    /// 样品放置到位后的档案处置：按货架库位号找到该库位上的 SCT 样 → 单事务级联删除本体、兼任孪生（同一物理样品）及双方的标准值、控制限
    /// （<c>SCT_OperationLog</c> 故意无外键，历史日志全部保留）→ 移除本体与孪生排队中的任务 → 补记一条归档留痕（操作类型 <see cref="SctStrategy.SctTaskType.Archive"/>）
    /// → 发布样品数据变更通知。该库位无 SCT 样（空位，或手动进料位 / 进料带位等不绑定档案的生产样）时不做任何处置、不发布通知。
    /// I/O 在后台线程执行；失败经统一错误链上报（错误码 5005）并写失败留痕，不向调用方抛出。
    /// </summary>
    /// <param name="rackPosition">货架库位号（如 A05 / B12）。</param>
    /// <param name="placementTarget">放置位描述（如「归档盒3」「废料滑槽」），写入归档留痕。</param>
    /// <returns>被处置的样品编号；库位无 SCT 样时为 null。</returns>
    Task<string?> ArchivePlacedAsync(string rackPosition, string placementTarget);
}
