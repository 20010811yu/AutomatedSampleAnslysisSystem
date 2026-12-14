using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>
/// 视觉页代码后置（严格遵循开发规范 3.3：仅承载纯视觉行为——把视觉面板进程窗口嵌入渲染区、
/// 随面板句柄变化重新挂接；严禁包含任何业务逻辑。渲染与方案执行均在面板进程内完成）。
/// </summary>
public partial class VisionPage : UserControl
{
    private VisionViewModel? _viewModel;
    private PanelEmbedHost? _embedHost;
    private long _attachedPanelHandle;

    public VisionPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = e.NewValue as VisionViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            TryAttachPanel(_viewModel.RenderPanelHandle);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VisionViewModel.RenderPanelHandle) && _viewModel is not null)
        {
            TryAttachPanel(_viewModel.RenderPanelHandle);
        }
    }

    /// <summary>面板句柄就绪后创建嵌入宿主并挂接面板窗口（幂等；句柄失效时解除旧挂接）。</summary>
    private void TryAttachPanel(long panelHandle)
    {
        try
        {
            if (panelHandle <= 0)
            {
                _embedHost?.DetachPanel();
                _attachedPanelHandle = 0;
                return;
            }

            if (_embedHost is null)
            {
                _embedHost = new PanelEmbedHost();
                RenderHostBorder.Child = _embedHost;
            }

            if (_attachedPanelHandle != panelHandle)
            {
                _embedHost.DetachPanel();
                _attachedPanelHandle = panelHandle;
            }

            _embedHost.AttachPanel(new IntPtr(panelHandle));
        }
        catch (Exception ex)
        {
            _viewModel?.ReportRenderControlInitError("嵌入视觉面板画面失败", ex);
        }
    }
}
