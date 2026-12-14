using System.IO;
using Microsoft.Data.Sqlite;
using SpectroscopicAnalysis.Host.Data.Database;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 认证标准值仓储 SQLite 集成测试（ReplaceBySampleId 事务覆盖 + GetBySampleIdOrPair 孪生回退）
/// 与注册表单 VM 标准值行校验/映射单测。
/// </summary>
public sealed class SctCertifiedValueRepositoryTests
{
    [Fact]
    public void ReplaceBySampleId_同事务覆盖旧值且GetBySampleIdOrPair支持孪生回退()
    {
        var path = Path.Combine(Path.GetTempPath(), $"certval_{Guid.NewGuid():N}.db");
        try
        {
            var db = new Db(path);
            new DbInitializer(db).EnsureCreated();
            var sampleRepo = new SctSampleRepository(db);
            var certRepo = new SctCertifiedValueRepository(db);

            // 主样（检查样）与兼任孪生（控样）互指 PairSampleId
            sampleRepo.Insert(new SctSample
            {
                SampleId = "HC-99", SampleType = SampleType.Control, AlloyType = "纯铝-Al99.70",
                RackPosition = "A01", PairSampleId = "HC-99-T",
                InitialThickness = 15, CurrentThickness = 15, MinThickness = 5, MaxUsageCount = 100,
                Status = SampleStatus.Normal, IsActive = true,
            });
            sampleRepo.Insert(new SctSample
            {
                SampleId = "HC-99-T", SampleType = SampleType.TypeStd, AlloyType = "纯铝-Al99.70",
                RackPosition = "A01", PairSampleId = "HC-99",
                InitialThickness = 15, CurrentThickness = 15, MinThickness = 5, MaxUsageCount = 100,
                Status = SampleStatus.Normal, IsActive = true,
            });

            // 首次写入 2 条标准值（含 Al 与可空 Uncertainty）
            certRepo.ReplaceBySampleId("HC-99", new[]
            {
                new SctCertifiedValue { SampleId = "HC-99", Element = "Al", CertifiedValue = 99.76, Unit = "%", Uncertainty = 0.01 },
                new SctCertifiedValue { SampleId = "HC-99", Element = "Si", CertifiedValue = 0.09, Unit = "%", Uncertainty = null },
            });

            var initial = certRepo.GetBySampleId("HC-99");
            Assert.Equal(2, initial.Count);
            Assert.Equal(99.76, initial.Single(v => v.Element == "Al").CertifiedValue);
            Assert.Null(initial.Single(v => v.Element == "Si").Uncertainty);

            // 孪生本体无行，经 GetBySampleIdOrPair 回退查到主样 HC-99 的标准值
            Assert.Empty(certRepo.GetBySampleId("HC-99-T"));
            var twinShared = certRepo.GetBySampleIdOrPair("HC-99-T", "HC-99");
            Assert.Equal(2, twinShared.Count);
            Assert.All(twinShared, v => Assert.Equal("HC-99", v.SampleId));

            // 再次 ReplaceBySampleId 覆盖旧值（旧 Al/Si 清除，只留新 Fe）
            certRepo.ReplaceBySampleId("HC-99", new[]
            {
                new SctCertifiedValue { SampleId = "HC-99", Element = "Fe", CertifiedValue = 0.14, Unit = "%", Uncertainty = 0.005 },
            });
            var replaced = certRepo.GetBySampleId("HC-99");
            var only = Assert.Single(replaced);
            Assert.Equal("Fe", only.Element);
            Assert.Equal(0.14, only.CertifiedValue);
            Assert.Equal(0.005, only.Uncertainty);

            // 再插入第二个样品并验证 DeleteBySampleId 仅清空目标样品
            sampleRepo.Insert(new SctSample
            {
                SampleId = "HC-100", SampleType = SampleType.SettingUp, RackPosition = "A02",
                InitialThickness = 15, CurrentThickness = 15, MinThickness = 5, MaxUsageCount = 100,
                Status = SampleStatus.Normal, IsActive = true,
            });
            certRepo.ReplaceBySampleId("HC-100", new[]
            {
                new SctCertifiedValue { SampleId = "HC-100", Element = "Si", CertifiedValue = 0.21, Unit = "%" },
            });

            certRepo.DeleteBySampleId("HC-99");
            Assert.Empty(certRepo.GetBySampleId("HC-99"));
            Assert.Single(certRepo.GetBySampleId("HC-100"));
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
    public async Task RegisterFormViewModel_检查样标准值校验与ToForm映射()
    {
        SampleRegisterForm? submitted = null;
        var vm = new SampleRegisterFormViewModel(formVm =>
        {
            submitted = formVm.ToForm();
            return Task.FromResult<string?>(null);
        })
        {
            SampleType = SampleType.Control,
            SampleId = "CTL-VM-1",
            SelectedGrade = "Al99.70",
            RackPosition = "A02",
            MinThickness = "5",
            Diameter = "50",
            MaxUsageCount = "50",
        };

        // 应包含 Al + 9 元素共 10 行
        Assert.Equal(10, vm.ElementValueInputs.Count);
        Assert.Equal("Al", vm.ElementValueInputs[0].Element);

        // 非法标准值阻断提交并在行内报错
        var siRow = vm.ElementValueInputs.Single(r => r.Element == "Si");
        siRow.ValueText = "-1";
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Null(submitted);
        Assert.NotNull(siRow.ValueError);

        // 修正后正常提交并映射到 ToForm
        siRow.ValueText = "0.08";
        siRow.UncertaintyText = "0.005";
        Assert.Null(siRow.ValueError);
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.NotNull(submitted);
        var mappedSi = Assert.Single(submitted!.CertifiedValues, v => v.Element == "Si");
        Assert.Equal("0.08", mappedSi.ValueText);
        Assert.Equal("0.005", mappedSi.UncertaintyText);
    }

    [Fact]
    public async Task SamplesViewModel_孪生档案详情展示共享标准值与共用提示()
    {
        var sampleRepo = new FakeSampleRepository();
        sampleRepo.Store.Add(new SctSample
        {
            SampleId = "HC-50", SampleType = SampleType.Control, AlloyType = "纯铝-Al99.70",
            RackPosition = "A01", PairSampleId = "HC-50-T",
            InitialThickness = 15, CurrentThickness = 15, MinThickness = 5, MaxUsageCount = 100,
            Status = SampleStatus.Normal, IsActive = true,
        });
        sampleRepo.Store.Add(new SctSample
        {
            SampleId = "HC-50-T", SampleType = SampleType.TypeStd, AlloyType = "纯铝-Al99.70",
            RackPosition = "A01", PairSampleId = "HC-50",
            InitialThickness = 15, CurrentThickness = 15, MinThickness = 5, MaxUsageCount = 100,
            Status = SampleStatus.Normal, IsActive = true,
        });

        var certRepo = new FakeCertifiedValueRepository();
        certRepo.ReplaceBySampleId("HC-50", new[]
        {
            new SctCertifiedValue { SampleId = "HC-50", Element = "Al", CertifiedValue = 99.72, Unit = "%", Uncertainty = 0.01 },
        });

        var vm = new SamplesViewModel(
            sampleRepo, new FakeProductionSampleRepository(), certRepo,
            new FakeControlLimitRepository(), new FakeCoefficientRepository(), new FakeOperationLogRepository(),
            new FakeSctStrategyEngine(), new FakeSampleRegistrationService(),
            new FakeUiDispatcher(), new FakeDialogService(), new FakeErrorCollector());

        await vm.LoadCommand.ExecuteAsync(null);
        var twinRow = vm.SctSamples.Single(r => r.SampleId == "HC-50-T");
        vm.SelectedRow = twinRow;

        // 后台异步加载详情短暂等待回填：默认首行（HC-50）详情可能先回填，须等到选中孪生行的结果落定
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (vm.DetailCertifiedSharedHint != "（与孪生档案 HC-50 共用）" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        var cert = Assert.Single(vm.DetailCertifiedValues);
        Assert.Equal("Al", cert.Element);
        Assert.Equal("99.72", cert.ValueText);
        Assert.Equal("（与孪生档案 HC-50 共用）", vm.DetailCertifiedSharedHint);
    }
}
