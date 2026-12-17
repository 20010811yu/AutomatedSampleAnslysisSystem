using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.Data.Repositories;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.SctStrategy;

namespace SpectroscopicAnalysis.Host.SampleManager;

/// <summary>
/// 样品注册服务实现（校验/查重规则见 docs/开发规范.md L118 合金约束；生产日志与样品档案两处注册入口共用）；
/// I/O 在后台线程执行（Task.Run），失败经统一错误链上报（错误码 5003/5004）。
/// </summary>
public sealed class SampleRegistrationService : ISampleRegistrationService
{
    /// <summary>兼任孪生档案编号后缀（检查样 HC-01 → 孪生 HC-01-T）。</summary>
    private const string TwinIdSuffix = "-T";

    /// <summary>生产样自动编号前缀（SP-YYYYMMDD-NNN，按日递增）。</summary>
    private static string ProductionIdPrefix => $"SP-{DateTime.Now:yyyyMMdd}-";

    private readonly ISctSampleRepository _samples;
    private readonly IProductionSampleRepository _production;
    private readonly ISctCertifiedValueRepository _certifiedValues;
    private readonly ISctStrategyEngine _engine;
    private readonly IErrorCollector _errors;
    private readonly LoggingAlarm.ISystemLogCollector _systemLog;

    public SampleRegistrationService(
        ISctSampleRepository samples,
        IProductionSampleRepository production,
        ISctCertifiedValueRepository certifiedValues,
        ISctStrategyEngine engine,
        IErrorCollector errors,
        LoggingAlarm.ISystemLogCollector systemLog)
    {
        _samples = samples;
        _production = production;
        _certifiedValues = certifiedValues;
        _engine = engine;
        _errors = errors;
        _systemLog = systemLog;
    }

