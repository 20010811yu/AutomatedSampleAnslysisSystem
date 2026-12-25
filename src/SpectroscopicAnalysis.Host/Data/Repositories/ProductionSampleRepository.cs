using Microsoft.Data.Sqlite;
using SpectroscopicAnalysis.Host.Data.Database;
using SpectroscopicAnalysis.Host.Data.Models;

namespace SpectroscopicAnalysis.Host.Data.Repositories;

/// <summary>生产样品档案仓储实现：参数化 SQL + keyset 游标分页（开发规范第 5 节）。</summary>
public sealed class ProductionSampleRepository : IProductionSampleRepository
{
    private const string SelectColumns =
        "SampleID, SampleType, AlloyType, AssociatedMethod, Status, CreatedTime, Remark, FailureReason, Diameter, FeedPosition";

    private readonly Db _db;

    public ProductionSampleRepository(Db db) => _db = db;

    /// <summary>生产样游标分页：按入库时间倒序（最新在前），(CreatedTime, SampleID) 复合游标防重漏；
    /// afterSampleId/beforeSampleId 传行内 SampleID，方法内部换算其时间作游标，每次仅取 pageSize 条。</summary>
    public IReadOnlyList<ProductionSample> GetPage(DateTime? createdOn, string? afterSampleId, string? beforeSampleId, int pageSize)
    {
        var list = new List<ProductionSample>();
        using var conn = _db.Open();
        // 游标行的时间（复合排序键的一部分）；游标行不存在时取 NULL（等价于从头/尾开始）
        DateTime? anchorTime = null;
        var anchorId = afterSampleId ?? beforeSampleId;
        if (anchorId is not null)
        {
            using var anchorCmd = conn.CreateCommand();
            anchorCmd.CommandText = "SELECT CreatedTime FROM Production_Sample WHERE SampleID = $id";
            anchorCmd.Parameters.AddWithValue("$id", anchorId);
            anchorTime = anchorCmd.ExecuteScalar() is string raw ? DateTime.Parse(raw) : null;
        }

        using var cmd = conn.CreateCommand();
        // 向后翻（after）：取游标之前（更旧）的 pageSize 条；向前翻（before）：取游标之后（更新）的最后一页
        var backward = beforeSampleId is not null;
        var anchor = FormatTime(anchorTime);
        cmd.CommandText = $"""
            SELECT {SelectColumns} FROM Production_Sample
            WHERE ($day IS NULL OR (CreatedTime >= $day AND CreatedTime < $dayNext))
              AND ($after IS NULL OR (CreatedTime < $afterTime OR (CreatedTime = $afterTime AND SampleID < $after)))
              AND ($before IS NULL OR (CreatedTime > $beforeTime OR (CreatedTime = $beforeTime AND SampleID > $before)))
            ORDER BY CreatedTime {(backward ? "ASC" : "DESC")}, SampleID {(backward ? "ASC" : "DESC")}
            LIMIT $limit
            """;
        BindDate(cmd, createdOn);
        cmd.Parameters.AddWithValue("$after", (object?)afterSampleId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$afterTime", (object?)(afterSampleId is null ? null : anchor) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$before", (object?)beforeSampleId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$beforeTime", (object?)(beforeSampleId is null ? null : anchor) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$limit", pageSize);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(Map(reader));
        }

        if (backward)
        {
            list.Reverse();
        }

