using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Host.Views;

/// <summary>
/// 视觉页代码后置（严格遵循开发规范 3.3：仅承载纯视觉行为——把面板回传的 JPEG 帧解码为图像
/// 并显示在自绘视口；严禁包含任何业务逻辑。取图与方案执行在面板进程内完成，解码显示在本页）。
/// 历史方案说明：窗口嵌入（跨进程 SetParent）会破坏 VmRenderControl 的 D3D 渲染，已废弃。
/// </summary>
public partial class VisionPage : UserControl
{
    private VisionViewModel? _viewModel;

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
            if (_viewModel.LatestFrame is { } frame)
            {
                _ = ShowFrameAsync(frame);
            }
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(VisionViewModel.LatestFrame):
                if (_viewModel?.LatestFrame is { } frame)
                {
                    _ = ShowFrameAsync(frame);
                }
                else
                {
                    FrameImage.Source = null; // 清空画面
                }

                break;
            case nameof(VisionViewModel.ViewScale):
                if (_viewModel is not null)
                {
                    FrameImage.LayoutTransform = new ScaleTransform(_viewModel.ViewScale, _viewModel.ViewScale);
                }

                break;
        }
    }

    /// <summary>后台线程解码 JPEG 并冻结后回 UI 线程显示（解码不阻塞界面，BitmapImage 跨线程需 Freeze）。</summary>
    private async Task ShowFrameAsync(byte[] jpeg)
    {
        try
        {
            var bitmap = await Task.Run(() =>
            {
                var image = new BitmapImage();
                using var stream = new MemoryStream(jpeg);
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze(); // 冻结后可跨线程传递到 UI
                return image;
            });

            FrameImage.Source = bitmap;
        }
        catch (Exception)
        {
            // 帧解码失败（数据截断等）保持上一帧画面即可，不构成错误链事件
        }
    }
}