    /// <inheritdoc />
    public async Task<string?> RegisterAsync(SampleRegisterForm form)
    {
        // 表单校验（同步纯逻辑，无需后台线程）：填写有误/未填写属用户输入问题，
        // 仅弹窗内红字提示（RegisterError），不进错误链（不写日志与报警面板）
        var error = ValidateForm(form, out var certifiedValues);
        if (error is not null)
        {
            return error;
        }

        var type = form.SampleType;
        var sample = type == SampleType.Production ? null : BuildSample(form);
        var productionSamples = new List<ProductionSample>();
        // 检查样兼任控样：同批构造 TypeStd 孪生档案（编号 -T 后缀、同架位、同牌号、互指 PairSampleId）
        SctSample? twinSample = null;
        if (sample is not null && type == SampleType.Control && form.RegisterAsTypeStdTwin)
        {
            var twinId = sample.SampleId + TwinIdSuffix;
            twinSample = new SctSample
            {
                SampleId = twinId,
                SampleType = SampleType.TypeStd,
                AlloyType = sample.AlloyType,
                RackPosition = sample.RackPosition,
                InitialThickness = sample.InitialThickness,
                CurrentThickness = sample.CurrentThickness,
                MinThickness = sample.MinThickness,
                Diameter = sample.Diameter,
                UsageCount = 0,
                MaxUsageCount = sample.MaxUsageCount,
                // 孪生随主样：未填初始厚度同样置需测高（首次使用前强制测高）
                Status = sample.Status,
                IsActive = sample.IsActive,
                CreatedTime = DateTime.Now,
                PairSampleId = sample.SampleId,
            };
            sample.PairSampleId = twinId;
        }

        // 重复校验（按类型查各自表：生产样查 Production_Sample，其余查 SCT_Sample 编号/架位）
        var dupError = await Task.Run(() =>
        {
            var errors = new List<string>();
            if (type == SampleType.Production)
            {
                // 生产样编号自动生成：SP-YYYYMMDD-NNN 按日递增（读库取当日最大序号 +1 起连续编号，天然不重复）；
                // 数量 N 一次构造 N 个；不再绑定架位（RackPosition 留空），无编号/架位查重
                var prefix = ProductionIdPrefix;
                var maxSeq = _production.GetAll()
                    .Where(p => p.SampleId.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(p => int.TryParse(p.SampleId!.Substring(prefix.Length), out var n) ? n : 0)
                    .DefaultIfEmpty(0).Max();
                var quantity = int.Parse(form.Quantity);
                for (var i = 1; i <= quantity; i++)
                {
                    productionSamples.Add(BuildProductionSample(form, $"{prefix}{maxSeq + i:000}"));
                }
            }
            else if (sample is not null)
            {
                if (_samples.GetById(sample.SampleId) is not null)
                {
                    errors.Add($"样品编号已存在：{sample.SampleId}");
                }
                // 兼任孪生编号查重（-T 后缀）
                if (twinSample is not null && _samples.GetById(twinSample.SampleId) is not null)
                {
                    errors.Add($"样品编号已存在：{twinSample.SampleId}");
                }
                var occupant = _samples.GetAll().FirstOrDefault(s =>
                    string.Equals(s.RackPosition?.Trim(), sample.RackPosition, StringComparison.Ordinal));
                if (occupant is not null)
                {
                    errors.Add($"货架位置已占用：{sample.RackPosition}（现有样品 {occupant.SampleId}）");
                }
            }
            return errors.Count > 0 ? string.Join("\n", errors) : null;
        });
        if (dupError is not null)
        {
            // 编号/架位重复同属填写类错误：仅 UI 提示，不进错误链
            return dupError;
        }

        try
        {
            if (productionSamples.Count > 0)
            {
                await Task.Run(() =>
                {
                    foreach (var productionSample in productionSamples)
                    {
                        _production.Insert(productionSample);
                    }
                });
            }
            else
            {
                await Task.Run(() =>
                {
                    _samples.Insert(sample!);
                    if (twinSample is not null)
                    {
                        _samples.Insert(twinSample);   // 兼任孪生同批入库（逐行事务，失败时上方统一进错误链）
                    }
                    // 检查样/控样认证标准值写入本体（兼任孪生共享主样一份，不重复写库）
                    if (certifiedValues.Count > 0)
                    {
                        _certifiedValues.ReplaceBySampleId(sample!.SampleId, certifiedValues);
                    }
                });
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            // 生产样编号为自动生成，错误留痕取本批首个编号；其余类型取表单编号
            _errors.Collect(ErrorCodes.SampleInsertFailed, "样品入库写库失败",
                productionSamples.Count > 0 ? productionSamples[0].SampleId : form.SampleId.Trim(), ex);
            return $"入库失败：{ex.Message}";
        }

        // 注册完成自动加入任务队列：任务类型按样品类型映射（引擎同目标同类型自动去重）。
        // 未填初始厚度的样（NeedMeasure）先入测高任务确认厚度，测高合格后由编排器按样品类型补入分析任务
        string taskType;
        string reason;
        if (sample is not null && sample.Status == SampleStatus.NeedMeasure)
        {
            taskType = SctTaskType.HeightMeasure;
            reason = SctTaskType.ReasonRegistrationMeasure;
        }
        else
        {
            taskType = productionSamples.Count > 0
                ? SctTaskType.Production
                : type switch
                {
                    SampleType.SettingUp => SctTaskType.Standardize,
                    SampleType.Control => SctTaskType.ControlCheck,
                    SampleType.TypeStd => SctTaskType.TypeStandardize,
                    _ => SctTaskType.Production,
                };
            reason = "样品注册自动入队";
        }
        // 生产样编号为自动生成：逐个入队；日志一条记录（数量 >1 时含编号范围）。其余类型取表单编号
        if (productionSamples.Count > 0)
        {
            foreach (var productionSample in productionSamples)
            {
                _engine.SubmitTask(taskType, productionSample.SampleId, reason);
            }
            var firstId = productionSamples[0].SampleId;
            var summary = productionSamples.Count == 1
                ? firstId
                : $"{firstId}~{productionSamples[^1].SampleId}（共 {productionSamples.Count} 个）";
            _systemLog.Log("UI操作", $"样品注册：{summary}（{form.SampleType}）");
            return null;
        }
        var registeredId = form.SampleId.Trim();
        _engine.SubmitTask(taskType, registeredId, reason);
        _systemLog.Log("UI操作", twinSample is null
            ? $"样品注册：{registeredId}（{form.SampleType}）"
            : $"样品注册：{registeredId}（{form.SampleType}，兼任控样，孪生档案 {twinSample.SampleId}）");
        return null;
    }

    /// <summary>表单校验（按注册类型条件化）；返回错误消息，null 表示通过并输出解析后的标准值列表。</summary>
    private static string? ValidateForm(SampleRegisterForm form, out List<SctCertifiedValue> certifiedValues)
    {
        certifiedValues = new List<SctCertifiedValue>();
        // 样品编号：生产样由服务端自动生成（SP-YYYYMMDD-NNN）免填；其余类型仍必填
        if (form.SampleType != SampleType.Production && string.IsNullOrWhiteSpace(form.SampleId))
        {
            return "样品编号不能为空";
        }
        // 样品直径（mm）：所有类型样品统一必填，须为大于 0 的有限数值
        if (string.IsNullOrWhiteSpace(form.Diameter))
        {
            return "请填写样品直径";
        }
        if (!double.TryParse(form.Diameter.Trim(), out var diameter)
            || double.IsNaN(diameter) || double.IsInfinity(diameter) || diameter <= 0)
        {
            return "样品直径必须为大于 0 的数值";
        }
        if (form.SampleType == SampleType.Production)
        {
            // 生产样：分析方法 + 牌号（合成 AlloyType）必填；编号自动生成、不再绑定架位；数量 ≥1（一次注册 N 个）
            if (string.IsNullOrWhiteSpace(form.AnalysisMethod))
            {
                return "请选择分析方法";
            }
            if (!int.TryParse(form.Quantity, out var quantity) || quantity < 1)
            {
                return "数量必须为不小于 1 的整数";
            }
            return ValidateAlloyGrade(form.AlloyType, requireSpecificRawGrade: false);
        }

        // 标准样/检查样/控样：架位 + 使用次数（初始厚度非必填：未填则注册后强制先测高）
        if (string.IsNullOrWhiteSpace(form.RackPosition))
        {
            return "样品架位置不能为空";
        }
        // 初始厚度：填了才校验（>0 且 > 最小厚度）；留空合法，注册后置需测高
        var hasInitial = double.TryParse(form.InitialThickness, out var init) && init > 0;
        if (!string.IsNullOrWhiteSpace(form.InitialThickness) && !hasInitial)
        {
            return "初始厚度必须为大于 0 的数值";
        }
        if (!double.TryParse(form.MinThickness, out var min) || min <= 0)
        {
            return "最小厚度必须为大于 0 的数值";
        }
        if (hasInitial && init <= min)
        {
            return "初始厚度必须大于最小厚度";
        }
        if (!int.TryParse(form.MaxUsageCount, out var maxUsage) || maxUsage < 1)
        {
            return "最大使用次数必须为不小于 1 的整数";
        }
        // 牌号约束：检查样与控样复用生产样牌号体系（必填，数据库触发器放行 Control/TypeStd）；标准样不关联牌号
        if (form.SampleType is SampleType.Control or SampleType.TypeStd)
        {
            var alloyError = ValidateAlloyGrade(form.AlloyType, requireSpecificRawGrade: true);
            if (alloyError is not null)
            {
                return alloyError;
            }
            return ValidateAndParseCertifiedValues(form.SampleId.Trim(), form.CertifiedValues, certifiedValues);
        }
        if (!string.IsNullOrWhiteSpace(form.AlloyType))
        {
            return "仅生产样/检查样/控样可关联牌号，标准样请留空";
        }
        return null;
    }

    /// <summary>校验并解析认证标准值输入行（可全留空；填了则要求标准值 ∈ (0,100]、不确定度 ≥ 0 且不可只填不确定度）。</summary>
    private static string? ValidateAndParseCertifiedValues(
        string sampleId,
        IReadOnlyList<CertifiedValueInput>? inputs,
        List<SctCertifiedValue> output)
    {
        if (inputs is null || inputs.Count == 0)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in inputs)
        {
            var valBlank = string.IsNullOrWhiteSpace(item.ValueText);
            var uncBlank = string.IsNullOrWhiteSpace(item.UncertaintyText);
            if (valBlank && uncBlank)
            {
                continue;
            }

            var element = item.Element?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(element))
            {
                return "标准值元素名称不能为空";
            }
            if (!seen.Add(element))
            {
                return $"标准值元素重复：{element}";
            }
            if (valBlank)
            {
                return $"{element} 填写不确定度时须先填标准值";
            }
            if (!double.TryParse(item.ValueText.Trim(), out var val) || double.IsNaN(val) || double.IsInfinity(val) || val <= 0 || val > 100)
            {
                return $"{element} 标准值须为 0~100 之间的数值";
            }

            double? unc = null;
            if (!uncBlank)
            {
                if (!double.TryParse(item.UncertaintyText.Trim(), out var parsedUnc) || double.IsNaN(parsedUnc) || double.IsInfinity(parsedUnc) || parsedUnc < 0)
                {
                    return $"{element} 不确定度须为不小于 0 的数值";
                }
                unc = parsedUnc;
            }

            output.Add(new SctCertifiedValue
            {
                SampleId = sampleId,
                Element = element,
                CertifiedValue = val,
                Unit = "%",
                Uncertainty = unc,
            });
        }
        return null;
    }

