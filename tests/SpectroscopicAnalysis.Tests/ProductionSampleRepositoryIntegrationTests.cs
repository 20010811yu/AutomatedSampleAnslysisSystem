using Microsoft.Data.Sqlite;
using System.IO;
using SpectroscopicAnalysis.Host.Data.Database;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;

namespace SpectroscopicAnalysis.Tests;

/// <summary>生产样仓储真实 SQLite 集成测试（临时文件库）：keyset 游标分页、日期过滤、结果插入与查询。</summary>
public sealed class ProductionSampleRepositoryIntegrationTests : IDisposable
{
    private readonly string _dbPath;
    private readonly Db _db;
    private readonly ProductionSampleRepository _repo;

    public ProductionSampleRepositoryIntegrationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "prd_repo_test", $"{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
        _db.Open().Dispose(); // 触发目录创建
        new DbInitializer(_db).EnsureCreated();
        _repo = new ProductionSampleRepository(_db);
    }

    [Fact]
    public void GetPage_游标分页与日期过滤()
    {
        var today = DateTime.Today;
        for (var i = 1; i <= 45; i++)
        {
            _repo.Insert(new ProductionSample
            {
                SampleId = $"P-{i:000}",
                AlloyType = "6xxx",
                Status = ProductionStatus.Pending,
                CreatedTime = i <= 5 ? today.AddDays(-1) : today, // 前 5 条昨日入库
            });
        }

        // 第一页（今日）：20 条（昨日 5 条被日期过滤排除，今日共 40 条）；时间倒序，同时间按 SampleID 倒序
        var page1 = _repo.GetPage(today, null, null, 20);
        Assert.Equal(20, page1.Count);
        Assert.Equal("P-045", page1[0].SampleId);
        Assert.Equal("P-026", page1[^1].SampleId);

        // 下一页：after 游标
        var page2 = _repo.GetPage(today, page1[^1].SampleId, null, 20);
        Assert.Equal(20, page2.Count);
        Assert.Equal("P-025", page2[0].SampleId);
        Assert.Equal("P-006", page2[^1].SampleId);
        Assert.Equal(40, _repo.Count(today));

        // 上一页：before 游标，倒序返回（与正向页一致）
        var back = _repo.GetPage(today, null, page2[0].SampleId, 20);
        Assert.Equal(20, back.Count);
        Assert.Equal("P-045", back[0].SampleId);
        Assert.Equal("P-026", back[^1].SampleId);

        // 昨日日期
        var yesterday = _repo.GetPage(today.AddDays(-1), null, null, 20);
        Assert.Equal(5, yesterday.Count);
        Assert.Equal("P-005", yesterday[0].SampleId);
        Assert.Equal(5, _repo.Count(today.AddDays(-1)));
    }

    [Fact]
    public void InsertResult_与GetResults_往返一致()
    {
        var now = DateTime.Parse("2026-11-10 09:30:00");
        _repo.Insert(new ProductionSample { SampleId = "P-001", Status = ProductionStatus.Completed, CreatedTime = now });
        _repo.InsertResult(new AnalysisResult
        {
            SampleId = "P-001",
            RawIntensity = "{\"Si\":1234.5}",
            CorrectedElements = new() { ["Si"] = 0.119 },
            CoeffVersion = 7,
            IsPass = true,
            ResultStatus = AnalysisResultStatus.Success,
            ArchivePosition = "A-03-1",
            OperationTime = now.AddMinutes(5),
        });
        _repo.InsertResult(new AnalysisResult
        {
            SampleId = "P-001",
            CorrectedElements = new() { ["Si"] = 0.128 },
            ResultStatus = AnalysisResultStatus.Warning,
            IsPass = false,
            OperationTime = now.AddMinutes(9),
        });

        var results = _repo.GetResults("P-001");
        Assert.Equal(2, results.Count);                          // 时间倒序
        Assert.Equal(AnalysisResultStatus.Warning, results[0].ResultStatus);
        Assert.False(results[0].IsPass);
        Assert.Null(results[0].ArchivePosition);
        Assert.Equal("{\"Si\":1234.5}", results[1].RawIntensity);
        Assert.Equal(0.119, results[1].CorrectedElements["Si"]!.Value, 3);
        Assert.Equal(7, results[1].CoeffVersion);
        Assert.Empty(_repo.GetResults("P-404"));                 // 无结果样品返回空
    }

    [Fact]
    public void UpdateLatestResultArchivePosition_只更新最新一条结果的归档位置()
    {
        var now = DateTime.Parse("2026-12-23 10:00:00");
        _repo.Insert(new ProductionSample { SampleId = "P-201", Status = ProductionStatus.Completed, CreatedTime = now });
        _repo.InsertResult(new AnalysisResult
        {
            SampleId = "P-201",
            ResultStatus = AnalysisResultStatus.Success,
            OperationTime = now,
        });
        _repo.InsertResult(new AnalysisResult
        {
            SampleId = "P-201",
            ResultStatus = AnalysisResultStatus.Success,
            OperationTime = now.AddMinutes(3),   // 最新一条
        });

        _repo.UpdateLatestResultArchivePosition("P-201", "归档盒3");

        var results = _repo.GetResults("P-201");
        Assert.Equal("归档盒3", results[0].ArchivePosition);      // 最新一条回写去向
        Assert.Null(results[1].ArchivePosition);                  // 历史结果不受影响
    }

    public void Dispose()
    {
        try
        {
            // 连接池（Pooling=true）会持有文件句柄，先清池再删临时目录（否则 IOException）
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var dir = Path.GetDirectoryName(_dbPath)!;
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // 清理失败不影响测试结论
        }
    }

    [Fact]
    public void 存量库迁移_元素双存表删除Measured列且Corrected数据保留()
    {
        // 复刻真实库存量形态：sqlite_master 中的 DDL 可能保留 "IF NOT EXISTS" 前缀
        // （建表脚本原样保留）或带双引号表名（历史换位重建 ALTER RENAME 后），
        // 回归：换位重建未改写任一形态时，重建语句会因目标表已存在而崩溃
        var dbPath = Path.Combine(Path.GetTempPath(), "ar_migration_dbl_" + Guid.NewGuid().ToString("N"), "t.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var legacyDb = new Db(dbPath);
        try
        {
            using (var conn = legacyDb.Open())
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE Production_Sample (
                        SampleID TEXT PRIMARY KEY, SampleType TEXT NOT NULL DEFAULT 'Production',
                        AlloyType TEXT, RackPosition TEXT, AssociatedMethod TEXT,
                        Status TEXT NOT NULL DEFAULT 'PendingAnalysis', CreatedTime TEXT NOT NULL,
                        Remark TEXT, FailureReason TEXT);
                    INSERT INTO Production_Sample (SampleID, CreatedTime) VALUES ('PRD-DBL1', '2026-01-01 08:00:00');
                    CREATE TABLE "Analysis_Result" (
                        ResultID INTEGER PRIMARY KEY AUTOINCREMENT,
                        SampleID TEXT NOT NULL REFERENCES "Production_Sample"(SampleID) ON DELETE CASCADE,
                        RawIntensity TEXT, Measured_Si REAL, Corrected_Si REAL,
                        CoeffVersion INTEGER, IsPass INTEGER NOT NULL DEFAULT 1,
                        ResultStatus TEXT NOT NULL DEFAULT 'Success',
                        ArchivePosition TEXT, OperationTime TEXT NOT NULL);
                    INSERT INTO Analysis_Result (SampleID, Measured_Si, Corrected_Si, IsPass, OperationTime)
                        VALUES ('PRD-DBL1', 0.12, 0.119, 1, '2026-01-01 08:05:00');
                    """;
                cmd.ExecuteNonQuery();
            }

            new DbInitializer(legacyDb).EnsureCreated();

            SqliteConnection.ClearAllPools();
            using var mc = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite }.ToString());
            mc.Open();
            using var check = mc.CreateCommand();
            check.CommandText = "SELECT Corrected_Si FROM Analysis_Result WHERE SampleID = 'PRD-DBL1'";
            Assert.Equal(0.119, Convert.ToDouble(check.ExecuteScalar()));   // Corrected 数据保留
            using var cols = mc.CreateCommand();
            cols.CommandText = "PRAGMA table_info(Analysis_Result);";
            var names = new List<string>();
            using (var r = cols.ExecuteReader())
            {
                while (r.Read()) { names.Add(r.GetString(1)); }
            }
            Assert.DoesNotContain("Measured_Si", names);   // Measured 列已删除
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            var dir = Path.GetDirectoryName(dbPath)!;
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void 存量库迁移_AnalysisResult单浓度列重建为元素列且数据保留()
    {
        // 模拟旧库：手工建含 MeasuredConc/CorrectedConc 的旧结构 Analysis_Result（无元素双存列）
        var dbPath = Path.Combine(Path.GetTempPath(), "prod_repo_test", $"{Guid.NewGuid():N}.db");
        try
        {
            var legacyDb = new Db(dbPath);
            using (var conn = legacyDb.Open())
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE Production_Sample (
                        SampleID TEXT PRIMARY KEY, SampleType TEXT NOT NULL DEFAULT 'Production',
                        AlloyType TEXT, RackPosition TEXT, AssociatedMethod TEXT,
                        Status TEXT NOT NULL DEFAULT 'PendingAnalysis', CreatedTime TEXT NOT NULL,
                        Remark TEXT, FailureReason TEXT);
                    INSERT INTO Production_Sample (SampleID, CreatedTime) VALUES ('PRD-MIG1', '2026-01-01 08:00:00');
                    CREATE TABLE Analysis_Result (
                        ResultID INTEGER PRIMARY KEY AUTOINCREMENT,
                        SampleID TEXT NOT NULL REFERENCES Production_Sample(SampleID) ON DELETE CASCADE,
                        RawIntensity TEXT, MeasuredConc REAL, CorrectedConc REAL, CoeffVersion INTEGER,
                        IsPass INTEGER NOT NULL DEFAULT 1, ResultStatus TEXT NOT NULL DEFAULT 'Success',
                        ArchivePosition TEXT, OperationTime TEXT NOT NULL);
                    INSERT INTO Analysis_Result (SampleID, MeasuredConc, CorrectedConc, IsPass, OperationTime)
                        VALUES ('PRD-MIG1', 0.12, 0.119, 1, '2026-01-01 08:05:00');
                    """;
                cmd.ExecuteNonQuery();
            }

            new DbInitializer(legacyDb).EnsureCreated();

            // 迁移后列结构校验：元素双存列存在、旧单浓度列已删除
            var migratedCols = new List<string>();
            SqliteConnection.ClearAllPools();
            using (var mc = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite }.ToString()))
            {
                mc.Open();
                using var mc2 = mc.CreateCommand();
                mc2.CommandText = "PRAGMA table_info(Analysis_Result);";
                using var r2 = mc2.ExecuteReader();
                while (r2.Read()) { migratedCols.Add(r2.GetString(1)); }
            }
            Assert.Contains("Corrected_Si", migratedCols);
            Assert.DoesNotContain("MeasuredConc", migratedCols);
            Assert.DoesNotContain("Measured_Al", migratedCols);   // v1.3：迁移后仅保留最终浓度列

            var repo = new ProductionSampleRepository(legacyDb);
            var results = repo.GetAllResults();
            var row = Assert.Single(results);
            Assert.Equal("PRD-MIG1", row.SampleId);           // 旧数据公共列保留
            Assert.Null(row.CorrectedElements.GetValueOrDefault("Si"));   // 旧单浓度值无法对应元素口径 → 留空
            Assert.True(row.IsPass);

            // 新结构可正常写入元素值并读回
            repo.InsertResult(new AnalysisResult
            {
                SampleId = "PRD-MIG1",
                CorrectedElements = new() { ["Si"] = 0.049 },
                OperationTime = DateTime.Now,
            });
            var after = repo.GetResults("PRD-MIG1");
            Assert.Equal(2, after.Count);
            Assert.Equal(0.049, after[0].CorrectedElements["Si"]);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var dir = Path.GetDirectoryName(dbPath)!;
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public void Diameter_插入分页往返与存量库迁移补齐()
    {
        var today = DateTime.Today;
        _repo.Insert(new ProductionSample
        {
            SampleId = "P-DIA-1",
            AlloyType = "纯铝",
            AssociatedMethod = "GB/T 7999-A",
            Diameter = 50.25,
            Status = ProductionStatus.Pending,
            CreatedTime = today,
        });

        var fromAll = Assert.Single(_repo.GetAll(), p => p.SampleId == "P-DIA-1");
        Assert.Equal(50.25, fromAll.Diameter);
        var fromPage = Assert.Single(_repo.GetPage(today, null, null, 20), p => p.SampleId == "P-DIA-1");
        Assert.Equal(50.25, fromPage.Diameter);
        Assert.Null(fromAll.FeedPosition);      // 未写进料位读回 NULL

        // 存量旧库（含 RackPosition 列触发 MigrateDropProductionRackColumn 换位重建，且缺 Diameter 列）：
        // EnsureCreated 须在表重建之后补齐 Diameter 列，避免重建覆盖新列（Status 用新值避免叠加旧状态约束迁移）
        var dbPath = Path.Combine(Path.GetTempPath(), "prd_repo_test", $"{Guid.NewGuid():N}.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        try
        {
            var legacyDb = new Db(dbPath);
            using (var conn = legacyDb.Open())
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE Production_Sample (
                        SampleID TEXT PRIMARY KEY,
                        SampleType TEXT NOT NULL DEFAULT 'Production' CHECK (SampleType = 'Production'),
                        AlloyType TEXT,
                        RackPosition TEXT,
                        AssociatedMethod TEXT,
                        Status TEXT NOT NULL DEFAULT 'PendingAnalysis' CHECK (Status IN ('PendingAnalysis','Completed')),
                        CreatedTime TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                        Remark TEXT,
                        FailureReason TEXT);
                    INSERT INTO Production_Sample (SampleID, AlloyType, RackPosition, AssociatedMethod, Status, CreatedTime)
                    VALUES ('PRD-OLD-1', '纯铝', 'P01', 'GB/T 7999-A', 'PendingAnalysis', '2026-01-01 08:00:00');
                    """;
                cmd.ExecuteNonQuery();
            }

            new DbInitializer(legacyDb).EnsureCreated();

            var repo = new ProductionSampleRepository(legacyDb);
            var legacy = Assert.Single(repo.GetAll(), p => p.SampleId == "PRD-OLD-1");
            Assert.Null(legacy.Diameter);
            Assert.Null(legacy.FeedPosition);       // 重建迁移后旧行补列保留 NULL

            repo.Insert(new ProductionSample
            {
                SampleId = "PRD-NEW-1",
                AlloyType = "铸造铝-ZL101-S",
                AssociatedMethod = "GB/T 7999-A",
                Diameter = 60.0,
                FeedPosition = ProductionFeedPosition.Manual,
                Status = ProductionStatus.Pending,
                CreatedTime = today,
            });
            var inserted = Assert.Single(repo.GetAll(), p => p.SampleId == "PRD-NEW-1");
            Assert.Equal(60.0, inserted.Diameter);
            Assert.Equal(ProductionFeedPosition.Manual, inserted.FeedPosition);     // 存量库补列后可写可读
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }
}
