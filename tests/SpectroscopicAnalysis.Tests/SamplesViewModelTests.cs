using CommunityToolkit.Mvvm.ComponentModel;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.SctStrategy;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>Fake 仓储：返回预设列表（不做真实 I/O）。供多个 ViewModel 测试类共用。</summary>
internal sealed class FakeSampleRepository : ISctSampleRepository
{
    public List<SctSample> Store { get; } = new();

    /// <summary>DeleteWithChildren 调用记录（供断言）。</summary>
    public List<string> DeletedWithChildren { get; } = new();

    /// <summary>Update 调用记录（供维护写库断言）。</summary>
    public List<string> Updated { get; } = new();

    public SctSample? GetById(string sampleId) => Store.FirstOrDefault(s => s.SampleId == sampleId);

    public IReadOnlyList<SctSample> GetAll() =>
        Store.OrderByDescending(s => s.LastUseTime)
             .ThenByDescending(s => s.LastHeightCheckTime)
             .ThenBy(s => s.SampleId, StringComparer.Ordinal)
             .ToList();

    public void Insert(SctSample sample) => Store.Add(sample);

    public void Update(SctSample sample)
    {
        Updated.Add(sample.SampleId);
        var idx = Store.FindIndex(s => s.SampleId == sample.SampleId);
        if (idx >= 0)
        {
            Store[idx] = sample;
        }
    }

    public void Delete(string sampleId) { }

    public void DeleteWithChildren(string sampleId)
    {
        DeletedWithChildren.Add(sampleId);
        Store.RemoveAll(s => s.SampleId == sampleId);
    }

    /// <summary>DeletePairWithChildren 调用记录（供断言）；语义与真实仓储一致：级联删除孪生双方。</summary>
    public List<string> DeletedPairWithChildren { get; } = new();

    public void DeletePairWithChildren(string sampleId)
    {
        DeletedPairWithChildren.Add(sampleId);
        // 与真实仓储语义一致：按 PairSampleId 互指级联删除孪生双方
        var self = Store.FirstOrDefault(s => s.SampleId == sampleId);
        var pairId = self?.PairSampleId;
        Store.RemoveAll(s => s.SampleId == sampleId);
        if (!string.IsNullOrEmpty(pairId) && pairId != sampleId)
        {
            Store.RemoveAll(s => s.SampleId == pairId);
        }
    }

    /// <summary>激发后持久化（与真实仓储语义一致：次数+1、厚度、状态、上次使用时间；兼任孪生次数/上次使用时间拉平）。</summary>
    public void UpdateAfterSpark(string sampleId, double currentThickness, string status, DateTime usedAt)
    {
        var sample = Store.FirstOrDefault(s => s.SampleId == sampleId);
        if (sample is null)
        {
            return;
        }

        sample.UsageCount++;
        sample.CurrentThickness = currentThickness;
        sample.Status = status;
        sample.LastUseTime = usedAt;
        // 兼任孪生同步（与真实仓储一致：仅拉平次数/上次使用时间，厚度状态按角色独立）
        var twin = string.IsNullOrEmpty(sample.PairSampleId)
            ? null
            : Store.FirstOrDefault(s => s.SampleId == sample.PairSampleId);
        if (twin is not null)
        {
            twin.UsageCount = sample.UsageCount;
            twin.LastUseTime = usedAt;
        }
        SparkedIds.Add(sampleId);
    }

    /// <summary>UpdateAfterSpark 调用记录（编排器激发落库断言用）。</summary>
    public List<string> SparkedIds { get; } = new();
}

/// <summary>Fake 调度器：同步执行（保证测试确定性）。</summary>
internal sealed class FakeUiDispatcher : IUiDispatcher
{
    public void Invoke(Action action) => action();

    public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
}

/// <summary>Fake 确认弹窗：返回预设结果（默认确认），记录弹窗内容供断言。</summary>
internal sealed class FakeDialogService : IDialogService
{
    /// <summary>下次 Confirm 的返回值（默认 true = 确认）。</summary>
    public bool Result { get; set; } = true;

    public List<string> Messages { get; } = new();

    public bool Confirm(string title, string message)
    {
        Messages.Add($"{title}|{message}");
        return Result;
    }

    public void Alert(string title, string message) => Messages.Add($"{title}|{message}");

    /// <summary>注册弹窗调用记录（主控台注册入口测试断言用）。</summary>
    public List<SampleRegisterFormViewModel> RegisterForms { get; } = new();

    /// <summary>注册弹窗预设返回（true = 用户确认入库成功）。</summary>
    public bool RegisterResult { get; set; } = true;

    /// <summary>弹窗显示期间的模拟交互（真实弹窗为模态，确认发生在返回之前；测试在此回调中 await 表单命令）。</summary>
    public Func<SampleRegisterFormViewModel, Task>? OnShown { get; set; }

    public bool ShowSampleRegister(SampleRegisterFormViewModel form)
    {
        RegisterForms.Add(form);
        // 模拟模态：同步等待弹窗内交互完成后再返回（与真实 ShowDialog 语义一致）
        OnShown?.Invoke(form).GetAwaiter().GetResult();
        return RegisterResult;
    }

    /// <summary>标准详情弹窗调用记录（详情"标准详情"按钮测试断言用）。</summary>
    public List<StandardDetailViewModel> StandardDetails { get; } = new();

    public void ShowStandardDetail(StandardDetailViewModel detail) => StandardDetails.Add(detail);

    /// <summary>新增判定标准弹窗调用记录与回调。</summary>
    public List<GradingStandardFormViewModel> GradingStandardForms { get; } = new();
    public Func<GradingStandardFormViewModel, Task>? OnGradingStandardShown { get; set; }

    public bool ShowAddGradingStandard(GradingStandardFormViewModel form)
    {
        GradingStandardForms.Add(form);
        OnGradingStandardShown?.Invoke(form).GetAwaiter().GetResult();
        return form.Confirmed;
    }

    /// <summary>编辑/补录认证标准值弹窗调用记录与回调。</summary>
    public List<CertifiedValueFormViewModel> CertifiedValueForms { get; } = new();
    public Func<CertifiedValueFormViewModel, Task>? OnCertifiedValueShown { get; set; }

    public bool ShowEditCertifiedValues(CertifiedValueFormViewModel form)
    {
        CertifiedValueForms.Add(form);
        OnCertifiedValueShown?.Invoke(form).GetAwaiter().GetResult();
        return form.Confirmed;
    }

