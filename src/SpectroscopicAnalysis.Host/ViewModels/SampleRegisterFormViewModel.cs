using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.SampleManager;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>注册弹窗标准值录入行（检查样/控样用；纯表单状态，不含 WPF 类型）。</summary>
public sealed partial class CertifiedValueInputRow : ObservableObject
{
    /// <summary>元素符号（只读展示）。</summary>
    public string Element { get; }

    /// <summary>标准值文本（可留空=不设限）。</summary>
    [ObservableProperty]
    private string _valueText = string.Empty;

    /// <summary>不确定度文本（可留空）。</summary>
    [ObservableProperty]
    private string _uncertaintyText = string.Empty;

    [ObservableProperty]
    private string? _valueError;

    [ObservableProperty]
    private string? _uncertaintyError;

    public CertifiedValueInputRow(string element) => Element = element;

    partial void OnValueTextChanged(string value)
    {
        ValueError = null;
        // 补填标准值时同步清除"缺标准值"类的不确定度错误
        UncertaintyError = null;
    }

    partial void OnUncertaintyTextChanged(string value) => UncertaintyError = null;
}

/// <summary>
/// 样品注册弹窗表单 ViewModel（主控台「样品注册」弹窗用；纯表单状态 + 确认/取消命令）。
/// 注册业务在 ISampleRegistrationService，经创建方注入的提交委托调用（VM 不依赖服务与窗口）。
/// 字段级校验在 VM 做即时提示（必填/数值范围，与注册服务规则一致）；查重类校验仍在服务层。
/// </summary>
public sealed partial class SampleRegisterFormViewModel : ObservableObject
{
    /// <summary>提交委托（创建方绑定注册服务）；返回错误提示，null 表示成功。</summary>
    private readonly Func<SampleRegisterFormViewModel, Task<string?>> _submitAsync;

    /// <summary>样品类型下拉选项（键 + 中文名成对，DisplayMemberPath 展示中文；SelectedValue 仍取英文键入库，生产样默认在前）。</summary>
    public IReadOnlyList<SampleTypeOption> SampleTypeOptions { get; } = new[]
    {
        new SampleTypeOption(Data.Models.SampleType.Production, Data.Models.SampleType.DisplayNames[Data.Models.SampleType.Production]),
        new SampleTypeOption(Data.Models.SampleType.SettingUp, Data.Models.SampleType.DisplayNames[Data.Models.SampleType.SettingUp]),
        new SampleTypeOption(Data.Models.SampleType.Control, Data.Models.SampleType.DisplayNames[Data.Models.SampleType.Control]),
        new SampleTypeOption(Data.Models.SampleType.TypeStd, Data.Models.SampleType.DisplayNames[Data.Models.SampleType.TypeStd]),
    };

    /// <summary>分析方法下拉选项（生产样注册用；与种子数据方法清单一致）。</summary>
    public IReadOnlyList<string> AnalysisMethodOptions { get; } = new[]
    {
        "GB/T 7999-A", "GB/T 7999-B", "ASTM E1251-A", "ASTM E1251-B",
    };

    /// <summary>进料位下拉选项（生产样注册必选；编码与三维监控进料放料位库位号一致：M01/CA/CB）。</summary>
    public IReadOnlyList<SampleTypeOption> FeedPositionOptions { get; } =
        ProductionFeedPosition.All
            .Select(code => new SampleTypeOption(code, ProductionFeedPosition.DisplayName(code)))
            .ToList();

    [ObservableProperty]
    private string _sampleId = string.Empty;

    [ObservableProperty]
    private string _sampleType = Data.Models.SampleType.Production;

    /// <summary>分析方法（生产样注册必选；其余类型不显示）。</summary>
    [ObservableProperty]
    private string? _analysisMethod;

    /// <summary>进料位（生产样注册必选；手动进料位一次只能放 1 块，其余类型不显示）。</summary>
    [ObservableProperty]
    private string? _feedPosition;

    /// <summary>当前样品类型是否需要关联牌号/铝锭类型（生产样/检查样/控样需要，标准样无需关联）。</summary>
    private static bool RequiresAlloyGrade(string sampleType) =>
        sampleType is Data.Models.SampleType.Production
            or Data.Models.SampleType.Control
            or Data.Models.SampleType.TypeStd;

