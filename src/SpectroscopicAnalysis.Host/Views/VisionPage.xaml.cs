using System.Windows.Controls;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>视觉页（InitializeComponent + 渲染宿主生命周期纯视觉信号转发，业务逻辑全在 VisionViewModel——开发规范 3.3）。</summary>
public partial class VisionPage : UserControl
{
    public VisionPage()
    {
        InitializeComponent();
        RenderViewport.RenderReady += status => (DataContext as VisionViewModel)?.ReportRenderReady(status);
        RenderViewport.RenderFailed += (reason, ex) => (DataContext as VisionViewModel)?.ReportRenderFailed(reason, ex);
    }
}
