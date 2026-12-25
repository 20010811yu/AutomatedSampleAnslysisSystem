using Correction = SpectroscopicAnalysis.Host.Correction;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>样品注册弹窗表单 ViewModel 测试：类型选项中文化映射 + 字段级校验即时提示。</summary>
public sealed class SampleRegisterFormViewModelTests
{
    private static SampleRegisterFormViewModel CreateVm() =>
        new(_ => Task.FromResult<string?>("服务端错误"));   // 提交委托默认返回错误，聚焦字段级校验

    [Fact]
    public void SampleTypeOptions_选项含中文名且键与常量一致()
    {
        var vm = CreateVm();

        Assert.Equal(4, vm.SampleTypeOptions.Count);
        Assert.Equal(SampleType.Production, vm.SampleTypeOptions[0].Key);       // 生产样默认在前
        Assert.Equal("生产样品", vm.SampleTypeOptions[0].Display);
        Assert.Equal(SampleType.SettingUp, vm.SampleTypeOptions[1].Key);
        Assert.Equal("标准样", vm.SampleTypeOptions[1].Display);
        // SelectedValue 键仍为英文常量（入库不变）
        Assert.Equal(SampleType.Production, vm.SampleType);
    }

    [Fact]
    public async Task Confirm_生产样缺分析方法_就地提示且不提交()
    {
        var submitted = false;
        var vm = new SampleRegisterFormViewModel(_ =>
        {
            submitted = true;
            return Task.FromResult<string?>(null);
        });
        vm.SampleId = "P-1";

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.False(submitted);                    // 字段级校验拦截，未走提交
        Assert.Equal("请选择分析方法", vm.AnalysisMethodError);
        Assert.Null(vm.RegisterError);
        Assert.False(vm.Confirmed);
    }

    [Fact]
    public async Task Confirm_生产样缺进料位_就地提示且不提交()
    {
        var submitted = false;
        var vm = new SampleRegisterFormViewModel(_ =>
        {
            submitted = true;
            return Task.FromResult<string?>(null);
        });
        vm.AnalysisMethod = "GB/T 7999-A";
        vm.SelectedGrade = "3003";                  // 通过牌号校验，仅缺进料位

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.False(submitted);
        Assert.Equal("请选择进料位", vm.FeedPositionError);
    }

    [Fact]
    public async Task Confirm_生产样手动进料位数量大于1_就地提示且不提交()
    {
        var submitted = false;
        var vm = new SampleRegisterFormViewModel(_ =>
        {
            submitted = true;
            return Task.FromResult<string?>(null);
        });
        vm.AnalysisMethod = "GB/T 7999-A";
        vm.SelectedGrade = "3003";
        vm.FeedPosition = ProductionFeedPosition.Manual;
        vm.Quantity = "2";                          // 手动位一次只能放 1 块

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.False(submitted);
        Assert.Equal("手动进料位一次只能放 1 块，数量须为 1", vm.FeedPositionError);
    }

    [Fact]
    public async Task Confirm_生产样进料位齐全_提交成功()
    {
        var submitted = false;
        var vm = new SampleRegisterFormViewModel(_ =>
        {
            submitted = true;
            return Task.FromResult<string?>(null);
        });
        vm.AnalysisMethod = "GB/T 7999-A";
        vm.SelectedGrade = "3003";
        vm.FeedPosition = ProductionFeedPosition.BeltB;
        vm.Quantity = "3";                          // 进料带允许多块
        vm.Diameter = "50";

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.True(submitted);
        Assert.True(vm.Confirmed);
        Assert.Null(vm.FeedPositionError);
    }

    [Fact]
    public async Task Confirm_切换到SCT样_清空生产样进料位残留()
    {
        var vm = CreateVm();
        vm.FeedPosition = ProductionFeedPosition.BeltA;

        vm.SampleType = SampleType.SettingUp;       // 离开生产样

        Assert.Null(vm.FeedPosition);
    }

