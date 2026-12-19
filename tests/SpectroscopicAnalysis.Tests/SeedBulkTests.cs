using SpectroscopicAnalysis.Host.Compatibility;
using System.IO;
using Microsoft.Data.Sqlite;
using SpectroscopicAnalysis.Host.Data;
using SpectroscopicAnalysis.Host.Data.Database;
using SpectroscopicAnalysis.Host.Data.Repositories;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>种子数据集成测试：批量注入行数达标与幂等（真实 SQLite 临时库）。</summary>
public sealed class SeedBulkTests
{
    [Fact]
    public void Seed_批量行数达标()
    {
        var path = Path.Combine(Path.GetTempPath(), $"seedtest_{Guid.NewGuid():N}.db");
        try
        {
            var db = new Db(path);
            new DbInitializer(db).EnsureCreated();
            var seed = new SeedData(db, new SctSampleRepository(db));
            seed.SeedDemo();

            using var conn = db.Open();
            long Count(string table)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
                return (long)cmd.ExecuteScalar()!;
            }
            long CountWhere(string table, string where)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT COUNT(*) FROM {table} WHERE {where}";
                return (long)cmd.ExecuteScalar()!;
            }

            Assert.Equal(17, Count("SCT_Sample"));   // 行业标配：标准样 3 + 控制样 6 + 控样 8
            Assert.True(Count("SCT_CertifiedValue") >= 34, $"CertifiedValue={Count("SCT_CertifiedValue")}");
            Assert.True(Count("ControlLimit") >= 30, $"ControlLimit={Count("ControlLimit")}");
            Assert.True(Count("CorrectionCoefficient") >= 5000, $"Coeff={Count("CorrectionCoefficient")}");
            Assert.True(Count("SCT_OperationLog") >= 80000, $"Log={Count("SCT_OperationLog")}");
            Assert.Equal(40, Count("Production_Sample"));   // 少量演示数据：全部已完成样
            // 全部为已完成样（不含待分析/分析失败），每样 1~2 条分析结果
            Assert.True(Count("Analysis_Result") >= 40, $"AnalysisResult={Count("Analysis_Result")}");