    /// <summary>是否为纯铝（原铝）生产样：分析前牌号未知，注册无需选择具体牌号，自动置 AlloyType="纯铝" 待判级定级。</summary>
    public bool IsRawAluminumProduction =>
        SampleType == Data.Models.SampleType.Production
        && SelectedIngotCategory == Correction.CompositionStandards.RawAluminumAlloyPrefix;

    /// <summary>合金类型（生产样纯铝默认 "纯铝" 待定级；其余由铝锭类别 + 具体牌号自动合成 "类别-牌号"）。</summary>
    [ObservableProperty]
    private string? _alloyType = Correction.CompositionStandards.RawAluminumAlloyPrefix;

    /// <summary>铝锭类型下拉选项（生产样/检查样/控样共用；判级标准录入情况见 CompositionStandards）。</summary>
    public IReadOnlyList<string> IngotCategoryOptions { get; } = Correction.CompositionStandards.IngotCategoryOptions;

    /// <summary>牌号下拉选项（随铝锭类别联动：纯铝→GB/T 1196 牌号；铸造铝→合金代号；变形铝→常见牌号清单）。</summary>
    public IReadOnlyList<Correction.CompositionStandards.AlloyOption> GradeOptions =>
        Correction.CompositionStandards.GradeChoicesFor(SelectedIngotCategory);

    /// <summary>牌号（检查样/控样与铸造铝/变形铝生产样必选；纯铝生产样未知牌号免选）。</summary>
    [ObservableProperty]
    private string? _selectedGrade;

    /// <summary>铝锭类型（生产样/检查样/控样必选；启动默认纯铝）。</summary>
    [ObservableProperty]
    private string _selectedIngotCategory = Correction.CompositionStandards.RawAluminumAlloyPrefix;

    partial void OnSelectedIngotCategoryChanged(string value)
    {
        OnPropertyChanged(nameof(GradeOptions));
        OnPropertyChanged(nameof(IsRawAluminumProduction));
        SelectedGrade = null;
        AlloyTypeError = null;
        // 纯铝生产样牌号未知，直接置 "纯铝" 待分析后自动定级；其余类别待选定具体牌号后合成 "类别-牌号"
        AlloyType = IsRawAluminumProduction
            ? Correction.CompositionStandards.RawAluminumAlloyPrefix
            : string.Empty;
    }

    partial void OnSelectedGradeChanged(string? value)
    {
        AlloyTypeError = null;
        if (IsRawAluminumProduction)
        {
            AlloyType = Correction.CompositionStandards.RawAluminumAlloyPrefix;
            return;
        }
        if (!string.IsNullOrEmpty(value))
        {
            // 选定牌号即合成 AlloyType（铸造铝/变形铝生产样判级与检查样/控样标样档案均记 "类别-牌号"）
            AlloyType = $"{SelectedIngotCategory}-{value}";
        }
    }

    /// <summary>检查样兼任控样（勾选后同事务创建 TypeStd 孪生档案，编号 -T 后缀、同架位、同牌号）。</summary>
    [ObservableProperty]
    private bool _registerAsTypeStdTwin;

    /// <summary>当前样品类型是否可填认证标准值（仅检查样/控样；行区随类型显隐）。</summary>
    public static bool AllowsCertifiedValues(string sampleType) =>
        sampleType is Data.Models.SampleType.Control or Data.Models.SampleType.TypeStd;

    /// <summary>注册数量文本（仅生产样显示；默认 1，服务端按数量自动注册 N 个、编号连续生成）。</summary>
    [ObservableProperty]
    private string _quantity = "1";

    /// <summary>认证标准值录入行（Al + 9 元素，与 Analysis_Result 元素口径一致；仅检查样/控样显示）。</summary>
    public IReadOnlyList<CertifiedValueInputRow> ElementValueInputs { get; } =
        new[] { "Al" }.Concat(Data.Models.GradingStandard.ElementNames)
            .Select(e => new CertifiedValueInputRow(e)).ToList();

    /// <summary>SCT 样可用架位（货架A A01–A25 + 货架B B01–B32；打开弹窗前由调用方按当前占用填充，默认全布局兜底）。
    /// 生产样不再绑定架位（编号自动生成、RackPosition 留空），架位选择仅 SCT 样使用。</summary>
    public IReadOnlyList<string> SctRackPositions { get; set; } =
        SampleManager.RackDirectory.AllPositions;

