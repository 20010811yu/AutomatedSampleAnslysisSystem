using SpectroscopicAnalysis.Host.Data.Models;

namespace SpectroscopicAnalysis.Host.SampleManager;

/// <summary>
/// 货架目录：静态布局常量 + 可用架位查询（注册下拉选择用）。
/// 货架A（5 行 × 5 列，架位码 A01–A25）+ 货架B（8 行 × 4 列，架位码 B01–B32），
/// 均按行优先连续编号；行以数字 1 起始（示意图行标签 1、2、3…）。
/// 架位无独立表，占用即样品库中 RackPosition 的出现。
/// </summary>
public static class RackDirectory
{
    /// <summary>货架A 行数（行标签 1–5）。</summary>
    public const int RackARows = 5;

    /// <summary>货架A 每行列数。</summary>
    public const int RackAColumns = 5;

    /// <summary>货架B 行数（行标签 1–8）。</summary>
    public const int RackBRows = 8;

    /// <summary>货架B 每行列数。</summary>
    public const int RackBColumns = 4;

    /// <summary>货架A 行标签（与控制台货架示意一致）。</summary>
    public static readonly string[] RackARowLabels = { "1", "2", "3", "4", "5" };

    /// <summary>货架B 行标签（与控制台货架示意一致）。</summary>
    public static readonly string[] RackBRowLabels = { "1", "2", "3", "4", "5", "6", "7", "8" };

    /// <summary>货架A 全部架位码（A01–A25，行优先连续编号）。</summary>
    public static IReadOnlyList<string> RackAPositions { get; } =
        GeneratePositions('A', RackARows, RackAColumns).ToList();

    /// <summary>货架B 全部架位码（B01–B32，行优先连续编号）。</summary>
    public static IReadOnlyList<string> RackBPositions { get; } =
        GeneratePositions('B', RackBRows, RackBColumns).ToList();

    /// <summary>全部架位码（货架A + 货架B，行优先排序）。</summary>
    public static IReadOnlyList<string> AllPositions { get; } =
        RackAPositions.Concat(RackBPositions).ToList();

    /// <summary>
    /// 查询当前可用（空闲）架位：全布局减去标样库已占用的 RackPosition。
    /// 生产样不再绑定架位（Production_Sample 无货架列），不参与占用。
    /// 超出新编号范围的既有架位码（如旧 E05）视为占用，不参与生成。
    /// </summary>
    public static IReadOnlyList<string> AvailablePositions(IEnumerable<SctSample> sctSamples)
    {
        var occupied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in sctSamples)
        {
            if (!string.IsNullOrEmpty(s.RackPosition))
            {
                occupied.Add((s.RackPosition ?? string.Empty).Trim());
            }
        }

        return AllPositions.Where(code => !occupied.Contains(code)).ToList();
    }

    /// <summary>按 前缀 + 行优先连续序号 生成架位码（如 A01–A25）。</summary>
    private static IEnumerable<string> GeneratePositions(char prefix, int rows, int columns)
    {
        var total = rows * columns;
        for (var i = 1; i <= total; i++)
        {
            yield return $"{prefix}{i:00}";
        }
    }
}
