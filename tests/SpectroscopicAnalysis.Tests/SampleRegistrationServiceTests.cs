using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.SctStrategy;

namespace SpectroscopicAnalysis.Tests;

/// <summary>样品注册服务测试：四类样品校验规则 / 编号与架位查重 / 注册成功自动入队映射（与样品档案页注册面板规则一致）。</summary>
public sealed class SampleRegistrationServiceTests
{
    private readonly FakeSampleRepository _samples = new();
    private readonly FakeProductionSampleRepository _production = new();
    private readonly FakeCertifiedValueRepository _certifiedValues = new();
    private readonly FakeSctStrategyEngine _engine = new();
    private readonly FakeErrorCollector _errors = new();

    private SampleRegistrationService Create() => new(_samples, _production, _certifiedValues, _engine, _errors, new SystemLogCollector());

    private static SampleRegisterForm MakeProductionForm(string id = "P-001", string alloy = "3003") => new()
    {
        SampleType = SampleType.Production,
        SampleId = id,
                AnalysisMethod = "GB/T 7999-A",
        AlloyType = alloy,
        RackPosition = "C-01",
        Diameter = "50",
    };

    private static SampleRegisterForm MakeSctForm(string type, string id = "SUS-001", string alloy = "") => new()
    {
        SampleType = type,
        SampleId = id,
                AlloyType = alloy,
        RackPosition = "A-01",
        InitialThickness = "10",
        MinThickness = "5",
        Diameter = "50",
        MaxUsageCount = "50",
    };

    // ==================== 校验规则 ====================

    [Fact]
    public async Task 生产样_编号名称方法齐全时入库并自动入队()
    {
        var error = await Create().RegisterAsync(MakeProductionForm());

        Assert.Null(error);
        Assert.Single(_production.Store);
        Assert.Equal(ProductionStatus.Pending, _production.Store[0].Status);
        Assert.Equal("GB/T 7999-A", _production.Store[0].AssociatedMethod);
        Assert.Equal("3003", _production.Store[0].AlloyType);   // 生产样合金必填并落库
        Assert.Equal("C-01", _production.Store[0].RackPosition); // 生产样架位必选并落库
        Assert.Single(_engine.Submitted);
        Assert.Equal(SctTaskType.Production, _engine.Submitted[0].TaskType);
        Assert.Equal("P-001", _engine.Submitted[0].SampleId);
    }

    [Fact]
    public async Task 生产样_缺架位被拒且不进错误链()
    {
        var form = MakeProductionForm();
        form.RackPosition = "";

        var error = await Create().RegisterAsync(form);

        Assert.Equal("样品架位置不能为空", error);
        Assert.Empty(_production.Store);
        Assert.Empty(_errors.Collected);
    }

    [Fact]
    public async Task 生产样_架位被SCT样占用被拒()
    {
        _samples.Store.Add(new SctSample
        {
            SampleId = "SUS-001", SampleType = SampleType.SettingUp,
            RackPosition = "C-01", InitialThickness = 10, CurrentThickness = 10,
            MinThickness = 5, MaxUsageCount = 50, Status = SampleStatus.Normal,
        });

        var error = await Create().RegisterAsync(MakeProductionForm());

        Assert.Contains("货架位置已占用：C-01（现有样品 SUS-001）", error);
        Assert.Empty(_production.Store);
    }

    [Fact]
    public async Task 生产样_架位被其他生产样占用被拒()
    {
        var service = Create();
        await service.RegisterAsync(MakeProductionForm());

        var error = await service.RegisterAsync(MakeProductionForm("P-002"));

        Assert.Contains("货架位置已占用：C-01（现有样品 P-001）", error);
        Assert.Single(_production.Store);
    }

    [Fact]
    public async Task 生产样_缺分析方法被拒且不进错误链()
    {
        var form = MakeProductionForm();
        form.AnalysisMethod = null;

        var error = await Create().RegisterAsync(form);

        Assert.Equal("请选择分析方法", error);
        Assert.Empty(_production.Store);
        Assert.Empty(_errors.Collected);        // 填写类错误仅 UI 提示，不写日志与报警面板
    }

