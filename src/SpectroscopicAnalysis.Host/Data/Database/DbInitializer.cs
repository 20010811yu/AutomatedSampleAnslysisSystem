using System.Data;
using System.Data.Common;

namespace SpectroscopicAnalysis.Host.Data.Database;

/// <summary>
/// 建表脚本：字段定义见 docs/上位机任务清单.md 第三节（P19–21）与进阶设计 1.3 节。
/// 全部幂等（IF NOT EXISTS），重复执行安全。
/// </summary>
public sealed class DbInitializer
{
    private readonly Db _db;

    public DbInitializer(Db db) => _db = db;

    private static readonly string[] Scripts =
    {
        // 样品档案表
        """
        CREATE TABLE IF NOT EXISTS SCT_Sample (
            SampleID            TEXT PRIMARY KEY,
            SampleType          TEXT NOT NULL CHECK (SampleType IN ('SettingUp','Control','TypeStd','Production')),
            AlloyType           TEXT,
            RackPosition        TEXT,
            AssociatedMethod    TEXT,
            PairSampleId        TEXT,
            InitialThickness    REAL NOT NULL,
            CurrentThickness    REAL NOT NULL,
            MinThickness        REAL NOT NULL,
            Diameter            REAL,
            UsageCount          INTEGER NOT NULL DEFAULT 0,
            MaxUsageCount       INTEGER NOT NULL,
            Status              TEXT NOT NULL CHECK (Status IN ('Normal','NeedMeasure','Warning','Disabled')),
            LastUseTime         TEXT,
            LastHeightCheckTime TEXT,
            IsActive            INTEGER NOT NULL DEFAULT 1,
            CreatedTime         TEXT NOT NULL DEFAULT (datetime('now','localtime'))
        );
        """,
        // 标准值表
        """
        CREATE TABLE IF NOT EXISTS SCT_CertifiedValue (
            ID             INTEGER PRIMARY KEY AUTOINCREMENT,
            SampleID       TEXT NOT NULL REFERENCES SCT_Sample(SampleID),
            Element        TEXT NOT NULL,
            CertifiedValue REAL NOT NULL,
            Unit           TEXT NOT NULL DEFAULT '%',
            Uncertainty    REAL
        );
        """,
        // 校正系数表（版本化：同方法/元素保留多版本，IsCurrent 仅生效时间最新的版本为 1；不含操作者字段——身份内容已移除）
        // SourceSampleID（来源标准样）外键引用 SCT_Sample.SampleID，可空（NULL 不参与约束）；
        // ON DELETE SET NULL：删除被引用标准样时不阻塞级联删除流程，系数版本保留（来源置空）
        """
        CREATE TABLE IF NOT EXISTS CorrectionCoefficient (
            CoeffID          INTEGER PRIMARY KEY AUTOINCREMENT,
            MethodID         TEXT NOT NULL,
            Element          TEXT NOT NULL,
            Slope            REAL NOT NULL,
            Intercept        REAL NOT NULL,
            EffectiveTime    TEXT NOT NULL,
            SourceSampleID   TEXT REFERENCES SCT_Sample(SampleID) ON DELETE SET NULL,
            IsCurrent        INTEGER NOT NULL DEFAULT 0,
            ReferenceElement TEXT,
            Version          INTEGER NOT NULL DEFAULT 1
        );
        """,
        // SCT 操作日志表（审计全字段，见任务清单 2.4）
        """
        CREATE TABLE IF NOT EXISTS SCT_OperationLog (
            LogID            INTEGER PRIMARY KEY AUTOINCREMENT,
            SampleID         TEXT,
            OperationType    TEXT NOT NULL,
            TriggerReason    TEXT,
            RawIntensity     TEXT,
            MeasuredConc     TEXT,
            CorrectedConc    TEXT,
            IsPass           INTEGER,
            ThicknessBefore  REAL,
            ThicknessAfter   REAL,
            CoeffBefore      TEXT,
            CoeffAfter       TEXT,
            StartTime        TEXT,
            OperationTime    TEXT NOT NULL DEFAULT (datetime('now','localtime')),
            ResultStatus     TEXT NOT NULL DEFAULT 'Success' CHECK (ResultStatus IN ('Success','Fail','Warning'))
        );
        """,
        // 控制限表
        """
        CREATE TABLE IF NOT EXISTS ControlLimit (
            LimitID    INTEGER PRIMARY KEY AUTOINCREMENT,
            SampleID   TEXT NOT NULL REFERENCES SCT_Sample(SampleID),
            Element    TEXT NOT NULL,
            UpperLimit REAL NOT NULL,
            LowerLimit REAL NOT NULL,
            LimitType  TEXT NOT NULL DEFAULT 'Sigma' CHECK (LimitType IN ('Absolute','Percent','Sigma'))
        );
        """,
        // 生产样品档案表（取 SCT_Sample 的生产样子集独立建表，生产样不再存于 SCT_Sample）
        """
        CREATE TABLE IF NOT EXISTS Production_Sample (
            SampleID         TEXT PRIMARY KEY,
            SampleType       TEXT NOT NULL DEFAULT 'Production' CHECK (SampleType = 'Production'),
            AlloyType        TEXT,
            AssociatedMethod TEXT,
            Diameter         REAL,
            Status           TEXT NOT NULL DEFAULT 'PendingAnalysis' CHECK (Status IN ('PendingAnalysis','Completed')),
            CreatedTime      TEXT NOT NULL DEFAULT (datetime('now','localtime')),
            Remark           TEXT,
            FailureReason    TEXT,
            FeedPosition     TEXT
        );
        """,
        // 分析结果表（生产样分析归档：GNR 仪器最终浓度 + 系数版本可追溯；浓度列 Corrected_* 为
        // 协议 v1.3 命令 160 返回的最终浓度——仪器已应用最近标准化系数，上位机不再自算校正）
        """
        CREATE TABLE IF NOT EXISTS Analysis_Result (
            ResultID        INTEGER PRIMARY KEY AUTOINCREMENT,
            SampleID        TEXT NOT NULL REFERENCES Production_Sample(SampleID) ON DELETE CASCADE,
            RawIntensity    TEXT,
            Corrected_Al      REAL,
            Corrected_Si      REAL,
            Corrected_Fe      REAL,
            Corrected_Cu      REAL,
            Corrected_Mg      REAL,
            Corrected_Zn      REAL,
            Corrected_Mn      REAL,
            Corrected_Ti      REAL,
            Corrected_V       REAL,
            Corrected_Ga      REAL,
            CoeffVersion    INTEGER,
            IsPass          INTEGER NOT NULL DEFAULT 1,
            ResultStatus    TEXT NOT NULL DEFAULT 'Success' CHECK (ResultStatus IN ('Success','Fail','Warning')),
            ArchivePosition TEXT,
            OperationTime   TEXT NOT NULL DEFAULT (datetime('now','localtime')),
            GradedAlloy     TEXT
        );
        """,
        // 判定标准表（各具体牌号的化学成分标准限值；一行对应一个具体牌号，元素口径与 Analysis_Result 一致）
        """
        CREATE TABLE IF NOT EXISTS Grading_Standard (
            StandardID            INTEGER PRIMARY KEY AUTOINCREMENT,
            Category              TEXT NOT NULL CHECK (Category IN ('纯铝','铸造铝','变形铝')),
            Grade                 TEXT NOT NULL,
            AlloyType             TEXT NOT NULL UNIQUE,
            DisplayName           TEXT,
            Alias                 TEXT,
            StandardCode          TEXT NOT NULL,
            SortOrder             INTEGER NOT NULL DEFAULT 100,
            AlMin                 REAL,
            OtherSingleMax        REAL,
            OtherSingleDecimals   INTEGER NOT NULL DEFAULT 2,
            TotalImpurityMax      REAL,
            TotalImpurityDecimals INTEGER NOT NULL DEFAULT 2,
            SiMin REAL, SiMax REAL, SiDecimals INTEGER,
            FeMin REAL, FeMax REAL, FeDecimals INTEGER,
            CuMin REAL, CuMax REAL, CuDecimals INTEGER,
            MgMin REAL, MgMax REAL, MgDecimals INTEGER,
            ZnMin REAL, ZnMax REAL, ZnDecimals INTEGER,
            MnMin REAL, MnMax REAL, MnDecimals INTEGER,
            TiMin REAL, TiMax REAL, TiDecimals INTEGER,
            VMin  REAL, VMax  REAL, VDecimals  INTEGER,
            GaMin REAL, GaMax REAL, GaDecimals INTEGER
        );
        """,
        // 常用查询索引
        "CREATE INDEX IF NOT EXISTS IX_OperationLog_Sample_Time ON SCT_OperationLog(SampleID, OperationTime);",
        "CREATE INDEX IF NOT EXISTS IX_Coefficient_Method_Current ON CorrectionCoefficient(MethodID, Element, IsCurrent);",
        "CREATE INDEX IF NOT EXISTS IX_ProductionSample_Status_Time ON Production_Sample(Status, CreatedTime);",
        "CREATE INDEX IF NOT EXISTS IX_AnalysisResult_Sample_Time ON Analysis_Result(SampleID, OperationTime);",
        "CREATE INDEX IF NOT EXISTS IX_GradingStandard_Category_Order ON Grading_Standard(Category, SortOrder);",
        // 控制限仅允许关联检查样（任务清单第三节硬性约束；SQLite 外键无法跨列限定父表类型，以触发器强制）
        "DROP TRIGGER IF EXISTS trg_ControlLimit_ControlOnly;",
        """
        CREATE TRIGGER trg_ControlLimit_ControlOnly
        BEFORE INSERT ON ControlLimit
        FOR EACH ROW
        WHEN (SELECT SampleType FROM SCT_Sample WHERE SampleID = NEW.SampleID) != 'Control'
        BEGIN
            SELECT RAISE(ABORT, '控制限仅允许关联检查样（SampleType=Control）');
        END;
        """,
        // 校正系数仅来源于标准样/控样（SourceSampleID 可空；同规则以触发器强制）
        // 触发器报错文案随样品显示名改名更新（控样→标准样、类型标准化样→控样），DROP 后重建使存量库同步生效
        "DROP TRIGGER IF EXISTS trg_CorrectionCoefficient_SourceSampleType;",
        """
        CREATE TRIGGER trg_CorrectionCoefficient_SourceSampleType
        BEFORE INSERT ON CorrectionCoefficient
        FOR EACH ROW
        WHEN NEW.SourceSampleID IS NOT NULL
             AND (SELECT SampleType FROM SCT_Sample WHERE SampleID = NEW.SourceSampleID) NOT IN ('SettingUp', 'TypeStd')
        BEGIN
            SELECT RAISE(ABORT, '校正系数来源样品仅允许标准样/控样（SettingUp/TypeStd）');
        END;
        """,
        // 存量库升级：删除旧版"仅 TypeStd 允许合金"触发器，改为放行检查样与控样（标准样 SettingUp 仍禁止）
        "DROP TRIGGER IF EXISTS trg_SCT_Sample_AlloyType_TypeStdOnly;",
        "DROP TRIGGER IF EXISTS trg_SCT_Sample_AlloyType_TypeStdOnly_Update;",
        // SCT 样品牌号仅检查样/控样可关联（标准样 SettingUp 不关联牌号；生产样 Production_Sample 不受限）
        // 报错文案改名后重建（CREATE IF NOT EXISTS 不会更新存量库，须先 DROP）
        "DROP TRIGGER IF EXISTS trg_SCT_Sample_AlloyType_Allowed;",
        "DROP TRIGGER IF EXISTS trg_SCT_Sample_AlloyType_Allowed_Update;",
        """
        CREATE TRIGGER trg_SCT_Sample_AlloyType_Allowed
        BEFORE INSERT ON SCT_Sample
        FOR EACH ROW
        WHEN NEW.AlloyType IS NOT NULL AND NEW.SampleType NOT IN ('TypeStd', 'Control')
        BEGIN
            SELECT RAISE(ABORT, '牌号仅允许关联检查样或控样（SampleType=Control/TypeStd）');
        END;
        """,
        """
        CREATE TRIGGER trg_SCT_Sample_AlloyType_Allowed_Update
        BEFORE UPDATE OF AlloyType ON SCT_Sample
        FOR EACH ROW
        WHEN NEW.AlloyType IS NOT NULL AND NEW.SampleType NOT IN ('TypeStd', 'Control')
        BEGIN
            SELECT RAISE(ABORT, '牌号仅允许关联检查样或控样（SampleType=Control/TypeStd）');
        END;
        """,
    };

