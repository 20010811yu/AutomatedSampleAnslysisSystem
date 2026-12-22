using SpectroscopicAnalysis.Host.Data.Repositories;

namespace SpectroscopicAnalysis.Host.SampleManager;

/// <summary>
/// 样品注册服务抽象（任务清单"入库初始化"：校验 → 查重 → 入库）。
/// 生产样入库后自动入队生产样分析任务；SCT 样（标准样/检查样/控样）仅入库即用，不进入任务队列
/// （SCT 操作由策略引擎按触发机制选样下发）。供样品档案页与主控台等入口共用；UI 层仅依赖本接口（MVVM 分层）。
/// </summary>
public interface ISampleRegistrationService
{
    /// <summary>
    /// 注册样品：表单校验 → 编号/架位查重 → Insert（事务由仓储保证）；
    /// 生产样自动入队生产分析任务，SCT 样不入队。
    /// 成功返回 null；失败返回就地展示的错误提示（已同步采集错误链 5003/5004）。
    /// </summary>
    Task<string?> RegisterAsync(SampleRegisterForm form);
}
