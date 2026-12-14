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
/// 并显示在自绘视口、多路输出按键切换、缩放变换；严禁包含任何业务逻辑）。
/// 历史方案说明：窗口嵌入（跨进程 SetParent）会破坏 VmRenderControl 的 D3D 渲染，已废弃。
/// </summary>
public partial class VisionPage : UserControl
{
    private VisionViewModel? _viewModel;

    /// <summary>已解码帧缓存（键=输出图像键；避免每次到达重复解码同一键的历史帧）。</summary>
    private readonly Dictionary<string, BitmapImage> _decodedFrames = new();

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
            _viewModel.KeyedFrameArrived += OnKeyedFrameArrived;
            foreach (var pair in _viewModel.Frames)
            {
                _ = ShowFrameAsync(pair.Key, pair.Value);
            }

            if (_viewModel.SelectedFrameKey is { } key)
            {
                ShowCachedFrame(key);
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
                    // 单路兼容：默认键帧同时经 LatestFrame 通知
                    _ = ShowFrameAsync(FrameworkDefaultKey, frame);
                }
                else
                {
                    FrameImage.Source = null; // 清空画面
                }

                break;
            case nameof(VisionViewModel.SelectedFrameKey):
                if (_viewModel?.SelectedFrameKey is { } key)
                {
                    ShowCachedFrame(key);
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

    private const string FrameworkDefaultKey = "ImageData";

    /// <summary>单路兼容：解码指定键帧并入缓存后显示。</summary>
    private async Task ShowFrameAsync(string key, byte[] jpeg)
    {
        var bitmap = await DecodeAsync(jpeg);
        if (bitmap is not null)
        {
            _decodedFrames[key] = bitmap;
            FrameImage.Source = bitmap;
        }
    }

    /// <summary>键控帧到达：后台解码入缓存；若正显示该键则立即刷新画面。</summary>
    private async void OnKeyedFrameArrived(string key, byte[] jpeg)
    {
        var bitmap = await DecodeAsync(jpeg);
        if (bitmap is null)
        {
            return;
        }

        _decodedFrames[key] = bitmap;
        if (_viewModel?.SelectedFrameKey == key)
        {
            FrameImage.Source = bitmap;
        }
    }

    /// <summary>切换显示已缓存的解码帧（未解码时忽略，等下一帧到达自动刷新）。</summary>
    private void ShowCachedFrame(string key)
    {
        if (_decodedFrames.TryGetValue(key, out var bitmap))
        {
            FrameImage.Source = bitmap;
        }
    }

    /// <summary>后台线程解码 JPEG 并冻结（BitmapImage 跨线程需 Freeze；失败保持上一帧）。</summary>
    private static async Task<BitmapImage?> DecodeAsync(byte[] jpeg)
    {
        try
        {
            return await Task.Run(() =>
            {
                var image = new BitmapImage();
                using var stream = new MemoryStream(jpeg);
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            });
        }
        catch (Exception)
        {
            return null; // 帧解码失败（数据截断等）保持上一帧画面即可，不构成错误链事件
        }
    }
}
