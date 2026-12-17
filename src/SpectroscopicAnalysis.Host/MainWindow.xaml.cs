using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using SpectroscopicAnalysis.Host.ViewModels;
using SpectroscopicAnalysis.Host.Views;

namespace SpectroscopicAnalysis.Host;

/// <summary>
/// 主窗口（组合根装配 DataContext）。页面承载采用"按 ViewModel 缓存视图实例"策略：
/// 每个页面仅在首次进入时构建一次视觉树，切换导航仅复用实例（避免整页 DataGrid 重建导致的切换卡顿）。
/// 纯视图层行为：仅做 VM→View 映射与实例复用，不含任何业务逻辑（开发规范 3.3）。
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>页面缓存（键 = 页面 ViewModel 实例；页面与 VM 一一对应）。</summary>
    private readonly Dictionary<object, UserControl> _pageCache = new();

    private MainViewModel? _navSource;

    /// <summary>退出流程是否已启动（防 Closing/OnExit 双路径重入）。</summary>
    private bool _exitStarted;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        // 拦截窗口关闭：销毁视觉树里的 VmRenderControl 原生子窗口会死锁（Application shutting down
        // 都不会触发，后台进程永久残留）——故在 WPF 销毁视觉树之前取消关闭、立即隐藏窗口，
        // 由 App 在后台线程完成宿主清理后内核级强杀进程（App.RequestApplicationExit）。
        Closing += (_, e) =>
        {
            if (_exitStarted)
            {
                return; // 二次 Closing（如 SessionEnding 触发的 Shutdown）放行
            }

            _exitStarted = true;
            e.Cancel = true;
            Hide(); // 立即视觉消失，用户感知等同已退出
            App.RequestApplicationExit();
        };
        // 首帧渲染完成后再预挂载视觉页：VmRenderControl 构造含 SDK 探测 + 原生渲染层初始化（实测十余秒），
        // 若在首帧前同步执行会阻塞首次布局渲染，窗口显示后呈现长时间白屏
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            PreloadVisionPage);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_navSource is not null)
        {
            _navSource.PropertyChanged -= NavSourcePropertyChanged;
        }

        _navSource = e.NewValue as MainViewModel;
        if (_navSource is not null)
        {
            _navSource.PropertyChanged += NavSourcePropertyChanged;
            ShowPage(_navSource.CurrentViewModel);
        }
    }

    private void NavSourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.CurrentViewModel) && _navSource is not null)
        {
            ShowPage(_navSource.CurrentViewModel);
        }
    }

    /// <summary>展示目标页（缓存未命中时构建一次并绑定 DataContext）。</summary>
    private void ShowPage(ObservableObject? viewModel)
    {
        if (viewModel is null)
        {
            PageHost.Content = null;
            return;
        }

        if (!_pageCache.TryGetValue(viewModel, out var page))
        {
            page = CreatePage(viewModel);
            page.DataContext = viewModel;
            _pageCache[viewModel] = page;
        }

        PageHost.Content = page;
    }

    /// <summary>启动即把视觉页预挂载到隐藏容器（Hidden 参与布局，保证 VmRenderControl 原生窗口创建与 Loaded 触发，
    /// 页面 Loaded 即把渲染控件挂接到进程内视觉服务补绑流程渲染源）；页面实例写入缓存，导航时由 ShowPage 复用并移回 PageHost。</summary>
    private void PreloadVisionPage()
    {
        if (_navSource is null)
        {
            return;
        }

        var visionVm = FindVisionViewModel(_navSource.NavItems);
        if (visionVm is null || _pageCache.ContainsKey(visionVm))
        {
            return;
        }

        var page = CreatePage(visionVm);
        page.DataContext = visionVm;
        _pageCache[visionVm] = page;
        PreloadHost.Content = page;
    }

    /// <summary>从导航树（含分组 Children）中查找视觉页 ViewModel。</summary>
    private static VisionViewModel? FindVisionViewModel(IEnumerable<NavItem> items)
    {
        foreach (var item in items)
        {
            if (item.Target is VisionViewModel visionVm)
            {
                return visionVm;
            }

            if (item.Children is not null)
            {
                var found = FindVisionViewModel(item.Children);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    /// <summary>VM→View 映射（与 App.xaml 的 DataTemplate 一一对应；新增页面两处同步登记）。</summary>
    private static UserControl CreatePage(ObservableObject viewModel) => viewModel switch
    {
        ProductionMonitorViewModel => new ProductionMonitorPage(),
        ConsoleViewModel => new ConsolePage(),
        SamplesViewModel => new SamplesPage(),
        SctViewModel => new SctPage(),
        CoefficientsViewModel => new CoefficientsPage(),
        VisionViewModel => new VisionPage(),
        DebugViewModel => new DebugPage(),
        SpectrometerDebugViewModel => new SpectrometerDebugPage(),
        SettingsViewModel => new SettingsPage(),
        _ => throw new ArgumentException($"未登记的页面 ViewModel：{viewModel.GetType().Name}"),
    };
}