    [Fact]
    public async Task 生产样_缺合金类型被拒且不进错误链()
    {
        var error = await Create().RegisterAsync(MakeProductionForm(alloy: ""));

        Assert.Equal("请选择牌号", error);
        Assert.Empty(_production.Store);
        Assert.Empty(_errors.Collected);
    }

    [Fact]
    public async Task 生产样_铸造铝合法代号入库()
    {
        var error = await Create().RegisterAsync(MakeProductionForm(id: "P-C1", alloy: "铸造铝-ZL104-S"));
        Assert.Null(error);
        Assert.Equal("铸造铝-ZL104-S", _production.Store.Single(s => s.SampleId == "P-C1").AlloyType);
    }

    [Fact]
    public async Task 生产样_铸造铝非法代号被拒()
    {
        var error = await Create().RegisterAsync(MakeProductionForm(id: "P-C2", alloy: "铸造铝-ABC999"));
        Assert.Contains("铸造铝合金代号无法识别", error);
        Assert.Empty(_production.Store.Where(s => s.SampleId == "P-C2"));
    }

    [Fact]
    public async Task 生产样_纯铝类别入库()
    {
        var error = await Create().RegisterAsync(MakeProductionForm(id: "P-C3", alloy: "纯铝"));
        Assert.Null(error);
        Assert.Equal("纯铝", _production.Store.Single(s => s.SampleId == "P-C3").AlloyType);
    }

    [Fact]
    public async Task 标准样_架位厚度使用次数齐全时入库初始化并入队标准化()
    {
        var error = await Create().RegisterAsync(MakeSctForm(SampleType.SettingUp));

        Assert.Null(error);
        var sample = _samples.Store.Single();
        Assert.Equal(SampleType.SettingUp, sample.SampleType);
        Assert.Equal(10, sample.CurrentThickness);      // 入库初始化：当前厚度 = 初始厚度
        Assert.Equal(0, sample.UsageCount);
        Assert.Equal(SampleStatus.Normal, sample.Status);
        Assert.True(sample.IsActive);
        Assert.Equal(SctTaskType.Standardize, _engine.Submitted.Single().TaskType);
    }

    [Fact]
    public async Task 标准样_未填初始厚度注册置需测高厚度未知()
    {
        var form = MakeSctForm(SampleType.SettingUp);
        form.InitialThickness = "";                          // 初始厚度留空（非必填）

        var error = await Create().RegisterAsync(form);

        Assert.Null(error);
        var sample = _samples.Store.Single();
        Assert.Equal(0, sample.CurrentThickness);            // 厚度未知存 0 哨兵（展示层显示 "—"）
        Assert.Equal(0, sample.InitialThickness);
        Assert.Equal(SampleStatus.NeedMeasure, sample.Status);   // 强制首次使用前测高（编排器前置/人工登记恢复）
        Assert.False(sample.IsActive);
        // 仅入队测高任务（Reason 带注册测高标记），测高合格后由编排器补入分析任务
        var submitted = _engine.Submitted.Single();
        Assert.Equal(SctTaskType.HeightMeasure, submitted.TaskType);
        Assert.Equal(SctTaskType.ReasonRegistrationMeasure, submitted.Reason);
    }

    [Fact]
    public async Task 标准样_初始厚度填非法值仍被拒()
    {
        var form = MakeSctForm(SampleType.SettingUp);
        form.InitialThickness = "-3";

        var error = await Create().RegisterAsync(form);

        Assert.Equal("初始厚度必须为大于 0 的数值", error);
        Assert.Empty(_samples.Store);
    }

    [Fact]
    public async Task 检查样_入队控制检查()
    {
        var error = await Create().RegisterAsync(MakeSctForm(SampleType.Control, "CTL-001", alloy: "纯铝-Al99.70"));

        Assert.Null(error);
        Assert.Equal("纯铝-Al99.70", _samples.Store.Single().AlloyType);
        Assert.Equal(SctTaskType.ControlCheck, _engine.Submitted.Single().TaskType);
    }