    /// <summary>文件选择对话框预设返回路径（null = 用户取消）。</summary>
    public string? OpenFileResult { get; set; }

    public string? OpenFile(string title, string filter, string? initialDirectory = null)
    {
        Messages.Add($"OpenFile|{title}|{filter}");
        return OpenFileResult;
    }
}

/// <summary>Fake 判定标准仓储（内存列表，供样品档案判定标准表测试用）。</summary>
internal sealed class FakeGradingStandardRepository : IGradingStandardRepository
{
    private long _nextId = 1;
    public List<GradingStandard> Store { get; } = new();

    public IReadOnlyList<GradingStandard> GetAll() => Store.ToList();

    public GradingStandard? GetByAlloyType(string alloyType) =>
        Store.FirstOrDefault(s => string.Equals(s.AlloyType, alloyType, StringComparison.Ordinal));

    public long Insert(GradingStandard standard)
    {
        standard.StandardId = _nextId++;
        Store.Add(standard);
        return standard.StandardId;
    }

    public void Delete(long standardId) => Store.RemoveAll(s => s.StandardId == standardId);

    public int Count() => Store.Count;
}

/// <summary>Fake 错误收集：记录 (错误码, 消息, 样品) 供断言，不做 I/O；内存报警表逻辑复用真实实现。</summary>
internal sealed class FakeErrorCollector : IErrorCollector
{
    /// <summary>真实实现承载报警表（计数/确认逻辑与生产一致）。</summary>
    private readonly ErrorCollector _inner = new(new SystemLogCollector());

    public List<(int Code, string Message, string? SampleId)> Collected { get; } = new();

    public void Collect(int errorCode, string message, string? sampleId = null, Exception? exception = null)
    {
        Collected.Add((errorCode, message, sampleId));
        _inner.Collect(errorCode, message, sampleId, exception);
        AlarmRaised?.Invoke();   // 与真实实现语义一致：报警产生即触发事件
    }

    /// <inheritdoc />
    public event Action? AlarmRaised;

    public int UnacknowledgedCount => _inner.UnacknowledgedCount;

    public IReadOnlyList<AlarmRecord> GetAlarms() => _inner.GetAlarms();

    public void Acknowledge(long alarmId) => _inner.Acknowledge(alarmId);

    public void AcknowledgeAll() => _inner.AcknowledgeAll();
}

/// <summary>Fake 样品注册服务：记录提交的表单，返回可预设的错误（默认成功）。</summary>
internal sealed class FakeSampleRegistrationService : ISampleRegistrationService
{
    public List<SampleRegisterForm> Submitted { get; } = new();

    /// <summary>预设返回错误（null = 成功）。</summary>
    public string? NextError { get; set; }

    public Task<string?> RegisterAsync(SampleRegisterForm form)
    {
        Submitted.Add(form);
        return Task.FromResult(NextError);
    }
}

/// <summary>Fake 标准值仓储：预设列表 + Delete/Replace 调用记录。</summary>
internal sealed class FakeCertifiedValueRepository : ISctCertifiedValueRepository
{
    private long _nextId = 1;
    public List<SctCertifiedValue> Store { get; } = new();
    public List<long> Deleted { get; } = new();
    public List<string> DeletedSampleIds { get; } = new();

    public IReadOnlyList<SctCertifiedValue> GetAll() => Store.ToList();
    public IReadOnlyList<SctCertifiedValue> GetBySampleId(string sampleId) =>
        Store.Where(v => v.SampleId == sampleId).OrderBy(v => v.Element).ToList();
    public void Delete(long id) { Deleted.Add(id); Store.RemoveAll(v => v.Id == id); }
    public void DeleteBySampleId(string sampleId)
    {
        DeletedSampleIds.Add(sampleId);
        Store.RemoveAll(v => string.Equals(v.SampleId, sampleId, StringComparison.OrdinalIgnoreCase));
    }

    public void ReplaceBySampleId(string sampleId, IReadOnlyList<SctCertifiedValue> values)
    {
        Store.RemoveAll(v => v.SampleId == sampleId);
        foreach (var v in values)
        {
            Store.Add(new SctCertifiedValue
            {
                Id = _nextId++,
                SampleId = sampleId,
                Element = v.Element,
                CertifiedValue = v.CertifiedValue,
                Unit = string.IsNullOrWhiteSpace(v.Unit) ? "%" : v.Unit,
                Uncertainty = v.Uncertainty,
            });
        }
    }

    public IReadOnlyList<SctCertifiedValue> GetBySampleIdOrPair(string sampleId, string? pairSampleId)
    {
        var own = GetBySampleId(sampleId);
        if (own.Count > 0 || string.IsNullOrWhiteSpace(pairSampleId))
        {
            return own;
        }
        return GetBySampleId(pairSampleId);
    }
}

/// <summary>Fake 控制限仓储：预设列表 + Delete 调用记录。</summary>
internal sealed class FakeControlLimitRepository : IControlLimitRepository
{
    public List<ControlLimit> Store { get; } = new();
    public List<long> Deleted { get; } = new();

    public IReadOnlyList<ControlLimit> GetAll() => Store.ToList();
    public void Delete(long id) { Deleted.Add(id); Store.RemoveAll(l => l.LimitId == id); }
}

/// <summary>Fake 校正系数仓储：预设列表 + Delete 调用记录。</summary>
internal sealed class FakeCoefficientRepository : ICorrectionCoefficientRepository
{
    public List<CorrectionCoefficient> Store { get; } = new();
    public List<long> Deleted { get; } = new();

    public IReadOnlyList<CorrectionCoefficient> GetAll() =>
        Store.OrderByDescending(c => c.EffectiveTime, StringComparer.Ordinal)
             .ThenBy(c => c.MethodId, StringComparer.Ordinal)
             .ThenBy(c => c.Element, StringComparer.Ordinal)
             .ThenByDescending(c => c.Version)
             .ToList();
    public void Delete(long coeffId) { Deleted.Add(coeffId); Store.RemoveAll(c => c.CoeffId == coeffId); }
}

/// <summary>Fake 操作日志仓储：预设列表 + Delete 调用记录。</summary>
internal sealed class FakeOperationLogRepository : ISctOperationLogRepository
{
    public List<SctOperationLog> Store { get; } = new();
    public List<long> Deleted { get; } = new();

    /// <summary>Insert 调用记录（供审计写入断言）。</summary>
    public List<SctOperationLog> Inserted { get; } = new();