    /// <summary>牌号必填与代号防御校验（纯铝生产样允许未知牌号 "纯铝"；检查样/控样须填写具体纯铝牌号）。</summary>
    private static string? ValidateAlloyGrade(string? alloyType, bool requireSpecificRawGrade)
    {
        if (string.IsNullOrWhiteSpace(alloyType))
        {
            return "请选择牌号";
        }
        var trimmed = alloyType!.Trim();
        if (requireSpecificRawGrade
            && string.Equals(trimmed, Correction.CompositionStandards.RawAluminumAlloyPrefix, StringComparison.Ordinal))
        {
            return "纯铝检查样/控样请选择具体牌号";
        }
        if (trimmed.StartsWith(Correction.CompositionStandards.CastingAlloyPrefix, StringComparison.Ordinal)
            && !Correction.CompositionStandards.TryParseCastingAlloyCode(trimmed, out _))
        {
            return "铸造铝合金代号无法识别，请从下拉列表选择已录入的牌号";
        }
        return null;
    }

    /// <summary>生产样注册：按表单构造 ProductionSample（写 Production_Sample，无厚度/使用次数/架位字段）。
    /// 编号由服务端自动生成传入；生产样不绑定架位（Production_Sample 无货架列）。</summary>
    private static ProductionSample BuildProductionSample(SampleRegisterForm form, string sampleId) => new()
    {
        SampleId = sampleId,
        SampleType = SampleType.Production,
        AlloyType = form.AlloyType!.Trim(),             // 校验已确保非空
        AssociatedMethod = form.AnalysisMethod!.Trim(), // 校验已确保非空
        Diameter = double.Parse(form.Diameter.Trim()),  // 校验已确保 > 0
        Status = ProductionStatus.Pending,
        CreatedTime = DateTime.Now,
    };

