using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.Vision;

namespace SpectroscopicAnalysis.Host.ViewModels;

/// <summary>激发点坐标行展示模型（DataGrid 行数据；仅字符串展示字段）。</summary>
public sealed class VisionPointRow
{
    /// <summary>点位序号文本。</summary>
    public string IndexText { get; init; } = string.Empty;

    /// <summary>X 坐标文本（mm）。</summary>
    public string XText { get; init; } = string.Empty;

    /// <summary>Y 坐标文本（mm）。</summary>
    public string YText { get; init; } = string.Empty;
}

/// <summary>
/// 视觉页 ViewModel：海康 VM 方案在线状态 + 手动触发表面识别/激发点规划 + 结果展示。
/// 设备交互全部经 <see cref="IVisionService"/>（MVVM 分层：VM 不引用 WPF 类型、不做设备通信实现）；
/// 在线状态事件可在任意线程触发，经 <see cref="Ui.IUiDispatcher"/> 切回 UI 线程。
/// </summary>
public sealed partial class VisionViewModel : ObservableObject, IPageLifecycle
{
    private readonly IVisionService _vision;
    private readonly Ui.IUiDispatcher _ui;
    private readonly IErrorCollector _errorCollector;

    /// <summary>海康 VM 方案在线状态（方案已加载且可执行；事件经 IUiDispatcher 切线程）。</summary>
    [ObservableProperty]
    private bool _isOnline;

    /// <summary>是否正在执行视觉操作（防重复点击；两个手动按钮共用）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;

    /// <summary>按钮可用态（非忙碌时可点，与调试页按钮绑定习惯一致）。</summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>最近一次表面识别结果描述（初始为「尚未识别」，识别后刷新）。</summary>
    [ObservableProperty]
    private string _surfaceResultText = "尚未识别";

    /// <summary>最近一次操作结果提示（成功/失败状态栏）。</summary>
    [ObservableProperty]
    private string _lastStatus = string.Empty;

    /// <summary>最近一次激发点规划时间文本（初始为「—」，规划后刷新）。</summary>
    [ObservableProperty]
    private string _lastPlanTimeText = "—";

    /// <summary>VMRender 渲染区状态说明（仅纯文本，View 层渲染宿主就绪/降级时经回调更新）。</summary>
    [ObservableProperty]
    private string _renderStatusText = "当前未绑定视觉方案图像源，接入相机后实时显示画面";

    /// <summary>激发点坐标行（最近一次规划结果；无结果为空集合）。</summary>
    public ObservableCollection<VisionPointRow> PointRows { get; } = [];

    /// <summary>是否有激发点结果（空态提示显隐）。</summary>
    public bool HasPoints => PointRows.Count > 0;

    public VisionViewModel(IVisionService vision, Ui.IUiDispatcher ui, IErrorCollector errorCollector)
    {
        _vision = vision;
        _ui = ui;
        _errorCollector = errorCollector;
        IsOnline = vision.IsOnline;
        // 在线状态事件可能在任意线程触发：统一经 IUiDispatcher 切回 UI 线程（开发规范 3.3）
        vision.OnlineStateChanged += () => _ui.Invoke(() => IsOnline = _vision.IsOnline);
    }

    /// <summary>进入页面时刷新在线状态（导航生命周期）。</summary>
    public void OnNavigatedTo()
    {
        IsOnline = _vision.IsOnline;
    }

    /// <summary>接收 View 层渲染宿主就绪通知，更新状态文案（MVVM 分层：VM 不接触任何渲染控件类型）。</summary>
    public void ReportRenderReady(string statusText)
    {
        _ui.Invoke(() => RenderStatusText = statusText);
    }

    /// <summary>接收 View 层渲染宿主初始化失败通知，更新状态文案并走统一错误链（错误码 4020）。</summary>
    public void ReportRenderFailed(string reason, Exception? exception = null)
    {
        _errorCollector.Collect(
            ErrorCodes.VisionConnectFailed,
            $"海康 VMRender 渲染初始化失败：{reason}",
            exception: exception);
        _ui.Invoke(() => RenderStatusText = reason);
    }

    /// <summary>手动触发表面识别。</summary>
    [RelayCommand]
    private async Task RecognizeAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastStatus = "正在执行表面识别…";
        try
        {
            var result = await _vision.RecognizeSurfaceAsync(cancellationToken);
            if (result.SampleDetected)
            {
                _ui.Invoke(() =>
                {
                    SurfaceResultText = $"{result.SurfaceText}（置信度 {result.Confidence:P0}）";
                    LastStatus = "表面识别完成";
                });
            }
            else
            {
                _ui.Invoke(() =>
                {
                    SurfaceResultText = "未检测到样品";
                    LastStatus = "表面识别完成：未检测到样品";
                });
                _errorCollector.Collect(
                    ErrorCodes.SampleNotDetected,
                    "视觉表面识别未检测到样品（走默认位）");
            }
        }
        catch (OperationCanceledException)
        {
            _ui.Invoke(() => LastStatus = string.Empty);
        }
        catch (TimeoutException ex)
        {
            _errorCollector.Collect(
                ErrorCodes.VisionRequestTimeout,
                $"视觉表面识别超时：{ex.Message}",
                exception: ex);
            _ui.Invoke(() => LastStatus = "表面识别超时（详见报警面板）");
        }
        catch (Exception ex)
        {
            _errorCollector.Collect(
                ErrorCodes.VisionConnectFailed,
                $"视觉表面识别执行失败：{ex.Message}",
                exception: ex);
            _ui.Invoke(() => LastStatus = "表面识别失败（详见报警面板）");
        }
        finally
        {
            _ui.Invoke(() => IsBusy = false);
        }
    }

    /// <summary>手动触发激发点规划。</summary>
    [RelayCommand]
    private async Task PlanSparksAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LastStatus = "正在执行激发点规划…";
        try
        {
            var result = await _vision.PlanSparksAsync(cancellationToken);
            if (result.Points.Count == 0)
            {
                _errorCollector.Collect(
                    ErrorCodes.VisionResultParseFailed,
                    "视觉激发点规划结果无有效点位");
                _ui.Invoke(() => LastStatus = "激发点规划失败：无有效点位");
                return;
            }

            _ui.Invoke(() =>
            {
                PointRows.Clear();
                foreach (var p in result.Points)
                {
                    PointRows.Add(new VisionPointRow
                    {
                        IndexText = $"#{p.Index}",
                        XText = p.X.ToString("F2"),
                        YText = p.Y.ToString("F2"),
                    });
                }
                OnPropertyChanged(nameof(HasPoints));
                LastPlanTimeText = result.PlannedTime.ToString("yyyy-MM-dd HH:mm:ss");
                LastStatus = $"激发点规划完成（共 {result.Points.Count} 点）";
            });
        }
        catch (OperationCanceledException)
        {
            _ui.Invoke(() => LastStatus = string.Empty);
        }
        catch (TimeoutException ex)
        {
            _errorCollector.Collect(
                ErrorCodes.VisionRequestTimeout,
                $"视觉激发点规划超时：{ex.Message}",
                exception: ex);
            _ui.Invoke(() => LastStatus = "激发点规划超时（详见报警面板）");
        }
        catch (Exception ex)
        {
            _errorCollector.Collect(
                ErrorCodes.VisionConnectFailed,
                $"视觉激发点规划执行失败：{ex.Message}",
                exception: ex);
            _ui.Invoke(() => LastStatus = "激发点规划失败（详见报警面板）");
        }
        finally
        {
            _ui.Invoke(() => IsBusy = false);
        }
    }
}
