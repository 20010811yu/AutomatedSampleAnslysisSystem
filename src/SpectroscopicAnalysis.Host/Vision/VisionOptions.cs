using System.IO;
using SpectroscopicAnalysis.Host.LoggingAlarm;
// Linq/集合表达式经 ImplicitUsings 全局引入

namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>
/// 海康 VisionMaster 视觉模块配置（绑定 appsettings.json "Vision" 节）。
/// VisionMaster 4.4.0 SDK 仅支持 .NET Framework 进程内运行，主程序（net48 x64）经
/// <see cref="VmInProcessSolutionService"/> 进程内承载方案加载与渲染（2026-12-17 起废弃面板子进程）。
/// </summary>
public sealed class VisionOptions
{
    /// <summary>海康 VisionMaster 安装根目录（进程内 SDK 运行依赖其安装环境与加密狗）。</summary>
    public string VmInstallDir { get; set; } = @"D:\VisionMaster4.4.0";

    /// <summary>默认 .sol 视觉方案文件路径（留空则启动仅待命，由视觉页手动选择加载）。</summary>
    public string SolutionPath { get; set; } = string.Empty;

    /// <summary>视觉方案密码（无密码留空）。</summary>
    public string SolutionPassword { get; set; } = string.Empty;

    /// <summary>方案加载后默认绑定到渲染控件的流程名（留空则自动选首个流程）。</summary>
    public string DefaultProcedureName { get; set; } = string.Empty;

    /// <summary>表面识别流程名（视觉页「表面识别」手动触发执行；留空按流程名含"表面"自动匹配，退化为首个流程）。</summary>
    public string SurfaceProcedureName { get; set; } = string.Empty;

    /// <summary>激发点规划流程名（视觉页「激发点规划」手动触发执行；留空按流程名含"激发"自动匹配，退化为首个流程）。</summary>
    public string IgnitionPlanProcedureName { get; set; } = string.Empty;

    /// <summary>激发点规划输出坐标键名单（单次执行后按此名单逐个尝试取值回传，单位 mm；
    /// SDK 无输出枚举 API，方案输出名各异时在此登记，缺省 ["X","Y"]）。</summary>
    public List<string> IgnitionOutputKeys { get; set; } = ["X", "Y"];

    /// <summary>宿主启动时是否自动加载 <see cref="SolutionPath"/> 指定的方案。</summary>
    public bool AutoLoadOnStartup { get; set; }

    /// <summary>机器人 CAMER_READY 触发拍照：表面识别流程执行完成后相机灯保持点亮的时长（毫秒；
    /// 到点关灯并向机器人回 CAMER_OK，默认 3000）。</summary>
    public int RobotCaptureLightHoldMs { get; set; } = 3_000;

    /// <summary>校验配置格式合法性（允许留空或当前未安装；仅拦截非法路径字符与非法时长，避免运行时路径拼接异常）。</summary>
    public void Validate()
    {
        if (RobotCaptureLightHoldMs < 0)
        {
            throw new InvalidOperationException(
                $"[{ErrorCodes.VisionSolutionLoadFailed}] Vision:RobotCaptureLightHoldMs 须 ≥0（当前 {RobotCaptureLightHoldMs}）");
        }

        if (string.IsNullOrWhiteSpace(VmInstallDir))
        {
            return;
        }

        if (VmInstallDir.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            throw new InvalidOperationException(
                $"[{ErrorCodes.VisionSolutionLoadFailed}] Vision:VmInstallDir 含非法路径字符：{VmInstallDir}");
        }
    }
}
