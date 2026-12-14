using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.Ui;
using SpectroscopicAnalysis.Host.Vision;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>视觉页状态语义级别（驱动状态徽章配色，严禁 VM 返回 Brush）。</summary>
public enum VisionStatusLevel
{
    Idle,
    Ready,
    Running,
    Error,
}

/// <summary>
/// 视觉页 ViewModel：海康 VisionMaster 方案加载、流程切换、单次/连续采图与视图控制。
/// 严格 MVVM（开发规范 3.3）：零 WPF / VMControls / VM.Core 类型引用；
/// 渲染与方案执行在视觉面板进程（net48 桥接）完成，本 VM 仅编排命令与状态。
/// </summary>
public sealed partial class VisionViewModel : ObservableObject, IPageLifecycle
{
    private readonly IVisionSolutionService _visionService;
    private readonly IDialogService _dialogs;
    private readonly IHikVisionLogger _visionLog;
    private readonly IErrorCollector _errors;
    private readonly IUiDispatcher _ui;
    private readonly VisionOptions _options;

    /// <summary>视觉方案文件路径（支持浏览选择或手工粘贴）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadSolution))]
    private string _solutionPath;

    /// <summary>视觉方案密码（无密码留空）。</summary>
    [ObservableProperty]
    private string _solutionPassword;

