using System.IO;
using SpectroscopicAnalysis.Host.LoggingAlarm;
// Linq/集合表达式经 ImplicitUsings 全局引入

namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>
/// 海康 VisionMaster 视觉模块配置（绑定 appsettings.json "Vision" 节）。
/// VisionMaster 4.4.0 SDK 仅支持 .NET Framework 进程内运行，主程序（.NET 10）经
/// <see cref="VmPanelBridgeService"/> 桥接独立视觉面板进程（tools/VmVisionPanel，net48）实现渲染与方案加载。
/// </summary>
public sealed class VisionOptions
{
    /// <summary>海康 VisionMaster 安装根目录（面板进程运行依赖其安装环境与加密狗；主程序自身不加载 SDK）。</summary>
    public string VmInstallDir { get; set; } = @"D:\VisionMaster4.4.0";

    /// <summary>视觉面板进程可执行文件路径（相对程序运行目录；net48 面板承载 VmRenderControl 与方案加载）。</summary>
    public string PanelExecutablePath { get; set; } = @"VmVisionPanel\VmVisionPanel.exe";

    /// <summary>等待视觉面板进程建立管道连接并上报窗口句柄的超时（毫秒）。</summary>
    public int PanelConnectTimeoutMs { get; set; } = 15000;

    /// <summary>默认 .sol 视觉方案文件路径（留空则启动仅待命，由视觉页手动选择加载）。</summary>
    public string SolutionPath { get; set; } = string.Empty;

    /// <summary>视觉方案密码（无密码留空）。</summary>
    public string SolutionPassword { get; set; } = string.Empty;

    /// <summary>方案加载后默认绑定到渲染控件的流程名（留空则自动选首个流程）。</summary>
    public string DefaultProcedureName { get; set; } = string.Empty;

    /// <summary>流程输出图像键列表（自绘显示；SDK 无输出枚举 API，按此候选名单逐个尝试取图回传，
    /// 流程有多路输出图像时宿主按键切换显示；默认 ["ImageData"]，留空自动回退默认值）。</summary>
    public List<string> FrameImageKeys { get; set; } = ["ImageData"];

    /// <summary>宿主启动时是否自动加载 <see cref="SolutionPath"/> 指定的方案。</summary>
    public bool AutoLoadOnStartup { get; set; }

    /// <summary>校验配置格式合法性（允许留空或当前未安装；仅拦截非法路径字符，避免运行时路径拼接异常）。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(VmInstallDir))
        {
            return;
        }

        if (VmInstallDir.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            throw new InvalidOperationException(
                $"[{ErrorCodes.VisionSolutionLoadFailed}] Vision:VmInstallDir 含非法路径字符：{VmInstallDir}");
        }

        // 输出图像键候选名单清洗：去空白项；全空回退默认单键（避免面板侧空转）
        FrameImageKeys = FrameImageKeys
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .ToList();
        if (FrameImageKeys.Count == 0)
        {
            FrameImageKeys = ["ImageData"];
        }
    }
}
