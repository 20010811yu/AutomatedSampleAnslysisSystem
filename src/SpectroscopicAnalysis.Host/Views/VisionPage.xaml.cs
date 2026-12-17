using System.Windows;
using System.Windows.Controls;
using SpectroscopicAnalysis.Host.Vision;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>
/// 视觉页代码后置（严格遵循开发规范 3.3：仅承载纯视觉行为——把 VmRenderControl 挂接/摘除到
/// 视觉方案服务，由服务在其上绑定流程渲染源，画面进程内原生渲染；严禁包含任何业务逻辑）。
/// 历史方案说明：面板子进程 JPEG 自绘（及更早的跨进程 SetParent 窗口嵌入）已废弃，
/// 2026-12-17 起改为 VisionMaster SDK 进程内运行 + VmRenderControl 原生显示。
/// </summary>
public partial class VisionPage : UserControl
{
    private bool _attached;

    public VisionPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>挂接渲染控件：服务随后在其上补绑当前流程渲染源（页面可能晚于方案加载进入）。</summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_attached)
        {
            return;
        }

        App.GetRequiredService<IVisionSolutionService>().AttachRenderControl(Render);
        _attached = true;
    }

    /// <summary>摘除渲染控件：页面实例会被缓存复用（MainWindow 页面缓存），Unloaded 也会在切页时触发，
    /// 摘除后服务清空渲染源引用，避免持有已脱离视觉树的控件。</summary>
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_attached)
        {
            return;
        }

        App.GetRequiredService<IVisionSolutionService>().DetachRenderControl();
        _attached = false;
    }
}