    /// <summary>
    /// SCT 样注册：入库初始化（UsageCount=0）。
    /// 初始厚度已填 → CurrentThickness=Initial、Status=Normal 直接可用；
    /// 未填 → 厚度未知存 0 哨兵（展示层显示 "—"）、Status=NeedMeasure 强制首次使用前测高（编排器前置测高/人工测高登记恢复）。
    /// </summary>
    private static SctSample BuildSample(SampleRegisterForm form)
    {
        // 初始厚度非必填：留空 = 厚度未知（0 哨兵），注册即需测高
        var hasInitial = double.TryParse(form.InitialThickness, out var init) && init > 0;
        return new SctSample
        {
            SampleId = form.SampleId.Trim(),
            SampleType = form.SampleType,
            AlloyType = string.IsNullOrWhiteSpace(form.AlloyType) ? null : form.AlloyType!.Trim(),
            RackPosition = form.RackPosition?.Trim(), // 校验已确保非空
            InitialThickness = hasInitial ? init : 0,
            CurrentThickness = hasInitial ? init : 0, // 已填：当前厚度 = 初始厚度；未填：0=厚度未知
            MinThickness = double.Parse(form.MinThickness),
            Diameter = double.Parse(form.Diameter.Trim()),
            UsageCount = 0,
            MaxUsageCount = int.Parse(form.MaxUsageCount),
            Status = hasInitial ? SampleStatus.Normal : SampleStatus.NeedMeasure,
            IsActive = hasInitial,
            CreatedTime = DateTime.Now,
        };
    }
}
