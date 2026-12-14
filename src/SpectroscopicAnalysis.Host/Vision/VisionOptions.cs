using System.IO;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>
/// 海康 VisionMaster 视觉模块配置（绑定 appsettings.json "Vision" 节）。
/// 缺省目录指向现场标准安装路径；目录在非真机环境下不存在时不阻断应用启动（渲染宿主自动降级为占位提示）。
/// </summary>
public sealed class VisionOptions
{
    /// <summary>海康 VisionMaster 安装根目录（如 D:\VisionMaster4.4.0；留空表示禁用真机渲染解析）。</summary>
    public string VmInstallDir { get; set; } = @"D:\VisionMaster4.4.0";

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
    }
}