    /// <summary>是否已成功加载视觉方案。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunProcedure))]
    [NotifyPropertyChangedFor(nameof(CanRunOnce))]
    [NotifyPropertyChangedFor(nameof(CanCloseSolution))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    private bool _isSolutionLoaded;

    /// <summary>是否正在执行异步方案加载/关闭/单次采图操作。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(CanLoadSolution))]
    [NotifyPropertyChangedFor(nameof(CanCloseSolution))]
    [NotifyPropertyChangedFor(nameof(CanRunProcedure))]
    [NotifyPropertyChangedFor(nameof(CanRunOnce))]
    private bool _isBusy;

    /// <summary>是否正在连续运行（相机连续采集渲染）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContinuousButtonText))]
    [NotifyPropertyChangedFor(nameof(CanRunOnce))]
    private bool _isContinuousRunning;

    /// <summary>当前方案内流程列表。</summary>
    [ObservableProperty]
    private ObservableCollection<string> _procedures = new();

    /// <summary>当前选中并绑定到渲染画面的流程名称。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunProcedure))]
    [NotifyPropertyChangedFor(nameof(CanRunOnce))]
    private string? _selectedProcedure;

    /// <summary>视觉面板窗口句柄（0 = 面板未就绪；View 层监听此属性把面板画面嵌入渲染区）。</summary>
    [ObservableProperty]
    private long _renderPanelHandle;

    /// <summary>顶部状态栏说明文字。</summary>
    [ObservableProperty]
    private string _statusText = "待命：请选择并加载海康 VM 视觉方案（.sol）以显示相机图像";

    /// <summary>状态徽章级别（视图层按枚举触发配色）。</summary>
    [ObservableProperty]
    private VisionStatusLevel _statusLevel = VisionStatusLevel.Idle;

    /// <summary>状态徽章文字（颜色+文字双表达）。</summary>
    [ObservableProperty]
    private string _statusBadgeText = "待命";

    /// <summary>视觉面板/渲染异常时的友好降级提示（null 表示渲染链路正常）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRenderError))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    private string? _renderErrorMessage;

    /// <summary>是否处于非繁忙态。</summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>渲染链路是否处于降级报错态。</summary>
    public bool HasRenderError => !string.IsNullOrWhiteSpace(RenderErrorMessage);

    /// <summary>是否展示未加载方案引导浮层（面板正常且未加载方案时显示）。</summary>
    public bool ShowEmptyHint => !HasRenderError && !IsSolutionLoaded;

    /// <summary>是否允许点击“加载方案”。</summary>
    public bool CanLoadSolution => !IsBusy && !string.IsNullOrWhiteSpace(SolutionPath);

    /// <summary>是否允许点击“关闭方案”。</summary>
    public bool CanCloseSolution => IsSolutionLoaded && !IsBusy;

    /// <summary>是否允许执行流程（已加载、非繁忙且已选流程）。</summary>
    public bool CanRunProcedure => IsSolutionLoaded && !IsBusy && !string.IsNullOrWhiteSpace(SelectedProcedure);

    /// <summary>是否允许点击“单次采图”（连续运行期间禁止叠加单次执行）。</summary>
    public bool CanRunOnce => CanRunProcedure && !IsContinuousRunning;

    /// <summary>连续采图按钮动态文案。</summary>
    public string ContinuousButtonText => IsContinuousRunning ? "停止连续" : "连续采图";

    public VisionViewModel(
        IVisionSolutionService visionService,
        IDialogService dialogs,
        IHikVisionLogger visionLog,
        IErrorCollector errors,
        IUiDispatcher ui,
        VisionOptions options)
    {
        _visionService = visionService;
        _dialogs = dialogs;
        _visionLog = visionLog;
        _errors = errors;
        _ui = ui;
        _options = options;

        _solutionPath = options.SolutionPath ?? string.Empty;
        _solutionPassword = options.SolutionPassword ?? string.Empty;

        _visionService.StateChanged += () => _ui.Invoke(SyncFromService);
        // 自绘显示：面板回传帧（JPEG 字节）经调度器转成 UI 线程属性通知，View 层自行解码显示
        _visionService.FrameArrived += frame => _ui.Invoke(() => LatestFrame = frame);
        // 多路输出：按键缓存帧并维护可选键列表（首个到达的键自动选中），转发给 View 层解码
        _visionService.KeyedFrameArrived += (key, frame) => _ui.Invoke(() =>
        {
            Frames[key] = frame;
            if (!FrameKeys.Contains(key))
            {
                FrameKeys.Add(key);
                HasFrameKeys = true;
            }

            if (string.IsNullOrEmpty(SelectedFrameKey))
            {
                SelectedFrameKey = key;
            }

            KeyedFrameArrived?.Invoke(key, frame);
        });
        SyncFromService();
    }

    /// <summary>面板进程回传的最新帧（JPEG 字节；自绘显示数据源，View 层解码为图像）。</summary>
    private byte[]? _latestFrame;
    public byte[]? LatestFrame
    {
        get => _latestFrame;
        private set => SetProperty(ref _latestFrame, value);
    }

    /// <summary>多路输出帧缓存（键=流程输出图像键，UI 线程读写；View 层按键解码显示）。</summary>
    public Dictionary<string, byte[]> Frames { get; } = new();

    /// <summary>已到达的输出图像键列表（供视觉页切换选择）。</summary>
    public System.Collections.ObjectModel.ObservableCollection<string> FrameKeys { get; } = new();

    /// <summary>是否有输出图像键到达（控制切换器可见性）。</summary>
    private bool _hasFrameKeys;
    public bool HasFrameKeys
    {
        get => _hasFrameKeys;
        private set => SetProperty(ref _hasFrameKeys, value);
    }

    /// <summary>当前显示的输出图像键（多路输出切换；null=未到达任何键）。</summary>
    private string? _selectedFrameKey;
    public string? SelectedFrameKey
    {
        get => _selectedFrameKey;
        set => SetProperty(ref _selectedFrameKey, value);
    }

    /// <summary>键控帧到达事件（UI 线程转发，供 View 层解码缓存；含键与 JPEG 字节）。</summary>
    public event Action<string, byte[]>? KeyedFrameArrived;

    /// <inheritdoc />
    public void OnNavigatedTo() => SyncFromService();

    /// <summary>切换选中流程时把渲染画面重新绑定到面板进程（fire-and-forget，失败走状态栏提示）。</summary>
    partial void OnSelectedProcedureChanged(string? value)
    {
        if (IsSolutionLoaded)
        {
            _ = BindSelectedProcedureAsync(value);
        }
    }

    private async Task BindSelectedProcedureAsync(string? procedure)
    {
        var result = await _visionService.BindProcedureAsync(procedure);
        if (!result.Success)
        {
            StatusText = result.Message;
        }
    }

    /// <summary>由 View 层在渲染画面嵌入失败时回调上报，统一纳入日志与错误链（4020）。</summary>
    public void ReportRenderControlInitError(string contextPrefix, Exception exception)
    {
        var detail = _visionService.DescribeException(exception);
        var msg = string.IsNullOrWhiteSpace(contextPrefix) ? detail : $"{contextPrefix}：{detail}";
        RenderErrorMessage = msg;
        StatusLevel = VisionStatusLevel.Error;
        StatusBadgeText = "渲染异常";
        StatusText = msg;

        _visionLog.Log(HikVisionLogLevel.Error, $"视觉渲染链路异常：{msg}");
        _errors.Collect(ErrorCodes.VisionConnectFailed, $"视觉渲染链路异常：{msg}", exception: exception);
    }

    /// <summary>从服务层拉取最新方案/流程/连续运行/面板句柄状态，并保持流程选中同步。</summary>
    private void SyncFromService()
    {
        IsSolutionLoaded = _visionService.IsLoaded;
        IsContinuousRunning = _visionService.IsContinuousRunning;
        RenderPanelHandle = _visionService.PanelWindowHandle;

        if (!string.IsNullOrWhiteSpace(_visionService.CurrentSolutionPath))
        {
            SolutionPath = _visionService.CurrentSolutionPath;
        }

        var latestProcedures = _visionService.Procedures;
        Procedures = new ObservableCollection<string>(latestProcedures);

        if (!IsSolutionLoaded)
        {
            SelectedProcedure = null;
            if (!HasRenderError)
            {
                StatusLevel = VisionStatusLevel.Idle;
                StatusBadgeText = "待命";
            }
            return;
        }

        // 选择目标流程：优先保留已选 → 其次连续运行中流程 → 其次配置默认流程 → 最后首个流程
        var targetProc = SelectedProcedure;
        if (string.IsNullOrWhiteSpace(targetProc) || !latestProcedures.Contains(targetProc))
        {
            targetProc = _visionService.ContinuousProcedureName;
        }
        if (string.IsNullOrWhiteSpace(targetProc) || !latestProcedures.Contains(targetProc))
        {
            targetProc = !string.IsNullOrWhiteSpace(_options.DefaultProcedureName)
                         && latestProcedures.Contains(_options.DefaultProcedureName)
                ? _options.DefaultProcedureName
                : latestProcedures.FirstOrDefault();
        }

        // 同名重新加载方案时值未变不触发 OnSelectedProcedureChanged，此处显式补一次绑定
        var needRebind = SelectedProcedure == targetProc;
        SelectedProcedure = targetProc;
        if (needRebind)
        {
            _ = BindSelectedProcedureAsync(targetProc);
        }

        if (!HasRenderError)
        {
            if (IsContinuousRunning)
            {
                StatusLevel = VisionStatusLevel.Running;
                StatusBadgeText = "连续采图中";
            }
            else
            {
                StatusLevel = VisionStatusLevel.Ready;
                StatusBadgeText = "方案就绪";
            }
        }
    }

    [RelayCommand]
    private void BrowseSolution()
    {
        var initialDir = !string.IsNullOrWhiteSpace(SolutionPath)
            ? Path.GetDirectoryName(SolutionPath)
            : null;
        var selected = _dialogs.OpenFile(
            "选择海康 VisionMaster 视觉方案",
            "VM 视觉方案 (*.sol)|*.sol|所有文件 (*.*)|*.*",
            initialDir);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            SolutionPath = selected;
        }
    }