    public IReadOnlyList<SctOperationLog> GetAll() =>
        Store.OrderByDescending(l => l.OperationTime, StringComparer.Ordinal).ToList();
    public IReadOnlyList<SctOperationLog> GetRecentBySampleId(string sampleId, int limit) =>
        Store.Where(l => l.SampleId == sampleId)
             .OrderByDescending(l => l.OperationTime, StringComparer.Ordinal)
             .Take(limit)
             .ToList();

    public IReadOnlyList<SctOperationLog> GetAllBySampleId(string sampleId) =>
        Store.Where(l => l.SampleId == sampleId)
             .OrderByDescending(l => l.OperationTime, StringComparer.Ordinal)
             .ToList();
    public void Insert(SctOperationLog log) { Inserted.Add(log); log.LogId = Store.Count + 1; Store.Add(log); }
    public void Delete(long logId) { Deleted.Add(logId); Store.RemoveAll(l => l.LogId == logId); }
}

/// <summary>Fake SCT 策略配置存储：内存字典模拟 JSON 文件往返（不落盘）。</summary>
internal sealed class FakeSctPolicyStore : ISctPolicyStore
{
    public SctPolicyOptions? LastSaved { get; private set; }

    public SctPolicyOptions Current { get; set; } = new();

    public SctPolicyOptions Load() => Current;

    public void Save(SctPolicyOptions options)
    {
        LastSaved = options;
        Current = options;
    }
}

/// <summary>样品档案 ViewModel 测试：数据加载 / 展示映射 / 类型筛选（开发计划 D4 先行项验收）。</summary>
public sealed class SamplesViewModelTests
{

    private static SctSample Make(string id, string type, string status = SampleStatus.Normal) => new()
    {
        SampleId = id,
                SampleType = type,
        AlloyType = "6xxx",
        RackPosition = "A01",
        InitialThickness = 12.0,
        CurrentThickness = 9.8,
        MinThickness = 8.0,
        UsageCount = 50,
        MaxUsageCount = 50,
        Status = status,
        LastHeightCheckTime = new DateTime(2026, 11, 7, 8, 0, 0),
    };

    private static SamplesViewModel CreateWith(params SctSample[] samples) =>
        CreateWith(new FakeDialogService(), samples);

