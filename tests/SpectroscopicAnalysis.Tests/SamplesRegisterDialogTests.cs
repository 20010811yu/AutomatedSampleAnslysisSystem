using SpectroscopicAnalysis.Host.Correction;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 样品档案注册入口（复用生产日志注册弹窗模式）测试：弹窗打开/提交委托接注册服务/成功后切回台账表刷新/取消不动表。
/// 内嵌注册表单已删除，注册业务统一在 SampleRegistrationService（其用例见 SampleRegistrationServiceTests）。
/// </summary>
public sealed class SamplesRegisterDialogTests
{
    private static SamplesViewModel CreateVm(
        FakeDialogService? dialogs = null,
        FakeSampleRegistrationService? registration = null,
        FakeSampleRepository? repo = null)
    {
        return new SamplesViewModel(
            repo ?? new FakeSampleRepository(),
            new FakeProductionSampleRepository(),
            new FakeCertifiedValueRepository(),
            new FakeControlLimitRepository(),
            new FakeCoefficientRepository(),
            new FakeOperationLogRepository(),
            new FakeSctStrategyEngine(),
            registration ?? new FakeSampleRegistrationService(),
            new FakeUiDispatcher(), dialogs ?? new FakeDialogService(), new FakeErrorCollector());
    }

    [Fact]
    public void OpenSampleRegister_弹窗打开且架位按编号空间预填()
    {
        var dialogs = new FakeDialogService { RegisterResult = false };   // 用户取消
        var repo = new FakeSampleRepository();
        repo.Store.Add(new SctSample
        {
            SampleId = "SUS-001", SampleType = SampleType.SettingUp,
            RackPosition = "A01", InitialThickness = 12, CurrentThickness = 12, MinThickness = 8,
            UsageCount = 0, MaxUsageCount = 50, Status = SampleStatus.Normal,
        });
        var vm = CreateVm(dialogs: dialogs, repo: repo);

        vm.OpenSampleRegisterCommand.Execute(null);

        var form = dialogs.RegisterForms.Single();
        // SCT 样 A01 已占用 → 可用架位不含 A01；生产样 P 空间全空闲
        Assert.DoesNotContain("A01", form.SctRackPositions);
        Assert.Equal(25, form.ProductionRackPositions.Count);   // P01–P25 全空闲
    }

    [Fact]
    public async Task OpenSampleRegister_确认注册走服务并切回台账表刷新()
    {
        var dialogs = new FakeDialogService();
        var registration = new FakeSampleRegistrationService();
        var vm = CreateVm(dialogs: dialogs, registration: registration);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableOperationLog);   // 先切到非台账表

        dialogs.OnShown = async form =>
        {
            form.SampleId = "REG-001";
                        form.SampleType = SampleType.SettingUp;
            form.RackPosition = "D01";
            form.MinThickness = "6.0";
            form.Diameter = "50";
            form.MaxUsageCount = "40";
            form.InitialThickness = "15.5";
            await form.ConfirmCommand.ExecuteAsync(null);
        };
        vm.OpenSampleRegisterCommand.Execute(null);

        var form = dialogs.RegisterForms.Single();
        Assert.True(form.Confirmed);
        Assert.Single(registration.Submitted);                  // 提交委托接到注册服务
        Assert.Equal("REG-001", registration.Submitted[0].SampleId);
        Assert.Equal(SamplesViewModel.TableSample, vm.ActiveTable);   // 成功后切回样品台账表
    }

    [Fact]
    public async Task OpenSampleRegister_服务报错时留在弹窗且不改表()
    {
        var dialogs = new FakeDialogService();
        var registration = new FakeSampleRegistrationService { NextError = "样品编号已存在" };
        // 弹窗宿主返回值由预设控制：确认失败（Confirmed=false）但宿主仍按 RegisterResult=false 返回"未成功"
        dialogs.RegisterResult = false;
        var vm = CreateVm(dialogs: dialogs, registration: registration);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableOperationLog);

        dialogs.OnShown = async form =>
        {
            form.SampleId = "REG-001";
                        form.SampleType = SampleType.SettingUp;
            form.RackPosition = "D01";
            form.InitialThickness = "15.5";
            form.MinThickness = "6.0";
            form.Diameter = "50";
            form.MaxUsageCount = "40";
            await form.ConfirmCommand.ExecuteAsync(null);
        };
        vm.OpenSampleRegisterCommand.Execute(null);

        var form = dialogs.RegisterForms.Single();
        Assert.False(form.Confirmed);
        Assert.Equal("样品编号已存在", form.RegisterError);
        Assert.Equal(SamplesViewModel.TableOperationLog, vm.ActiveTable);   // 未注册成功不动表
    }

    [Fact]
    public void 牌号选项_为具名属性记录类型_可被DisplayMemberPath反射绑定()
    {
        // 回归用例：曾用命名元组 (Code, Display)——元组字段非公共属性，WPF SelectedValuePath/DisplayMemberPath
        // 反射解析静默失败，牌号下拉空白；改为 record 后 Code/Display 为真实属性
        var form = new SampleRegisterFormViewModel(_ => Task.FromResult<string?>(null));
        form.SelectedIngotCategory = CompositionStandards.CastingAlloyPrefix;   // 切到铸造铝类别使牌号下拉为合金代号

        Assert.All(form.GradeOptions, option =>
        {
            Assert.NotNull(typeof(CompositionStandards.AlloyOption).GetProperty(nameof(CompositionStandards.AlloyOption.Code)));
            Assert.NotNull(typeof(CompositionStandards.AlloyOption).GetProperty(nameof(CompositionStandards.AlloyOption.Display)));
            Assert.False(string.IsNullOrEmpty(option.Code));
            Assert.False(string.IsNullOrEmpty(option.Display));
        });
        // 别名约定：ZL101H 显示 ZL101A 别名；牌号下拉默认纯铝类别含 GB/T 1196 牌号
        Assert.Contains("ZL101H(ZL101A)", form.GradeOptions.Select(o => o.Display));
    }
}