    /// <summary>创建全部表与索引（单事务执行）；并迁移存量库缺失列。</summary>
    public void EnsureCreated()
    {
        using var conn = _db.Open();
        // 修复历史迁移中断遗留的悬空外键（子表 DDL 引用已删除的 X_old 表；事务外：换位重建含 RENAME）
        RepairStaleForeignKeyReferences(conn);
        // 一次性重建旧结构系数表（缺版本唯一索引即旧表）：来源必填（标准样/控样）+ 版本唯一约束，
        // 重建后由 SeedData.SeedCoefficientsIfEmpty 重填；新结构表不重复重建。
        DropLegacyCoefficientTableIfAny(conn);
        // 存量库移除样品名称字段（须在事务外：legacy_alter_table PRAGMA 事务内不生效）
        DropSampleNameColumnIfPresent(conn);
        // 生产样货架列删除（须在事务外：DROP 父表会触发外键级联清空 Analysis_Result，需临时关闭外键）
        MigrateDropProductionRackColumn(conn);
        // Analysis_Result 旧结构（MeasuredConc/CorrectedConc 单浓度列）重建为元素级最终浓度列（事务外，原因同上）
        RebuildAnalysisResultIfLegacy(conn);
        // 存量"元素双存"结构（Measured_*/Corrected_* 20 列）迁移为仅最终浓度列（协议 v1.3 起仪器只输出
        // 已应用标准化系数的最终浓度，实测浓度列无数据来源；事务外，原因同上）
        DropMeasuredElementColumns(conn);
        // 记录建表前 Grading_Standard 是否已存在及当前库迁移版本（PRAGMA user_version）：
        // - 新库（!hadGradingStandardTable）：写入全部 51 个初始牌号并置 user_version=1；
        // - 存量旧库（hadGradingStandardTable && user_version < 1）：仅一次性补齐 GB/T 1173-2013 新增的 34 条，
        //   绝不复活用户曾删除的旧牌号，完成后置 user_version=1；
        // - 已迁移库（user_version >= 1）：重启不再补插，任何删除的牌号均不复活。
        var hadGradingStandardTable = TableExists(conn, "Grading_Standard");
        var userVersion = GetUserVersion(conn);
        using var tx = conn.BeginTransaction();
        foreach (var sql in Scripts)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        if (!hadGradingStandardTable)
        {
            foreach (var std in Correction.CompositionStandards.CreateInitialStandards())
            {
                Repositories.GradingStandardRepository.InsertCore(conn, tx, std, ignoreDuplicate: true);
            }
            SetUserVersion(conn, tx, 1);
        }
        else if (userVersion < 1)
        {
            foreach (var std in Correction.CompositionStandards.CreateGb1173SupplementStandards())
            {
                Repositories.GradingStandardRepository.InsertCore(conn, tx, std, ignoreDuplicate: true);
            }
            SetUserVersion(conn, tx, 1);
        }
        // 存量库迁移：建表脚本对旧库不生效（IF NOT EXISTS），缺失列按表逐个补齐
        AddColumnIfMissing(conn, tx, "SCT_Sample", "AssociatedMethod", "TEXT");
        // 兼任孪生档案编号（检查样 ↔ 控样互指；存量行为 NULL）
        AddColumnIfMissing(conn, tx, "SCT_Sample", "PairSampleId", "TEXT");
        // 操作日志补开始时间列（生产样=注册提交时刻，SCT 样=指令下发时刻；存量行为 NULL）
        AddColumnIfMissing(conn, tx, "SCT_OperationLog", "StartTime", "TEXT");
        // 分析结果补自动定级牌号列（原铝自动定级留痕，如 "纯铝-Al99.70"；存量行为 NULL）
        AddColumnIfMissing(conn, tx, "Analysis_Result", "GradedAlloy", "TEXT");
        // 生产样状态机改版（Normal/Analyzing/Failed → PendingAnalysis，失败改记 FailureReason）：
        // 旧表 Status 带 4 值 CHECK 约束无法直接改，需重建表迁移（幂等：仅旧约束存在时执行）
        MigrateProductionStatusCheck(conn, tx);
        // 样品直径列（单位 mm；存量库幂等补齐；须在 Production_Sample 重建迁移之后执行防覆盖）
        AddColumnIfMissing(conn, tx, "SCT_Sample", "Diameter", "REAL");
        AddColumnIfMissing(conn, tx, "Production_Sample", "Diameter", "REAL");
        // 生产样进料位列（M01 手动进料位 / CA 进料带A / CB 进料带B；存量库幂等补齐，存量行为 NULL；
        // 同样须在 Production_Sample 重建迁移之后执行防覆盖）
        AddColumnIfMissing(conn, tx, "Production_Sample", "FeedPosition", "TEXT");
        // 控制限仅允许关联检查样：清理存量库中挂在非 Control 样上的控制限（幂等）
        using (var clean = conn.CreateCommand())
        {
            clean.Transaction = tx;
            clean.CommandText = """
                DELETE FROM ControlLimit
                WHERE SampleID IN (SELECT SampleID FROM SCT_Sample WHERE SampleType != 'Control')
                """;
            clean.ExecuteNonQuery();
        }
        // 校正系数仅来源于标准样/控样：清理存量库中来源为其他类型的系数行（幂等）
        using (var cleanCoeff = conn.CreateCommand())
        {
            cleanCoeff.Transaction = tx;
            cleanCoeff.CommandText = """
                DELETE FROM CorrectionCoefficient
                WHERE SourceSampleID IS NOT NULL
                  AND SourceSampleID IN (SELECT SampleID FROM SCT_Sample WHERE SampleType NOT IN ('SettingUp', 'TypeStd'))
                """;
            cleanCoeff.ExecuteNonQuery();
        }
        // SCT 样品牌号仅检查样/控样：清理存量库中标准样（SettingUp）上的牌号值（幂等）
        using (var cleanAlloy = conn.CreateCommand())
        {
            cleanAlloy.Transaction = tx;
            cleanAlloy.CommandText = "UPDATE SCT_Sample SET AlloyType = NULL WHERE SampleType NOT IN ('TypeStd', 'Control') AND AlloyType IS NOT NULL";
            cleanAlloy.ExecuteNonQuery();
        }
        // 过薄自动禁用兜底（幂等）：运行时各写厚度路径（测高回喂/手动测高登记/阈值调整）均已判定，
        // 此处兜住存量/导入数据——当前厚度低于最小厚度的样品状态统一归一为 Disabled（报废更换）；
        // CurrentThickness > 0 守卫：0=厚度未知（新注册未测高样），不得误判过薄
        using (var thinDisabled = conn.CreateCommand())
        {
            thinDisabled.Transaction = tx;
            thinDisabled.CommandText = "UPDATE SCT_Sample SET Status = 'Disabled' WHERE CurrentThickness > 0 AND CurrentThickness < MinThickness AND Status != 'Disabled'";
            thinDisabled.ExecuteNonQuery();
        }
        // 启停用归一（幂等）：IsActive 随状态联动（需测高/过薄禁用 → 停用）；
        // 仅单向收敛停用，Normal 样不强制启用（保留 SCT 管理页人工停用的结果）
        using (var activeNormalize = conn.CreateCommand())
        {
            activeNormalize.Transaction = tx;
            activeNormalize.CommandText = "UPDATE SCT_Sample SET IsActive = 0 WHERE Status IN ('NeedMeasure','Disabled') AND IsActive != 0";
            activeNormalize.ExecuteNonQuery();
        }
        // 生产样档案独立建表后，清理存量库 SCT_Sample 中的生产样行（先删子表引用再删本体，生产样数据由 Production_Sample 提供）
        PurgeProductionFromSctSample(conn, tx);
        // 校正系数版本化修复（幂等，须在建唯一索引前执行）：
        // ① 历史库无版本唯一约束时种子数据可能重复播种，先按（方法,元素,版本,来源）去重，保留最小 CoeffID
        //   （来源参与唯一性：同方法/元素/版本允许标准样与控样两套系数并存）；
        // ② 有效性规则：同（方法,元素）保留多版本，仅生效时间最新的版本为当前有效（并列时取版本高者），归一化 IsCurrent。
        DedupeAndNormalizeCoefficients(conn, tx);
        // 来源必填：系数来源仅标准样/控样两类，存量空来源回填为具体标准样型号（按 CoeffID 轮转分配，幂等；
        // 注意 SQLite 子查询 OFFSET 内不能引用外层列，改用"按编号计数定位"实现轮转）
        using (var fillSource = conn.CreateCommand())
        {
            fillSource.Transaction = tx;
            fillSource.CommandText = """
                UPDATE CorrectionCoefficient SET SourceSampleID = (
                    SELECT s.SampleID FROM SCT_Sample s
                    WHERE s.SampleType = 'SettingUp'
                      AND (SELECT COUNT(*) FROM SCT_Sample s2
                           WHERE s2.SampleType = 'SettingUp' AND s2.SampleID <= s.SampleID)
                        = (CorrectionCoefficient.CoeffID % (SELECT COUNT(*) FROM SCT_Sample WHERE SampleType = 'SettingUp')) + 1
                )
                WHERE SourceSampleID IS NULL
                  AND EXISTS (SELECT 1 FROM SCT_Sample WHERE SampleType = 'SettingUp')
                """;
            fillSource.ExecuteNonQuery();
        }
        using (var idx = conn.CreateCommand())
        {
            idx.Transaction = tx;
            // 版本+来源唯一索引：同方法/元素/版本允许标准样与控样两套系数并存；防重复播种，使 INSERT OR IGNORE 真正生效
            idx.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS UX_Coefficient_Method_Element_Version_Source ON CorrectionCoefficient(MethodID, Element, Version, SourceSampleID);";
            idx.ExecuteNonQuery();
        }
        // 货架编号改版迁移（一次性，user_version 1→2）：
        // 货架1 更名货架A（A01–A25 行优先连续编号，行以数字 1–5 表示）、货架2 更名货架B（B01–B32）；
        // 存量旧编号按物理位置换算：A01–A05 不变，B→A06–A10，C→A11–A15，D→A16–A20，E→A21–A25，P01–P32→B01–B32
        MigrateRackPositionCodes(conn, tx, (int)userVersion);
        tx.Commit();
    }

