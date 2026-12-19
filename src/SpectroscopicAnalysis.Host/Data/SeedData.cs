using Microsoft.Data.Sqlite;
using SpectroscopicAnalysis.Host.Correction;
using SpectroscopicAnalysis.Host.Data.Database;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;

namespace SpectroscopicAnalysis.Host.Data;

/// <summary>
/// 演示种子数据：标样按电解铝厂行业标配（标准样 3、控制样 6 低/中/高各 2、控样 8 合金系列，
/// 总 17 块；架位对齐货架示意 A01–A25）；单事务、幂等，仅空库注入。
/// </summary>
public sealed class SeedData
{
    private readonly Db _db;
    private readonly ISctSampleRepository _samples;

    public SeedData(Db db, ISctSampleRepository samples)
    {
        _db = db;
        _samples = samples;
    }

    /// <summary>
    /// 仅空库首次注入演示数据：两张主档表（SCT_Sample 与 Production_Sample）都为空才播种。
    /// 库中一旦有数据（含删除后残留）不再重播——删除的数据不会在下次启动恢复；生产数据由人工录入替代。
    /// </summary>
    public void SeedIfEmpty()
    {
        using var conn = _db.Open();
        foreach (var table in new[] { "SCT_Sample", "Production_Sample" })
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
            if ((long)cmd.ExecuteScalar()! > 0)
            {
                return;     // 任一主档表非空即视为已有数据，不播种
            }
        }