    [Fact]
    public async Task 检查样_缺牌号被拒()
    {
        var error = await Create().RegisterAsync(MakeSctForm(SampleType.Control, "CTL-001"));

        Assert.Equal("请选择牌号", error);
        Assert.Empty(_samples.Store);
    }

    [Fact]
    public async Task 控样_合金必填并映射类型标准化任务()
    {
        var error = await Create().RegisterAsync(MakeSctForm(SampleType.TypeStd, "TYP-001", alloy: "变形铝-3003"));

        Assert.Null(error);
        Assert.Equal("变形铝-3003", _samples.Store.Single().AlloyType);
        Assert.Equal(SctTaskType.TypeStandardize, _engine.Submitted.Single().TaskType);
    }

    [Fact]
    public async Task 控样_缺合金被拒()
    {
        var error = await Create().RegisterAsync(MakeSctForm(SampleType.TypeStd, "TYP-001"));

        Assert.Equal("请选择牌号", error);
        Assert.Empty(_samples.Store);
    }

    [Fact]
    public async Task 检查样与控样_铸造铝代号无法识别被拒()
    {
        var ctlErr = await Create().RegisterAsync(MakeSctForm(SampleType.Control, "CTL-BAD", alloy: "铸造铝-ABC999"));
        var tsErr = await Create().RegisterAsync(MakeSctForm(SampleType.TypeStd, "TS-BAD", alloy: "铸造铝-ABC999"));

        Assert.NotNull(ctlErr);
        Assert.Contains("铸造铝合金代号无法识别", ctlErr);
        Assert.NotNull(tsErr);
        Assert.Contains("铸造铝合金代号无法识别", tsErr);
        Assert.Empty(_samples.Store);
    }

    [Fact]
    public async Task 标准样_填写合金被拒()
    {
        var error = await Create().RegisterAsync(MakeSctForm(SampleType.SettingUp, alloy: "变形铝-3003"));

        Assert.Equal("仅生产样/检查样/控样可关联牌号，标准样请留空", error);
    }

    [Theory]
    [InlineData("", "5", "50", "样品架位置不能为空")]
    [InlineData("A-01", "0", "50", "初始厚度必须为大于 0 的数值")]
    [InlineData("A-01", "abc", "50", "初始厚度必须为大于 0 的数值")]
    [InlineData("A-01", "5", "50", "初始厚度必须大于最小厚度")]
    [InlineData("A-01", "10", "0", "最大使用次数必须为不小于 1 的整数")]
    public async Task SCT样_厚度与使用次数校验(string rack, string init, string maxUsage, string expected)
    {
        var form = MakeSctForm(SampleType.SettingUp);
        form.RackPosition = rack;
        form.InitialThickness = init;
        form.MinThickness = "5";
        form.MaxUsageCount = maxUsage;

        var error = await Create().RegisterAsync(form);

        Assert.Equal(expected, error);
        Assert.Empty(_samples.Store);
    }

    // ==================== 查重 ====================

    [Fact]
    public async Task 生产样_编号重复被拒()
    {
        var service = Create();
        await service.RegisterAsync(MakeProductionForm());

        var form = MakeProductionForm();
        form.RackPosition = "C-02";   // 换架位隔离编号重复断言（架位占用另有专门用例）
        var error = await service.RegisterAsync(form);

        Assert.Equal("样品编号已存在：P-001", error);
        Assert.Single(_production.Store);
    }

    [Fact]
    public async Task SCT样_编号重复被拒()
    {
        var service = Create();
        await service.RegisterAsync(MakeSctForm(SampleType.SettingUp));

        var error = await service.RegisterAsync(MakeSctForm(SampleType.SettingUp));

        // 同一表单重复提交：编号重复 + 架位占用两条错误一并返回
        Assert.Contains("样品编号已存在：SUS-001", error);
        Assert.Contains("货架位置已占用：A-01", error);
        Assert.Single(_samples.Store);
        Assert.Empty(_errors.Collected);        // 重复同属填写类错误，不进错误链
    }