    /// <summary>SCT 样架位旧编号 → 新编号一次性迁移（幂等，user_version 门控）：
    /// 旧 5×5 布局 A01–E05（行字母）与货架2 P01–P32 换算为新布局 货架A A01–A25 + 货架B B01–B32；
    /// 物理位置不变，仅编号换算。已在目标编码内的值（如新库种子）原样保留。</summary>
    private static void MigrateRackPositionCodes(DbConnection conn, DbTransaction tx, int userVersion)
    {
        if (userVersion >= 2)
        {
            return;     // 已迁移库：跳过
        }

        var updates = new List<(string SampleId, string NewCode)>();
        using (var select = conn.CreateCommand())
        {
            select.Transaction = tx;
            select.CommandText = "SELECT SampleID, RackPosition FROM SCT_Sample WHERE RackPosition IS NOT NULL AND RackPosition != ''";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                var sampleId = reader.GetString(0);
                var old = reader.GetString(1).Trim();
                var rowLetter = '\0';
                var col = 0;
                if (old.Length >= 2 && old[0] >= 'A' && old[0] <= 'E'
                    && int.TryParse(old[1..], out col) && col >= 1 && col <= 5)
                {
                    rowLetter = old[0];
                }

                string? newCode;
                if (rowLetter != '\0')
                {
                    newCode = rowLetter switch
                    {
                        'A' => $"A{col:00}",                          // 货架A 第1行：不变
                        'B' => $"A{5 + col:00}",                      // 第2行 → A06–A10
                        'C' => $"A{10 + col:00}",                     // 第3行 → A11–A15
                        'D' => $"A{15 + col:00}",                     // 第4行 → A16–A20
                        _ => $"A{20 + col:00}",                       // 第5行 → A21–A25
                    };
                }
                else if (old.Length >= 2 && old[0] == 'P'
                         && int.TryParse(old[1..], out var p) && p >= 1 && p <= 32)
                {
                    newCode = $"B{p:00}";                             // 货架2 → 货架B B01–B32
                }
                else
                {
                    newCode = null;                                   // 非旧编号口径（遗留/异常值）：不动
                }
                if (newCode != null && newCode != old)
                {
                    updates.Add((sampleId, newCode));
                }
            }
        }

