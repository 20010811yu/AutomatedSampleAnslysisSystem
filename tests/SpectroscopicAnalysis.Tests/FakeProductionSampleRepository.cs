using SpectroscopicAnalysis.Host.Compatibility;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;

namespace SpectroscopicAnalysis.Tests;

/// <summary>Fake 生产样仓储：内存模拟 keyset 游标分页语义（与真实 SQL DESC LIMIT 后反转等价）。供 Dashboard 测试共用。</summary>
internal sealed class FakeProductionSampleRepository : IProductionSampleRepository
{
    public List<ProductionSample> Store { get; } = new();

    public List<AnalysisResult> Results { get; } = new();

    public IReadOnlyList<ProductionSample> GetPage(DateTime? createdOn, string? afterSampleId, string? beforeSampleId, int pageSize)
    {
        var query = Store.AsEnumerable();
        if (createdOn is not null)
        {
            var day = createdOn.Value.Date;
            query = query.Where(s => s.CreatedTime >= day && s.CreatedTime < day.AddDays(1));
        }

        // 与真实 SQL 一致：入库时间倒序（最新在前），(CreatedTime, SampleID) 复合游标防重漏
        var anchorId = afterSampleId ?? beforeSampleId;
        var anchorTime = anchorId is null
            ? null
            : Store.FirstOrDefault(s => s.SampleId == anchorId)?.CreatedTime;
        var backward = beforeSampleId is not null;

        if (afterSampleId is not null)
        {
            query = query.Where(s => s.CreatedTime < anchorTime
                || (s.CreatedTime == anchorTime && string.CompareOrdinal(s.SampleId, afterSampleId) < 0));
        }

        if (beforeSampleId is not null)
        {
            query = query.Where(s => s.CreatedTime > anchorTime
                || (s.CreatedTime == anchorTime && string.CompareOrdinal(s.SampleId, beforeSampleId) > 0));
        }

        var ordered = query.OrderByDescending(s => s.CreatedTime)
            .ThenByDescending(s => s.SampleId, StringComparer.Ordinal);
        if (backward)
        {
            // 与真实 SQL（ASC LIMIT 后反转）等价：游标之后（更新）的相邻一页，保持倒序返回
            return ordered.Reverse().Take(pageSize).ToList();
        }

        return ordered.Take(pageSize).ToList();
    }

    public int Count(DateTime? createdOn)
    {
        var query = Store.AsEnumerable();
        if (createdOn is not null)
        {
            var day = createdOn.Value.Date;
            query = query.Where(s => s.CreatedTime >= day && s.CreatedTime < day.AddDays(1));
        }

        return query.Count();
    }

    public void Insert(ProductionSample sample) => Store.Add(sample);

    public void UpdateStatus(string sampleId, string status, string? failureReason = null)
    {
        var sample = Store.FirstOrDefault(s => s.SampleId == sampleId);
        if (sample is not null)
        {
            sample.Status = status;
            if (failureReason is not null)
            {
                sample.FailureReason = failureReason;
            }
        }
    }

    public void InsertResult(AnalysisResult result) => Results.Add(result);

    /// <summary>判级回写：镜像真实仓储语义——单事务更新该样最新一条结果的 IsPass 与 GradedAlloy；
    /// 定级合格且 gradedAlloy 非空时同步回写 Production_Sample.AlloyType（纯铝自动定级落牌号）。</summary>
    public void UpdateLatestResultGrading(string sampleId, bool isPass, string? gradedAlloy = null)
    {
        var latest = GetResults(sampleId).FirstOrDefault();
        if (latest is not null)
        {
            latest.IsPass = isPass;
            if (!string.IsNullOrWhiteSpace(gradedAlloy))
            {
                latest.GradedAlloy = gradedAlloy;
            }
        }

        if (isPass && !string.IsNullOrWhiteSpace(gradedAlloy))
        {
            var sample = Store.FirstOrDefault(s => s.SampleId == sampleId);
            if (sample is not null)
            {
                sample.AlloyType = gradedAlloy;
            }
        }
    }

    /// <summary>归档位置回写：镜像真实仓储语义——更新该样最新一条结果的 ArchivePosition。</summary>
    public void UpdateLatestResultArchivePosition(string sampleId, string archivePosition)
    {
        var latest = GetResults(sampleId).FirstOrDefault();
        if (latest is not null)
        {
            latest.ArchivePosition = archivePosition;
        }
    }

    public IReadOnlyList<AnalysisResult> GetResults(string sampleId) =>
        Results.Where(r => r.SampleId == sampleId).OrderByDescending(r => r.OperationTime).ToList();

    public IReadOnlyList<ProductionSample> GetAll() =>
        Store.OrderByDescending(s => s.CreatedTime)
             .ThenBy(s => s.SampleId, StringComparer.Ordinal)
             .ToList();

    public IReadOnlyList<AnalysisResult> GetAllResults() =>
        Results.OrderByDescending(r => r.OperationTime).ThenByDescending(r => r.ResultId).ToList();

    public void DeleteWithResults(string sampleId)
    {
        Store.RemoveAll(s => s.SampleId == sampleId);
        Results.RemoveAll(r => r.SampleId == sampleId);
    }
}