    [Fact]
    public async Task SCT样_架位被其他样品占用被拒()
    {
        var service = Create();
        await service.RegisterAsync(MakeSctForm(SampleType.SettingUp, "SUS-001"));

        var error = await service.RegisterAsync(MakeSctForm(SampleType.Control, "CTL-001", alloy: "纯铝-Al99.70"));

        Assert.Contains("货架位置已占用：A-01", error);
        Assert.Single(_samples.Store);
    }

    // ==================== 检查样兼任控样（孪生档案） ====================

    [Fact]
    public async Task 检查样兼任_双档案互指同架位且同存牌号()
    {
        var form = MakeSctForm(SampleType.Control, "HC-01", alloy: "变形铝-6063");
        form.RegisterAsTypeStdTwin = true;

        var error = await Create().RegisterAsync(form);

        Assert.Null(error);
        Assert.Equal(2, _samples.Store.Count);
        var control = _samples.Store.Single(s => s.SampleId == "HC-01");
        var twin = _samples.Store.Single(s => s.SampleId == "HC-01-T");
        Assert.Equal(SampleType.Control, control.SampleType);
        Assert.Equal("变形铝-6063", control.AlloyType);        // 检查样本体与孪生档案同存选定牌号
        Assert.Equal("HC-01-T", control.PairSampleId);
        Assert.Equal(SampleType.TypeStd, twin.SampleType);
        Assert.Equal("变形铝-6063", twin.AlloyType);
        Assert.Equal("HC-01", twin.PairSampleId);
        Assert.Equal(control.RackPosition, twin.RackPosition);  // 同一物理样品同架位
        Assert.Equal(twin.MaxUsageCount, control.MaxUsageCount);
        Assert.Equal(0, twin.UsageCount);
        // 仅检查样入控制检查队列，孪生不主动入队（由合金切换/期限/生产前置触发）
        var submitted = Assert.Single(_engine.Submitted);
        Assert.Equal(SctTaskType.ControlCheck, submitted.TaskType);
        Assert.Equal("HC-01", submitted.SampleId);
    }

    [Fact]
    public async Task 检查样兼任_缺合金被拒()
    {
        var form = MakeSctForm(SampleType.Control, "HC-01");
        form.RegisterAsTypeStdTwin = true;

        var error = await Create().RegisterAsync(form);

        Assert.Equal("请选择牌号", error);
        Assert.Empty(_samples.Store);
    }

    [Fact]
    public async Task 检查样兼任_孪生编号已存在被拒()
    {
        var service = Create();
        _samples.Store.Add(new SctSample
        {
            SampleId = "HC-01-T", SampleType = SampleType.TypeStd,
            AlloyType = "变形铝-6063", RackPosition = "B-09", InitialThickness = 10, CurrentThickness = 10,
            MinThickness = 5, MaxUsageCount = 50, Status = SampleStatus.Normal,
        });

        var form = MakeSctForm(SampleType.Control, "HC-01", alloy: "变形铝-6063");
        form.RackPosition = "B-02";
        form.RegisterAsTypeStdTwin = true;

        var error = await service.RegisterAsync(form);

        Assert.Equal("样品编号已存在：HC-01-T", error);
        Assert.Single(_samples.Store);                  // 既有样品未被覆盖
    }

    [Fact]
    public async Task 检查样不兼任_可正常写入牌号且不建孪生()
    {
        var error = await Create().RegisterAsync(MakeSctForm(SampleType.Control, "HC-01", alloy: "变形铝-6063"));

        Assert.Null(error);
        var control = Assert.Single(_samples.Store);
        Assert.Equal(SampleType.Control, control.SampleType);
        Assert.Equal("变形铝-6063", control.AlloyType);
        Assert.Null(control.PairSampleId);
    }

    // ==================== 认证标准值录入（Al + 9 元素；孪生共享主样一份） ====================