    /// <summary>当前类型的可用架位选项（仅 SCT 样显示架位行；生产样无架位绑定）。</summary>
    public IReadOnlyList<string> CurrentRackOptions => SctRackPositions;

    /// <summary>货架已满提示（SCT 样货架 A01–A25 与 B01–B32 均无空闲架位时红字提示；生产样无架位恒为 null）。</summary>
    public string? RackFullHint =>
        SampleType == Data.Models.SampleType.Production
            ? null
            : SctRackPositions.Count == 0
                ? "SCT 货架已满（货架A A01–A25 与货架B B01–B32 全部占用），请先清理架位后再注册"
                : null;

    [ObservableProperty]
    private string? _rackPosition;

    partial void OnSampleTypeChanged(string value)
    {
        OnPropertyChanged(nameof(CurrentRackOptions));
        OnPropertyChanged(nameof(RackFullHint));
        OnPropertyChanged(nameof(IsRawAluminumProduction));
        // 生产样编号由系统自动生成，表单不再接受手填（残留输入清空避免误用）
        if (value == Data.Models.SampleType.Production)
        {
            SampleId = string.Empty;
        }
        // 离开生产样时清空进料位选择（进料位仅生产样使用，避免残留带入其他类型）
        if (value != Data.Models.SampleType.Production)
        {
            FeedPosition = null;
        }
        // 切类型后已选架位若不在 SCT 编号空间（货架A A01–A25 + 货架B B01–B32）则清空，避免跨空间残留
        if (!string.IsNullOrEmpty(RackPosition) && !CurrentRackOptions.Contains(RackPosition, StringComparer.Ordinal))
        {
            RackPosition = null;
        }
        // 离开检查样时复位兼任孪生开关，避免误带入其他类型
        if (value != Data.Models.SampleType.Control)
        {
            RegisterAsTypeStdTwin = false;
        }
        // 离开检查样/控样时清除标准值行级校验错误（保留输入以便切回继续填写）
        if (!AllowsCertifiedValues(value))
        {
            foreach (var row in ElementValueInputs)
            {
                row.ValueError = null;
                row.UncertaintyError = null;
            }
        }
        AlloyTypeError = null;
        // 标准样不关联牌号；纯铝生产样未知牌号直接置 "纯铝"；检查样/控样及非纯铝生产样须选定具体牌号
        if (!RequiresAlloyGrade(value))
        {
            SelectedGrade = null;
            AlloyType = null;
        }
        else if (IsRawAluminumProduction)
        {
            SelectedGrade = null;
            AlloyType = Correction.CompositionStandards.RawAluminumAlloyPrefix;
        }
        else if (!string.IsNullOrEmpty(SelectedGrade))
        {
            AlloyType = $"{SelectedIngotCategory}-{SelectedGrade}";
        }
        else
        {
            AlloyType = string.Empty;
        }
    }

    [ObservableProperty]
    private string _initialThickness = string.Empty;

    [ObservableProperty]
    private string _minThickness = string.Empty;

    /// <summary>样品直径文本（mm；所有类型样品必填，须为大于 0 的数值）。</summary>
    [ObservableProperty]
    private string _diameter = string.Empty;

    [ObservableProperty]
    private string _maxUsageCount = string.Empty;

    // ---- 字段级校验错误（就地红字提示；用户修改该字段即清除）----

    [ObservableProperty]
    private string? _sampleIdError;

    [ObservableProperty]
    private string? _analysisMethodError;

    [ObservableProperty]
    private string? _feedPositionError;

    [ObservableProperty]
    private string? _rackPositionError;

    [ObservableProperty]
    private string? _quantityError;

    [ObservableProperty]
    private string? _thicknessError;

    [ObservableProperty]
    private string? _diameterError;

    [ObservableProperty]
    private string? _maxUsageCountError;

    [ObservableProperty]
    private string? _alloyTypeError;

    /// <summary>注册校验错误提示（查重/服务端错误汇总；空即无错误；就地红字显示）。</summary>
    [ObservableProperty]
    private string? _registerError;