        foreach (var (sampleId, newCode) in updates)
        {
            using var update = conn.CreateCommand();
            update.Transaction = tx;
            update.CommandText = "UPDATE SCT_Sample SET RackPosition = @code WHERE SampleID = @id";
            var pCode = update.CreateParameter();
            pCode.ParameterName = "@code";
            pCode.Value = newCode;
            update.Parameters.Add(pCode);
            var pId = update.CreateParameter();
            pId.ParameterName = "@id";
            pId.Value = sampleId;
            update.Parameters.Add(pId);
            update.ExecuteNonQuery();
        }

        SetUserVersion(conn, tx, 2);
    }

    /// <summary>旧结构系数表一次性重建：表存在但缺版本+来源唯一索引（UX_Coefficient_Method_Element_Version_Source）即视为旧表，整体删除；
    /// 表结构与演示数据由建表脚本与 SeedData.SeedCoefficientsIfEmpty 重填。新结构表跳过，不丢失后续录入数据。</summary>
    private static void DropLegacyCoefficientTableIfAny(DbConnection conn)
    {
        using (var check = conn.CreateCommand())
        {
            check.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'table' AND name = 'CorrectionCoefficient'
                  AND NOT EXISTS (
                      SELECT 1 FROM sqlite_master
                      WHERE type = 'index' AND name = 'UX_Coefficient_Method_Element_Version_Source'
                  )
                """;
            var legacy = (long)(check.ExecuteScalar() ?? 0L);
            if (legacy == 0)
            {
                return;
            }
        }

        using var drop = conn.CreateCommand();
        drop.CommandText = "DROP TABLE CorrectionCoefficient;";
        drop.ExecuteNonQuery();
    }

    /// <summary>校正系数去重与 IsCurrent 归一化（幂等）：有效性仅由生效时间最新（并列取版本高者）的版本持有。</summary>
    private static void DedupeAndNormalizeCoefficients(DbConnection conn, DbTransaction tx)
    {
        using (var dedupe = conn.CreateCommand())
        {
            dedupe.Transaction = tx;
            dedupe.CommandText = """
                DELETE FROM CorrectionCoefficient
                WHERE CoeffID NOT IN (
                    SELECT MIN(CoeffID) FROM CorrectionCoefficient GROUP BY MethodID, Element, Version, SourceSampleID
                )
                """;
            dedupe.ExecuteNonQuery();
        }

        using var normalize = conn.CreateCommand();
        normalize.Transaction = tx;
        normalize.CommandText = """
            UPDATE CorrectionCoefficient SET IsCurrent = CASE WHEN CoeffID = (
                SELECT c2.CoeffID FROM CorrectionCoefficient c2
                WHERE c2.MethodID = CorrectionCoefficient.MethodID
                  AND c2.Element  = CorrectionCoefficient.Element
                ORDER BY c2.EffectiveTime DESC, c2.Version DESC, c2.CoeffID DESC
                LIMIT 1
            ) THEN 1 ELSE 0 END
            """;
        normalize.ExecuteNonQuery();
    }

    /// <summary>清理存量库 SCT_Sample 中的生产样行（幂等）：先删子表引用再删本体；生产样数据由 Production_Sample 表提供。
    /// SCT_OperationLog 为审计日志按规范保留（其 SampleID 无外键约束，不受影响）。</summary>
    private static void PurgeProductionFromSctSample(DbConnection conn, DbTransaction tx)
    {
        foreach (var table in new[] { "ControlLimit", "SCT_CertifiedValue" })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                DELETE FROM {table} WHERE SampleID IN (
                    SELECT SampleID FROM SCT_Sample WHERE SampleType = 'Production'
                )
                """;
            cmd.ExecuteNonQuery();
        }

        using var purge = conn.CreateCommand();
        purge.Transaction = tx;
        purge.CommandText = "DELETE FROM SCT_Sample WHERE SampleType = 'Production'";
        purge.ExecuteNonQuery();
    }

    /// <summary>生产样状态机改版迁移（幂等）：旧表 Status 带 4 值 CHECK（Normal/Analyzing/Completed/Failed）时
    /// 重建表——新表 CHECK 仅允许 PendingAnalysis/Completed，旧状态值归一化为 PendingAnalysis，并补 FailureReason 列。</summary>
    private static void MigrateProductionStatusCheck(DbConnection conn, DbTransaction tx)
    {
        var needsRebuild = false;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'Production_Sample';";
            var ddl = cmd.ExecuteScalar() as string ?? string.Empty;
            needsRebuild = ddl.Contains("'Normal'", StringComparison.Ordinal);
        }

        if (!needsRebuild)
        {
            return;
        }

        var statements = new[]
        {
            """
            CREATE TABLE Production_Sample_new (
                SampleID         TEXT PRIMARY KEY,
                SampleType       TEXT NOT NULL DEFAULT 'Production' CHECK (SampleType = 'Production'),
                AlloyType        TEXT,
                RackPosition     TEXT,
                AssociatedMethod TEXT,
                Status           TEXT NOT NULL DEFAULT 'PendingAnalysis' CHECK (Status IN ('PendingAnalysis','Completed')),
                CreatedTime      TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                Remark           TEXT,
                FailureReason    TEXT
            );
            """,
            """
            INSERT INTO Production_Sample_new (SampleID, SampleType, AlloyType, RackPosition,
                AssociatedMethod, Status, CreatedTime, Remark, FailureReason)
            SELECT SampleID, SampleType, AlloyType, RackPosition, AssociatedMethod,
                CASE WHEN Status = 'Completed' THEN 'Completed' ELSE 'PendingAnalysis' END,
                CreatedTime, Remark,
                CASE WHEN Status = 'Failed' THEN '历史分析失败，原因未记录' ELSE NULL END
            FROM Production_Sample;
            """,
            "DROP TABLE Production_Sample;",
            "ALTER TABLE Production_Sample_new RENAME TO Production_Sample;",
        };
        foreach (var sql in statements)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>生产样货架列删除迁移（幂等）：生产样不再绑定架位（编号自动生成、RackPosition 恒空），
    /// 旧表含 RackPosition 列时重建表去除；约束按新基线 DDL 固定。
    /// 须在事务外执行并临时关闭外键——DROP 父表 Production_Sample 会触发外键级联清空 Analysis_Result。</summary>
    private static void MigrateDropProductionRackColumn(DbConnection conn)
    {
        string ddl;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'Production_Sample';";
            ddl = cmd.ExecuteScalar() as string ?? string.Empty;
        }
        if (string.IsNullOrEmpty(ddl) || !ddl.Contains("RackPosition", StringComparison.Ordinal))
        {
            return;     // 新表（无该列）或表不存在：无需迁移
        }

        SetForeignKeys(conn, enabled: false);
        try
        {
            var statements = new[]
            {
                """
                CREATE TABLE Production_Sample_new (
                    SampleID         TEXT PRIMARY KEY,
                    SampleType       TEXT NOT NULL DEFAULT 'Production' CHECK (SampleType = 'Production'),
                    AlloyType        TEXT,
                    AssociatedMethod TEXT,
                    Status           TEXT NOT NULL DEFAULT 'PendingAnalysis' CHECK (Status IN ('PendingAnalysis','Completed')),
                    CreatedTime      TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    Remark           TEXT,
                    FailureReason    TEXT
                );
                """,
                """
                INSERT INTO Production_Sample_new (SampleID, SampleType, AlloyType, AssociatedMethod,
                    Status, CreatedTime, Remark, FailureReason)
                SELECT SampleID, SampleType, AlloyType, AssociatedMethod, Status, CreatedTime, Remark, FailureReason
                FROM Production_Sample;
                """,
                "DROP TABLE Production_Sample;",
                "ALTER TABLE Production_Sample_new RENAME TO Production_Sample;",
            };
            foreach (var sql in statements)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }
        finally
        {
            SetForeignKeys(conn, enabled: true);
        }
    }

    /// <summary>开关外键约束（PRAGMA foreign_keys 仅在事务外生效，调用方须保证当前无活动事务）。</summary>
    private static void SetForeignKeys(DbConnection conn, bool enabled)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA foreign_keys={(enabled ? "ON" : "OFF")};";
        cmd.ExecuteNonQuery();
    }

    /// <summary>存量库移除样品名称字段迁移（幂等）：SampleName 与编号语义重复，彻底移除——
    /// 两表仍含该列时按重建表模式迁移；表 DDL 取自 sqlite_master 去掉 SampleName 行，
    /// 保留主键/CHECK/默认值约束（CREATE AS SELECT 会丢约束，不可用）；列清单取自 PRAGMA table_info。</summary>
    private static void DropSampleNameColumnIfPresent(DbConnection conn)
    {
        foreach (var table in new[] { "SCT_Sample", "Production_Sample" })
        {
            string ddl;
            var columns = new List<string>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = $table;";
                var p = cmd.CreateParameter();
                p.ParameterName = "$table";
                p.Value = table;
                cmd.Parameters.Add(p);
                ddl = cmd.ExecuteScalar() as string ?? string.Empty;
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"PRAGMA table_info({table});";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var name = reader.GetString(1);
                    if (!string.Equals(name, "SampleName", StringComparison.Ordinal))
                    {
                        columns.Add(name);
                    }
                }
            }

            if (string.IsNullOrEmpty(ddl) || columns.Count == 0 || !ddl.Contains("SampleName", StringComparison.Ordinal))
            {
                continue;     // 表不存在（新建库走 CREATE TABLE）、列清单异常或已迁移
            }

            // 精确删除 SampleName 列定义 token（含行尾逗号；避免 SampleName 与其他列同行时整行误删）
            var newDdl = System.Text.RegularExpressions.Regex.Replace(
                ddl, @"\s*SampleName\s+TEXT NOT NULL\s*,?", string.Empty);

            var columnList = string.Join(", ", columns);

            // 清理上次中断迁移残留的 _new/_old 表（换位式重建非事务执行，中断后可能遗留，直接重建会报 already exists）
            DropRebuildLeftovers(conn, table);

            // 换位式重建：建 _new → 迁移数据 → 旧表改名 _old → _new 顶替原名 → 删 _old。
            // RENAME 期间临时开启 legacy_alter_table（RENAME 不改写触发器/视图里对表名的引用），
            // 使引用本表的触发器（如 trg_ControlLimit_ControlOnly）在换位后仍指向原名即新表，全程不悬空。
            var statements = new List<string>
            {
                "PRAGMA legacy_alter_table=ON;",
                newDdl.Replace($"CREATE TABLE {table}", $"CREATE TABLE {table}_new", StringComparison.Ordinal),
                $"INSERT INTO {table}_new ({columnList}) SELECT {columnList} FROM {table};",
                $"ALTER TABLE {table} RENAME TO {table}_old;",
                $"ALTER TABLE {table}_new RENAME TO {table};",
                $"DROP TABLE {table}_old;",
            };
            statements.Add("PRAGMA legacy_alter_table=OFF;");
            foreach (var sql in statements)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                try
                {
                    cmd.ExecuteNonQuery();
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"[DropSampleNameColumnIfPresent] 语句失败：{sql}", ex);
                }
            }
        }
    }

    /// <summary>
    /// Analysis_Result 旧结构重建迁移（幂等）：检测含 MeasuredConc/CorrectedConc 单浓度列的旧表时，
    /// 按换位式重建为元素级最终浓度列（Corrected_元素，事务外 + legacy_alter_table 原因同上）；
    /// 旧数据迁移公共列（浓度列留空——旧单浓度值无法对应元素口径），迁移后重建随表删除的查询索引。
    /// </summary>
    private static void RebuildAnalysisResultIfLegacy(DbConnection conn)
    {
        // 判定与列解析一律走 sqlite_master（实测发现 WAL 池化连接上 PRAGMA table_info 可能返回空行集，不可靠）
        var ddl = string.Empty;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'Analysis_Result';";
            ddl = cmd.ExecuteScalar() as string ?? string.Empty;
        }

        if (string.IsNullOrEmpty(ddl) || !ddl.Contains("MeasuredConc", StringComparison.Ordinal))
        {
            return;     // 表不存在（新建库走建表脚本）或已是新结构
        }

        // 从 DDL 解析列名：按括号深度 0 的逗号切分列定义（兼容一行多列与 DEFAULT 内含逗号），
        // 每段首词为列名或表级约束（PRIMARY/CHECK/FOREIGN/CONSTRAINT 排除），去掉单浓度列
        var body = ddl[(ddl.IndexOf('(') + 1)..ddl.LastIndexOf(')')];
        var segments = new List<string>();
        var depth = 0;
        var current = new System.Text.StringBuilder();
        foreach (var ch in body)
        {
            if (ch == '(')
            {
                depth++;
            }
            else if (ch == ')')
            {
                depth--;
            }

            if (ch == ',' && depth == 0)
            {
                segments.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }
        segments.Add(current.ToString());

        var columns = segments
            .Select(seg => seg.Trim())
            .Where(seg => seg.Length > 0)
            .Select(seg => seg.Split(new[] { ' ', '\t' }, 2)[0])
            .Where(name => name.Length > 0
                && !name.StartsWith("PRIMARY", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("CHECK", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("FOREIGN", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("CONSTRAINT", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("UNIQUE", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var keptColumns = columns.Where(c => c != "MeasuredConc" && c != "CorrectedConc").ToList();

        // 新表 DDL：去掉单浓度列定义、追加元素最终浓度列（插在 CoeffVersion 行之前；旧单浓度值无法对应元素口径，列留空）
        var newDdl = System.Text.RegularExpressions.Regex.Replace(
            ddl, @"\s*(Measured|Corrected)Conc\s+REAL\s*,?", string.Empty);
        var elementDdl = string.Join("\n", new[] { "Al", "Si", "Fe", "Cu", "Mg", "Zn", "Mn", "Ti", "V", "Ga" }
            .Select(e => $"Corrected_{e} REAL,"));
        newDdl = newDdl.Replace("CoeffVersion", elementDdl + "\n            CoeffVersion", StringComparison.Ordinal);

        // 旧表 DDL 里的外键可能仍指向历史迁移已删除的 X_old 表（DDL 文本不随 DROP 更新），
        // 基表 X 存在时把引用重定向到 X，否则 INSERT 在 foreign_keys=ON 下因父表缺失失败
        newDdl = System.Text.RegularExpressions.Regex.Replace(newDdl, "\"(\\w+)_old\"", match =>
        {
            var baseTable = match.Groups[1].Value;
            return TableExists(conn, baseTable) ? $"\"{baseTable}\"" : match.Value;
        });

        var sharedList = string.Join(", ", keptColumns);

        // 清理上次中断迁移残留的 _new/_old 表（换位式重建非事务执行，中断后可能遗留，直接重建会报 already exists）
        DropRebuildLeftovers(conn, "Analysis_Result");

        // 换位式重建：建 _new → 迁移数据 → 旧表改名 _old → _new 顶替原名 → 删 _old。
        // RENAME 期间临时开启 legacy_alter_table（RENAME 不改写触发器/视图里对表名的引用），
        // 使引用本表的触发器在换位后仍指向原名即新表，全程不悬空。
        var statements = new List<string>
        {
            "PRAGMA legacy_alter_table=ON;",
            NormalizeCreateNew(newDdl),
            $"INSERT INTO Analysis_Result_new ({sharedList}) SELECT {sharedList} FROM Analysis_Result;",
            "ALTER TABLE Analysis_Result RENAME TO Analysis_Result_old;",
            "ALTER TABLE Analysis_Result_new RENAME TO Analysis_Result;",
            "DROP TABLE Analysis_Result_old;",
            "CREATE INDEX IX_AnalysisResult_Sample_Time ON Analysis_Result(SampleID, OperationTime);",   // 旧索引随 DROP TABLE 删除，换位后重建
            "PRAGMA legacy_alter_table=OFF;",
        };
        foreach (var sql in statements)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Analysis_Result"元素双存"结构迁移（幂等）：存量表含 Measured_* 列时按换位式重建删除全部
    /// Measured_元素 列，只保留 Corrected_元素 最终浓度列（协议 v1.3 命令 160 只输出已应用最近
    /// 标准化系数的最终浓度，实测浓度无数据来源；Corrected_* 数据原样保留）。事务外执行（原因同上）。
    /// </summary>
    private static void DropMeasuredElementColumns(DbConnection conn)
    {
        var ddl = string.Empty;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'Analysis_Result';";
            ddl = cmd.ExecuteScalar() as string ?? string.Empty;
        }

        // 新建库/旧单浓度结构库（由 RebuildAnalysisResultIfLegacy 直接重建为新结构）不含 Measured_ 列，跳过
        if (string.IsNullOrEmpty(ddl) || !ddl.Contains("Measured_", StringComparison.Ordinal))
        {
            return;
        }

        // 从 DDL 解析列名（解析方式与 RebuildAnalysisResultIfLegacy 一致，详见其注释）
        var body = ddl[(ddl.IndexOf('(') + 1)..ddl.LastIndexOf(')')];
        var segments = new List<string>();
        var depth = 0;
        var current = new System.Text.StringBuilder();
        foreach (var ch in body)
        {
            if (ch == '(')
            {
                depth++;
            }
            else if (ch == ')')
            {
                depth--;
            }

            if (ch == ',' && depth == 0)
            {
                segments.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }
        segments.Add(current.ToString());

        var isConstraint = new[] { "PRIMARY", "CHECK", "FOREIGN", "CONSTRAINT", "UNIQUE" };
        var keptColumns = segments
            .Select(seg => seg.Trim())
            .Where(seg => seg.Length > 0)
            .Select(seg => seg.Split(new[] { ' ', '\t' }, 2)[0])
            .Where(name => name.Length > 0 && !isConstraint.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
            .Where(name => !name.StartsWith("Measured_", StringComparison.Ordinal))
            .ToList();

        // 新表 DDL：逐段剔除 Measured_* 列定义（行级正则删除，含行尾逗号）
        var newDdl = System.Text.RegularExpressions.Regex.Replace(
            ddl, @"\s*Measured_\w+\s+REAL\s*,?", string.Empty);

        // 旧表 DDL 里的外键可能仍指向历史迁移已删除的 X_old 表（同 RebuildAnalysisResultIfLegacy 处理）
        newDdl = System.Text.RegularExpressions.Regex.Replace(newDdl, "\"(\\w+)_old\"", match =>
        {
            var baseTable = match.Groups[1].Value;
            return TableExists(conn, baseTable) ? $"\"{baseTable}\"" : match.Value;
        });

        var sharedList = string.Join(", ", keptColumns);

        DropRebuildLeftovers(conn, "Analysis_Result");

        // 换位式重建（与 RebuildAnalysisResultIfLegacy 相同步骤，RENAME 期间临时开启 legacy_alter_table）
        var statements = new List<string>
        {
            "PRAGMA legacy_alter_table=ON;",
            NormalizeCreateNew(newDdl),
            $"INSERT INTO Analysis_Result_new ({sharedList}) SELECT {sharedList} FROM Analysis_Result;",
            "ALTER TABLE Analysis_Result RENAME TO Analysis_Result_old;",
            "ALTER TABLE Analysis_Result_new RENAME TO Analysis_Result;",
            "DROP TABLE Analysis_Result_old;",
            "CREATE INDEX IX_AnalysisResult_Sample_Time ON Analysis_Result(SampleID, OperationTime);",
            "PRAGMA legacy_alter_table=OFF;",
        };
        foreach (var sql in statements)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// 删除换位式重建迁移中断残留的 {table}_new / {table}_old 表（幂等）。
    /// 换位式重建各语句独立执行、不在事务内（见错误库 3.6 legacy_alter_table 说明），
    /// 进程中断会遗留半成品表；残留 _new 会让下一次重建 CREATE 报 already exists 崩溃，
    /// 残留 _old 则占用旧表名导致 RENAME 失败，重建前一律清掉（旧数据仍以 Analysis_Result 本表为准）。
    /// </summary>
    /// <summary>
    /// 把换位重建用的建表 DDL 改写到 _new 表：sqlite_master 存量的 DDL 文本形态不唯一——
    /// 建表脚本原样保留 "IF NOT EXISTS"，历史换位重建经 ALTER RENAME 后表名带双引号
    /// （如 CREATE TABLE "Analysis_Result"）。统一用正则改写表名，任何形态未命中都会
    /// 导致 _new 替换失效、重建语句因目标表已存在而崩溃。
    /// </summary>
    private static string NormalizeCreateNew(string ddl) => System.Text.RegularExpressions.Regex.Replace(
        ddl,
        @"CREATE TABLE (IF NOT EXISTS )?""?Analysis_Result""?",
        "CREATE TABLE Analysis_Result_new",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static void DropRebuildLeftovers(DbConnection conn, string table)
    {
        foreach (var leftover in new[] { $"{table}_new", $"{table}_old" })
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"DROP TABLE IF EXISTS {leftover};";
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// 修复历史迁移中断遗留的悬空外键（幂等）：换位式重建非事务执行，进程中断可能使子表 DDL
    /// 仍引用已删除的 X_old 表（DDL 文本不随 DROP TABLE 更新），后续任何 FK 校验/触发器执行都会
    /// 报 no such table。基表 X 存在时按原列序换位重建（仅重定向外键引用到 X，数据原样迁移），
    /// 重建后按原 DDL 恢复随表删除的索引。
    /// </summary>
    private static void RepairStaleForeignKeyReferences(DbConnection conn)
    {
        // 判定走 sqlite_master（避开 WAL 池化连接上 PRAGMA table_info 不可靠问题）
        var tables = new List<(string Name, string Ddl)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name, sql FROM sqlite_master WHERE type = 'table' AND sql IS NOT NULL;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                tables.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        foreach (var (table, ddl) in tables)
        {
            // 存在指向 X_old 的外键且 X_old 已删、基表 X 在 → 需要修复
            var staleRefs = System.Text.RegularExpressions.Regex.Matches(ddl, "\"(\\w+)_old\"")
                .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value)
                .Where(baseTable => TableExists(conn, baseTable) && !TableExists(conn, $"{baseTable}_old"))
                .Distinct()
                .ToList();
            if (staleRefs.Count == 0)
            {
                continue;
            }

            // 重定向全部失效 _old 引用（基表存在的才改写，保留异常数据可辨性）
            var newDdl = System.Text.RegularExpressions.Regex.Replace(ddl, "\"(\\w+)_old\"", match =>
            {
                var baseTable = match.Groups[1].Value;
                return TableExists(conn, baseTable) ? $"\"{baseTable}\"" : match.Value;
            });

            // 收集随表删除的索引 DDL，换位后按原样重建
            var indexDdls = new List<string>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = $table AND sql IS NOT NULL;";
                var p = cmd.CreateParameter();
                p.ParameterName = "$table";
                p.Value = table;
                cmd.Parameters.Add(p);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    indexDdls.Add(reader.GetString(0));
                }
            }

            // 列序与原表完全一致（仅改引用文本），可整行 SELECT * 迁移；foreign_keys 临时关闭以防
            // 迁移过程触发对悬空父表的校验，RENAME 期间 legacy_alter_table=ON 使触发器引用保持指向原名
            var statements = new List<string>
            {
                "PRAGMA foreign_keys=OFF;",
                "PRAGMA legacy_alter_table=ON;",
                newDdl.Replace($"CREATE TABLE {table}", $"CREATE TABLE {table}_new", StringComparison.Ordinal)
                      .Replace($"CREATE TABLE \"{table}\"", $"CREATE TABLE \"{table}_new\"", StringComparison.Ordinal),
                $"INSERT INTO \"{table}_new\" SELECT * FROM \"{table}\";",
                $"ALTER TABLE \"{table}\" RENAME TO \"{table}_old\";",
                $"ALTER TABLE \"{table}_new\" RENAME TO \"{table}\";",
                $"DROP TABLE \"{table}_old\";",
                "PRAGMA legacy_alter_table=OFF;",
            };
            statements.AddRange(indexDdls);
            statements.Add("PRAGMA foreign_keys=ON;");
            foreach (var sql in statements)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }
    }

    /// <summary>检查表是否存在于 sqlite_master（与列解析同源，避开 WAL 池化连接上 PRAGMA 不可靠问题）。</summary>
    private static bool TableExists(DbConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $table;";
        var p = cmd.CreateParameter();
        p.ParameterName = "$table";
        p.Value = table;
        cmd.Parameters.Add(p);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    /// <summary>读取 SQLite 内建库版本号（PRAGMA user_version，默认 0；用于存量库一次性增量补齐内置标准）。</summary>
    private static long GetUserVersion(DbConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    /// <summary>写入 SQLite 内建库版本号（事务内生效，随事务提交持久化）。</summary>
    private static void SetUserVersion(DbConnection conn, DbTransaction tx, int version)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA user_version = {version};";
        cmd.ExecuteNonQuery();
    }

    /// <summary>列不存在时 ALTER TABLE 补列（幂等；SQLite 仅支持 ADD COLUMN）。</summary>
    private static void AddColumnIfMissing(DbConnection conn, DbTransaction tx, string table, string column, string type)
    {
        var exists = false;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"PRAGMA table_info({table});";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }

        if (!exists)
        {
            using var alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type};";
            alter.ExecuteNonQuery();
        }
    }
}
