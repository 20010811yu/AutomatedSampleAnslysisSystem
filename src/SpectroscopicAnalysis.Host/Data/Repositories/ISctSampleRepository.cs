using SpectroscopicAnalysis.Host.Data.Models;

namespace SpectroscopicAnalysis.Host.Data.Repositories;

/// <summary>SCT 样品档案仓储（其余 4 表仓储随 D4 按同一模式补齐）。</summary>
public interface ISctSampleRepository
{
    SctSample? GetById(string sampleId);

    IReadOnlyList<SctSample> GetAll();

    void Insert(SctSample sample);

    void Update(SctSample sample);

    void Delete(string sampleId);

    /// <summary>
    /// 删除样品及其外键子数据（标准值、控制限），单事务执行；
    /// SCT_OperationLog 保留（审计追溯）。样品不存在时静默成功。
    /// </summary>
    void DeleteWithChildren(string sampleId);

    /// <summary>
    /// 删除样品及其兼任孪生（PairSampleId 互指，任一方删除对方同步删除）及双方外键子数据，
    /// 单事务执行；SCT_OperationLog 保留（审计追溯）。孪生不存在时退化为仅删本体。
    /// </summary>
    void DeletePairWithChildren(string sampleId);

    /// <summary>激发完成后持久化使用结果：次数 +1、当前厚度、状态、上次使用时间（事务内更新）。</summary>
    void UpdateAfterSpark(string sampleId, double currentThickness, string status, DateTime usedAt);
}