    /// <summary>注册提交中标记（防重复提交；提交期间禁用确认按钮）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private bool _isRegistering;

    /// <summary>注册结果（弹窗宿主据此关闭窗口：true=注册成功并关闭；false=取消关闭。
    /// 必须带变更通知——弹窗宿主监听 PropertyChanged 关窗，此前无通知导致确认/取消均无法关闭）。</summary>
    private bool _confirmed;

    public bool Confirmed
    {
        get => _confirmed;
        private set
        {
            // 不做同值守卫：取消（false→false）也必须发通知，弹窗宿主靠本事件关窗
            _confirmed = value;
            OnPropertyChanged();    // CommunityToolkit：按调用方成员名通知
        }
    }

    public SampleRegisterFormViewModel(Func<SampleRegisterFormViewModel, Task<string?>> submitAsync)
    {
        _submitAsync = submitAsync;
    }

    // 用户修改字段即清除对应错误提示（输入修正即时反馈）
    partial void OnSampleIdChanged(string value) => SampleIdError = null;
    partial void OnAnalysisMethodChanged(string? value) => AnalysisMethodError = null;
    partial void OnFeedPositionChanged(string? value) => FeedPositionError = null;
    partial void OnRackPositionChanged(string? value) => RackPositionError = null;
    partial void OnQuantityChanged(string value) => QuantityError = null;
    partial void OnInitialThicknessChanged(string value) => ThicknessError = null;
    partial void OnMinThicknessChanged(string value) => ThicknessError = null;
    partial void OnDiameterChanged(string value) => DiameterError = null;
    partial void OnMaxUsageCountChanged(string value) => MaxUsageCountError = null;
    partial void OnAlloyTypeChanged(string? value) => AlloyTypeError = null;

    /// <summary>确认入库：先字段级校验（全部通过才提交），再调提交委托；失败就地显示错误留在弹窗，成功置 Confirmed。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        if (IsRegistering)
        {
            return;
        }

        RegisterError = null;
        if (!ValidateFields())
        {
            return;     // 字段级错误已就地提示，不提交
        }

