using System;
using System.Windows;
using System.Windows.Media;

namespace VmVisionPanel;

/// <summary>视觉面板进程入口（.NET Framework 4.6.1 宿主：VisionMaster 4.4.0 SDK 仅支持 Framework 进程内运行）。</summary>
public partial class App : Application
{
    /// <summary>显式创建主窗口：App.xaml 无 StartupUri（ShutdownMode=OnExplicitShutdown），
    /// 若不在此处实例化 MainWindow，进程仅空转消息泵——管道握手代码（SourceInitialized→StartLink）永不执行，
    /// 宿主侧等待面板上报句柄直到超时。</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 强制软件渲染：本进程窗口会被宿主 SetParent 跨进程 reparent，硬件渲染目标（D3D）在此场景下
        // 可能失效——表现为控件 WPF 层小部件正常绘制、图像视图（原生 D2D/D3D 引擎）始终空白。
        // 软件渲染绕过 GPU 表面共享问题；性能对工业静态/低速图像显示可接受。若验证后需恢复 GPU 性能再做成配置项。
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        // 全局异常兜底：SDK 加载失败等原因需落盘可查（AppDomain/Dispatcher 双覆盖）
        DispatcherUnhandledException += (_, ex) =>
        {
            global::VmVisionPanel.MainWindow.Dbg("dispatcher exception: " + ex.Exception);
            ex.Handled = false;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
            global::VmVisionPanel.MainWindow.Dbg("unhandled exception: " + ex.ExceptionObject);

        var window = new MainWindow();
        window.Show();
        global::VmVisionPanel.MainWindow.Dbg("mainwindow shown");
    }
}