        SeedDemo();
    }

    /// <summary>操作日志种子行数（无外键表，承担大部分数据量；标样收敛到 17 块标配后由本表保住全表总量 > 10 万行）。</summary>
    private const int LogSeedCount = 80000;

    /// <summary>生产样种子条数（少量演示数据；全部为已完成样，每样带 1~2 条分析结果）。</summary>
    private const int ProductionSeedTargetCount = 40;

    /// <summary>
    /// 注入演示样品与各子表数据（INSERT OR IGNORE 幂等，单事务）。
    /// 标样配置按电解铝厂行业标准（任务清单补充）：标准样 3 块（2–4）、控制样 6 块低/中/高各 2（3–6）、
    /// 控样 8 个合金系列（5–10），总 17 块（12–25）；架位全部落在货架示意 A01–A25（货架A，RackDirectory 5×5）+ 货架B B01–B32。
    /// </summary>
    public void SeedDemo()
    {
        var samples = new List<SctSample>
        {
            // 标准样（Setting-up/漂移校正样）×3：适中含量、稳定性好，日常标准化用
            new() { SampleId = "SUS-101", SampleType = SampleType.SettingUp, RackPosition = "A01", InitialThickness = 12.0, CurrentThickness = 11.8, MinThickness = 8.0, Diameter = 50.0, UsageCount = 18, MaxUsageCount = 50, Status = SampleStatus.Normal, LastUseTime = DateTime.Parse("2026-11-09 08:02"), LastHeightCheckTime = DateTime.Parse("2026-11-08 08:00") },
            new() { SampleId = "SUS-102", SampleType = SampleType.SettingUp, RackPosition = "A02", InitialThickness = 11.5, CurrentThickness = 11.4, MinThickness = 8.0, Diameter = 50.0, UsageCount = 12, MaxUsageCount = 50, Status = SampleStatus.Normal, LastUseTime = DateTime.Parse("2026-11-09 09:40"), LastHeightCheckTime = DateTime.Parse("2026-11-07 08:00") },
            new() { SampleId = "SUS-103", SampleType = SampleType.SettingUp, RackPosition = "A03", InitialThickness = 12.0, CurrentThickness = 8.5, MinThickness = 8.0, Diameter = 50.0, UsageCount = 48, MaxUsageCount = 50, Status = SampleStatus.NeedMeasure, LastUseTime = DateTime.Parse("2026-11-09 10:12"), LastHeightCheckTime = DateTime.Parse("2026-11-05 14:20") },
            // 控制样/检查样（Control Sample）×6：覆盖纯铝/变形铝/铸造铝三大类别牌号，与生产样/控样一致
            new() { SampleId = "CTL-101", SampleType = SampleType.Control, AlloyType = "纯铝-Al99.85", RackPosition = "A06", InitialThickness = 17.0, CurrentThickness = 16.9, MinThickness = 6.0, Diameter = 50.0, UsageCount = 22, MaxUsageCount = 60, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-11-06 08:00") },
            new() { SampleId = "CTL-102", SampleType = SampleType.Control, AlloyType = "纯铝-Al99.70", RackPosition = "A07", InitialThickness = 17.5, CurrentThickness = 17.5, MinThickness = 6.0, Diameter = 50.0, UsageCount = 0, MaxUsageCount = 60, Status = SampleStatus.Normal },
            new() { SampleId = "CTL-103", SampleType = SampleType.Control, AlloyType = "变形铝-1060", RackPosition = "A08", InitialThickness = 19.0, CurrentThickness = 18.6, MinThickness = 6.0, Diameter = 55.0, UsageCount = 41, MaxUsageCount = 60, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-11-08 08:00") },
            new() { SampleId = "CTL-104", SampleType = SampleType.Control, AlloyType = "变形铝-3003", RackPosition = "A09", InitialThickness = 18.5, CurrentThickness = 18.2, MinThickness = 6.0, Diameter = 55.0, UsageCount = 15, MaxUsageCount = 60, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-11-04 08:00") },
            new() { SampleId = "CTL-105", SampleType = SampleType.Control, AlloyType = "铸造铝-ZL101-S", RackPosition = "A10", InitialThickness = 18.0, CurrentThickness = 17.8, MinThickness = 6.0, Diameter = 60.0, UsageCount = 9, MaxUsageCount = 60, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-11-08 08:00") },
            new() { SampleId = "CTL-106", SampleType = SampleType.Control, AlloyType = "铸造铝-ZL104-S", RackPosition = "A11", InitialThickness = 18.0, CurrentThickness = 17.6, MinThickness = 6.0, Diameter = 60.0, UsageCount = 30, MaxUsageCount = 60, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-11-03 08:00") },
            // 控样（Type Standardization）×8：覆盖纯铝/变形铝/铸造铝三大类别，AlloyType 与
            // 注册表单合成格式一致（"类别-牌号"，如"纯铝-Al99.70"/"铸造铝-ZL104-S"），保证生产样合金切换可精确匹配
            new() { SampleId = "TS-AL9985", SampleType = SampleType.TypeStd, AlloyType = "纯铝-Al99.85", RackPosition = "A12", InitialThickness = 15.0, CurrentThickness = 14.7, MinThickness = 7.0, Diameter = 50.0, UsageCount = 28, MaxUsageCount = 40, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-10-30 16:00") },
            new() { SampleId = "TS-AL9970", SampleType = SampleType.TypeStd, AlloyType = "纯铝-Al99.70", RackPosition = "A13", InitialThickness = 16.0, CurrentThickness = 15.5, MinThickness = 7.0, Diameter = 50.0, UsageCount = 8, MaxUsageCount = 40, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-11-02 09:30") },
            new() { SampleId = "TS-1060", SampleType = SampleType.TypeStd, AlloyType = "变形铝-1060", RackPosition = "A14", InitialThickness = 15.5, CurrentThickness = 15.2, MinThickness = 7.0, Diameter = 45.0, UsageCount = 20, MaxUsageCount = 40, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-11-01 09:30") },
            new() { SampleId = "TS-3003", SampleType = SampleType.TypeStd, AlloyType = "变形铝-3003", RackPosition = "A15", InitialThickness = 16.0, CurrentThickness = 15.2, MinThickness = 7.0, Diameter = 45.0, UsageCount = 12, MaxUsageCount = 40, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-11-01 09:30") },
            new() { SampleId = "TS-5052", SampleType = SampleType.TypeStd, AlloyType = "变形铝-5052", RackPosition = "A16", InitialThickness = 15.0, CurrentThickness = 14.9, MinThickness = 7.0, Diameter = 45.0, UsageCount = 5, MaxUsageCount = 40, Status = SampleStatus.Normal },
            new() { SampleId = "TS-6063", SampleType = SampleType.TypeStd, AlloyType = "变形铝-6063", RackPosition = "A17", InitialThickness = 16.5, CurrentThickness = 16.0, MinThickness = 7.0, Diameter = 45.0, UsageCount = 35, MaxUsageCount = 40, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-10-28 16:00") },
            new() { SampleId = "TS-ZL101S", SampleType = SampleType.TypeStd, AlloyType = "铸造铝-ZL101-S", RackPosition = "A18", InitialThickness = 16.0, CurrentThickness = 15.6, MinThickness = 7.0, Diameter = 60.0, UsageCount = 17, MaxUsageCount = 40, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-11-05 09:30") },
            new() { SampleId = "TS-ZL104S", SampleType = SampleType.TypeStd, AlloyType = "铸造铝-ZL104-S", RackPosition = "A19", InitialThickness = 16.0, CurrentThickness = 15.2, MinThickness = 7.0, Diameter = 60.0, UsageCount = 12, MaxUsageCount = 40, Status = SampleStatus.Normal, LastHeightCheckTime = DateTime.Parse("2026-11-01 09:30") },
        };

        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();

        foreach (var s in samples)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR IGNORE INTO SCT_Sample (SampleID, SampleType, AlloyType, RackPosition,
                    InitialThickness, CurrentThickness, MinThickness, Diameter, UsageCount, MaxUsageCount,
                    Status, LastUseTime, LastHeightCheckTime, IsActive)
                VALUES ($id, $type, $alloy, $rack, $initThk, $curThk, $minThk, $diameter, $usage, $maxUsage,
                    $status, $lastUse, $lastHeight, 1)
                """;
            cmd.Parameters.AddWithValue("$id", s.SampleId);
            cmd.Parameters.AddWithValue("$type", s.SampleType);
            cmd.Parameters.AddWithValue("$alloy", (object?)s.AlloyType ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$rack", (object?)s.RackPosition ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$initThk", s.InitialThickness);
            cmd.Parameters.AddWithValue("$curThk", s.CurrentThickness);
            cmd.Parameters.AddWithValue("$minThk", s.MinThickness);
            cmd.Parameters.AddWithValue("$diameter", (object?)s.Diameter ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$usage", s.UsageCount);
            cmd.Parameters.AddWithValue("$maxUsage", s.MaxUsageCount);
            cmd.Parameters.AddWithValue("$status", s.Status);
            cmd.Parameters.AddWithValue("$lastUse", (object?)s.LastUseTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$lastHeight", (object?)s.LastHeightCheckTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        // 标准样-102 标准值（演示）
        InsertCertifiedValue(conn, tx, "SUS-102", "Si", 0.0812, 0.0008);
        InsertCertifiedValue(conn, tx, "SUS-102", "Fe", 0.2045, 0.0015);
        InsertCertifiedValue(conn, tx, "SUS-102", "Cu", 0.0018, 0.0002);

        // 控制样-103 控制限（±2σ 示例）
        InsertControlLimit(conn, tx, "CTL-103", "Si", 0.90, 0.70, "Sigma");
        InsertControlLimit(conn, tx, "CTL-103", "Fe", 0.28, 0.14, "Sigma");
        InsertControlLimit(conn, tx, "CTL-103", "Mg", 1.05, 0.85, "Sigma");

        // 批量子表数据：标准值/控制限/校正系数/操作日志各 ≥5000 行（确定性生成）
        SeedBulkSubTables(conn, tx, samples);

        // 生产样独立档案表：≥10000 条（多日期入库）+ 分析结果（每样 1~2 条）
        SeedProductionSamples(conn, tx);

        tx.Commit();
    }

    /// <summary>
    /// 批量生成子表演示数据（确定性：按索引取模，每次种子一致；标样为 17 块行业标配，见 SeedDemo）：
    /// 标准值 = 每样品 2 个元素 × 17 样品 = 34 行；
    /// 控制限 = 6 块控制样 × 5 元素（轮转）= 30 行；
    /// 校正系数 = 4 方法 × 10 元素 × 125 版本 = 5000 行（来源轮转标准样/控样共 11 块）；
    /// 操作日志 = 80000 行（轮转类型/结果状态，时间递减，样品轮转 17 块）。
    /// </summary>
    private static void SeedBulkSubTables(SqliteConnection conn, SqliteTransaction tx, List<SctSample> samples)
    {
        var elements = new[] { "Si", "Fe", "Cu", "Mg", "Mn", "Zn", "Cr", "Ni", "Ti", "V" };
        var methods = new[] { "GB/T 7999-A", "GB/T 7999-B", "ASTM E1251-A", "ASTM E1251-B" };
        var opTypes = new[] { "Standardization", "ControlCheck", "HeightMeasure" };
        var controlSamples = samples.Where(s => s.SampleType == SampleType.Control).ToList();
        var baseTime = DateTime.Parse("2026-11-10 08:00");

        // 标准值：每个样品 2 个元素（轮转取元素表），34 行
        for (var i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            InsertCertifiedValue(conn, tx, s.SampleId, elements[i % elements.Length], 0.05 + (i % 90) / 100.0, 0.001 + (i % 5) / 10000.0);
            InsertCertifiedValue(conn, tx, s.SampleId, elements[(i + 3) % elements.Length], 0.10 + (i % 50) / 100.0, 0.002 + (i % 3) / 10000.0);
        }

        // 控制限：6 块控制样 × 5 个元素（轮转）= 30 行
        for (var i = 0; i < controlSamples.Count; i++)
        {
            var s = controlSamples[i];
            for (var j = 0; j < 5; j++)
            {
                var element = elements[(i + j) % elements.Length];
                var upper = 0.60 + ((i + j) % 20) / 20.0;
                var limitType = ((i + j) % 3) switch { 0 => "Sigma", 1 => "Percent", _ => "Absolute" };
                InsertControlLimit(conn, tx, s.SampleId, element, upper, upper - 0.20, limitType);
            }
        }

        // 校正系数：4 方法 × 10 元素 × 125 版本 = 5000 行（来源必填，轮转标准样/控样）
        SeedCoefficients(conn, tx, samples);

        // 操作日志：80000 行（类型/结果轮转，时间按小时递减，关联样品轮转；无外键表承担主要数据量）
        for (var i = 0; i < LogSeedCount; i++)
        {
            var opType = opTypes[i % opTypes.Length];
            var status = (i % 10) switch { 8 => "Warning", 9 => "Fail", _ => "Success" };
            var reason = opType switch
            {
                "Standardization" => i % 4 == 0 ? "类型标准化超期" : "累计激发次数到达",
                "ControlCheck" => i % 3 == 0 ? "定时插入" : "人工触发",
                _ => "测高提醒触发",
            };
            var sampleId = samples[i % samples.Count].SampleId;   // 操作日志轮转引用 17 块标配标样
            InsertOperationLog(conn, tx, i + 1, sampleId, opType, reason,
                baseTime.AddHours(-i).ToString("yyyy-MM-dd HH:mm:ss"), status);
        }
    }

    /// <summary>
    /// 校正系数表为空时重填演示系数（幂等）：来源仅标准样/控样两类、必填（轮转分配），
    /// 有效性仅生效时间最新版本为当前有效（IsCurrent）。配合 DbInitializer 的一次性旧表重建使用。
    /// </summary>
    public void SeedCoefficientsIfEmpty()
    {
        using var conn = _db.Open();
        using (var count = conn.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM CorrectionCoefficient";
            if ((long)count.ExecuteScalar()! > 0)
            {
                return;     // 已有数据不重填（含用户录入的真实系数）
            }
        }

        // 来源样品：仅标准样与控样（任务清单硬性约束；DB 触发器同规则强制）
        var sources = new List<SctSample>();
        using (var query = conn.CreateCommand())
        {
            query.CommandText = "SELECT SampleID, SampleType FROM SCT_Sample WHERE SampleType IN ('SettingUp','TypeStd')";
            using var reader = query.ExecuteReader();
            while (reader.Read())
            {
                sources.Add(new SctSample
                {
                    SampleId = reader.GetString(0),
                    SampleType = reader.GetString(1),
                });
            }
        }

        if (sources.Count == 0)
        {
            return;         // 无来源样品可引用，留待样品录入后再填
        }

        using var tx = conn.BeginTransaction();
        SeedCoefficients(conn, tx, sources);
        tx.Commit();
    }

    /// <summary>生成演示校正系数：4 方法 × 10 元素 × 125 版本 = 5000 行；来源必填（标准样/控样轮转）；IsCurrent 仅最新版本为 1。</summary>
    private static void SeedCoefficients(SqliteConnection conn, SqliteTransaction tx, List<SctSample> candidates)
    {
        // 来源仅允许标准样/控样（任务清单硬性约束；DB 触发器同规则强制）
        var sources = candidates.Where(s => s.SampleType is SampleType.SettingUp or SampleType.TypeStd).ToList();
        if (sources.Count == 0)
        {
            return;
        }

        var elements = new[] { "Si", "Fe", "Cu", "Mg", "Mn", "Zn", "Cr", "Ni", "Ti", "V" };
        var methods = new[] { "GB/T 7999-A", "GB/T 7999-B", "ASTM E1251-A", "ASTM E1251-B" };
        var baseTime = DateTime.Parse("2026-11-10 08:00");

        foreach (var method in methods)
        {
            foreach (var element in elements)
            {
                for (var v = 1; v <= 125; v++)
                {
                    InsertCoefficient(conn, tx, method, element, 1.0 + (v % 50) / 100.0, -0.5 + (v % 30) / 100.0,
                        baseTime.AddDays(-125 + v).ToString("yyyy-MM-dd HH:mm:ss"),
                        sources[v % sources.Count].SampleId,
                        v == 125, v);
                }
            }
        }
    }

    private static void InsertCertifiedValue(SqliteConnection conn, SqliteTransaction tx, string sampleId, string element, double value, double uncertainty)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR IGNORE INTO SCT_CertifiedValue (SampleID, Element, CertifiedValue, Unit, Uncertainty)
            VALUES ($sid, $element, $value, '%', $unc)
            """;
        cmd.Parameters.AddWithValue("$sid", sampleId);
        cmd.Parameters.AddWithValue("$element", element);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.Parameters.AddWithValue("$unc", uncertainty);
        cmd.ExecuteNonQuery();
    }

    private static void InsertControlLimit(SqliteConnection conn, SqliteTransaction tx, string sampleId, string element, double upper, double lower, string limitType)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR IGNORE INTO ControlLimit (SampleID, Element, UpperLimit, LowerLimit, LimitType)
            VALUES ($sid, $element, $upper, $lower, $type)
            """;
        cmd.Parameters.AddWithValue("$sid", sampleId);
        cmd.Parameters.AddWithValue("$element", element);
        cmd.Parameters.AddWithValue("$upper", upper);
        cmd.Parameters.AddWithValue("$lower", lower);
        cmd.Parameters.AddWithValue("$type", limitType);
        cmd.ExecuteNonQuery();
    }

    /// <summary>插入校正系数（版本化；不含操作者字段——身份内容已移除）。</summary>
    private static void InsertCoefficient(SqliteConnection conn, SqliteTransaction tx, string methodId, string element,
        double slope, double intercept, string effectiveTime, string? sourceSampleId, bool isCurrent, int version)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR IGNORE INTO CorrectionCoefficient (MethodID, Element, Slope, Intercept, EffectiveTime,
                SourceSampleID, IsCurrent, Version)
            VALUES ($method, $element, $slope, $intercept, $time, $source, $current, $version)
            """;
        cmd.Parameters.AddWithValue("$method", methodId);
        cmd.Parameters.AddWithValue("$element", element);
        cmd.Parameters.AddWithValue("$slope", slope);
        cmd.Parameters.AddWithValue("$intercept", intercept);
        cmd.Parameters.AddWithValue("$time", effectiveTime);
        cmd.Parameters.AddWithValue("$source", (object?)sourceSampleId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$current", isCurrent ? 1 : 0);
        cmd.Parameters.AddWithValue("$version", version);
        cmd.ExecuteNonQuery();
    }

    /// <summary>插入操作日志（审计留痕，全字段演示值）。</summary>
    private static void InsertOperationLog(SqliteConnection conn, SqliteTransaction tx, long logId, string sampleId,
        string opType, string triggerReason, string operationTime, string resultStatus)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR IGNORE INTO SCT_OperationLog (LogID, SampleID, OperationType, TriggerReason,
                RawIntensity, MeasuredConc, CorrectedConc, IsPass, ThicknessBefore, ThicknessAfter,
                CoeffBefore, CoeffAfter, OperationTime, ResultStatus)
            VALUES ($logId, $sid, $opType, $reason, $raw, $measured, $corrected, $isPass,
                $thkBefore, $thkAfter, $coeffBefore, $coeffAfter, $time, $status)
            """;
        cmd.Parameters.AddWithValue("$logId", logId);
        cmd.Parameters.AddWithValue("$sid", sampleId);
        cmd.Parameters.AddWithValue("$opType", opType);
        cmd.Parameters.AddWithValue("$reason", triggerReason);
        cmd.Parameters.AddWithValue("$raw", $"{{\"I\":{1000 + logId % 500}.5,\"Bg\":{80 + logId % 20}.2}}");
        cmd.Parameters.AddWithValue("$measured", $"{{\"Si\":{0.1 + logId % 50 / 100.0:0.00}}}");
        cmd.Parameters.AddWithValue("$corrected", $"{{\"Si\":{0.1 + logId % 45 / 100.0:0.00}}}");
        cmd.Parameters.AddWithValue("$isPass", resultStatus == "Success" ? 1 : 0);
        cmd.Parameters.AddWithValue("$thkBefore", 10.0 + logId % 100 / 10.0);
        cmd.Parameters.AddWithValue("$thkAfter", 9.9 + logId % 90 / 10.0);
        cmd.Parameters.AddWithValue("$coeffBefore", "{\"a\":1.05,\"b\":-0.20}");
        cmd.Parameters.AddWithValue("$coeffAfter", "{\"a\":1.06,\"b\":-0.21}");
        cmd.Parameters.AddWithValue("$time", operationTime);
        cmd.Parameters.AddWithValue("$status", resultStatus);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 生产样演示数据（确定性，按序号播种的 Random）：10000 条生产样（入库时间近 30 天内多日期分布；
    /// 架位落生产样独立编号空间 B01–B32，不占货架A A01–A25；与标样占用互不冲突）
    /// + 每已完成样 1~2 条分析结果（原始/校正后双存、系数版本可追溯）。
    /// 成分按 CompositionStandards 快照（Grading_Standard）限值生成：纯铝按目标牌号杂质限值取比例值，
    /// 铸造铝按主元素区间/杂质上限取值，变形铝按典型成分取值；Al 均按 100% − 杂质总和推算。
    /// 合格判定与纯铝定级经 CompositionStandardEvaluator（与运行时判级任务同源）计算：
    /// 纯铝定级合格回写 GradedAlloy 并同步 Production_Sample.AlloyType（复刻 UpdateLatestResultGrading 语义）；
    /// 含少量全不达标纯铝样与单元素超标铸造铝样（判不合格），以及裸"纯铝"注册的待定级/已定级样。
    /// </summary>
    private static void SeedProductionSamples(SqliteConnection conn, SqliteTransaction tx)
    {
        // 牌号轮转：仅纯铝与铸造铝两类（"类别-牌号"格式，与注册表单合成格式一致；演示数据不含变形铝）
        var alloys = new[]
        {
            "纯铝-Al99.85", "纯铝-Al99.80", "纯铝-Al99.70", "纯铝-Al99.60", "纯铝-Al99.00",
            "铸造铝-ZL101-S", "铸造铝-ZL101-J", "铸造铝-ZL104-S", "铸造铝-ZL104-J",
            "铸造铝-ZL102-S", "铸造铝-ZL105-S", "铸造铝-ZL107-S",
        };
        var methods = new[] { "GB/T 7999-A", "ASTM E1251-A" };
        var diameters = new[] { 40.0, 45.0, 50.0, 55.0, 60.0 };
        // 近 30 天多日期分布（以当前时间回推，演示数据始终"新鲜"；元素值仅由 seq 决定，与时间无关保持确定性）
        var baseTime = DateTime.Now;

        for (var seq = 1; seq <= ProductionSeedTargetCount; seq++)
        {
            // 全部为已完成样：演示数据不含待分析/分析失败场景，每样均带分析结果
            var status = ProductionStatus.Completed;
            // 最近 6 条样落在当日（其余近 30 天分布）：保证生产日志"今日"始终有演示数据
            var created = seq > ProductionSeedTargetCount - 6
                ? baseTime.AddHours(-(ProductionSeedTargetCount - seq) * 3)
                : baseTime.AddDays(-(seq % 30)).AddSeconds(-(seq % 86400));
            var alloy = alloys[seq % alloys.Length];
            var sampleId = $"PRD-G{seq:000}";
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT OR IGNORE INTO Production_Sample (SampleID, SampleType, AlloyType,
                        AssociatedMethod, Diameter, Status, CreatedTime, Remark, FailureReason)
                    VALUES ($id, 'Production', $alloy, $method, $diameter, $status, $created, $remark, $failure)
                    """;
                cmd.Parameters.AddWithValue("$id", sampleId);
                cmd.Parameters.AddWithValue("$alloy", alloy);
                cmd.Parameters.AddWithValue("$method", methods[seq % methods.Length]);
                cmd.Parameters.AddWithValue("$diameter", diameters[seq % diameters.Length]);
                cmd.Parameters.AddWithValue("$status", status);
                cmd.Parameters.AddWithValue("$created", created.ToString("yyyy-MM-dd HH:mm:ss"));
                cmd.Parameters.AddWithValue("$failure", DBNull.Value);
                cmd.Parameters.AddWithValue("$remark", seq % 20 == 0 ? "加急样品" : "常规生产分析");
                cmd.ExecuteNonQuery();
            }

            // 分析结果：每样 1~2 条
            var resultCount = seq % 2 + 1;
            for (var r = 0; r < resultCount; r++)
            {
                // 成分生成与判定（与运行时判级任务同源）；首条结果允许注入不合格场景（超标/全不达标），第二条保持正常
                var rnd = new Random(seq * 31 + r * 7 + 17);
                var injectFail = r == 0 && seq % 25 == 7;
                var composition = GenerateComposition(alloy, rnd, injectFail);
                // 最终浓度 = 成分 × correctedOffset（模拟 GNR 仪器应用标准化系数后的微小偏移）；
                // 合格判定与自动定级按最终浓度执行（v1.3：判定口径 = 仪器最终浓度），保证与展示/判定同源
                var offset = 1 + (seq % 5 - 2) / 200.0;
                var finalConc = AllElements.ToDictionary(
                    e => e, e => Math.Round(composition.GetValueOrDefault(e) * offset, 4));
                var (isPass, gradedAlloy) = EvaluateComposition(alloy, finalConc);

                var resultStatus = seq % 9 == 0 ? AnalysisResultStatus.Warning : AnalysisResultStatus.Success;
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO Analysis_Result (SampleID, RawIntensity,
                        Corrected_Al, Corrected_Si, Corrected_Fe, Corrected_Cu,
                        Corrected_Mg, Corrected_Zn, Corrected_Mn, Corrected_Ti,
                        Corrected_V, Corrected_Ga,
                        CoeffVersion, IsPass, ResultStatus, ArchivePosition, OperationTime, GradedAlloy)
                    VALUES ($id, $raw,
                        $cal, $csi, $cfe, $ccu, $cmg, $czn, $cmn, $cti, $cv, $cga,
                        $coeff, $pass, $status, $archive, $time, $graded)
                    """;
                cmd.Parameters.AddWithValue("$id", sampleId);
                cmd.Parameters.AddWithValue("$raw", $"{{\"Si\":{1000 + seq % 500}.5,\"Fe\":{200 + seq % 90}.2}}");
                AddElementParameters(cmd, finalConc);
                cmd.Parameters.AddWithValue("$coeff", seq % 125 + 1);
                cmd.Parameters.AddWithValue("$pass", isPass ? 1 : 0);
                cmd.Parameters.AddWithValue("$status", resultStatus);
                cmd.Parameters.AddWithValue("$archive", $"A-{seq % 40:00}-{r + 1}");
                cmd.Parameters.AddWithValue("$time", created.AddMinutes(5 + r).ToString("yyyy-MM-dd HH:mm:ss"));
                cmd.Parameters.AddWithValue("$graded", (object?)gradedAlloy ?? DBNull.Value);
                cmd.ExecuteNonQuery();

                // 纯铝自动定级回写（复刻 UpdateLatestResultGrading 语义）：定级合格同步更新生产样 AlloyType 为具体牌号
                // （逐条回写，后一条结果时间更晚自然覆盖，与"最新一条为准"的运行时语义一致）
                if (isPass && gradedAlloy is not null
                    && alloy.StartsWith(CompositionStandards.RawAluminumAlloyPrefix, StringComparison.Ordinal))
                {
                    using var updateSample = conn.CreateCommand();
                    updateSample.Transaction = tx;
                    updateSample.CommandText = "UPDATE Production_Sample SET AlloyType = $alloy WHERE SampleID = $id";
                    updateSample.Parameters.AddWithValue("$id", sampleId);
                    updateSample.Parameters.AddWithValue("$alloy", gradedAlloy);
                    updateSample.ExecuteNonQuery();
                }

                // 生产分析轨迹日志（复刻 WorkflowOrchestrator 写日志语义）：每条分析结果一条生产日志，
                // 生产监控"生产样日志"分表据此展示合格/不合格徽章与纯铝判级；LogID 用高位段避免与 SCT 日志种子冲突
                var resultTime = created.AddMinutes(5 + r).ToString("yyyy-MM-dd HH:mm:ss");
                using (var logCmd = conn.CreateCommand())
                {
                    logCmd.Transaction = tx;
                    logCmd.CommandText = """
                        INSERT OR IGNORE INTO SCT_OperationLog (LogID, SampleID, OperationType, TriggerReason,
                            RawIntensity, MeasuredConc, CorrectedConc, IsPass,
                            StartTime, OperationTime, ResultStatus)
                        VALUES ($logId, $sid, 'Production', '生产分析',
                            $raw, $measured, $corrected, $isPass, $start, $time, $status)
                        """;
                    logCmd.Parameters.AddWithValue("$logId", 900_000L + seq * 10 + r);
                    logCmd.Parameters.AddWithValue("$sid", sampleId);
                    logCmd.Parameters.AddWithValue("$raw", $"{{\"Si\":{1000 + seq % 500}.5,\"Fe\":{200 + seq % 90}.2}}");
                    logCmd.Parameters.AddWithValue("$measured", $"{{\"Si\":{0.1 + seq % 50 / 100.0:0.00}}}");
                    logCmd.Parameters.AddWithValue("$corrected", $"{{\"Si\":{0.1 + seq % 45 / 100.0:0.00}}}");
                    logCmd.Parameters.AddWithValue("$isPass", isPass ? 1 : 0);
                    logCmd.Parameters.AddWithValue("$start", resultTime);
                    logCmd.Parameters.AddWithValue("$time", resultTime);
                    logCmd.Parameters.AddWithValue("$status", resultStatus);
                    logCmd.ExecuteNonQuery();
                }
            }
        }
    }

    /// <summary>
    /// 清空并重建生产样与分析结果演示数据（单事务）：先删子表 Analysis_Result 再删主表 Production_Sample
    /// （与仓储 DeleteWithResults 级联同序），随后按最新种子逻辑重新生成；SCT 样/操作日志/系数等其他表不受影响。
    /// </summary>
    public void RebuildProductionDemoData()
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        foreach (var table in new[] { "Analysis_Result", "Production_Sample" })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {table}";
            cmd.ExecuteNonQuery();
        }

        SeedProductionSamples(conn, tx);
        tx.Commit();
    }

    // ==================== 生产样成分生成与判定（演示数据专用，与运行时判定同源） ====================

    /// <summary>纯铝/铸造铝不合格注入样比例分母（约 4% 已完成样判不合格，兼顾界面红标展示与整体合格率）。</summary>
    private const int InjectFailModulo = 25;

    /// <summary>
    /// 按牌号类别生成完整 10 元素成分（%）：
    /// 纯铝按目标牌号各杂质限值取 25%~85% 比例值；铸造铝主元素取区间内值、杂质取限值比例值；
    /// 变形铝按典型成分表取值；未列元素按其他单个上限取小值；Al 统一按 100% − 杂质总和推算。
    /// injectFail=true 时注入单元素超标（纯铝抬 Fe/Si 破坏全部牌号达标，铸造铝抬 Fe 超上限），用于不合格场景演示。
    /// </summary>
    private static Dictionary<string, double> GenerateComposition(string alloy, Random rnd, bool injectFail)
    {
        var composition = new Dictionary<string, double>();

        if (alloy.StartsWith(CompositionStandards.RawAluminumAlloyPrefix, StringComparison.Ordinal)
            && CompositionStandards.RawAluminumGrades.Count > 0)
        {
            // 目标牌号限值（裸"纯铝"按最宽松档 Al99.00 生成，定级自然落档）
            var gradeName = alloy.Length > CompositionStandards.RawAluminumAlloyPrefix.Length
                ? alloy[(CompositionStandards.RawAluminumAlloyPrefix.Length + 1)..]
                : null;
            var grade = CompositionStandards.RawAluminumGrades.FirstOrDefault(g => g.Grade == gradeName)
                ?? CompositionStandards.GetWidestRawAluminumGrade()
                ?? CompositionStandards.RawAluminumGrades[0];
            foreach (var (element, limit) in grade.ElementLimits)
            {
                var value = Math.Round(limit.Limit * (0.25 + 0.6 * rnd.NextDouble()), limit.Decimals);
                if (injectFail && element is "Fe" or "Si")
                {
                    // 抬到全部纯铝牌号上限之上（Al99.00 的 Si 0.42/Fe 0.50 也超），保证判不合格
                    value = element == "Fe" ? 0.55 : 0.45;
                }

                composition[element] = value;
            }

            // 未列元素（如 E 系牌号的 Mn/V 等）按其他单个上限取小值
            foreach (var element in AllElements.Except(composition.Keys))
            {
                composition[element] = Math.Round(grade.OtherSingleLimit.Limit * 0.2 * rnd.NextDouble(), 3);
            }
        }
        else if (alloy.StartsWith(CompositionStandards.CastingAlloyPrefix, StringComparison.Ordinal)
                 && CompositionStandards.TryParseCastingAlloyCode(alloy, out var code)
                 && CompositionStandards.CastingAlloys.TryGetValue(code, out var limits))
        {
            // 主元素区间内取值（偏下限 30%~85%），杂质取上限 15%~70%
            foreach (var (element, range) in limits.MainRanges)
            {
                composition[element] = Math.Round(range.Min + (range.Max - range.Min) * (0.3 + 0.55 * rnd.NextDouble()), range.Decimals);
            }

            foreach (var (element, limit) in limits.ImpurityLimits)
            {
                var value = Math.Round(limit.Limit * (0.15 + 0.55 * rnd.NextDouble()), limit.Decimals);
                if (injectFail && element == "Fe")
                {
                    value = Math.Round(limit.Limit * 1.5, limit.Decimals);   // 抬 Fe 超 1.5 倍上限
                }

                composition[element] = value;
            }

            foreach (var element in AllElements.Except(composition.Keys))
            {
                composition[element] = Math.Round(limits.OtherSingleLimit.Limit * 0.3 * rnd.NextDouble(), 3);
            }
        }
        else
        {
            // 变形铝暂无限值表（Grading_Standard 未建变形铝行）：按牌号典型成分生成，判级默认合格
            var typical = alloy switch
            {
                "变形铝-1060" => new[] { 0.18, 0.25, 0.02, 0.02, 0.03, 0.02, 0.02, 0.01, 0.01 },
                "变形铝-3003" => new[] { 0.50, 0.60, 0.10, 0.05, 0.05, 1.20, 0.03, 0.01, 0.01 },
                "变形铝-5052" => new[] { 0.20, 0.30, 0.05, 2.50, 0.05, 0.05, 0.03, 0.01, 0.01 },
                _ => new[] { 0.45, 0.25, 0.05, 0.75, 0.05, 0.05, 0.05, 0.01, 0.01 },   // 6063 等
            };
            for (var i = 0; i < ImpurityElements.Length; i++)
            {
                composition[ImpurityElements[i]] = Math.Round(typical[i] * (0.85 + 0.3 * rnd.NextDouble()), 3);
            }
        }

        // Al = 100% − 杂质总和（修约两位，与判定器表注 a 口径一致）
        composition["Al"] = Math.Round(100.0 - composition.Where(kv => kv.Key != "Al").Sum(kv => kv.Value), 2);
        return composition;
    }

    /// <summary>
    /// 与运行时判级任务同源判定：纯铝经 EvaluateRawAluminum 自动定级（合格回写"纯铝-牌号"）；
    /// 铸造铝经 EvaluateCastingAlloy 按合金代号判定；变形铝/其他类别暂无限值表默认合格（IsPass=true）。
    /// </summary>
    private static (bool IsPass, string? GradedAlloy) EvaluateComposition(string alloy, IReadOnlyDictionary<string, double> composition)
    {
        if (alloy.StartsWith(CompositionStandards.RawAluminumAlloyPrefix, StringComparison.Ordinal))
        {
            var evaluation = CompositionStandardEvaluator.EvaluateRawAluminum(composition);
            return (evaluation.IsPass, evaluation.IsPass && !string.IsNullOrWhiteSpace(evaluation.Grade)
                ? $"{CompositionStandards.RawAluminumAlloyPrefix}-{evaluation.Grade}"
                : null);
        }

        if (alloy.StartsWith(CompositionStandards.CastingAlloyPrefix, StringComparison.Ordinal)
            && CompositionStandards.TryParseCastingAlloyCode(alloy, out var code))
        {
            // 铸造铝判定不含 Al 键（Al 为余量，非"其它杂质分量"；与编排器传入的激发浓度口径一致）
            var withoutAl = composition.Where(kv => kv.Key != "Al").ToDictionary(kv => kv.Key, kv => kv.Value);
            return (CompositionStandardEvaluator.EvaluateCastingAlloy(code, withoutAl).IsPass, null);
        }

        return (true, null);
    }

    /// <summary>杂质元素固定顺序（不含 Al；成分生成与落库参数化共用）。</summary>
    private static readonly string[] ImpurityElements = ["Si", "Fe", "Cu", "Mg", "Zn", "Mn", "Ti", "V", "Ga"];

    /// <summary>Analysis_Result 全部 10 元素列（Al 在首）。</summary>
    private static readonly string[] AllElements = ["Al", .. ImpurityElements];

    /// <summary>
    /// 把最终浓度字典参数化绑定为 Corrected_* 全部 10 列参数（缺失元素绑定 0）。
    /// </summary>
    private static void AddElementParameters(SqliteCommand cmd, IReadOnlyDictionary<string, double> finalConc)
    {
        foreach (var element in AllElements)
        {
            cmd.Parameters.AddWithValue($"$c{element.ToLowerInvariant()}", finalConc.GetValueOrDefault(element));
        }
    }
}