        IsRegistering = true;
        try
        {
            var error = await _submitAsync(this);
            if (error is not null)
            {
                RegisterError = error;
                return;
            }

            Confirmed = true;
        }
        finally
        {
            IsRegistering = false;
        }
    }

    private bool CanConfirm() => !IsRegistering;

    /// <summary>取消注册（弹窗宿主据此关闭窗口，不做任何写入）。</summary>
    [RelayCommand]
    private void Cancel() => Confirmed = false;

    /// <summary>字段级校验（与注册服务 ValidateForm 规则一致，前置于提交即时反馈）；返回是否全部通过。</summary>
    private bool ValidateFields()
    {
        var valid = true;

        // 样品编号：生产样由系统自动生成免填；其余类型仍必填
        if (SampleType != Data.Models.SampleType.Production && string.IsNullOrWhiteSpace(SampleId))
        {
            SampleIdError = "请填写样品编号";
            valid = false;
        }

        // 样品直径（mm）：所有样品类型统一必填，须为大于 0 的有限数值
        if (string.IsNullOrWhiteSpace(Diameter))
        {
            DiameterError = "请填写样品直径";
            valid = false;
        }
        else if (!double.TryParse(Diameter.Trim(), out var diameter)
                 || double.IsNaN(diameter) || double.IsInfinity(diameter) || diameter <= 0)
        {
            DiameterError = "样品直径必须为大于 0 的数值";
            valid = false;
        }

        if (SampleType == Data.Models.SampleType.Production)
        {
            // 生产样：分析方法必选 + 牌号必选（合成 AlloyType）；编号自动生成、不再绑定架位
            if (string.IsNullOrWhiteSpace(AnalysisMethod))
            {
                AnalysisMethodError = "请选择分析方法";
                valid = false;
            }
            if (!IsRawAluminumProduction && string.IsNullOrEmpty(SelectedGrade))
            {
                AlloyTypeError = "请选择牌号";
                valid = false;
            }
            if (!int.TryParse(Quantity, out var quantity) || quantity < 1)
            {
                QuantityError = "数量必须为不小于 1 的整数";
                valid = false;
            }
            // 进料位：生产样必选；手动进料位一次只能放一块，数量 > 1 禁止
            if (string.IsNullOrWhiteSpace(FeedPosition))
            {
                FeedPositionError = "请选择进料位";
                valid = false;
            }
            else if (FeedPosition == ProductionFeedPosition.Manual
                     && int.TryParse(Quantity, out var manualQty) && manualQty > 1)
            {
                FeedPositionError = "手动进料位一次只能放 1 块，数量须为 1";
                valid = false;
            }

            return valid;
        }

        // SCT 样（标准样/检查样/控样）：架位、厚度（初始厚度非必填）、使用次数
        if (string.IsNullOrWhiteSpace(RackPosition))
        {
            RackPositionError = "请填写样品架位置";
            valid = false;
        }

        // 初始厚度：留空合法（注册后强制先测高）；填了才校验 >0 且 > 最小厚度
        var hasMin = double.TryParse(MinThickness, out var min);
        var initialBlank = string.IsNullOrWhiteSpace(InitialThickness);
        var hasInitial = double.TryParse(InitialThickness, out var initial);
        if (!initialBlank && (!hasInitial || initial <= 0))
        {
            ThicknessError = "初始厚度必须为大于 0 的数值";
            valid = false;
        }
        else if (!hasMin || min <= 0)
        {
            ThicknessError = "最小厚度必须为大于 0 的数值";
            valid = false;
        }
        else if (hasInitial && initial <= min)
        {
            ThicknessError = "初始厚度必须大于最小厚度";
            valid = false;
        }

        if (!int.TryParse(MaxUsageCount, out var usage) || usage < 1)
        {
            MaxUsageCountError = "最大使用次数必须为不小于 1 的整数";
            valid = false;
        }

        // 检查样/控样复用生产样「铝锭类型 + 牌号」下拉，注册必选牌号（标准样无需关联）
        if (RequiresAlloyGrade(SampleType) && string.IsNullOrEmpty(SelectedGrade))
        {
            AlloyTypeError = "请选择牌号";
            valid = false;
        }

        // 认证标准值校验（仅检查样/控样；全留空合法，填了则校验数值区间）
        if (AllowsCertifiedValues(SampleType))
        {
            foreach (var row in ElementValueInputs)
            {
                row.ValueError = null;
                row.UncertaintyError = null;
                var valBlank = string.IsNullOrWhiteSpace(row.ValueText);
                var uncBlank = string.IsNullOrWhiteSpace(row.UncertaintyText);
                if (valBlank && uncBlank)
                {
                    continue;
                }

                if (valBlank)
                {
                    row.ValueError = "填写不确定度时须先填标准值";
                    valid = false;
                }
                else if (!double.TryParse(row.ValueText.Trim(), out var v) || double.IsNaN(v) || double.IsInfinity(v) || v <= 0 || v > 100)
                {
                    row.ValueError = "须为 0~100 之间的数值";
                    valid = false;
                }

                if (!uncBlank
                    && (!double.TryParse(row.UncertaintyText.Trim(), out var u) || double.IsNaN(u) || double.IsInfinity(u) || u < 0))
                {
                    row.UncertaintyError = "须为 ≥ 0 的数值";
                    valid = false;
                }
            }
        }

        return valid;
    }

    /// <summary>转换为注册表单数据（供注册服务消费；字符串保留原始输入）。</summary>
    public SampleRegisterForm ToForm() => new()
    {
        SampleType = SampleType,
        SampleId = SampleId,
        AnalysisMethod = AnalysisMethod,
        AlloyType = AlloyType,
        RegisterAsTypeStdTwin = RegisterAsTypeStdTwin,
        Quantity = Quantity,
        RackPosition = RackPosition,
        FeedPosition = FeedPosition,
        InitialThickness = InitialThickness,
        MinThickness = MinThickness,
        Diameter = Diameter,
        MaxUsageCount = MaxUsageCount,
        CertifiedValues = AllowsCertifiedValues(SampleType)
            ? ElementValueInputs.Select(r => new CertifiedValueInput
            {
                Element = r.Element,
                ValueText = r.ValueText,
                UncertaintyText = r.UncertaintyText,
            }).ToList()
            : Array.Empty<CertifiedValueInput>(),
    };
}
