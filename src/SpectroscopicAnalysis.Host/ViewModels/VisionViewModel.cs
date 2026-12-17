using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.Vision;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>视觉方案状态语义级别（驱动状态徽章配色，严禁 VM 返回 Brush）。</summary>
public enum VisionStatusLevel
{
    Offline,
    Online,
    Running,
    Error,
}

/// <summary>
/// 视觉页 ViewModel：海康 VisionMaster 方案自动加载（宿主启动即触发，无需进入本页）+ 手动触发
/// 表面识别/激发点规划 + 渲染状态展示。严格 MVVM（开发规范 3.3）：零 WPF / VMControls / VM.Core
/// 类型引用；方案执行与渲染由进程内视觉服务（VmInProcessSolutionService）完成，本 VM 仅编排命令与状态。
/// </summary>
public sealed partial class VisionViewModel : ObservableObject, IPageLifecycle
{
    private readonly IVisionSolutionService _visionService;
    private readonly IHikVisionLogger _visionLog;
    private readonly IErrorCollector _errors;
    private readonly IUiDispatcher _ui;
    private readonly VisionOptions _options;

    /// <summary>是否已成功加载视觉方案（方案状态徽章"在线"的条件之一）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNotReadyHint))]
    [NotifyPropertyChangedFor(nameof(CanRunSurface))]
    [NotifyPropertyChangedFor(nameof(CanRunIgnitionPlan))]
    private bool _isSolutionLoaded;

    /// <summary>是否正在执行手动触发（表面识别/激发点规划）异步操作。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunSurface))]
    [NotifyPropertyChangedFor(nameof(CanRunIgnitionPlan))]
    private bool _isBusy;

    /// <summary>顶部状态栏说明文字（渲染区副标题：错误详情或操作反馈）。</summary>
    [ObservableProperty]
    private string _statusText = "正在初始化 VisionMaster 环境，随后自动加载 VM 视觉方案…";

    /// <summary>状态徽章级别（视图层按枚举触发配色）。</summary>
    [ObservableProperty]
    private VisionStatusLevel _statusLevel = VisionStatusLevel.Offline;

    /// <summary>状态徽章文字（颜色+文字双表达：离线/在线/执行中/异常）。</summary>
    [ObservableProperty]
    private string _statusBadgeText = "离线";

    /// <summary>表面识别状态展示（未识别过 / 已识别时间 / 失败原因）。</summary>
    [ObservableProperty]
    private string _surfaceStateText = "尚未识别";

    /// <summary>最近一次激发点规划的完成时间展示（未规划过显示 —）。</summary>
    [ObservableProperty]
    private string _lastPlanTimeText = "—";

    /// <summary>激发点规划坐标展示（规划输出键值对，单位 mm）。</summary>
    [ObservableProperty]
    private string _ignitionResultText = "暂无激发点规划结果（点击上方「激发点规划」触发）";

    /// <summary>视觉面板/渲染异常时的友好降级提示（null 表示渲染链路正常）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRenderError))]
    [NotifyPropertyChangedFor(nameof(ShowNotReadyHint))]
    [NotifyPropertyChangedFor(nameof(RenderHintText))]
    private string? _renderErrorMessage;

    /// <summary>渲染链路是否处于降级报错态。</summary>
    public bool HasRenderError => !string.IsNullOrWhiteSpace(RenderErrorMessage);

    /// <summary>是否显示渲染区未就绪提示层（方案未加载 / 渲染异常任一成立）。</summary>
    public bool ShowNotReadyHint => !IsSolutionLoaded || HasRenderError;

    /// <summary>渲染区未就绪提示层的详情文案（优先渲染异常详情，其次状态说明）。</summary>
    public string RenderHintText =>
        HasRenderError ? RenderErrorMessage!
        : StatusText;

    /// <summary>是否允许点击「表面识别」（方案在线且无在途操作）。</summary>
    public bool CanRunSurface => IsSolutionLoaded && !IsBusy;

    /// <summary>是否允许点击「激发点规划」（方案在线且无在途操作）。</summary>
    public bool CanRunIgnitionPlan => IsSolutionLoaded && !IsBusy;

    public VisionViewModel(
        IVisionSolutionService visionService,
        IHikVisionLogger visionLog,
        IErrorCollector errors,
        IUiDispatcher ui,
        VisionOptions options)
    {
        _visionService = visionService;
        _visionLog = visionLog;
        _errors = errors;
        _ui = ui;
        _options = options;

        _visionService.StateChanged += () => _ui.Invoke(SyncFromService);
        SyncFromService();
    }

    /// <inheritdoc />
    public void OnNavigatedTo() => SyncFromService();

    /// <summary>由 View 层在渲染画面初始化失败时回调上报，统一纳入日志与错误链（4020）。</summary>
    public void ReportRenderControlInitError(string contextPrefix, Exception exception)
    {
        var detail = _visionService.DescribeException(exception);
        var msg = string.IsNullOrWhiteSpace(contextPrefix) ? detail : $"{contextPrefix}：{detail}";
        RenderErrorMessage = msg;
        StatusLevel = VisionStatusLevel.Error;
        StatusBadgeText = "异常";
        StatusText = msg;

        _visionLog.Log(HikVisionLogLevel.Error, $"视觉渲染链路异常：{msg}");
        _errors.Collect(ErrorCodes.VisionConnectFailed, $"视觉渲染链路异常：{msg}", exception: exception);
    }

