namespace SpectroscopicAnalysis.Host.Vision;

/// <summary>
/// 流程名解析（显式配置名 → 流程名含关键字 → 首个流程兜底）。
/// 视觉页手动触发（表面识别/激发点规划）与机器人 CAMER_READY 触发拍照共用同一规则，
/// 保证两条路径对同一配置解析到同一流程。
/// </summary>
internal static class VisionProcedureResolver
{
    /// <summary>按配置解析目标流程名；方案内无流程返回 null。</summary>
    public static string? Resolve(IReadOnlyList<string> procedures, string? configuredName, string keyword)
    {
        if (procedures.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(configuredName) && procedures.Contains(configuredName))
        {
            return configuredName;
        }

        return procedures.FirstOrDefault(p => p.Contains(keyword, StringComparison.Ordinal))
            ?? procedures[0];
    }
}