        return list;
    }

    /// <summary>符合条件的生产样总数（分页页数计算）。</summary>
    public int Count(DateTime? createdOn)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM Production_Sample
            WHERE ($day IS NULL OR (CreatedTime >= $day AND CreatedTime < $dayNext))
            """;
        BindDate(cmd, createdOn);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>全量生产样（样品档案页台账缓存用；按 SampleID 升序）。</summary>
    public IReadOnlyList<ProductionSample> GetAll()
    {
        var list = new List<ProductionSample>();
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        // 生产样档案排序：按入库时间倒序（同时间按 SampleID 稳定排列）
        cmd.CommandText = $"SELECT {SelectColumns} FROM Production_Sample ORDER BY CreatedTime DESC, SampleID";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(Map(reader));
        }

        return list;
    }

    /// <summary>全量分析结果（按 OperationTime 倒序）。</summary>
    public IReadOnlyList<AnalysisResult> GetAllResults()
    {
        var list = new List<AnalysisResult>();
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT ResultID, SampleID, RawIntensity,
                   Corrected_Al,
                   Corrected_Si,
                   Corrected_Fe,
                   Corrected_Cu,
                   Corrected_Mg,
                   Corrected_Zn,
                   Corrected_Mn,
                   Corrected_Ti,
                   Corrected_V,
                   Corrected_Ga,
                   CoeffVersion, IsPass, ResultStatus, ArchivePosition, OperationTime, GradedAlloy
            FROM Analysis_Result ORDER BY OperationTime DESC, ResultID DESC
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(MapResult(reader));
        }

        return list;
    }

    public void Insert(ProductionSample sample)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO Production_Sample (SampleID, SampleType, AlloyType,
                AssociatedMethod, Diameter, FeedPosition, Status, CreatedTime, Remark, FailureReason)
            VALUES ($id, $type, $alloy, $method, $diameter, $feed, $status,
                COALESCE($created, datetime('now','localtime')), $remark, $failure)
            """;
        Fill(cmd, sample);
        cmd.ExecuteNonQuery();
    }

    /// <summary>更新生产样状态；failureReason 非空时写入失败原因，为空时不清空原值。</summary>
    public void UpdateStatus(string sampleId, string status, string? failureReason = null)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Production_Sample
            SET Status = $status,
                FailureReason = CASE WHEN $failure IS NULL THEN FailureReason ELSE $failure END
            WHERE SampleID = $id
            """;
        cmd.Parameters.AddWithValue("$id", sampleId);
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$failure", (object?)failureReason ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void InsertResult(AnalysisResult result)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Analysis_Result (SampleID, RawIntensity,
                Corrected_Al, Corrected_Si, Corrected_Fe, Corrected_Cu, Corrected_Mg, Corrected_Zn, Corrected_Mn, Corrected_Ti, Corrected_V, Corrected_Ga,
                CoeffVersion, IsPass, ResultStatus, ArchivePosition, OperationTime, GradedAlloy)
            VALUES ($id, $raw,
                $c_Al, $c_Si, $c_Fe, $c_Cu, $c_Mg, $c_Zn, $c_Mn, $c_Ti, $c_V, $c_Ga,
                $coeff, $pass, $status,
                $archive, COALESCE($time, datetime('now','localtime')), $gradedAlloy)
            """;
        cmd.Parameters.AddWithValue("$id", result.SampleId);
        cmd.Parameters.AddWithValue("$raw", (object?)result.RawIntensity ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c_Al", (object?)result.CorrectedElements.GetValueOrDefault("Al") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c_Si", (object?)result.CorrectedElements.GetValueOrDefault("Si") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c_Fe", (object?)result.CorrectedElements.GetValueOrDefault("Fe") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c_Cu", (object?)result.CorrectedElements.GetValueOrDefault("Cu") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c_Mg", (object?)result.CorrectedElements.GetValueOrDefault("Mg") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c_Zn", (object?)result.CorrectedElements.GetValueOrDefault("Zn") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c_Mn", (object?)result.CorrectedElements.GetValueOrDefault("Mn") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c_Ti", (object?)result.CorrectedElements.GetValueOrDefault("Ti") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c_V", (object?)result.CorrectedElements.GetValueOrDefault("V") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c_Ga", (object?)result.CorrectedElements.GetValueOrDefault("Ga") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$coeff", (object?)result.CoeffVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pass", result.IsPass ? 1 : 0);
        cmd.Parameters.AddWithValue("$status", result.ResultStatus);
        cmd.Parameters.AddWithValue("$archive", (object?)result.ArchivePosition ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$time", (object?)FormatTime(result.OperationTime) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$gradedAlloy", (object?)result.GradedAlloy ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 判级回写（单事务）：更新该样最新一条分析结果的 IsPass 与 GradedAlloy；
    /// 当定级合格且 gradedAlloy 非空时，同步回写 Production_Sample.AlloyType（纯铝自动定级落牌号）。
    /// </summary>
    public void UpdateLatestResultGrading(string sampleId, bool isPass, string? gradedAlloy = null)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE Analysis_Result
                SET IsPass = $pass,
                    GradedAlloy = COALESCE($gradedAlloy, GradedAlloy)
                WHERE ResultId = (
                    SELECT ResultId FROM Analysis_Result WHERE SampleID = $id
                    ORDER BY datetime(OperationTime) DESC, ResultId DESC LIMIT 1)
                """;
            cmd.Parameters.AddWithValue("$id", sampleId);
            cmd.Parameters.AddWithValue("$pass", isPass ? 1 : 0);
            cmd.Parameters.AddWithValue("$gradedAlloy", (object?)gradedAlloy ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        if (isPass && !string.IsNullOrWhiteSpace(gradedAlloy))
        {
            using var updateSample = conn.CreateCommand();
            updateSample.Transaction = tx;
            updateSample.CommandText = "UPDATE Production_Sample SET AlloyType = $alloy WHERE SampleID = $id";
            updateSample.Parameters.AddWithValue("$id", sampleId);
            updateSample.Parameters.AddWithValue("$alloy", gradedAlloy);
            updateSample.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>更新该样最新一条分析结果的归档位置（归档放置完成后的去向回写）。</summary>
    public void UpdateLatestResultArchivePosition(string sampleId, string archivePosition)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Analysis_Result
            SET ArchivePosition = $archive
            WHERE ResultId = (
                SELECT ResultId FROM Analysis_Result WHERE SampleID = $id
                ORDER BY datetime(OperationTime) DESC, ResultId DESC LIMIT 1)
            """;
        cmd.Parameters.AddWithValue("$id", sampleId);
        cmd.Parameters.AddWithValue("$archive", archivePosition);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AnalysisResult> GetResults(string sampleId)
    {
        var list = new List<AnalysisResult>();
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT ResultID, SampleID, RawIntensity,
                   Corrected_Al,
                   Corrected_Si,
                   Corrected_Fe,
                   Corrected_Cu,
                   Corrected_Mg,
                   Corrected_Zn,
                   Corrected_Mn,
                   Corrected_Ti,
                   Corrected_V,
                   Corrected_Ga,
                   CoeffVersion, IsPass, ResultStatus, ArchivePosition, OperationTime, GradedAlloy
            FROM Analysis_Result WHERE SampleID = $id ORDER BY OperationTime DESC
            """;
        cmd.Parameters.AddWithValue("$id", sampleId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(MapResult(reader));
        }

        return list;
    }

    /// <summary>事务级联删除：先删分析结果再删档案，任一失败整体回滚。</summary>
    public void DeleteWithResults(string sampleId)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        foreach (var table in new[] { "Analysis_Result", "Production_Sample" })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {table} WHERE SampleID = $id";
            cmd.Parameters.AddWithValue("$id", sampleId);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>列序：0-2 公共列，3-12 元素最终浓度列（Al Si Fe Cu Mg Zn Mn Ti V Ga），13+ 系数/判定/归档/时间。</summary>
    private static AnalysisResult MapResult(SqliteDataReader r)
    {
        var result = new AnalysisResult
        {
            ResultId = r.GetInt64(0),
            SampleId = r.GetString(1),
            RawIntensity = r.IsDBNull(2) ? null : r.GetString(2),
            CoeffVersion = r.IsDBNull(13) ? null : r.GetInt32(13),
            IsPass = r.GetInt64(14) != 0,
            ResultStatus = r.GetString(15),
            ArchivePosition = r.IsDBNull(16) ? null : r.GetString(16),
            OperationTime = ParseTime(r, 17),
            GradedAlloy = r.IsDBNull(18) ? null : r.GetString(18),
        };
        for (var i = 0; i < ResultElementColumns.Length; i++)
        {
            var ci = 3 + i;
            result.CorrectedElements[ResultElementColumns[i]] = r.IsDBNull(ci) ? null : r.GetDouble(ci);
        }
        return result;
    }

    /// <summary>元素最终浓度列的元素名顺序（与 SQL 列序一致）。</summary>
    internal static readonly string[] ResultElementColumns = { "Al", "Si", "Fe", "Cu", "Mg", "Zn", "Mn", "Ti", "V", "Ga" };

    private static void BindDate(SqliteCommand cmd, DateTime? createdOn)
    {
        cmd.Parameters.AddWithValue("$day", (object?)createdOn?.Date.ToString("yyyy-MM-dd HH:mm:ss") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dayNext", (object?)createdOn?.Date.AddDays(1).ToString("yyyy-MM-dd HH:mm:ss") ?? DBNull.Value);
    }

    private static void Fill(SqliteCommand cmd, ProductionSample sample)
    {
        cmd.Parameters.AddWithValue("$id", sample.SampleId);
        cmd.Parameters.AddWithValue("$type", sample.SampleType);
        cmd.Parameters.AddWithValue("$alloy", (object?)sample.AlloyType ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$method", (object?)sample.AssociatedMethod ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$diameter", (object?)sample.Diameter ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$feed", (object?)sample.FeedPosition ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$status", sample.Status);
        cmd.Parameters.AddWithValue("$created", (object?)FormatTime(sample.CreatedTime) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$remark", (object?)sample.Remark ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$failure", (object?)sample.FailureReason ?? DBNull.Value);
    }

    private static ProductionSample Map(SqliteDataReader r) => new()
    {
        SampleId = r.GetString(0),
        SampleType = r.GetString(1),
        AlloyType = r.IsDBNull(2) ? null : r.GetString(2),
        AssociatedMethod = r.IsDBNull(3) ? null : r.GetString(3),
        Status = r.GetString(4),
        CreatedTime = ParseTime(r, 5),
        Remark = r.IsDBNull(6) ? null : r.GetString(6),
        FailureReason = r.IsDBNull(7) ? null : r.GetString(7),
        Diameter = r.IsDBNull(8) ? null : r.GetDouble(8),
        FeedPosition = r.IsDBNull(9) ? null : r.GetString(9),
    };

    private static string? FormatTime(DateTime? time) =>
        time?.ToString("yyyy-MM-dd HH:mm:ss");

    private static DateTime? ParseTime(SqliteDataReader r, int ordinal) =>
        r.IsDBNull(ordinal) ? null : DateTime.Parse(r.GetString(ordinal));
}