    [Fact]
    public void FeedPositionOptions_编码与三维监控进料位一致()
    {
        var vm = CreateVm();

        Assert.Equal(
        [
            (ProductionFeedPosition.Manual, "手动进料位"),
            (ProductionFeedPosition.BeltA, "进料带A"),
            (ProductionFeedPosition.BeltB, "进料带B"),
        ],
        vm.FeedPositionOptions.Select(o => (o.Key, o.Display)).ToList());
    }

    [Fact]
    public async Task Confirm_SCT样厚度非法_就地提示且不提交()
    {
        var vm = CreateVm();
        vm.SampleType = SampleType.SettingUp;
        vm.SampleId = "S-1";
                vm.RackPosition = "A-01";
        vm.InitialThickness = "5";
        vm.MinThickness = "8";                      // 初始 <= 最小 → 拦截
        vm.MaxUsageCount = "10";

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal("初始厚度必须大于最小厚度", vm.ThicknessError);
        Assert.Null(vm.MaxUsageCountError);
    }

    [Fact]
    public async Task Confirm_SCT样使用次数非整数_就地提示且不提交()
    {
        var vm = CreateVm();
        vm.SampleType = SampleType.Control;
        vm.SampleId = "S-2";
                vm.RackPosition = "A-02";
        vm.InitialThickness = "8";
        vm.MinThickness = "5";
        vm.MaxUsageCount = "abc";

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal("最大使用次数必须为不小于 1 的整数", vm.MaxUsageCountError);
    }

    [Fact]
    public async Task Confirm_TypeStd缺合金_就地提示且不提交()
    {
        var vm = CreateVm();
        vm.SampleType = SampleType.TypeStd;
        vm.SampleId = "T-1";
        vm.RackPosition = "A-03";
        vm.InitialThickness = "8";
        vm.MinThickness = "5";
        vm.MaxUsageCount = "3";

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal("请选择牌号", vm.AlloyTypeError);
    }

    [Fact]
    public async Task Confirm_Control缺牌号_就地提示且不提交()
    {
        var vm = CreateVm();
        vm.SampleType = SampleType.Control;
        vm.SampleId = "C-1";
        vm.RackPosition = "B-01";
        vm.InitialThickness = "10";
        vm.MinThickness = "5";
        vm.MaxUsageCount = "20";

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal("请选择牌号", vm.AlloyTypeError);
    }

    [Fact]
    public void 检查样与控样_复用铝锭类型与牌号下拉合成AlloyType()
    {
        var vm = new SampleRegisterFormViewModel(_ => Task.FromResult<string?>(null));

        // 检查样复用铝锭类型 + 牌号联动下拉
        vm.SampleType = SampleType.Control;
        vm.SelectedIngotCategory = Correction.CompositionStandards.CastingAlloyPrefix;
        vm.SelectedGrade = "ZL101-S";
        Assert.Equal("铸造铝-ZL101-S", vm.AlloyType);
        vm.RegisterAsTypeStdTwin = true;

        // 切到控样：保留已选牌号并自动复位兼任孪生开关
        vm.SampleType = SampleType.TypeStd;
        Assert.False(vm.RegisterAsTypeStdTwin);
        Assert.Equal("铸造铝-ZL101-S", vm.AlloyType);

        // 切到标准样（SettingUp）：清空牌号选择与合成值
        vm.SampleType = SampleType.SettingUp;
        Assert.Null(vm.SelectedGrade);
        Assert.Null(vm.AlloyType);
    }

    [Fact]
    public async Task Confirm_字段全通过_提交服务并回填服务端错误()
    {
        var vm = CreateVm();
        vm.SampleType = SampleType.SettingUp;
        vm.SampleId = "S-3";
                vm.RackPosition = "A-04";
        vm.InitialThickness = "8";
        vm.MinThickness = "5";
        vm.Diameter = "50";
        vm.MaxUsageCount = "3";

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.Null(vm.SampleIdError);              // 字段级校验全部通过
        Assert.Null(vm.RackPositionError);
        Assert.Null(vm.DiameterError);
        Assert.Equal("服务端错误", vm.RegisterError);   // 服务端错误（如查重）回填汇总区
        Assert.False(vm.Confirmed);
    }

