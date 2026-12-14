using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>样品档案「切换数据表」测试：切表加载、行映射、子表删除、样品表控件显隐。</summary>
public sealed class SamplesTableSwitchTests
{
    private static SamplesViewModel Create(
        FakeSampleRepository? repo = null,
        FakeProductionSampleRepository? production = null,
        FakeCertifiedValueRepository? certs = null,
        FakeControlLimitRepository? limits = null,
        FakeCoefficientRepository? coeffs = null,
        FakeOperationLogRepository? logs = null,
        FakeDialogService? dialogs = null)
    {
        return new SamplesViewModel(
            repo ?? new FakeSampleRepository(),
            production ?? new FakeProductionSampleRepository(),
            certs ?? new FakeCertifiedValueRepository(),
            limits ?? new FakeControlLimitRepository(),
            coeffs ?? new FakeCoefficientRepository(),
            logs ?? new FakeOperationLogRepository(),
            new FakeSctStrategyEngine(), new FakeSampleRegistrationService(),
            new FakeUiDispatcher(), dialogs ?? new FakeDialogService(), new FakeErrorCollector());
    }

    private static async Task<SamplesViewModel> CreateWithSubTables(
        FakeCertifiedValueRepository certs,
        FakeControlLimitRepository limits,
        FakeDialogService? dialogs = null)
    {
        var vm = Create(certs: certs, limits: limits, dialogs: dialogs);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableCertifiedValue);
        return vm;
    }

    [Fact]
    public async Task SetTable_标准值表_按样品一行横向聚合并映射()
    {
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample
        {
            SampleId = "CTL-001", SampleType = SampleType.Control, AlloyType = "铸造铝-ZL101A",
            PairSampleId = "CTL-001-T", Status = SampleStatus.Normal, IsActive = true,
        });
        samples.Store.Add(new SctSample
        {
            SampleId = "CTL-001-T", SampleType = SampleType.TypeStd, AlloyType = "铸造铝-ZL101A",
            PairSampleId = "CTL-001", Status = SampleStatus.Normal, IsActive = true,
        });

        var certs = new FakeCertifiedValueRepository();
        certs.Store.Add(new SctCertifiedValue { Id = 1, SampleId = "CTL-001", Element = "Si", CertifiedValue = 6.85, Unit = "%", Uncertainty = 0.05 });
        certs.Store.Add(new SctCertifiedValue { Id = 2, SampleId = "CTL-001", Element = "Fe", CertifiedValue = 0.12, Unit = "%" });
        certs.Store.Add(new SctCertifiedValue { Id = 3, SampleId = "CTL-001", Element = "Cr", CertifiedValue = 0.015, Unit = "%" });

        var vm = Create(repo: samples, certs: certs);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableCertifiedValue);
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal(SamplesViewModel.TableCertifiedValue, vm.ActiveTable);
        Assert.False(vm.IsSampleTable);                          // 非样品表：台账筛选隐藏
        Assert.True(vm.IsCertifiedValueTable);                   // 标准值表：类型筛选与新增按钮显示
        Assert.Equal("标准值（SCT_CertifiedValue）", vm.ActiveTableDisplay);

        // 同一样品 3 条元素记录聚合为 1 行
        var row = Assert.Single(vm.CertifiedValues);
        Assert.Equal("CTL-001", row.SampleId);
        Assert.Equal("检查样", row.SampleTypeText);
        Assert.Equal("兼任 CTL-001-T", row.TwinHintText);
        Assert.Equal("铸造铝-ZL101A", row.AlloyTypeText);
        Assert.Equal("6.85", row.Si.ValueText);
        Assert.Equal("±0.05", row.Si.UncertaintyText);
        Assert.True(row.Si.HasUncertainty);
        Assert.Equal("0.12", row.Fe.ValueText);
        Assert.False(row.Fe.HasUncertainty);
        Assert.Equal("—", row.Al.ValueText);                     // 未录入元素显示占位
        Assert.False(row.Al.HasValue);
        Assert.Contains("Cr", row.ExtraElementsText);            // 非 10 核心元素保留摘要
    }

    [Fact]
    public async Task SetTable_控制限表_加载并映射()
    {
        var limits = new FakeControlLimitRepository();
        limits.Store.Add(new ControlLimit { LimitId = 1, SampleId = "CTL-002", Element = "Si", UpperLimit = 1.2, LowerLimit = 0.8, LimitType = "Sigma" });

        var vm = Create(limits: limits);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableControlLimit);
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Single(vm.ControlLimitRows);
        Assert.Equal("σ 偏差", vm.ControlLimitRows[0].LimitTypeText);
        Assert.Equal("1.2", vm.ControlLimitRows[0].UpperText);
    }

    [Fact]
    public async Task SetTable_系数与日志表_加载并映射()
    {
        var coeffs = new FakeCoefficientRepository();
        coeffs.Store.Add(new CorrectionCoefficient { CoeffId = 1, MethodId = "GB/T 7999", Element = "Si", Slope = 1.5, Intercept = -0.2, EffectiveTime = "2026-11-01 08:00:00", IsCurrent = true, Version = 2 });
        var logs = new FakeOperationLogRepository();
        logs.Store.Add(new SctOperationLog { LogId = 9, SampleId = "CTL-002", OperationType = "ControlCheck", TriggerReason = "定时插入", OperationTime = "2026-11-10 09:00:00", ResultStatus = "Warning" });

        var vm = Create(coeffs: coeffs, logs: logs);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableCoefficient);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Single(vm.CoefficientRows);
        Assert.Equal("✓ 当前有效", vm.CoefficientRows[0].CurrentText);
        Assert.Equal("v2", vm.CoefficientRows[0].VersionText);
        Assert.Equal("—", vm.CoefficientRows[0].SourceSampleText); // 可空来源显示占位

        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableOperationLog);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Single(vm.OperationLogRows);
        Assert.Equal("控制检查", vm.OperationLogRows[0].OperationTypeText);
        Assert.Equal("▲ 预警", vm.OperationLogRows[0].ResultStatusText);
    }

    [Fact]
    public async Task DeleteCertifiedValue_确认后按样品批量删除并刷新()
    {
        var certs = new FakeCertifiedValueRepository();
        certs.Store.Add(new SctCertifiedValue { Id = 1, SampleId = "SUS-001", Element = "Si", CertifiedValue = 0.6, Unit = "%" });
        certs.Store.Add(new SctCertifiedValue { Id = 2, SampleId = "SUS-001", Element = "Fe", CertifiedValue = 0.2, Unit = "%" });
        var vm = await CreateWithSubTables(certs, new FakeControlLimitRepository());
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.DeleteCertifiedValueCommand.ExecuteAsync(vm.CertifiedValues[0]);

        Assert.Equal(new[] { "SUS-001" }, certs.DeletedSampleIds); // 按样品编号批量删除
        Assert.Empty(certs.Store);                                 // 该样品下所有元素均清空
        Assert.Empty(vm.CertifiedValues);                          // 删除后表格刷新
        Assert.Null(vm.DeleteError);
    }

    [Fact]
    public async Task DeleteControlLimit_确认后删除()
    {
        var limits = new FakeControlLimitRepository();
        limits.Store.Add(new ControlLimit { LimitId = 7, SampleId = "CTL-002", Element = "Si", UpperLimit = 1.2, LowerLimit = 0.8, LimitType = "Sigma" });
        var vm = Create(limits: limits);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableControlLimit);
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.DeleteControlLimitCommand.ExecuteAsync(vm.ControlLimitRows[0]);

        Assert.Equal(new long[] { 7 }, limits.Deleted);
        Assert.Empty(vm.ControlLimitRows);
        Assert.Null(vm.DeleteError);
    }

    [Fact]
    public async Task Delete_弹窗取消则不删除()
    {
        var certs = new FakeCertifiedValueRepository();
        certs.Store.Add(new SctCertifiedValue { Id = 1, SampleId = "SUS-001", Element = "Si", CertifiedValue = 0.6, Unit = "%" });
        var vm = await CreateWithSubTables(certs, new FakeControlLimitRepository(), dialogs: new FakeDialogService { Result = false });
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.DeleteCertifiedValueCommand.ExecuteAsync(vm.CertifiedValues[0]);

        Assert.Empty(certs.DeletedSampleIds);                     // 未调用仓储批量删除
        Assert.Single(vm.CertifiedValues);                        // 行保持原样
    }

    [Fact]
    public async Task 标准值表_类型筛选与兼任孪生匹配_及弹窗编辑补录()
    {
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample { SampleId = "SUS-1", SampleType = SampleType.SettingUp, Status = SampleStatus.Normal, IsActive = true });
        samples.Store.Add(new SctSample { SampleId = "CTL-1", SampleType = SampleType.Control, AlloyType = "纯铝-Al99.70", PairSampleId = "CTL-1-T", Status = SampleStatus.Normal, IsActive = true });
        samples.Store.Add(new SctSample { SampleId = "CTL-1-T", SampleType = SampleType.TypeStd, AlloyType = "纯铝-Al99.70", PairSampleId = "CTL-1", Status = SampleStatus.Normal, IsActive = true });
        samples.Store.Add(new SctSample { SampleId = "TS-2", SampleType = SampleType.TypeStd, AlloyType = "铸造铝-ZL101", Status = SampleStatus.Normal, IsActive = true });

        var certs = new FakeCertifiedValueRepository();
        certs.Store.Add(new SctCertifiedValue { Id = 1, SampleId = "SUS-1", Element = "Si", CertifiedValue = 0.08, Unit = "%" });
        certs.Store.Add(new SctCertifiedValue { Id = 2, SampleId = "CTL-1", Element = "Al", CertifiedValue = 99.72, Unit = "%", Uncertainty = 0.01 });

        var dialogs = new FakeDialogService();
        var vm = Create(repo: samples, certs: certs, dialogs: dialogs);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableCertifiedValue);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.CertifiedValues.Count);

        // 筛选「控样」应同时命中兼任控样的 CTL-1
        vm.SetCertifiedTypeFilterCommand.Execute(SampleType.TypeStd);
        var twinHit = Assert.Single(vm.CertifiedValues);
        Assert.Equal("CTL-1", twinHit.SampleId);

        // 筛选「标准样」仅剩 SUS-1
        vm.SetCertifiedTypeFilterCommand.Execute(SampleType.SettingUp);
        Assert.Equal("SUS-1", Assert.Single(vm.CertifiedValues).SampleId);

        // 切回「全部」，通过「新增标准值」弹窗为 TS-2 补录标准值（确认孪生副样 CTL-1-T 被自动过滤）
        vm.SetCertifiedTypeFilterCommand.Execute(SamplesViewModel.FilterAll);
        dialogs.OnCertifiedValueShown = async form =>
        {
            Assert.DoesNotContain(form.SampleOptions, o => o.SampleId == "CTL-1-T");
            form.SelectedSample = form.SampleOptions.Single(o => o.SampleId == "TS-2");
            form.ElementValueInputs.Single(r => r.Element == "Si").ValueText = "7.12";
            form.ElementValueInputs.Single(r => r.Element == "Si").UncertaintyText = "0.04";
            await form.ConfirmCommand.ExecuteAsync(null);
        };
        await vm.OpenAddCertifiedValuesCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.CertifiedValues.Count);
        var tsRow = vm.CertifiedValues.Single(r => r.SampleId == "TS-2");
        Assert.Equal("7.12", tsRow.Si.ValueText);
        Assert.Equal("±0.04", tsRow.Si.UncertaintyText);

        // 通过行内「编辑」按钮修改 TS-2 的 Si 值并新增 Fe
        dialogs.OnCertifiedValueShown = async form =>
        {
            Assert.True(form.IsEditMode);
            Assert.Equal("7.12", form.ElementValueInputs.Single(r => r.Element == "Si").ValueText);
            form.ElementValueInputs.Single(r => r.Element == "Si").ValueText = "7.25";
            form.ElementValueInputs.Single(r => r.Element == "Fe").ValueText = "0.18";
            await form.ConfirmCommand.ExecuteAsync(null);
        };
        await vm.EditCertifiedValuesCommand.ExecuteAsync(tsRow);
        var updated = vm.CertifiedValues.Single(r => r.SampleId == "TS-2");
        Assert.Equal("7.25", updated.Si.ValueText);
        Assert.Equal("0.18", updated.Fe.ValueText);
    }

    [Fact]
    public async Task SetTable_切回样品表_控件恢复且台账刷新()
    {
        var repo = new FakeSampleRepository();
        repo.Store.Add(new SctSample
        {
            SampleId = "SUS-001", SampleType = SampleType.SettingUp,
            InitialThickness = 12, CurrentThickness = 12, MinThickness = 6, MaxUsageCount = 50, Status = SampleStatus.Normal,
        });
        var vm = Create(repo: repo);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableCertifiedValue);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.IsSampleTable);

        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableSample);
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.True(vm.IsSampleTable);                            // 录入/筛选控件重新可见
        Assert.Single(vm.SctSamples);                             // 台账重新加载
    }

    [Fact]
    public async Task SetTable_生产样与分析结果表_加载映射且专属搜索生效()
    {
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-G001", AlloyType = "1xxx", AssociatedMethod = "GB/T 7999-A", Status = ProductionStatus.Completed, CreatedTime = DateTime.Today, Remark = "常规生产分析" });
        production.Store.Add(new ProductionSample { SampleId = "PRD-G002", AlloyType = "6xxx", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });
        production.InsertResult(new AnalysisResult { SampleId = "PRD-G001", CorrectedElements = new() { ["Si"] = 0.119 }, CoeffVersion = 7, IsPass = true, ResultStatus = AnalysisResultStatus.Success, ArchivePosition = "A-01-1", OperationTime = DateTime.Today });

        var vm = Create(production: production);

        // 生产样档案表
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableProductionSample);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal("生产样档案（Production_Sample）", vm.ActiveTableDisplay);
        Assert.Equal(2, vm.ProductionRows.Count);
        Assert.Equal("✓ 已完成", vm.ProductionRows[0].StatusText);

        vm.ProductionSearchText = "G002";
        vm.SearchCommand.Execute(null);
        Assert.Single(vm.ProductionRows);                        // 专属搜索命中
        Assert.Equal("PRD-G002", vm.ProductionRows[0].SampleId);
        vm.ProductionSearchText = string.Empty;
        vm.SearchCommand.Execute(null);

        // 分析结果表
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableAnalysisResult);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal("分析结果（Analysis_Result）", vm.ActiveTableDisplay);
        Assert.Single(vm.AnalysisResultRows);
        Assert.Equal("v7", vm.AnalysisResultRows[0].CoeffVersionText);
        Assert.Equal("✓ 合格", vm.AnalysisResultRows[0].PassText);
        Assert.Equal("A-01-1", vm.AnalysisResultRows[0].ArchiveText);

        vm.AnalysisSearchText = "不存在的关键字";
        vm.SearchCommand.Execute(null);
        Assert.Single(vm.AnalysisResultRows);                    // 专属搜索不命中 → 保留当前数据页（不清空）
    }

    [Fact]
    public async Task SearchText_切表时关键词按表独立记忆()
    {
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-G001", AlloyType = "1xxx", Status = ProductionStatus.Completed, CreatedTime = DateTime.Today });
        production.Store.Add(new ProductionSample { SampleId = "PRD-G002", AlloyType = "6xxx", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });

        var vm = Create(production: production);

        // 台账表输入关键词并搜索
        vm.SearchText = "keepA";
        vm.SearchCommand.Execute(null);

        // 切到生产样档案表：搜索框切换为该表缓存的关键词（初始为空），数据不过滤
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableProductionSample);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, vm.SearchText);
        Assert.Equal(2, vm.ProductionRows.Count);

        // 生产样表输入自己的关键词并搜索
        vm.SearchText = "G002";
        vm.SearchCommand.Execute(null);
        Assert.Single(vm.ProductionRows);
        Assert.Equal("PRD-G002", vm.ProductionRows[0].SampleId);

        // 切回台账表：关键词恢复为台账表上次输入的值
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableSample);
        Assert.Equal("keepA", vm.SearchText);
    }

    [Fact]
    public void SearchHint_随激活表切换提示词()
    {
        var vm = Create();
        Assert.Contains("关键字", vm.SearchHint);                // 默认台账表

        vm.ActiveTable = SamplesViewModel.TableProductionSample;
        Assert.Contains("生产样", vm.SearchHint);
        Assert.False(vm.HasSearchText);

        vm.SearchText = "abc";
        Assert.True(vm.HasSearchText);                          // 输入关键词后水印隐藏

        vm.ActiveTable = SamplesViewModel.TableAnalysisResult;
        Assert.Contains("分析结果", vm.SearchHint);
        Assert.False(vm.HasSearchText);                         // 切表后按新表缓存判定
    }

    [Fact]
    public async Task SearchText_专属属性与路由属性指向同一表缓存()
    {
        var vm = Create();

        vm.ProductionSearchText = "prod-key";
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableProductionSample);
        Assert.Equal("prod-key", vm.SearchText);            // 路由属性读到生产样表缓存

        vm.SearchText = "route-key";
        Assert.Equal("route-key", vm.ProductionSearchText); // 专属属性同步更新

        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableAnalysisResult);
        vm.AnalysisSearchText = "analysis-key";
        Assert.Equal("analysis-key", vm.SearchText);
        Assert.Equal("route-key", vm.ProductionSearchText); // 生产样表缓存未被分析结果表影响
    }

    [Fact]
    public async Task SetTable_非法键与重复键_忽略且不报错()
    {
        var vm = Create();

        await vm.SetTableCommand.ExecuteAsync("NotATable");                  // 非法键：忽略
        Assert.Equal(SamplesViewModel.TableSample, vm.ActiveTable);

        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableSample); // 重复键：忽略
        Assert.Equal(SamplesViewModel.TableSample, vm.ActiveTable);
    }

    [Fact]
    public async Task SetTable_判定标准表_加载搜索新增删除并联动运行时快照()
    {
        try
        {
            var grading = new FakeGradingStandardRepository();
            foreach (var std in SpectroscopicAnalysis.Host.Correction.CompositionStandards.CreateInitialStandards())
            {
                grading.Insert(std);
            }
            var dialogs = new FakeDialogService { Result = true };
            var vm = new SamplesViewModel(
                new FakeSampleRepository(),
                new FakeProductionSampleRepository(),
                new FakeCertifiedValueRepository(),
                new FakeControlLimitRepository(),
                new FakeCoefficientRepository(),
                new FakeOperationLogRepository(),
                new FakeSctStrategyEngine(), new FakeSampleRegistrationService(),
                new FakeUiDispatcher(), dialogs, new FakeErrorCollector(),
                gradingStandards: grading);

            await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableGradingStandard);
            Assert.True(vm.IsGradingStandardTable);
            Assert.Equal("判定标准（Grading_Standard）", vm.ActiveTableDisplay);
            Assert.Contains("判定标准", vm.SearchHint);
            Assert.Equal(51, vm.TotalCount);
            Assert.Equal(15, vm.GradingStandardRows.Count);   // 每页 15 行

            // 搜索过滤
            vm.SearchText = "ZL101-S";
            vm.SearchCommand.Execute(null);
            var row = Assert.Single(vm.GradingStandardRows);
            Assert.Equal("6.50~7.50", row.SiText);
            Assert.Equal("≤0.5", row.FeText);

            // 新增自定义变形铝牌号 → 入库且 StandardGradeLookup 即时可查
            vm.SearchText = string.Empty;
            vm.SearchCommand.Execute(null);
            dialogs.OnGradingStandardShown = async form =>
            {
                form.SelectedCategory = SpectroscopicAnalysis.Host.Correction.CompositionStandards.WroughtAlloyPrefix;
                form.Grade = "6061-T6";
                var mg = form.ElementInputs.Single(e => e.Element == "Mg");
                mg.MinText = "0.80";
                mg.MaxText = "1.20";
                await form.ConfirmCommand.ExecuteAsync(null);
            };
            await vm.OpenAddGradingStandardCommand.ExecuteAsync(null);
            Assert.Equal(52, vm.TotalCount);
            Assert.True(SpectroscopicAnalysis.Host.Correction.StandardGradeLookup.TryGetElementLimit("变形铝-6061-T6", "Mg", out var mgLimit));
            Assert.Equal(0.80, mgLimit.Min);
            Assert.Equal(1.20, mgLimit.Max);

            // 删除该自定义牌号 → 库与运行时快照同步移除
            vm.SearchText = "6061-T6";
            vm.SearchCommand.Execute(null);
            var addedRow = Assert.Single(vm.GradingStandardRows);
            await vm.DeleteGradingStandardCommand.ExecuteAsync(addedRow);
            Assert.False(SpectroscopicAnalysis.Host.Correction.StandardGradeLookup.TryGetElementLimit("变形铝-6061-T6", "Mg", out _));
            Assert.Equal(51, grading.Count());
        }
        finally
        {
            SpectroscopicAnalysis.Host.Correction.CompositionStandards.ResetToDefaults();
        }
    }
}