    private static SamplesViewModel CreateWith(FakeDialogService dialogs, params SctSample[] samples)
    {
        var repo = new FakeSampleRepository();
        foreach (var s in samples)
        {
            repo.Store.Add(s);
        }
        return new SamplesViewModel(repo, new FakeProductionSampleRepository(), new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), dialogs, new FakeErrorCollector());
    }

    [Fact]
    public async Task Load_台账含各类型SCT样品且可按类型筛选()
    {
        // 生产样已独立建档（Production_Sample），SCT 台账仅承载 SettingUp/Control/TypeStd
        var vm = CreateWith(
            Make("SUS-001", SampleType.SettingUp),
            Make("CTL-002", SampleType.Control, SampleStatus.NeedMeasure),
            Make("TS-6061-01", SampleType.TypeStd),
            Make("P-20261110-07", SampleType.Production));

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal(4, vm.SctSamples.Count);                    // 仓储返回的行全部展示
        vm.SetFilterCommand.Execute(SampleType.Control);
        var filtered = vm.SctSamples.ToList();
        Assert.Single(filtered);
        Assert.Equal("CTL-002", filtered[0].SampleId);
        Assert.Equal("检查样", filtered[0].TypeDisplay);
    }

    [Fact]
    public async Task Load_展示映射正确()
    {
        var vm = CreateWith(
            Make("SUS-001", SampleType.SettingUp),
            Make("SUS-003", SampleType.SettingUp, SampleStatus.Disabled),
            Make("TS-6061-01", SampleType.TypeStd));

        await vm.LoadCommand.ExecuteAsync(null);
        var sus = vm.SctSamples.First(r => r.SampleId == "SUS-001");

        Assert.Equal("标准样", sus.TypeDisplay);
        Assert.Equal("9.8 / 12.0", sus.ThicknessText);
        Assert.Equal("50/50", sus.UsageText);
        Assert.Equal("2026-11-07 08:00:00", sus.LastHeightText);
        Assert.Equal("● 正常", sus.StatusText);

        var disabled = vm.SctSamples.First(r => r.SampleId == "SUS-003");
        Assert.Equal("控样", vm.SctSamples.First(r => r.SampleId == "TS-6061-01").TypeDisplay);
        Assert.Equal("✖ 过薄", disabled.StatusText);   // 档案状态列只展示三种：正常/需测高/过薄
    }

    [Fact]
    public async Task Load_直径展示映射_SCT与生产样及详情面板()
    {
        var sctRepo = new FakeSampleRepository();
        var sctWithDia = Make("SUS-DIA", SampleType.SettingUp);
        sctWithDia.Diameter = 50.25;
        var sctNoDia = Make("SUS-NODIA", SampleType.SettingUp);
        sctNoDia.Diameter = null;
        sctRepo.Store.Add(sctWithDia);
        sctRepo.Store.Add(sctNoDia);

        var prodRepo = new FakeProductionSampleRepository();
        prodRepo.Store.Add(new ProductionSample
        {
            SampleId = "PRD-DIA", AlloyType = "纯铝", AssociatedMethod = "GB/T 7999-A",
            Diameter = 45.0, Status = ProductionStatus.Pending, CreatedTime = DateTime.Today,
        });
        prodRepo.Store.Add(new ProductionSample
        {
            SampleId = "PRD-NODIA", AlloyType = "纯铝", AssociatedMethod = "GB/T 7999-A",
            Diameter = null, Status = ProductionStatus.Pending, CreatedTime = DateTime.Today,
        });

        var vm = new SamplesViewModel(
            sctRepo, prodRepo, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), new FakeDialogService(), new FakeErrorCollector());

        await vm.LoadCommand.ExecuteAsync(null);
        var sctRow1 = vm.SctSamples.Single(r => r.SampleId == "SUS-DIA");
        var sctRow2 = vm.SctSamples.Single(r => r.SampleId == "SUS-NODIA");
        Assert.Equal("50.25", sctRow1.DiameterText);
        Assert.Equal("—", sctRow2.DiameterText);
        vm.SelectedRow = sctRow1;
        Assert.Equal("50.25", vm.Detail!.DiameterText);

        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableProductionSample);
        var prodRow1 = vm.ProductionRows.Single(r => r.SampleId == "PRD-DIA");
        var prodRow2 = vm.ProductionRows.Single(r => r.SampleId == "PRD-NODIA");
        Assert.Equal("45.0", prodRow1.DiameterText);
        Assert.Equal("—", prodRow2.DiameterText);
        vm.SelectedRow = prodRow1;
        Assert.Equal("45.0", vm.Detail!.DiameterText);
    }

    [Fact]
    public async Task SetFilter_按类型过滤()
    {
        var vm = CreateWith(
            Make("SUS-001", SampleType.SettingUp),
            Make("CTL-002", SampleType.Control),
            Make("TS-6061-01", SampleType.TypeStd));
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SetFilterCommand.Execute("Control");
        var filtered = vm.SctSamples.ToList();
        Assert.Single(filtered);
        Assert.Equal("CTL-002", filtered[0].SampleId);

        vm.SetFilterCommand.Execute(SamplesViewModel.FilterAll);
        Assert.Equal(3, vm.SctSamples.Count);
    }

    [Fact]
    public async Task SetFilter_全部时清空搜索框并显示所有数据()    {
        var vm = CreateWith(
            Make("SUS-001", SampleType.SettingUp),
            Make("CTL-002", SampleType.Control),
            Make("TS-6061-01", SampleType.TypeStd));
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SearchText = "CTL";
        vm.SearchCommand.Execute(null);     // 搜索过滤后仅剩 1 条
        Assert.Single(vm.SctSamples);

        vm.SetFilterCommand.Execute(SamplesViewModel.FilterAll);

        Assert.Equal(string.Empty, vm.SearchText);      // 搜索框已清空
        Assert.False(vm.HasSearchText);                 // 水印恢复
        Assert.Equal(3, vm.SctSamples.Count);           // 表格显示所有数据
    }

    [Fact]
    public async Task SampleDataChanged_通知后台账即时重载()
    {
        var notifier = new SampleDataChangeNotifier();
        var samples = new FakeSampleRepository();
        samples.Store.Add(Make("SUS-001", SampleType.SettingUp));
        var vm = new SamplesViewModel(samples, new FakeProductionSampleRepository(), new FakeCertifiedValueRepository(),
            new FakeControlLimitRepository(), new FakeCoefficientRepository(), new FakeOperationLogRepository(),
            new FakeSctStrategyEngine(), new FakeSampleRegistrationService(), new FakeUiDispatcher(), new FakeDialogService(), new FakeErrorCollector(), notifier);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal("9.8 / 12.0", vm.SctSamples.Single(r => r.SampleId == "SUS-001").ThicknessText);

        // 模拟 SCT 管理页维护操作/任务回喂直接改库后发布通知（不经本页导航）
        samples.Store.Single(s => s.SampleId == "SUS-001").CurrentThickness = 7.7;
        notifier.NotifySampleDataChanged();

        // 通知触发的重载在后台线程执行，轮询等待其落回 UI（与真实异步刷新语义一致）
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && !vm.SctSamples.Any(r => r.ThicknessText.StartsWith("7.7")))
        {
            await Task.Delay(10);
        }

        Assert.Equal("7.7 / 12.0", vm.SctSamples.Single(r => r.SampleId == "SUS-001").ThicknessText);
    }

    [Fact]
    public async Task Load_空库时台账为空()
    {
        var vm = CreateWith();
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Empty(vm.SctSamples);
    }

    [Fact]
    public async Task Load_重复调用幂等()
    {
        var vm = CreateWith(Make("SUS-001", SampleType.SettingUp));
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Single(vm.SctSamples);
    }

    [Fact]
    public async Task Delete_弹窗确认后级联删除并从集合移除()
    {
        var dialogs = new FakeDialogService();
        var vm = CreateWith(dialogs,
            Make("SUS-001", SampleType.SettingUp),
            Make("TS-6061-01", SampleType.TypeStd));
        await vm.LoadCommand.ExecuteAsync(null);

        var row = vm.SctSamples.First(r => r.SampleId == "SUS-001");
        await vm.DeleteCommand.ExecuteAsync(row);

        Assert.Single(dialogs.Messages);                    // 弹窗确认已弹出且携带样品上下文
        Assert.Contains("SUS-001", dialogs.Messages[0]);
        Assert.Single(vm.SctSamples);                       // 被删行已移除
        Assert.DoesNotContain(vm.SctSamples, r => r.SampleId == "SUS-001");
        Assert.Null(vm.DeleteError);
    }

    [Fact]
    public async Task Delete_弹窗取消则不删除()
    {
        var dialogs = new FakeDialogService { Result = false };
        var vm = CreateWith(dialogs, Make("SUS-001", SampleType.SettingUp));
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.DeleteCommand.ExecuteAsync(vm.SctSamples[0]);

        Assert.Single(vm.SctSamples);                       // 行数据保持原样
        Assert.Null(vm.DeleteError);
    }

    [Fact]
    public async Task Delete_多行样品可逐行删除()
    {
        var dialogs = new FakeDialogService();
        var vm = CreateWith(dialogs, Make("SUS-001", SampleType.SettingUp), Make("TS-6061-01", SampleType.TypeStd));
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.DeleteCommand.ExecuteAsync(vm.SctSamples[0]);

        Assert.Single(vm.SctSamples);                       // 删除后剩余一行
        Assert.Null(vm.DeleteError);
    }

    [Fact]
    public async Task Delete_空参数不抛异常()
    {
        var vm = CreateWith(Make("SUS-001", SampleType.SettingUp));
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Single(vm.SctSamples);                       // 状态不变
    }

    [Fact]
    public async Task Locate_跨表跳转生产样_命中且不误弹未找到数据()
    {
        // 回归：跳转触发切表加载，旧逻辑在加载完成前就执行搜索（空数据+keepPageWhenEmpty）误弹"未找到数据"
        var dialogs = new FakeDialogService();
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-112646", AlloyType = "4000", Status = ProductionStatus.Completed, CreatedTime = DateTime.Today });
        var vm = new SamplesViewModel(new FakeSampleRepository(), production, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), dialogs, new FakeErrorCollector());
        await vm.LoadCommand.ExecuteAsync(null);   // 默认落在样品台账表（非目标表）

        await vm.LocateSampleAsync("PRD-112646", DateTime.Today);

        Assert.DoesNotContain(dialogs.Messages, m => m.Contains("未找到数据"));   // 不再误弹
        Assert.Equal(SamplesViewModel.TableProductionSample, vm.ActiveTable);     // 已切到生产样档案表
        Assert.Equal("PRD-112646", vm.SearchText);                                // 编号作为关键词
        var row = Assert.Single(vm.ProductionRows);                               // 命中目标行
        Assert.Equal("PRD-112646", row.SampleId);
        Assert.Equal("PRD-112646", ((ProductionRowItem)vm.SelectedRow!).SampleId); // 详情面板自动选中
    }

    [Fact]
    public async Task Locate_同表跳转SCT样_命中且不误弹未找到数据()
    {
        var dialogs = new FakeDialogService();
        var vm = CreateWith(dialogs,
            Make("SUS-001", SampleType.SettingUp),
            Make("TS-6061-01", SampleType.TypeStd));
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.LocateSampleAsync("TS-6061-01", DateTime.Today);

        Assert.DoesNotContain(dialogs.Messages, m => m.Contains("未找到数据"));
        Assert.Equal(SamplesViewModel.TableSample, vm.ActiveTable);
        Assert.Single(vm.SctSamples);
        Assert.Equal("TS-6061-01", ((SampleRowItem)vm.SelectedRow!).SampleId);
    }

    [Fact]
    public async Task Delete_删除成功后清空搜索词并显示全量样品()
    {
        var dialogs = new FakeDialogService();
        var vm = CreateWith(dialogs,
            MakeNamed("SUS-001", "标准样 1", SampleType.SettingUp),
            MakeNamed("CTL-002", "检查样 2", SampleType.Control));
        await vm.LoadCommand.ExecuteAsync(null);

        // 搜索定位被删样（视图收缩为 1 行）→ 详情面板删除
        vm.SearchText = "CTL";
        vm.SearchCommand.Execute(null);
        var row = vm.SctSamples.Single(r => r.SampleId == "CTL-002");
        await vm.DeleteCommand.ExecuteAsync(row);

        Assert.Equal(string.Empty, vm.SearchText);          // 删除成功后搜索框已清空
        Assert.False(vm.HasSearchText);
        Assert.Single(vm.SctSamples);                       // 全量数据恢复（仅剩未删的 SUS-001）
        Assert.Equal("SUS-001", vm.SctSamples[0].SampleId);
    }

    [Fact]
    public async Task Delete_生产样删除成功后清空搜索词并显示全量样品()
    {
        var dialogs = new FakeDialogService();
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-G001", AlloyType = "1xxx", Status = ProductionStatus.Completed, CreatedTime = DateTime.Today });
        production.Store.Add(new ProductionSample { SampleId = "PRD-G002", AlloyType = "6xxx", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });
        // 生产样档案依赖生产样仓储，直接组装构造（CreateWith 不含该参数）
        var repo = new FakeSampleRepository();
        var vm2 = new SamplesViewModel(repo, production, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), dialogs, new FakeErrorCollector());
        await vm2.SetTableCommand.ExecuteAsync(SamplesViewModel.TableProductionSample);
        await vm2.LoadCommand.ExecuteAsync(null);
        Assert.Equal(2, vm2.ProductionRows.Count);

        // 搜索定位被删生产样 → 详情面板删除
        vm2.SearchText = "G002";
        vm2.SearchCommand.Execute(null);
        Assert.Single(vm2.ProductionRows);
        await vm2.DeleteCommand.ExecuteAsync(vm2.ProductionRows[0]);

        Assert.Equal(string.Empty, vm2.SearchText);         // 删除成功后搜索框已清空
        Assert.Single(vm2.ProductionRows);                  // 全量恢复：仅剩 PRD-G001
        Assert.Equal("PRD-G001", vm2.ProductionRows[0].SampleId);
    }

    // ==================== 查询（关键词模糊匹配编号/名称） ====================

    private static SctSample MakeNamed(string id, string name, string type) => new()
    {
        SampleId = id, SampleType = type,
        InitialThickness = 12.0, CurrentThickness = 11.0, MinThickness = 8.0,
        UsageCount = 1, MaxUsageCount = 50, Status = SampleStatus.Normal,
    };

    [Fact]
    public async Task Search_按编号命中()
    {
        var vm = CreateWith(
            MakeNamed("SUS-001", "标准样 1", SampleType.SettingUp),
            MakeNamed("CTL-002", "检查样 2", SampleType.Control));
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SearchText = "CTL";
        vm.SearchCommand.Execute(null);

        Assert.Single(vm.SctSamples);
        Assert.Equal("CTL-002", vm.SctSamples[0].SampleId);
        Assert.Equal(1, vm.TotalCount);
    }

    [Fact]
    public async Task Search_按编号片段命中()
    {
        var vm = CreateWith(
            MakeNamed("TS-A-01", "TypeStd", SampleType.TypeStd),
            MakeNamed("TS-B-01", "TypeStd", SampleType.TypeStd));
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SearchText = "A-01";   // 编号片段模糊匹配
        vm.SearchCommand.Execute(null);

        Assert.Single(vm.SctSamples);
        Assert.Equal("TS-A-01", vm.SctSamples[0].SampleId);
    }

    [Fact]
    public async Task Search_类型筛选与关键词组合过滤()
    {
        var vm = CreateWith(
            MakeNamed("SUS-001", "标准样 1", SampleType.SettingUp),
            MakeNamed("SUS-002", "标准样 2", SampleType.SettingUp),
            MakeNamed("CTL-001", "检查样 1", SampleType.Control));
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SetFilterCommand.Execute(SampleType.SettingUp);
        vm.SearchText = "1";
        vm.SearchCommand.Execute(null);

        Assert.Single(vm.SctSamples);                       // 标准样 ∩ "1" → 仅 SUS-001
        Assert.Equal("SUS-001", vm.SctSamples[0].SampleId);
    }

    [Fact]
    public async Task Search_无命中_保留原数据并弹窗提示()
    {
        var dialogs = new FakeDialogService();
        var vm = CreateWith(dialogs, MakeNamed("SUS-001", "标准样 1", SampleType.SettingUp));
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SearchText = "ZZZ";
        vm.SearchCommand.Execute(null);

        Assert.Single(vm.SctSamples);                       // 无命中保留当前数据页（不清空）
        Assert.Equal(1, vm.TotalCount);
        Assert.Single(dialogs.Messages);                    // 弹窗提示未找到数据
        Assert.Contains("未找到数据", dialogs.Messages[0]);
    }

    // ==================== 分页（每页 15 条，行高统一完整展示） ====================

    private static List<SctSample> MakeMany(int count) =>
        Enumerable.Range(1, count)
            .Select(i => MakeNamed($"S-{i:000}", $"样品 {i:000}", SampleType.SettingUp))
            .ToList();

    [Fact]
    public async Task Paging_总数与页数正确且只显示当前页()
    {
        var vm = CreateWith(MakeMany(45).ToArray());
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal(45, vm.TotalCount);
        Assert.Equal(3, vm.TotalPages);
        Assert.Equal(SamplesViewModel.PageSize, vm.SctSamples.Count);   // 第 1 页满 15 条
        Assert.Equal("S-001", vm.SctSamples[0].SampleId);
        Assert.False(vm.HasPrevPage);
        Assert.True(vm.HasNextPage);
    }

    [Fact]
    public async Task Paging_翻页与边界禁用()
    {
        var vm = CreateWith(MakeMany(45).ToArray());
        await vm.LoadCommand.ExecuteAsync(null);

        vm.NextPageCommand.Execute(null);
        Assert.Equal(2, vm.CurrentPage);
        Assert.Equal("S-016", vm.SctSamples[0].SampleId);   // 每页 15 条，第 2 页从 S-016 起
        Assert.True(vm.HasPrevPage && vm.HasNextPage);

        vm.NextPageCommand.Execute(null);
        Assert.Equal(3, vm.CurrentPage);
        Assert.Equal(15, vm.SctSamples.Count);              // 末页 45 - 30 = 15 条（满页）
        Assert.False(vm.HasNextPage);
        Assert.False(vm.NextPageCommand.CanExecute(null));  // 末页"下一页"禁用

        vm.PrevPageCommand.Execute(null);
        Assert.Equal(2, vm.CurrentPage);

        vm.PrevPageCommand.Execute(null);
        vm.PrevPageCommand.Execute(null);                   // 已在第 1 页，再点不再前翻（CanExecute=false）
        Assert.Equal(1, vm.CurrentPage);
    }

    [Fact]
    public async Task Paging_搜索后回到第1页且页数收敛()
    {
        var vm = CreateWith(MakeMany(45).ToArray());
        await vm.LoadCommand.ExecuteAsync(null);
        vm.NextPageCommand.Execute(null);
        vm.NextPageCommand.Execute(null);
        Assert.Equal(3, vm.CurrentPage);

        // 搜索命中 7 条（S-004、S-040~045）→ 回到第 1 页，总页数变 1
        vm.SearchText = "04";
        vm.SearchCommand.Execute(null);
        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal(7, vm.TotalCount);
        Assert.Equal(1, vm.TotalPages);
    }

    [Fact]
    public async Task Paging_删除末页最后一条后页码回退()
    {
        var dialogs = new FakeDialogService();
        var many = MakeMany(21);
        var vm = CreateWith(dialogs, many.ToArray());
        await vm.LoadCommand.ExecuteAsync(null);

        vm.NextPageCommand.Execute(null);
        Assert.Equal(6, vm.SctSamples.Count);               // 第 2 页（末页）45→21 条，剩 21 - 15 = 6 条
        await vm.DeleteCommand.ExecuteAsync(vm.SctSamples[0]);

        Assert.Equal(2, vm.CurrentPage);                    // 删除后 20 条共 2 页 → 保持末页（第 2 页，5 条）
        Assert.Equal(5, vm.SctSamples.Count);
        Assert.Equal(20, vm.TotalCount);
    }

    [Fact]
    public async Task Paging_页码跳转_合法页码直达并清空输入()
    {
        var vm = CreateWith(MakeMany(45).ToArray());
        await vm.LoadCommand.ExecuteAsync(null);

        vm.PageJumpInput = "3";
        vm.JumpToPageCommand.Execute(null);
        Assert.Equal(3, vm.CurrentPage);
        Assert.Equal("S-031", vm.SctSamples[0].SampleId);   // 第 3 页从 S-031 起
        Assert.Equal(string.Empty, vm.PageJumpInput);       // 跳转后清空输入框
    }

    [Fact]
    public async Task Paging_页码跳转_非法输入忽略()
    {
        var vm = CreateWith(MakeMany(45).ToArray());
        await vm.LoadCommand.ExecuteAsync(null);

        vm.PageJumpInput = "abc";
        vm.JumpToPageCommand.Execute(null);
        Assert.Equal(1, vm.CurrentPage);                    // 非法输入不跳转
        Assert.Equal("abc", vm.PageJumpInput);              // 输入保留便于修正
    }

    [Fact]
    public async Task Paging_页码跳转_越界收敛到末页()
    {
        var vm = CreateWith(MakeMany(45).ToArray());
        await vm.LoadCommand.ExecuteAsync(null);

        vm.PageJumpInput = "999";
        vm.JumpToPageCommand.Execute(null);
        Assert.Equal(3, vm.TotalPages);
        Assert.Equal(3, vm.CurrentPage);                    // 越界收敛到末页
        Assert.Equal(15, vm.SctSamples.Count);
    }

    [Fact]
    public async Task Search_无命中_保留当前数据页并弹窗提示()
    {
        var dialogs = new FakeDialogService();
        var vm = CreateWith(dialogs, MakeMany(45).ToArray());
        await vm.LoadCommand.ExecuteAsync(null);
        vm.NextPageCommand.Execute(null);
        Assert.Equal(2, vm.CurrentPage);
        var before = vm.SctSamples.Select(r => r.SampleId).ToList();

        vm.SearchText = "不存在的关键词XYZ";
        vm.SearchCommand.Execute(null);

        Assert.Equal(2, vm.CurrentPage);                    // 保留原数据页
        Assert.Equal(before, vm.SctSamples.Select(r => r.SampleId).ToList());   // 数据未清空
        Assert.Equal(45, vm.TotalCount);                    // 分页状态未变
        Assert.Equal(3, vm.TotalPages);
        Assert.Single(dialogs.Messages);                    // 弹窗提示一次
        Assert.Contains("未找到数据", dialogs.Messages[0]);
    }

    [Fact]
    public async Task Search_有命中_回到第1页且不弹窗()
    {
        var dialogs = new FakeDialogService();
        var vm = CreateWith(dialogs, MakeMany(45).ToArray());
        await vm.LoadCommand.ExecuteAsync(null);
        vm.NextPageCommand.Execute(null);

        vm.SearchText = "04";
        vm.SearchCommand.Execute(null);

        Assert.Equal(1, vm.CurrentPage);                    // 正常回第 1 页
        Assert.Equal(7, vm.TotalCount);
        Assert.Empty(dialogs.Messages);                     // 命中不弹窗
    }

    [Fact]
    public async Task Search_关键词为空_正常全量刷新()
    {
        var dialogs = new FakeDialogService();
        var vm = CreateWith(dialogs, MakeMany(45).ToArray());
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SearchText = string.Empty;
        vm.SearchCommand.Execute(null);

        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal(45, vm.TotalCount);
        Assert.Equal(15, vm.SctSamples.Count);
        Assert.Empty(dialogs.Messages);
    }

    [Fact]
    public async Task 标准详情_生产样纯铝牌号_弹窗含标准号与限值行()
    {
        var dialogs = new FakeDialogService();
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-STD1", AlloyType = "纯铝-Al99.70", Status = ProductionStatus.Completed, CreatedTime = DateTime.Today });
        var vm = new SamplesViewModel(new FakeSampleRepository(), production, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), dialogs, new FakeErrorCollector());
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.LocateSampleAsync("PRD-STD1", DateTime.Today);   // 跳转定位选中行 → 详情面板就绪

        vm.ShowStandardDetailCommand.Execute(null);

        var detail = Assert.Single(dialogs.StandardDetails);
        Assert.Equal("标准详情：纯铝-Al99.70（GB/T 1196-2023）", detail.Title);
        Assert.Null(detail.NotEnteredHint);
        Assert.Contains(detail.Rows, r => r.Item == "Si" && r.Limit == "<=0.10%");
    }

    [Fact]
    public async Task 标准详情_变形铝牌号_弹窗带未录入提示()
    {
        var dialogs = new FakeDialogService();
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-STD2", AlloyType = "变形铝-1060", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });
        var vm = new SamplesViewModel(new FakeSampleRepository(), production, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), dialogs, new FakeErrorCollector());
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.LocateSampleAsync("PRD-STD2", DateTime.Today);

        vm.ShowStandardDetailCommand.Execute(null);

        var detail = Assert.Single(dialogs.StandardDetails);
        Assert.Contains("GB/T 3190", detail.Title);
        Assert.Equal("该牌号标准限值未录入，判级暂跳过", detail.NotEnteredHint);
        Assert.Empty(detail.Rows);
    }

    [Fact]
    public async Task 标准详情_历史遗留类别_就地提示未找到()
    {
        var dialogs = new FakeDialogService();
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-STD3", AlloyType = "4000", Status = ProductionStatus.Completed, CreatedTime = DateTime.Today });
        var vm = new SamplesViewModel(new FakeSampleRepository(), production, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), dialogs, new FakeErrorCollector());
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.LocateSampleAsync("PRD-STD3", DateTime.Today);

        vm.ShowStandardDetailCommand.Execute(null);

        Assert.Empty(dialogs.StandardDetails);
        Assert.Contains(dialogs.Messages, m => m.StartsWith("标准详情|") && m.Contains("未找到"));
    }

    [Fact]
    public async Task 状态筛选_待分析排除分析失败样_三分支互斥()
    {
        // 分析失败=Pending+FailureReason（两值状态机的失败回退视图）：待分析筛选须排除，与分析失败/已完成互斥
        var dialogs = new FakeDialogService();
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-P1", AlloyType = "纯铝-Al99.70", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });
        production.Store.Add(new ProductionSample { SampleId = "PRD-P2", AlloyType = "纯铝-Al99.70", Status = ProductionStatus.Pending, FailureReason = "激发失败，待重新分析", CreatedTime = DateTime.Today });
        production.Store.Add(new ProductionSample { SampleId = "PRD-C1", AlloyType = "纯铝-Al99.70", Status = ProductionStatus.Completed, CreatedTime = DateTime.Today });
        var vm = new SamplesViewModel(new FakeSampleRepository(), production, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), dialogs, new FakeErrorCollector());
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableProductionSample);

        vm.ProductionStatusFilter = vm.ProductionStatusOptions.Single(o => o.Key == "Pending");
        Assert.Equal("PRD-P1", Assert.Single(vm.ProductionRows).SampleId);   // 失败回退样被排除

        vm.ProductionStatusFilter = vm.ProductionStatusOptions.Single(o => o.Key == "Failed");
        Assert.Equal("PRD-P2", Assert.Single(vm.ProductionRows).SampleId);

        vm.ProductionStatusFilter = vm.ProductionStatusOptions.Single(o => o.Key == "Completed");
        Assert.Equal("PRD-C1", Assert.Single(vm.ProductionRows).SampleId);
    }

    [Fact]
    public async Task 一级分类筛选_按AlloyType类别前缀过滤_历史格式仅全部可见()
    {
        var dialogs = new FakeDialogService();
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-R1", AlloyType = "纯铝-Al99.70", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });
        production.Store.Add(new ProductionSample { SampleId = "PRD-R2", AlloyType = "铸造铝-ZL101-S", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });
        production.Store.Add(new ProductionSample { SampleId = "PRD-R3", AlloyType = "变形铝-1060", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });
        production.Store.Add(new ProductionSample { SampleId = "PRD-R4", AlloyType = "4000", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });
        var vm = new SamplesViewModel(new FakeSampleRepository(), production, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), dialogs, new FakeErrorCollector());
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableProductionSample);

        Assert.Equal(4, vm.ProductionRows.Count);   // 默认全部

        vm.SetProductionGradeFilterCommand.Execute("纯铝");
        Assert.Equal("PRD-R1", Assert.Single(vm.ProductionRows).SampleId);

        vm.SetProductionGradeFilterCommand.Execute("铸造铝");
        Assert.Equal("PRD-R2", Assert.Single(vm.ProductionRows).SampleId);

        vm.SetProductionGradeFilterCommand.Execute("变形铝");
        Assert.Equal("PRD-R3", Assert.Single(vm.ProductionRows).SampleId);

        vm.SetProductionGradeFilterCommand.Execute(SamplesViewModel.ProductionGradeAll);
        Assert.Equal(4, vm.ProductionRows.Count);   // 历史格式仅在全部可见
    }

    [Fact]
    public async Task 分析结果表_元素单元格实测限值与超限红标()
    {
        var dialogs = new FakeDialogService();
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-EL1", AlloyType = "纯铝-Al99.70", Status = ProductionStatus.Completed, CreatedTime = DateTime.Today });
        production.InsertResult(new AnalysisResult
        {
            SampleId = "PRD-EL1",
            CorrectedElements = new() { ["Si"] = 0.05, ["Fe"] = 0.30, ["Cu"] = 0.007 },
            IsPass = true,
            ResultStatus = AnalysisResultStatus.Success,
            OperationTime = DateTime.Today,
        });
        var vm = new SamplesViewModel(new FakeSampleRepository(), production, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), dialogs, new FakeErrorCollector());
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableAnalysisResult);

        var row = Assert.Single(vm.AnalysisResultRows);
        Assert.Equal("0.05/<=0.10%", row.SiCell);   // 文本 = 浓度/限值（按表列位数）
        Assert.False(row.SiExceeded);
        Assert.Equal("0.30/<=0.20%", row.FeCell);
        Assert.True(row.FeExceeded);                 // 超 GB/T 1196 上限 → 红标
        Assert.Equal("0.007/<=0.007%", row.CuCell);  // 修约比较（0.007 不大于 0.007）
        Assert.False(row.CuExceeded);
        Assert.Equal("—", row.MgCell);               // 浓度缺失 → "—"
        Assert.False(row.MgExceeded);
    }

    [Fact]
    public async Task 生产样详情页_按次分析卡片含完整10元素浓度限值与超标摘要_无结果空态()
    {
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-D1", AlloyType = "铸造铝-ZL101-S", Status = ProductionStatus.Completed, CreatedTime = DateTime.Today });
        production.Store.Add(new ProductionSample { SampleId = "PRD-D2", AlloyType = "纯铝-Al99.70", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });
        production.InsertResult(new AnalysisResult
        {
            SampleId = "PRD-D1",
            CorrectedElements = new() { ["Al"] = 90.68, ["Si"] = 8.12, ["Fe"] = 0.66, ["Mg"] = 0.34 },
            CoeffVersion = 3,
            ArchivePosition = "AR-01",
            IsPass = false,
            ResultStatus = AnalysisResultStatus.Success,
            OperationTime = DateTime.Today.AddHours(10),
        });

        var vm = new SamplesViewModel(new FakeSampleRepository(), production, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), new FakeDialogService(), new FakeErrorCollector());
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableProductionSample);

        // 选中 PRD-D1 等待详情子表异步回填
        vm.SelectedRow = vm.ProductionRows.Single(r => r.SampleId == "PRD-D1");
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (vm.DetailResults.Count == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(vm.HasDetailResults);
        Assert.Equal("共 1 条", vm.DetailResultsCountText);
        var card = Assert.Single(vm.DetailResults);
        Assert.False(card.IsPass);
        Assert.Equal("✖ 不合格", card.PassText);
        Assert.Equal("超标：Si、Fe", card.ExceededSummaryText);
        Assert.Equal("系数 v3 · AR-01", card.MetaText);
        Assert.Equal(10, card.ElementRows.Count);
        Assert.Equal("Al", card.ElementRows[0].Element);

        var si = card.ElementRows.Single(e => e.Element == "Si");
        Assert.Equal("8.12", si.ConcentrationText);
        Assert.Equal("6.50~7.50%", si.LimitText);
        Assert.True(si.IsExceeded);

        var mg = card.ElementRows.Single(e => e.Element == "Mg");
        Assert.Equal("0.34", mg.ConcentrationText);
        Assert.False(mg.IsExceeded);

        var ga = card.ElementRows.Single(e => e.Element == "Ga");
        Assert.Equal("—", ga.ConcentrationText);
        Assert.False(ga.IsExceeded);

        // 切换到无分析结果的待分析样 PRD-D2：HasDetailResults 为 false（展示空态提示）
        vm.SelectedRow = vm.ProductionRows.Single(r => r.SampleId == "PRD-D2");
        deadline = DateTime.UtcNow.AddSeconds(2);
        while (vm.DetailResults.Count > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
        Assert.False(vm.HasDetailResults);
    }

    [Fact]
    public async Task 纯铝裸牌号_一级分类筛选可见且分析结果表保留浓度值并展示定级牌号()
    {
        var production = new FakeProductionSampleRepository();
        production.Store.Add(new ProductionSample { SampleId = "PRD-RAW-PENDING", AlloyType = "纯铝", Status = ProductionStatus.Pending, CreatedTime = DateTime.Today });
        production.Store.Add(new ProductionSample { SampleId = "PRD-RAW-GRADED", AlloyType = "纯铝-Al99.70", Status = ProductionStatus.Completed, CreatedTime = DateTime.Today });
        production.InsertResult(new AnalysisResult
        {
            SampleId = "PRD-RAW-PENDING",
            CorrectedElements = new() { ["Si"] = 0.08, ["Fe"] = 0.14 },
            IsPass = true, ResultStatus = AnalysisResultStatus.Success, OperationTime = DateTime.Today,
        });
        production.InsertResult(new AnalysisResult
        {
            SampleId = "PRD-RAW-GRADED",
            CorrectedElements = new() { ["Al"] = 99.75, ["Si"] = 0.08, ["Fe"] = 0.12 },
            GradedAlloy = "纯铝-Al99.70",
            IsPass = true, ResultStatus = AnalysisResultStatus.Success, OperationTime = DateTime.Today,
        });

        var vm = new SamplesViewModel(new FakeSampleRepository(), production, new FakeCertifiedValueRepository(), new FakeControlLimitRepository(),
            new FakeCoefficientRepository(), new FakeOperationLogRepository(), new FakeSctStrategyEngine(),
            new FakeSampleRegistrationService(), new FakeUiDispatcher(), new FakeDialogService(), new FakeErrorCollector());
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableProductionSample);

        // 一级分类筛选「纯铝」须同时命中裸 "纯铝" 与已定级 "纯铝-Al99.70"
        vm.SetProductionGradeFilterCommand.Execute("纯铝");
        Assert.Equal(2, vm.ProductionRows.Count);

        // 分析结果表：待定级原铝保留浓度值（非 "—"），已定级原铝展示定级牌号
        await vm.SetTableCommand.ExecuteAsync(SamplesViewModel.TableAnalysisResult);
        var pendingRow = vm.AnalysisResultRows.Single(r => r.SampleId == "PRD-RAW-PENDING");
        Assert.Equal("0.08", pendingRow.SiCell);
        var gradedRow = vm.AnalysisResultRows.Single(r => r.SampleId == "PRD-RAW-GRADED");
        Assert.Equal("✓ 合格（Al99.70）", gradedRow.PassText);
    }
}