    [Fact]
    public async Task Confirm_字段与服务端全部通过_置Confirmed()
    {
        var vm = new SampleRegisterFormViewModel(_ => Task.FromResult<string?>(null));
        vm.SampleId = "P-2";
                vm.AnalysisMethod = "GB/T 7999-A";
        vm.SelectedGrade = "3003";   // 生产样牌号必选（合成 AlloyType="纯铝-3003"）
        vm.Diameter = "50";
        vm.FeedPosition = ProductionFeedPosition.BeltA;     // 生产样进料位必选

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.True(vm.Confirmed);
    }

    [Fact]
    public void 修改字段即清除对应错误提示()
    {
        var vm = CreateVm();
        vm.SampleIdError = "请填写样品编号";
        vm.ThicknessError = "初始厚度必须大于 0 的数值";
        vm.DiameterError = "请填写样品直径";

        vm.SampleId = "P-9";
        vm.InitialThickness = "10";
        vm.Diameter = "45.5";

        Assert.Null(vm.SampleIdError);
        Assert.Null(vm.ThicknessError);
        Assert.Null(vm.DiameterError);
    }

    [Fact]
    public async Task Confirmed_成功与取消均触发变更通知_弹窗宿主据此关窗()
    {
        var changes = new List<string?>();
        var vm = new SampleRegisterFormViewModel(_ => Task.FromResult<string?>(null));
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        vm.SampleId = "P-3";
                vm.AnalysisMethod = "GB/T 7999-A";
        vm.SelectedGrade = "3003";   // 生产样牌号必选（合成 AlloyType="纯铝-3003"）
        vm.Diameter = "50";
        vm.FeedPosition = ProductionFeedPosition.BeltA;     // 生产样进料位必选
        await vm.ConfirmCommand.ExecuteAsync(null);     // 成功 → Confirmed=true 通知
        vm.CancelCommand.Execute(null);                 // 取消 → Confirmed=false 通知

        Assert.Contains(nameof(SampleRegisterFormViewModel.Confirmed), changes);
        Assert.Equal(2, changes.Count(c => c == nameof(SampleRegisterFormViewModel.Confirmed)));
    }

    // ==================== 铝锭类型/合金代号联动 ====================