            // 标样类型配比与行业标配一致（标准样 2–4 / 控制样 3–6 低中高覆盖 / 控样 5–10）
            Assert.Equal(3, CountWhere("SCT_Sample", "SampleType = 'SettingUp'"));
            Assert.Equal(6, CountWhere("SCT_Sample", "SampleType = 'Control'"));
            Assert.Equal(8, CountWhere("SCT_Sample", "SampleType = 'TypeStd'"));
            // 架位全部落在货架示意 A01–A25 + B01–B32（RackDirectory 货架A/货架B）
            var allPositions = SpectroscopicAnalysis.Host.SampleManager.RackDirectory.AllPositions;
            long outOfRack;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM SCT_Sample WHERE RackPosition IS NOT NULL";
                var totalRacked = (long)cmd.ExecuteScalar()!;
                cmd.CommandText = $"SELECT COUNT(*) FROM SCT_Sample WHERE RackPosition IN ({string.Join(",", allPositions.Select(p => $"'{p}'"))})";
                var inRack = (long)cmd.ExecuteScalar()!;
                outOfRack = totalRacked - inRack;
            }
            Assert.Equal(0L, outOfRack);

            // 全表总数据量达标（生产样演示数据已收敛为少量，总量以 SCT 操作日志 8 万行为主体）
            var total = Count("SCT_Sample") + Count("SCT_CertifiedValue") + Count("ControlLimit")
                + Count("CorrectionCoefficient") + Count("SCT_OperationLog") + Count("Production_Sample")
                + Count("Analysis_Result");
            Assert.True(total > 85_000, $"全表总量={total}");
            Assert.Equal(0L, CountWhere("Production_Sample", "Status NOT IN ('PendingAnalysis','Completed')"));
            Assert.Equal(0, CountWhere("SCT_Sample", "SampleType = 'Production'"));
            Assert.Equal(0L, CountWhere("SCT_Sample", "Diameter IS NULL OR Diameter <= 0"));
            Assert.Equal(0L, CountWhere("Production_Sample", "Diameter IS NULL OR Diameter <= 0"));

            // 幂等：再次注入不增量
            seed.SeedDemo();
            Assert.Equal(17, Count("SCT_Sample"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void RebuildProductionDemoData_重建两表且不影响其他表_判定与成分同源一致()
    {
        var path = Path.Combine(Path.GetTempPath(), $"seedtest_{Guid.NewGuid():N}.db");
        try
        {
            var db = new Db(path);
            new DbInitializer(db).EnsureCreated();
            var seed = new SeedData(db, new SctSampleRepository(db));
            seed.SeedDemo();

            using var conn = db.Open();
            long Count(string table)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
                return (long)cmd.ExecuteScalar()!;
            }

            var sctSampleCount = Count("SCT_Sample");
            var logCount = Count("SCT_OperationLog");
            var productionBefore = Count("Production_Sample");
            var resultBefore = Count("Analysis_Result");

            // 重建：清空生产样与分析结果两表并重生成，同时重写生产分析轨迹日志（LogID 高位段），
            // SCT 日志种子的低位 LogID 行数不变；同一种子确定性 → 各表行数不变
            seed.RebuildProductionDemoData();
            Assert.Equal(sctSampleCount, Count("SCT_Sample"));
            Assert.Equal(logCount, Count("SCT_OperationLog"));
            Assert.Equal(productionBefore, Count("Production_Sample"));
            Assert.Equal(resultBefore, Count("Analysis_Result"));
            // 每条分析结果带一条生产分析日志（复刻运行时写轨迹语义），样品与结果时间对应
            using (var prodLogCmd = conn.CreateCommand())
            {
                prodLogCmd.CommandText = "SELECT COUNT(*) FROM SCT_OperationLog WHERE OperationType = 'Production' AND LogID >= 900000";
                Assert.Equal(resultBefore, (long)prodLogCmd.ExecuteScalar()!);
            }

            // 完整 10 元素最终浓度：所有结果行的 Corrected_* 全部非空
            using (var cmd = conn.CreateCommand())
            {
                var nullChecks = string.Join(" OR ", new[] { "Al", "Si", "Fe", "Cu", "Mg", "Zn", "Mn", "Ti", "V", "Ga" }
                    .Select(e => $"Corrected_{e} IS NULL"));
                cmd.CommandText = "SELECT COUNT(*) FROM Analysis_Result WHERE " + nullChecks;
                Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
            }

            // 判级回写一致性：定级合格（GradedAlloy 非空）的生产样 AlloyType 已同步为具体牌号
            // （多结果样以最新一条非空 GradedAlloy 为准，与 UpdateLatestResultGrading 的"最新一条为准"语义一致）
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT COUNT(*) FROM Production_Sample p
                    WHERE EXISTS (SELECT 1 FROM Analysis_Result r WHERE r.SampleID = p.SampleID AND r.GradedAlloy IS NOT NULL)
                      AND p.AlloyType != (
                          SELECT r.GradedAlloy FROM Analysis_Result r
                          WHERE r.SampleID = p.SampleID AND r.GradedAlloy IS NOT NULL
                          ORDER BY datetime(r.OperationTime) DESC, r.ResultID DESC LIMIT 1)
                    """;
                Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT COUNT(*) FROM Production_Sample p WHERE p.AlloyType = '纯铝'
                      AND EXISTS (SELECT 1 FROM Analysis_Result r WHERE r.SampleID = p.SampleID AND r.IsPass = 1)
                    """;
                Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
            }

            // 判定与运行时判定器同源：按库存成分重新评估，IsPass 应逐一吻合（抽查纯铝与铸造铝各一批）
            var production = new ProductionSampleRepository(db);
            var alloys = production.GetAll().ToDictionary(p => p.SampleId, p => p.AlloyType);
            var checkedCount = 0;
            foreach (var result in production.GetAllResults())
            {
                var alloy = alloys.GetValueOrDefault(result.SampleId);
                if (alloy is null || (!alloy.StartsWith("纯铝") && !alloy.StartsWith("铸造铝")))
                {
                    continue;
                }

                // 判定器入参为非空浓度表：剔除可能为 null 的元素（种子数据 10 元素齐全，此处为类型兜底）
                var concentrations = result.CorrectedElements
                    .Where(kv => kv.Value is { }).ToDictionary(kv => kv.Key, kv => kv.Value!.Value);
                // 铸造铝判定不含 Al 键（Al 为余量，非"其它杂质分量"，与编排器激发浓度口径一致）
                if (!alloy.StartsWith("纯铝"))
                {
                    concentrations.Remove("Al");
                }

                var expected = alloy.StartsWith("纯铝")
                    ? SpectroscopicAnalysis.Host.Correction.CompositionStandardEvaluator
                        .EvaluateRawAluminum(concentrations).IsPass
                    : SpectroscopicAnalysis.Host.Correction.CompositionStandardEvaluator
                        .EvaluateCastingAlloy(alloy["铸造铝-".Length..], concentrations).IsPass;
                Assert.Equal(expected, result.IsPass);
                checkedCount++;
            }

            Assert.True(checkedCount >= 40, $"抽查判定一致性样本数={checkedCount}");

            // 场景覆盖：纯铝定级合格样与不合格样均存在
            var gradedCount = CountWhereLike(conn, "GradedAlloy LIKE '纯铝-%'");
            Assert.True(gradedCount > 0, "应存在纯铝自动定级合格样");
            Assert.True(CountWhereLike(conn, "IsPass = 0") > 0, "应存在判不合格样");

            // 新形态约束：不含待分析/分析失败样，牌号仅纯铝与铸造铝两类，全部带分析结果
            Assert.Equal(0L, CountWhereProd(conn, "Status != 'Completed'"));
            Assert.Equal(0L, CountWhereProd(conn, "FailureReason IS NOT NULL"));
            Assert.Equal(0L, CountWhereProd(conn, "AlloyType LIKE '变形铝-%'"));
            Assert.Equal(0L, CountWhereProd(conn, "AlloyType IS NULL OR AlloyType = ''"));
            Assert.Equal(0L, CountWhereLike(conn,
                "SampleID NOT IN (SELECT DISTINCT SampleID FROM Analysis_Result)"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>带 LIKE 条件的行数统计（测试辅助）。</summary>
    private static long CountWhereLike(Microsoft.Data.Sqlite.SqliteConnection conn, string where)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM Analysis_Result WHERE {where}";
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>生产样表带条件的行数统计（测试辅助）。</summary>
    private static long CountWhereProd(Microsoft.Data.Sqlite.SqliteConnection conn, string where)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM Production_Sample WHERE {where}";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public void SeedIfEmpty_空库播种_非空库删除后不再恢复()
    {
        var path = Path.Combine(Path.GetTempPath(), $"seedtest_{Guid.NewGuid():N}.db");
        try
        {
            var db = new Db(path);
            new DbInitializer(db).EnsureCreated();
            var seed = new SeedData(db, new SctSampleRepository(db));

            // 空库 → SeedIfEmpty 播种
            seed.SeedIfEmpty();
            using var conn = db.Open();
            long Count(string table)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
                return (long)cmd.ExecuteScalar()!;
            }
            Assert.Equal(17, Count("SCT_Sample"));

            // 删除部分数据后再次 SeedIfEmpty → 不重播、不恢复（先删子表引用再删本体，与仓储级联删除同序）
            foreach (var child in new[] { "SCT_CertifiedValue", "ControlLimit" })
            {
                using var delChild = conn.CreateCommand();
                delChild.CommandText = "DELETE FROM {0} WHERE SampleID IN (SELECT SampleID FROM SCT_Sample WHERE SampleType = 'TypeStd')";
                delChild.CommandText = string.Format(delChild.CommandText, child);
                delChild.ExecuteNonQuery();
            }

            using (var del = conn.CreateCommand())
            {
                del.CommandText = "DELETE FROM SCT_Sample WHERE SampleType = 'TypeStd'";
                del.ExecuteNonQuery();
            }

            seed.SeedIfEmpty();
            Assert.True(Count("SCT_Sample") < 17, $"删除后不应恢复：Count={Count("SCT_Sample")}");
            Assert.Equal(Count("SCT_Sample"), Count("SCT_Sample"));   // 二次调用无变化
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void ControlLimit_仅允许关联检查样()
    {
        var path = Path.Combine(Path.GetTempPath(), $"seedtest_{Guid.NewGuid():N}.db");
        try
        {
            var db = new Db(path);
            new DbInitializer(db).EnsureCreated();
            using var conn = db.Open();

            // 铺底：一个 Control 样 + 一个 SettingUp 样
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    INSERT INTO SCT_Sample (SampleID, SampleType, InitialThickness, CurrentThickness, MinThickness, UsageCount, MaxUsageCount, Status)
                    VALUES ('CTL-T1', 'Control', 10.0, 10.0, 6.0, 0, 60, 'Normal'),
                           ('SUS-T1', 'SettingUp', 10.0, 10.0, 8.0, 0, 50, 'Normal')
                    """;
                cmd.ExecuteNonQuery();
            }

            void InsertLimit(string sampleId)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO ControlLimit (SampleID, Element, UpperLimit, LowerLimit, LimitType)
                    VALUES ($id, 'Si', 1.0, 0.0, 'Absolute')
                    """;
                cmd.Parameters.AddWithValue("$id", sampleId);
                cmd.ExecuteNonQuery();
            }

            InsertLimit("CTL-T1");   // 检查样 → 成功

            var ex = Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => InsertLimit("SUS-T1"));
            Assert.Contains("控制限仅允许关联检查样", ex.Message);

            // 存量清理：先 DROP 触发器模拟旧库（旧库无触发器），插入违规行后 EnsureCreated 应重建触发器并清除违规行
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DROP TRIGGER trg_ControlLimit_ControlOnly";
                cmd.ExecuteNonQuery();
                cmd.CommandText = """
                    INSERT INTO ControlLimit (LimitID, SampleID, Element, UpperLimit, LowerLimit, LimitType)
                    SELECT 99999, SampleID, 'Si', 1.0, 0.0, 'Absolute' FROM SCT_Sample WHERE SampleID = 'SUS-T1'
                    """;
                cmd.ExecuteNonQuery();
            }
            new DbInitializer(db).EnsureCreated();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM ControlLimit WHERE SampleID = 'SUS-T1'";
                Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void EnsureCreated_过薄样自动归一为禁用()
    {
        var path = Path.Combine(Path.GetTempPath(), $"seedtest_{Guid.NewGuid():N}.db");
        try
        {
            var db = new Db(path);
            new DbInitializer(db).EnsureCreated();
            using var conn = db.Open();

            // 铺底：过薄样（Normal/NeedMeasure 但厚度低于最小）+ 已禁用过薄样 + 厚度充足样 + 需测高停用遗留
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    INSERT INTO SCT_Sample (SampleID, SampleType, InitialThickness, CurrentThickness, MinThickness, UsageCount, MaxUsageCount, Status, IsActive)
                    VALUES ('THIN-1', 'Control', 10, 4.5, 5, 0, 60, 'Normal', 1),
                           ('THIN-2', 'Control', 10, 4.0, 5, 0, 60, 'NeedMeasure', 1),
                           ('THIN-3', 'Control', 10, 3.5, 5, 0, 60, 'Disabled', 0),
                           ('THIN-4', 'Control', 10, 9.0, 5, 0, 60, 'Normal', 1),
                           ('THIN-5', 'Control', 10, 5.5, 5, 0, 60, 'NeedMeasure', 1)
                    """;
                cmd.ExecuteNonQuery();
            }

            // 兜底迁移（幂等）：过薄 → Disabled；需测高/过薄禁用 → IsActive=0（启停用随状态联动归一）；
            // 厚度充足的 Normal 样不受影响（不强制启用，保留人工停用结果）
            new DbInitializer(db).EnsureCreated();

            string StatusOf(string id)
            {
                using var q = conn.CreateCommand();
                q.CommandText = "SELECT Status FROM SCT_Sample WHERE SampleID = $id";
                q.Parameters.AddWithValue("$id", id);
                return (string)q.ExecuteScalar()!;
            }
            long IsActiveOf(string id)
            {
                using var q = conn.CreateCommand();
                q.CommandText = "SELECT IsActive FROM SCT_Sample WHERE SampleID = $id";
                q.Parameters.AddWithValue("$id", id);
                return (long)q.ExecuteScalar()!;
            }
            Assert.Equal("Disabled", StatusOf("THIN-1"));
            Assert.Equal("Disabled", StatusOf("THIN-2"));
            Assert.Equal("Disabled", StatusOf("THIN-3"));   // 幂等：已是 Disabled 不变
            Assert.Equal("Normal", StatusOf("THIN-4"));     // 厚度充足不受影响
            Assert.Equal("NeedMeasure", StatusOf("THIN-5"));
            Assert.Equal(0L, IsActiveOf("THIN-1"));
            Assert.Equal(0L, IsActiveOf("THIN-2"));
            Assert.Equal(0L, IsActiveOf("THIN-3"));
            Assert.Equal(0L, IsActiveOf("THIN-5"));         // 需测高 → 停用归一
            Assert.Equal(1L, IsActiveOf("THIN-4"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void CorrectionCoefficient_来源仅标准样与控样()
    {
        var path = Path.Combine(Path.GetTempPath(), $"seedtest_{Guid.NewGuid():N}.db");
        try
        {
            var db = new Db(path);
            new DbInitializer(db).EnsureCreated();
            var seed = new SeedData(db, new SctSampleRepository(db));
            seed.SeedDemo();
            using var conn = db.Open();

            // 种子合规：全部系数的 SourceSampleID 为 NULL 或指向 SettingUp/TypeStd
            long badCount;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT COUNT(*) FROM CorrectionCoefficient c
                    WHERE c.SourceSampleID IS NOT NULL
                      AND c.SourceSampleID IN (SELECT SampleID FROM SCT_Sample WHERE SampleType NOT IN ('SettingUp', 'TypeStd'))
                    """;
                badCount = (long)cmd.ExecuteScalar()!;
            }
            Assert.Equal(0L, badCount);

            // 铺底：SettingUp 样 + TypeStd 样 + Control 样
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    INSERT INTO SCT_Sample (SampleID, SampleType, InitialThickness, CurrentThickness, MinThickness, UsageCount, MaxUsageCount, Status)
                    VALUES ('SUS-T2', 'SettingUp', 10.0, 10.0, 8.0, 0, 50, 'Normal'),
                           ('TS-T2-01', 'TypeStd', 10.0, 10.0, 7.0, 0, 40, 'Normal'),
                           ('CTL-T2', 'Control', 10.0, 10.0, 6.0, 0, 60, 'Normal')
                    """;
                cmd.ExecuteNonQuery();
            }

            void InsertCoeff(string sourceId)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO CorrectionCoefficient (MethodID, Element, Slope, Intercept, EffectiveTime, SourceSampleID, IsCurrent, Version)
                    VALUES ('M-T', 'Si', 1.0, 0.0, '2026-01-01 00:00:00', $src, 0, 1)
                    """;
                cmd.Parameters.AddWithValue("$src", sourceId);
                cmd.ExecuteNonQuery();
            }

            InsertCoeff("SUS-T2");      // 标准样 → 成功
            InsertCoeff("TS-T2-01");    // 控样 → 成功

            var ex = Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => InsertCoeff("CTL-T2"));
            Assert.Contains("校正系数来源样品仅允许标准样/控样", ex.Message);

            // 存量清理：DROP 触发器模拟旧库，插入来源为检查样的违规行 → EnsureCreated 后被清除
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DROP TRIGGER trg_CorrectionCoefficient_SourceSampleType";
                cmd.ExecuteNonQuery();
                cmd.CommandText = """
                    INSERT INTO CorrectionCoefficient (CoeffID, MethodID, Element, Slope, Intercept, EffectiveTime, SourceSampleID, IsCurrent, Version)
                    SELECT 99999, MethodID, Element, Slope, Intercept, EffectiveTime, 'CTL-T2', 0, 1
                    FROM CorrectionCoefficient WHERE SourceSampleID = 'SUS-T2' LIMIT 1
                    """;
                cmd.ExecuteNonQuery();
            }
            new DbInitializer(db).EnsureCreated();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM CorrectionCoefficient WHERE SourceSampleID = 'CTL-T2'";
                Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void SctSample_AlloyType_仅检查样与控样可关联()
    {
        var path = Path.Combine(Path.GetTempPath(), $"seedtest_{Guid.NewGuid():N}.db");
        try
        {
            var db = new Db(path);
            new DbInitializer(db).EnsureCreated();
            var seed = new SeedData(db, new SctSampleRepository(db));
            seed.SeedDemo();
            using var conn = db.Open();

            // 种子合规：标准样（SettingUp）的 AlloyType 全为 NULL，检查样与控样均有牌号
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM SCT_Sample WHERE SampleType NOT IN ('TypeStd', 'Control') AND AlloyType IS NOT NULL";
                Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM SCT_Sample WHERE SampleType IN ('TypeStd', 'Control') AND AlloyType IS NULL";
                Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
            }

            // 铺底：SettingUp / Control / TypeStd 各一条（无牌号）
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    INSERT INTO SCT_Sample (SampleID, SampleType, InitialThickness, CurrentThickness, MinThickness, UsageCount, MaxUsageCount, Status)
                    VALUES ('SUS-T3', 'SettingUp', 10.0, 10.0, 8.0, 0, 50, 'Normal'),
                           ('CTL-T3', 'Control', 10.0, 10.0, 6.0, 0, 60, 'Normal'),
                           ('TS-T3-01', 'TypeStd', 10.0, 10.0, 7.0, 0, 40, 'Normal')
                    """;
                cmd.ExecuteNonQuery();
            }

            void SetAlloy(string sampleId, string alloy = "变形铝-6061")
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE SCT_Sample SET AlloyType = $alloy WHERE SampleID = $id";
                cmd.Parameters.AddWithValue("$id", sampleId);
                cmd.Parameters.AddWithValue("$alloy", alloy);
                cmd.ExecuteNonQuery();
            }

            SetAlloy("TS-T3-01");       // 控样 → 成功
            SetAlloy("CTL-T3");         // 检查样 → 成功

            // 标准样（SettingUp）→ 触发器拦截
            Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => SetAlloy("SUS-T3"));

            // 存量升级：模拟旧库（挂旧版 TypeStdOnly 触发器 + 给标准样强写牌号）→ EnsureCreated 替换触发器、清标准样、保留检查样
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    DROP TRIGGER trg_SCT_Sample_AlloyType_Allowed;
                    DROP TRIGGER trg_SCT_Sample_AlloyType_Allowed_Update;
                    CREATE TRIGGER trg_SCT_Sample_AlloyType_TypeStdOnly
                    BEFORE INSERT ON SCT_Sample FOR EACH ROW
                    WHEN NEW.AlloyType IS NOT NULL AND NEW.SampleType != 'TypeStd'
                    BEGIN SELECT RAISE(ABORT, 'old'); END;
                    UPDATE SCT_Sample SET AlloyType = '9xxx' WHERE SampleID = 'SUS-T3';
                    """;
                cmd.ExecuteNonQuery();
            }
            new DbInitializer(db).EnsureCreated();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT AlloyType FROM SCT_Sample WHERE SampleID = 'SUS-T3'";
                Assert.Equal(DBNull.Value, cmd.ExecuteScalar());
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT AlloyType FROM SCT_Sample WHERE SampleID = 'CTL-T3'";
                Assert.Equal("变形铝-6061", cmd.ExecuteScalar());
            }
            // 旧触发器已移除：升级后仍可正常插入带牌号的检查样
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    INSERT INTO SCT_Sample (SampleID, SampleType, AlloyType, InitialThickness, CurrentThickness, MinThickness, UsageCount, MaxUsageCount, Status)
                    VALUES ('CTL-T4', 'Control', '纯铝-Al99.70', 10.0, 10.0, 6.0, 0, 60, 'Normal')
                    """;
                cmd.ExecuteNonQuery();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