    /// <summary>从服务层拉取方案状态并刷新徽章；手动触发结果文案不在本方法覆盖（保留最近一次执行反馈）。</summary>
    private void SyncFromService()
    {
        IsSolutionLoaded = _visionService.IsLoaded;

        if (IsSolutionLoaded)
        {
            if (StatusLevel is not VisionStatusLevel.Error)
            {
                StatusLevel = VisionStatusLevel.Online;
                StatusBadgeText = "在线";
                if (HasRenderError)
                {
                    RenderErrorMessage = null; // 方案恢复就绪后清除历史渲染异常提示
                    StatusText = "VM 视觉方案已加载，相机画面就绪";
                }
            }
        }
        else if (!HasRenderError)
        {
            StatusLevel = VisionStatusLevel.Offline;
            StatusBadgeText = "离线";
            StatusText = "正在初始化 VisionMaster 环境，随后自动加载 VM 视觉方案…";
        }
    }

    /// <summary>按配置解析目标流程名（显式配置 → 流程名模糊匹配 → 首个流程兜底）。</summary>
    private string? ResolveProcedure(string? configuredName, string keyword)
    {
        var procedures = _visionService.Procedures;
        if (procedures.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(configuredName) && procedures.Contains(configuredName))
        {
            return configuredName;
        }

        return procedures.FirstOrDefault(p => p.Contains(keyword, StringComparison.Ordinal))
            ?? procedures[0];
    }

    /// <summary>手动触发通用执行：单次运行指定流程并返回是否成功（失败文案写回状态栏与错误链）。</summary>
    private async Task<bool> RunProcedureOnceAsync(string procedure, string display)
    {
        IsBusy = true;
        StatusLevel = VisionStatusLevel.Running;
        StatusBadgeText = "执行中";
        StatusText = $"正在执行{display}…";

        try
        {
            var result = await _visionService.RunOnceAsync(procedure);
            StatusText = result.Message;
            if (result.Success)
            {
                SyncFromService();
                return true;
            }

            StatusLevel = VisionStatusLevel.Error;
            StatusBadgeText = "执行失败";
            _visionLog.Log(HikVisionLogLevel.Error, $"{display}执行失败：{result.Message}");
            _errors.Collect(ErrorCodes.VisionResultParseFailed, $"{display}执行失败：{result.Message}");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>「表面识别」手动触发：单次执行表面识别流程，成功后刷新识别状态与时间。</summary>
    [RelayCommand]
    private async Task RunSurfaceRecognitionAsync()
    {
        if (!CanRunSurface)
        {
            StatusText = IsSolutionLoaded ? "当前有操作执行中，请稍后再试" : "视觉方案尚未就绪（等待自动加载）";
            return;
        }

        var procedure = ResolveProcedure(_options.SurfaceProcedureName, "表面");
        if (procedure is null)
        {
            StatusText = "方案内未找到可执行的流程";
            return;
        }

        if (await RunProcedureOnceAsync(procedure, "表面识别"))
        {
            SurfaceStateText = $"已识别（{DateTime.Now:HH:mm:ss}）";
        }
        else
        {
            SurfaceStateText = "识别失败（见状态栏与报警）";
        }
    }

    /// <summary>「激发点规划」手动触发：单次执行规划流程，成功后刷新规划时间与坐标展示。</summary>
    [RelayCommand]
    private async Task RunIgnitionPlanAsync()
    {
        if (!CanRunIgnitionPlan)
        {
            StatusText = IsSolutionLoaded ? "当前有操作执行中，请稍后再试" : "视觉方案尚未就绪（等待自动加载）";
            return;
        }

        var procedure = ResolveProcedure(_options.IgnitionPlanProcedureName, "激发");
        if (procedure is null)
        {
            StatusText = "方案内未找到可执行的流程";
            return;
        }

        if (await RunProcedureOnceAsync(procedure, "激发点规划"))
        {
            LastPlanTimeText = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            IgnitionResultText = FormatIgnitionValues();
        }
        else
        {
            IgnitionResultText = "规划失败（见状态栏与报警）";
        }
    }

    /// <summary>把最近一次流程输出值格式化为只读展示文本（按配置键顺序；无输出时给出提示）。</summary>
    private string FormatIgnitionValues()
    {
        var values = _visionService.LastRunValues;
        if (values.Count == 0)
        {
            return "本次规划未取到坐标输出（请在 Vision:IgnitionOutputKeys 配置方案实际输出键名）";
        }

        var keys = _options.IgnitionOutputKeys;
        return string.Join("    ", keys
            .Where(values.ContainsKey)
            .Select(k => $"{k} = {values[k]} mm")
            .Concat(values.Keys.Except(keys).Select(k => $"{k} = {values[k]}")));
    }
}