    [Fact]
    public void 铝锭类型_默认纯铝生产样未知牌号免选()
    {
        var vm = new SampleRegisterFormViewModel(_ => Task.FromResult<string?>(null));

        Assert.Equal(Correction.CompositionStandards.RawAluminumAlloyPrefix, vm.SelectedIngotCategory);
        Assert.True(vm.IsRawAluminumProduction);
        Assert.Equal("纯铝", vm.AlloyType);                     // 原铝生产样未知牌号直接置 "纯铝" 待自动定级
        Assert.Equal("Al99.85", vm.GradeOptions.First().Code);  // 纯铝牌号选项保留供检查样/控样使用

        // 不选具体牌号即可通过生产样表单校验
        vm.SampleId = "P-RAW-1";
        vm.AnalysisMethod = "GB/T 7999-A";
        vm.Diameter = "50";
        vm.FeedPosition = ProductionFeedPosition.BeltA;     // 生产样进料位必选
        var validate = vm.GetType().GetMethod("ValidateFields", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.True((bool)validate.Invoke(vm, null)!);
        Assert.Null(vm.AlloyTypeError);
    }

    [Fact]
    public void 铝锭类型_铸造铝需选牌号并合成AlloyType()
    {
        var vm = new SampleRegisterFormViewModel(_ => Task.FromResult<string?>(null));

        vm.SelectedIngotCategory = Correction.CompositionStandards.CastingAlloyPrefix;
        Assert.Equal("ZL101-S", vm.GradeOptions.First().Code);    // 铸造铝牌号选项联动（首项为 ZL101 砂型档）

        // 未选牌号：字段级校验失败并提示选择牌号
        vm.SampleId = "P-1";
                vm.AnalysisMethod = "GB/T 7999-A";
        var validate = vm.GetType().GetMethod("ValidateFields", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.False((bool)validate.Invoke(vm, null)!);
        Assert.Equal("请选择牌号", vm.AlloyTypeError);

        // 选定牌号：AlloyType 合成"铸造铝-ZL104-S"（档别后缀入库）
        vm.SelectedGrade = "ZL104-S";
        Assert.Equal("铸造铝-ZL104-S", vm.AlloyType);
    }

    [Fact]
    public void 铝锭类型_变形铝选牌号合成AlloyType()
    {
        var vm = new SampleRegisterFormViewModel(_ => Task.FromResult<string?>(null));

        vm.SelectedIngotCategory = "变形铝";
        Assert.Contains("6063", vm.GradeOptions.Select(o => o.Code));   // 变形铝常见牌号选项联动
        Assert.Equal(string.Empty, vm.AlloyType);   // 清空待选牌号

        vm.SelectedGrade = "1060";
        Assert.Equal("变形铝-1060", vm.AlloyType);
    }

    [Fact]
    public void 铝锭类型_纯铝检查样与控样仍必填具体牌号并合成AlloyType()
    {
        var vm = new SampleRegisterFormViewModel(_ => Task.FromResult<string?>(null))
        {
            SampleType = SpectroscopicAnalysis.Host.Data.Models.SampleType.Control,
        };

        Assert.False(vm.IsRawAluminumProduction);
        Assert.Equal(string.Empty, vm.AlloyType);   // 切到检查样后清空 "纯铝"，须显式选具体牌号

        vm.SelectedGrade = "Al99.70";
        Assert.Equal("纯铝-Al99.70", vm.AlloyType);
    }

    [Fact]
    public void 货架已满提示_生产样不绑定架位恒无提示()
    {
        var vm = new SampleRegisterFormViewModel(_ => Task.FromResult<string?>(null));

        // 生产样不再绑定架位（编号自动生成），货架已满提示恒为 null
        Assert.Null(vm.RackFullHint);
        Assert.Equal(string.Empty, vm.SampleId);    // 生产样编号免填，切换后清空残留输入
    }

    [Fact]
    public void 货架已满提示_SCT货架全占用时红字提示()
    {
        var vm = new SampleRegisterFormViewModel(_ => Task.FromResult<string?>(null));
        vm.SampleType = SpectroscopicAnalysis.Host.Data.Models.SampleType.Control;
        vm.SctRackPositions = [];
        Assert.Equal("SCT 货架已满（货架A A01–A25 与货架B B01–B32 全部占用），请先清理架位后再注册", vm.RackFullHint);
    }

    [Theory]
    [InlineData(SampleType.Production, "", "请填写样品直径")]
    [InlineData(SampleType.Production, "0", "样品直径必须为大于 0 的数值")]
    [InlineData(SampleType.Production, "-10", "样品直径必须为大于 0 的数值")]
    [InlineData(SampleType.SettingUp, "", "请填写样品直径")]
    [InlineData(SampleType.SettingUp, "abc", "样品直径必须为大于 0 的数值")]
    [InlineData(SampleType.Control, "NaN", "样品直径必须为大于 0 的数值")]
    public async Task Confirm_样品直径为空或非法_就地提示且不提交(string sampleType, string diameter, string expectedError)
    {
        var submitted = false;
        var vm = new SampleRegisterFormViewModel(_ =>
        {
            submitted = true;
            return Task.FromResult<string?>(null);
        })
        {
            SampleType = sampleType,
            SampleId = "S-D1",
            AnalysisMethod = "GB/T 7999-A",
            RackPosition = "A01",
            InitialThickness = "12",
            MinThickness = "5",
            MaxUsageCount = "50",
            Diameter = diameter,
        };
        if (sampleType == SampleType.Control)
        {
            vm.SelectedGrade = "Al99.70";
        }

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.False(submitted);
        Assert.Equal(expectedError, vm.DiameterError);
        Assert.False(vm.Confirmed);
    }

    [Fact]
    public void ToForm_包含样品直径原文()
    {
        var vm = CreateVm();
        vm.Diameter = "52.5";

        Assert.Equal("52.5", vm.ToForm().Diameter);
    }

    [Fact]
    public void ToForm_带出进料位()
    {
        var vm = CreateVm();
        vm.FeedPosition = ProductionFeedPosition.BeltB;

        Assert.Equal(ProductionFeedPosition.BeltB, vm.ToForm().FeedPosition);
    }
}