    [Fact]
    public async Task 检查样_填写认证标准值入库写入SCT_CertifiedValue()
    {
        var form = MakeSctForm(SampleType.Control, "CTL-10", alloy: "纯铝-Al99.70");
        form.CertifiedValues = new[]
        {
            new CertifiedValueInput { Element = "Al", ValueText = "99.75", UncertaintyText = "0.02" },
            new CertifiedValueInput { Element = "Si", ValueText = "0.085", UncertaintyText = "" },
            new CertifiedValueInput { Element = "Fe", ValueText = "", UncertaintyText = "" },
        };

        var error = await Create().RegisterAsync(form);

        Assert.Null(error);
        var saved = _certifiedValues.GetBySampleId("CTL-10");
        Assert.Equal(2, saved.Count);
        var al = Assert.Single(saved, v => v.Element == "Al");
        Assert.Equal(99.75, al.CertifiedValue);
        Assert.Equal(0.02, al.Uncertainty);
        Assert.Equal("%", al.Unit);
        var si = Assert.Single(saved, v => v.Element == "Si");
        Assert.Equal(0.085, si.CertifiedValue);
        Assert.Null(si.Uncertainty);
    }

    [Fact]
    public async Task 控样_填写认证标准值入库写入SCT_CertifiedValue()
    {
        var form = MakeSctForm(SampleType.TypeStd, "TS-10", alloy: "铸造铝-ZL101-S");
        form.CertifiedValues = new[]
        {
            new CertifiedValueInput { Element = "Si", ValueText = "7.05", UncertaintyText = "0.05" },
            new CertifiedValueInput { Element = "Mg", ValueText = "0.32", UncertaintyText = "0" },
        };

        var error = await Create().RegisterAsync(form);

        Assert.Null(error);
        var saved = _certifiedValues.GetBySampleId("TS-10");
        Assert.Equal(2, saved.Count);
        Assert.Equal(7.05, saved.Single(v => v.Element == "Si").CertifiedValue);
        Assert.Equal(0d, saved.Single(v => v.Element == "Mg").Uncertainty);
    }

    [Fact]
    public async Task 检查样兼任孪生_标准值仅存主样一份孪生经Pair回退共享()
    {
        var form = MakeSctForm(SampleType.Control, "HC-20", alloy: "变形铝-6061");
        form.RegisterAsTypeStdTwin = true;
        form.CertifiedValues = new[]
        {
            new CertifiedValueInput { Element = "Si", ValueText = "0.62", UncertaintyText = "0.01" },
            new CertifiedValueInput { Element = "Mg", ValueText = "0.98", UncertaintyText = "0.02" },
        };

        var error = await Create().RegisterAsync(form);

        Assert.Null(error);
        // 仅主样 HC-20 写入行，孪生 HC-20-T 不重复存行
        Assert.Equal(2, _certifiedValues.Store.Count);
        Assert.All(_certifiedValues.Store, v => Assert.Equal("HC-20", v.SampleId));
        Assert.Empty(_certifiedValues.GetBySampleId("HC-20-T"));
        // 孪生按 PairSampleId 回退可查到同一套标准值
        var shared = _certifiedValues.GetBySampleIdOrPair("HC-20-T", "HC-20");
        Assert.Equal(2, shared.Count);
    }

    [Fact]
    public async Task 检查样_标准值全留空合法且不写入标准值表()
    {
        var form = MakeSctForm(SampleType.Control, "CTL-11", alloy: "纯铝-Al99.70");
        form.CertifiedValues = new[]
        {
            new CertifiedValueInput { Element = "Al", ValueText = "", UncertaintyText = "" },
            new CertifiedValueInput { Element = "Si", ValueText = "  ", UncertaintyText = "" },
        };

        var error = await Create().RegisterAsync(form);

        Assert.Null(error);
        Assert.Single(_samples.Store);
        Assert.Empty(_certifiedValues.Store);
    }

    [Fact]
    public async Task 检查样_标准值非法被拒且不写库不进错误链()
    {
        var form = MakeSctForm(SampleType.Control, "CTL-12", alloy: "纯铝-Al99.70");
        form.CertifiedValues = new[]
        {
            new CertifiedValueInput { Element = "Si", ValueText = "120", UncertaintyText = "" },
        };

        var error = await Create().RegisterAsync(form);

        Assert.NotNull(error);
        Assert.Contains("Si", error);
        Assert.Empty(_samples.Store);
        Assert.Empty(_certifiedValues.Store);
        Assert.Empty(_errors.Collected);
    }