    [RelayCommand]
    private async Task LoadSolutionAsync()
    {
        if (!CanLoadSolution)
        {
            return;
        }

        IsBusy = true;
        StatusLevel = VisionStatusLevel.Running;
        StatusBadgeText = "加载中";
        StatusText = "正在加载海康 VM 视觉方案…";

        try
        {
            var result = await _visionService.LoadSolutionAsync(SolutionPath, SolutionPassword);
            SyncFromService();
            StatusText = result.Message;
            if (!result.Success)
            {
                StatusLevel = VisionStatusLevel.Error;
                StatusBadgeText = "加载失败";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CloseSolutionAsync()
    {
        if (!CanCloseSolution)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _visionService.CloseSolutionAsync();
            SyncFromService();
            LatestFrame = null; // 关闭方案同时清空自绘视口
            StatusText = result.Message;
            if (!result.Success)
            {
                StatusLevel = VisionStatusLevel.Error;
                StatusBadgeText = "异常";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RunOnceAsync()
    {
        if (!CanRunOnce || string.IsNullOrWhiteSpace(SelectedProcedure))
        {
            // 不满足执行条件时给出可见反馈，禁止静默吞掉点击（排障时无提示会误判为渲染故障）
            StatusText = !IsSolutionLoaded
                ? "请先加载视觉方案"
                : IsContinuousRunning ? "连续采图运行中，请先停止连续再单次执行"
                : string.IsNullOrWhiteSpace(SelectedProcedure) ? "请先选择流程"
                : "当前有操作执行中，请稍后再试";
            return;
        }

        IsBusy = true;
        StatusLevel = VisionStatusLevel.Running;
        StatusBadgeText = "采图中";
        StatusText = $"正在执行流程「{SelectedProcedure}」…";

        try
        {
            var result = await _visionService.RunOnceAsync(SelectedProcedure);
            StatusText = result.Message;
            if (result.Success)
            {
                StatusLevel = VisionStatusLevel.Ready;
                StatusBadgeText = "方案就绪";
            }
            else
            {
                StatusLevel = VisionStatusLevel.Error;
                StatusBadgeText = "执行失败";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ToggleContinuousAsync()
    {
        if (!CanRunProcedure || string.IsNullOrWhiteSpace(SelectedProcedure))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = IsContinuousRunning
                ? await _visionService.StopContinuousAsync()
                : await _visionService.StartContinuousAsync(SelectedProcedure);
            SyncFromService();
            StatusText = result.Message;
            if (!result.Success)
            {
                StatusLevel = VisionStatusLevel.Error;
                StatusBadgeText = "运行异常";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>视口缩放倍率（自绘视图宿主本地控制，View 层据此应用 ScaleTransform；1.0=自适应铺满）。</summary>
    private double _viewScale = 1.0;
    public double ViewScale
    {
        get => _viewScale;
        private set => SetProperty(ref _viewScale, value);
    }

    private const double MaxViewScale = 8.0;
    private const double MinViewScale = 0.25;
    private const double ViewScaleStep = 1.25;

    /// <summary>放大视口（步进 ×1.25，上限 8 倍）。</summary>
    [RelayCommand]
    private void ZoomIn()
    {
        if (ViewScale < MaxViewScale)
        {
            ViewScale = Math.Min(ViewScale * ViewScaleStep, MaxViewScale);
        }
    }

    /// <summary>缩小视口（步进 ÷1.25，下限 0.25 倍）。</summary>
    [RelayCommand]
    private void ZoomOut()
    {
        if (ViewScale > MinViewScale)
        {
            ViewScale = Math.Max(ViewScale / ViewScaleStep, MinViewScale);
        }
    }

    /// <summary>视口自适应复位（1 倍 Uniform 铺满）。</summary>
    [RelayCommand]
    private void ResetView() => ViewScale = 1.0;

    /// <summary>清空画面（丢弃当前帧，等下一帧采图重建）。</summary>
    [RelayCommand]
    private void ClearDisplay() => LatestFrame = null;
}
