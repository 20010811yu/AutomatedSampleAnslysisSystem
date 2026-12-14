using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>
/// 海康 VMRender 渲染视口宿主（纯视图层控件，开发规范 3.3：code-behind 仅纯视觉承载，不含业务逻辑）。
/// 首次 Loaded 时实例化 <c>VMControls.WPF.Release.VmRenderControl</c> 并跨页面切换复用；
/// 借助 <see cref="MethodImplOptions.NoInlining"/> 隔离 SDK 类型加载，确保缺少 VisionMaster 运行时或加密狗时
/// 异常被可靠捕获、上报错误链并平滑降级为占位区，不导致视觉页崩溃。
/// </summary>
public partial class VmRenderViewport : UserControl
{
    /// <summary>持有的真机渲染控件实例（用 object 存储以隔离非 SDK 环境的类加载）。</summary>
    private object? _renderControl;

    /// <summary>幂等初始化守卫（MainWindow 缓存页面实例，来回切换导航会重复触发 Loaded）。</summary>
    private bool _initialized;

    /// <summary>渲染控件挂载就绪通知（供外层页面转发到 ViewModel 展示纯文本状态）。</summary>
    public event Action<string>? RenderReady;

    /// <summary>渲染控件初始化失败通知（不吞异常，供外层页面转发至 ViewModel 进统一错误链）。</summary>
    public event Action<string, Exception?>? RenderFailed;

    public VmRenderViewport()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Dispatcher.ShutdownStarted += OnDispatcherShutdownStarted;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        MountRenderControl();
    }

    /// <summary>尝试实例化并挂载 VmRenderControl；失败时切换降级占位区并上报异常。</summary>
    private void MountRenderControl()
    {
        LoadingHint.Visibility = Visibility.Collapsed;

#if HAS_VISIONMASTER_SDK
        try
        {
            var control = CreateVmRenderControl();
            _renderControl = control;
            RenderHost.Content = control;
            FallbackPanel.Visibility = Visibility.Collapsed;
            RenderReady?.Invoke("VMRender 渲染控件已就绪（当前未绑定图像源）");
        }
        catch (Exception ex)
        {
            ShowFallback($"渲染控件初始化失败：{ex.Message}", ex);
        }
#else
        ShowFallback("编译环境未检测到海康 VisionMaster SDK，当前以占位模式显示。", null);
#endif
    }

    /// <summary>显示降级占位信息并向上层发出失败信号。</summary>
    private void ShowFallback(string reason, Exception? exception)
    {
        RenderHost.Content = null;
        FallbackReasonText.Text = reason;
        FallbackPanel.Visibility = Visibility.Visible;
        RenderFailed?.Invoke(reason, exception);
    }

    /// <summary>清空当前渲染画面（纯视图能力，预留给后续图像源接入使用）。</summary>
    public void ClearDisplay()
    {
#if HAS_VISIONMASTER_SDK
        if (_renderControl is not null)
        {
            ClearVmRenderControl(_renderControl);
        }
#endif
    }

    /// <summary>绑定视觉流程/相机模块源（纯视图能力，预留给后续真机方案加载接入使用）。</summary>
    public void BindModuleSource(object? moduleSource)
    {
#if HAS_VISIONMASTER_SDK
        if (_renderControl is not null)
        {
            BindVmModuleSource(_renderControl, moduleSource);
        }
#endif
    }

    /// <summary>应用退出时释放非托管渲染句柄。</summary>
    private void OnDispatcherShutdownStarted(object? sender, EventArgs e)
    {
        Dispatcher.ShutdownStarted -= OnDispatcherShutdownStarted;
        DisposeRenderControl();
    }

    private void DisposeRenderControl()
    {
#if HAS_VISIONMASTER_SDK
        if (_renderControl is null)
        {
            return;
        }

        try
        {
            DisposeVmRenderControl(_renderControl);
        }
        catch (Exception ex)
        {
            // 应用退出清理期异常不吞，经事件留痕
            RenderFailed?.Invoke($"释放 VMRender 资源异常：{ex.Message}", ex);
        }
        finally
        {
            _renderControl = null;
            RenderHost.Content = null;
        }
#endif
    }

#if HAS_VISIONMASTER_SDK
    /// <summary>独立方法禁止内联：防止缺运行时 DLL 时 JIT 在进入 try/catch 前抛出 FileNotFoundException。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static FrameworkElement CreateVmRenderControl()
    {
        var control = new VMControls.WPF.Release.VmRenderControl
        {
            CoordinateInfoVisible = true,
        };
        control.SetRenderToolbarVisible(true);
        return control;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ClearVmRenderControl(object instance)
    {
        if (instance is VMControls.WPF.Release.VmRenderControl control)
        {
            control.ClearDisplayView();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void BindVmModuleSource(object instance, object? moduleSource)
    {
        if (instance is VMControls.WPF.Release.VmRenderControl control)
        {
            control.ModuleSource = moduleSource as VMControls.Interface.IVmModule;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DisposeVmRenderControl(object instance)
    {
        if (instance is VMControls.WPF.Release.VmRenderControl control)
        {
            control.Dispose();
        }
    }
#endif
}