    [Fact]
    public async Task 检查样_仅填不确定度未填标准值被拒()
    {
        var form = MakeSctForm(SampleType.Control, "CTL-13", alloy: "纯铝-Al99.70");
        form.CertifiedValues = new[]
        {
            new CertifiedValueInput { Element = "Fe", ValueText = "", UncertaintyText = "0.01" },
        };

        var error = await Create().RegisterAsync(form);

        Assert.NotNull(error);
        Assert.Contains("Fe", error);
        Assert.Empty(_samples.Store);
        Assert.Empty(_certifiedValues.Store);
    }

    [Fact]
    public async Task 检查样_不确定度为负数被拒()
    {
        var form = MakeSctForm(SampleType.TypeStd, "TS-13", alloy: "纯铝-Al99.70");
        form.CertifiedValues = new[]
        {
            new CertifiedValueInput { Element = "Cu", ValueText = "0.005", UncertaintyText = "-0.001" },
        };

        var error = await Create().RegisterAsync(form);

        Assert.NotNull(error);
        Assert.Contains("Cu", error);
        Assert.Empty(_samples.Store);
        Assert.Empty(_certifiedValues.Store);
    }

    [Fact]
    public async Task 纯铝检查样与控样未填具体牌号_服务端拦截()
    {
        var ctlForm = new SampleRegisterForm
        {
            SampleType = SampleType.Control,
            SampleId = "CTL-RAW-NO-GRADE",
            AlloyType = "纯铝",
            RackPosition = "A01",
            InitialThickness = "12",
            MinThickness = "5",
            Diameter = "50",
            MaxUsageCount = "50",
        };

        var error = await Create().RegisterAsync(ctlForm);

        Assert.Equal("纯铝检查样/控样请选择具体牌号", error);
        Assert.Empty(_samples.Store);
    }

    [Theory]
    [InlineData(SampleType.Production, "", "请填写样品直径")]
    [InlineData(SampleType.Production, "0", "样品直径必须为大于 0 的数值")]
    [InlineData(SampleType.Production, "-5.5", "样品直径必须为大于 0 的数值")]
    [InlineData(SampleType.SettingUp, "", "请填写样品直径")]
    [InlineData(SampleType.SettingUp, "abc", "样品直径必须为大于 0 的数值")]
    public async Task 样品直径_为空或非正数被拒且不进错误链(string type, string diameter, string expectedError)
    {
        var form = type == SampleType.Production
            ? MakeProductionForm()
            : MakeSctForm(type);
        form.Diameter = diameter;

        var error = await Create().RegisterAsync(form);

        Assert.Equal(expectedError, error);
        Assert.Empty(_production.Store);
        Assert.Empty(_samples.Store);
        Assert.Empty(_errors.Collected);
    }

    [Fact]
    public async Task 样品直径_生产样批量与检查样孪生同步落库()
    {
        var service = Create();

        // 生产样注册：直径随档案落库（架位须各不相同，P 空间查重）
        var prodForm = MakeProductionForm(alloy: "纯铝");
        prodForm.Diameter = "48.5";
        Assert.Null(await service.RegisterAsync(prodForm));
        Assert.Equal(48.5, _production.Store.Single().Diameter);

        var second = MakeProductionForm(id: "P-002", alloy: "纯铝");
        second.RackPosition = "C-02";
        second.Diameter = "48.5";
        Assert.Null(await service.RegisterAsync(second));
        Assert.Equal(48.5, _production.Store.Last().Diameter);

        // 检查样兼任控样：孪生档案复制本体直径（同一物理样品）
        var ctlForm = MakeSctForm(SampleType.Control, "CTL-DIA-1", alloy: "纯铝-Al99.70");
        ctlForm.Diameter = "52.5";
        ctlForm.RegisterAsTypeStdTwin = true;
        Assert.Null(await service.RegisterAsync(ctlForm));
        var main = _samples.Store.Single(s => s.SampleId == "CTL-DIA-1");
        var twin = _samples.Store.Single(s => s.SampleId == "CTL-DIA-1-T");
        Assert.Equal(52.5, main.Diameter);
        Assert.Equal(52.5, twin.Diameter);
    }
}
