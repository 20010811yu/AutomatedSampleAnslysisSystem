using SpectroscopicAnalysis.Host.Data.Models;

using SpectroscopicAnalysis.Host.Compatibility;
namespace SpectroscopicAnalysis.Host.Correction;

/// <summary>
/// 成分标准判定模块（生产样合格判定；判级标准对照见 docs/上位机任务清单 与 GB/T 标准对照表）：
/// 运行时标准数据源为 SQLite 表 Grading_Standard（启动加载 + 界面新增/删除即时调用 LoadFrom 刷新）；
/// CreateInitialStandards() 提供首次建表初始化的 51 个具体牌号（纯铝 8 + 铸造铝 43）及无库单元测试默认快照。
/// </summary>
public static class CompositionStandards
{
    /// <summary>纯铝样（原铝/重熔用铝锭，GB/T 1196）在 AlloyType 中的类别前缀约定（如"纯铝"或"纯铝-Al99.70"）：以该前缀开头即按纯铝限值自动定级判定。</summary>
    public const string RawAluminumAlloyPrefix = "纯铝";

    /// <summary>铸造铝合金样在 AlloyType 中的类别前缀约定（如"铸造铝-ZL104-S"）：以该前缀开头按合金代号判定。</summary>
    public const string CastingAlloyPrefix = "铸造铝";

    /// <summary>变形铝合金样在 AlloyType 中的类别前缀约定（如"变形铝-6061"）。</summary>
    public const string WroughtAlloyPrefix = "变形铝";

    /// <summary>注册表单"铝锭类型"选项（生产样/检查样/控样共用；判级标准录入情况见 CategoryStandardNames）。</summary>
    public static readonly IReadOnlyList<string> IngotCategoryOptions =
        [RawAluminumAlloyPrefix, CastingAlloyPrefix, WroughtAlloyPrefix];

    /// <summary>注册表单下拉选项（Code+Display 成对；用 record 而非命名元组——WPF DisplayMemberPath/SelectedValuePath
    /// 靠反射取公共属性，元组字段非属性会静默绑定失败、下拉空白）。</summary>
    public sealed record AlloyOption(string Code, string Display);

    /// <summary>变形铝默认常见牌号选项（GB/T 3190 常用牌号种子清单；数据库中新增的变形铝牌号会自动合并进下拉）。</summary>
    private static readonly IReadOnlyList<AlloyOption> DefaultWroughtAlloyGradeChoices =
    [
        new AlloyOption("1060", "1060"),
        new AlloyOption("1050A", "1050A"),
        new AlloyOption("1100", "1100"),
        new AlloyOption("2A12", "2A12"),
        new AlloyOption("3003", "3003"),
        new AlloyOption("3004", "3004"),
        new AlloyOption("5052", "5052"),
        new AlloyOption("5083", "5083"),
        new AlloyOption("5754", "5754"),
        new AlloyOption("6061", "6061"),
        new AlloyOption("6063", "6063"),
        new AlloyOption("6082", "6082"),
        new AlloyOption("7075", "7075"),
        new AlloyOption("8011", "8011"),
    ];

    /// <summary>运行时标准快照（由数据库表 Grading_Standard 驱动，volatile 原子切换保证多线程读安全）。</summary>
    private sealed class StandardsSnapshot
    {
        public required IReadOnlyList<GradeLimits> RawAluminumGrades { get; init; }
        public required IReadOnlyList<AlloyOption> RawAluminumGradeChoices { get; init; }
        public required IReadOnlyDictionary<string, CastingAlloyLimits> CastingAlloys { get; init; }
        public required IReadOnlyList<AlloyOption> CastingAlloyChoices { get; init; }
        public required IReadOnlyList<AlloyOption> WroughtAlloyGradeChoices { get; init; }
        public required IReadOnlyDictionary<string, GradingStandard> WroughtCustomStandards { get; init; }
    }

    private static volatile StandardsSnapshot _snapshot = BuildSnapshot(CreateInitialStandards());

    /// <summary>铸造铝合金二级"牌号"选项（动态反映 Grading_Standard 表当前铸造铝牌号）。</summary>
    public static IReadOnlyList<AlloyOption> CastingAlloyChoices => _snapshot.CastingAlloyChoices;

    /// <summary>纯铝牌号选项（动态反映 Grading_Standard 表当前纯铝牌号顺序）。</summary>
    public static IReadOnlyList<AlloyOption> RawAluminumGradeChoices => _snapshot.RawAluminumGradeChoices;

    /// <summary>变形铝牌号选项（默认常见牌号 + Grading_Standard 表中已录入的自定义变形铝牌号）。</summary>
    public static IReadOnlyList<AlloyOption> WroughtAlloyGradeChoices => _snapshot.WroughtAlloyGradeChoices;

    /// <summary>纯铝限值表（按 SortOrder 升序；定级按此序从高纯度到低纯度）。</summary>
    internal static IReadOnlyList<GradeLimits> RawAluminumGrades => _snapshot.RawAluminumGrades;

    /// <summary>判断合金字符串是否属于纯铝（未知牌号 "纯铝" 或已定级/标样 "纯铝-Al99.xx"）。</summary>
    public static bool IsRawAluminumAlloy(string? alloyType)
    {
        var trimmed = alloyType?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        return string.Equals(trimmed, RawAluminumAlloyPrefix, StringComparison.Ordinal)
            || (trimmed ?? string.Empty).StartsWith($"{RawAluminumAlloyPrefix}-", StringComparison.Ordinal);
    }

    /// <summary>
    /// SCT 类型标准化与控制检查的合金匹配规则：
    /// 纯铝按大类匹配（未知牌号 "纯铝" 与任意具体纯铝牌号 "纯铝-Al99.xx" 互通，无需精确到具体牌号）；
    /// 铸造铝/变形铝等其余合金严格按精确字符串相等匹配。
    /// </summary>
    public static bool IsAlloyScheduleMatch(string? candidateAlloy, string? targetAlloy)
    {
        var candidate = candidateAlloy?.Trim();
        var target = targetAlloy?.Trim();
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(target))
        {
            return false;
        }

        if (IsRawAluminumAlloy(candidate) && IsRawAluminumAlloy(target))
        {
            return true;
        }

        return string.Equals(candidate, target, StringComparison.Ordinal);
    }

    /// <summary>返回当前标准快照中最宽松的纯铝档位（按 MinAl 最小、杂质总和上限最大选取，即 Al99.00；空表返回 null）。</summary>
    internal static GradeLimits? GetWidestRawAluminumGrade() =>
        RawAluminumGrades
            .OrderBy(g => g.MinAl)
            .ThenByDescending(g => g.TotalImpurityLimit.Limit)
            .FirstOrDefault();

    /// <summary>铸造铝合金限值表（键含规范代号与可选别名）。</summary>
    internal static IReadOnlyDictionary<string, CastingAlloyLimits> CastingAlloys => _snapshot.CastingAlloys;

    /// <summary>变形铝自定义限值表（来自 Grading_Standard 表的变形铝记录，按牌号忽略大小写索引）。</summary>
    internal static IReadOnlyDictionary<string, GradingStandard> WroughtCustomStandards => _snapshot.WroughtCustomStandards;

    /// <summary>按铝锭类别返回对应牌号选项（注册表单"牌号"下拉数据源；类别未匹配时返回空表）。</summary>
    public static IReadOnlyList<AlloyOption> GradeChoicesFor(string category) => category switch
    {
        var c when c == RawAluminumAlloyPrefix => RawAluminumGradeChoices,
        var c when c == CastingAlloyPrefix => CastingAlloyChoices,
        var c when c == WroughtAlloyPrefix => WroughtAlloyGradeChoices,
        _ => Array.Empty<AlloyOption>(),
    };

    /// <summary>用数据库表 Grading_Standard 的全量记录刷新运行时标准快照（启动加载与界面增删后调用）。</summary>
    public static void LoadFrom(IEnumerable<GradingStandard> standards)
    {
        Guard.NotNull(standards, nameof(standards));
        _snapshot = BuildSnapshot(standards);
    }

    /// <summary>恢复默认 51 个内置具体牌号快照（供无库单元测试重置状态使用）。</summary>
    public static void ResetToDefaults() => _snapshot = BuildSnapshot(CreateInitialStandards());

    /// <summary>类别 → 判级标准号对照（GB/T 7999 方法标准之外）；新增判定标准时用于默认建议标准号。</summary>
    public static readonly IReadOnlyDictionary<string, string> CategoryStandardNames = new Dictionary<string, string>
    {
        [WroughtAlloyPrefix] = "GB/T 3190",
        [CastingAlloyPrefix] = "GB/T 1173 / GB/T 8733",
        [RawAluminumAlloyPrefix] = "GB/T 1196",
    };

    /// <summary>牌号限值项：上限值与修约位数（修约比较法 GB/T 8170，修约位数与标准表列位数一致）。</summary>
    public sealed record LimitItem(double Limit, int Decimals);

    /// <summary>单个牌号的化学成分限值（质量分数 %）：Al 不小于 MinAl；元素上限 null = 该元素不设限（标准表中"—"）。</summary>
    public sealed record GradeLimits(
        string Grade,
        double MinAl,
        IReadOnlyDictionary<string, LimitItem> ElementLimits,
        LimitItem OtherSingleLimit,
        LimitItem TotalImpurityLimit,
        string StandardCode = "GB/T 1196-2023");

    private static GradingStandard CreateCastingStandard(
        int order, string code, string displayName, string? alias,
        double? otherSingle, int otherDec, double total, int totalDec,
        (string El, double Min, double Max, int Dec)[] mainRanges,
        (string El, double Max, int Dec)[] impurities,
        string standardCode = "GB/T 1173")
    {
        var dict = new Dictionary<string, ElementStandardSpec>();
        foreach (var (el, min, max, dec) in mainRanges)
        {
            dict[el] = new ElementStandardSpec(min, max, dec);
        }
        foreach (var (el, max, dec) in impurities)
        {
            // 防御性不覆盖主元素区间（例如 GB/T 1173 表 1 中 ZL402 Mn 为主元素）
            if (!dict.ContainsKey(el))
            {
                dict[el] = new ElementStandardSpec(null, max, dec);
            }
        }

        return new GradingStandard
        {
            Category = CastingAlloyPrefix,
            Grade = code,
            AlloyType = $"{CastingAlloyPrefix}-{code}",
            DisplayName = displayName,
            Alias = alias,
            StandardCode = standardCode,
            SortOrder = order,
            OtherSingleMax = otherSingle,
            OtherSingleDecimals = otherDec,
            TotalImpurityMax = total,
            TotalImpurityDecimals = totalDec,
            ElementLimits = dict,
        };
    }

    /// <summary>构造首次建表写入 Grading_Standard 的 51 个具体牌号（纯铝 8 个 + 铸造铝 43 个，不含泛化类别行）。</summary>
    public static IReadOnlyList<GradingStandard> CreateInitialStandards()
    {
        static GradingStandard Raw(
            int order, string grade, double minAl,
            double otherSingle, int otherDec, double total, int totalDec,
            params (string El, double Max, int Dec)[] elements)
        {
            var dict = new Dictionary<string, ElementStandardSpec>();
            foreach (var (el, max, dec) in elements)
            {
                dict[el] = new ElementStandardSpec(null, max, dec);
            }

            return new GradingStandard
            {
                Category = RawAluminumAlloyPrefix,
                Grade = grade,
                AlloyType = $"{RawAluminumAlloyPrefix}-{grade}",
                DisplayName = grade,
                StandardCode = "GB/T 1196-2023",
                SortOrder = order,
                AlMin = minAl,
                OtherSingleMax = otherSingle,
                OtherSingleDecimals = otherDec,
                TotalImpurityMax = total,
                TotalImpurityDecimals = totalDec,
                ElementLimits = dict,
            };
        }

        var list = new List<GradingStandard>
        {
            // 纯铝具体牌号 ×8（按纯度从高到低排序，E 系紧随同纯度普通牌号）
            Raw(1, "Al99.85", 99.85, 0.015, 3, 0.15, 2,
                ("Si", 0.08, 2), ("Fe", 0.12, 2), ("Cu", 0.005, 3), ("Ga", 0.03, 2), ("Mg", 0.02, 2), ("Zn", 0.025, 3), ("V", 0.02, 2), ("Ti", 0.02, 2)),
            Raw(2, "Al99.80", 99.80, 0.015, 3, 0.20, 2,
                ("Si", 0.09, 2), ("Fe", 0.14, 2), ("Cu", 0.005, 3), ("Ga", 0.03, 2), ("Mg", 0.02, 2), ("Zn", 0.03, 2), ("V", 0.03, 2), ("Ti", 0.02, 2)),
            Raw(3, "Al99.70", 99.70, 0.03, 2, 0.30, 2,
                ("Si", 0.10, 2), ("Fe", 0.20, 2), ("Cu", 0.007, 3), ("Ga", 0.03, 2), ("Mg", 0.02, 2), ("Zn", 0.03, 2), ("V", 0.03, 2), ("Ti", 0.02, 2)),
            Raw(4, "Al99.60", 99.60, 0.03, 2, 0.40, 2,
                ("Si", 0.16, 2), ("Fe", 0.25, 2), ("Cu", 0.01, 2), ("Ga", 0.03, 2), ("Mg", 0.03, 2), ("Zn", 0.03, 2), ("V", 0.03, 2), ("Ti", 0.03, 2)),
            Raw(5, "Al99.50", 99.50, 0.03, 2, 0.50, 2,
                ("Si", 0.22, 2), ("Fe", 0.30, 2), ("Cu", 0.02, 2), ("Ga", 0.03, 2), ("Mg", 0.05, 2), ("Zn", 0.05, 2), ("V", 0.03, 2), ("Ti", 0.03, 2)),
            Raw(6, "Al99.00", 99.00, 0.05, 2, 1.00, 2,
                ("Si", 0.42, 2), ("Fe", 0.50, 2), ("Cu", 0.02, 2), ("Ga", 0.05, 2), ("Mg", 0.05, 2), ("Zn", 0.05, 2), ("V", 0.03, 2), ("Ti", 0.03, 2)),
            Raw(7, "Al99.7E", 99.70, 0.03, 2, 0.30, 2,
                ("Si", 0.07, 2), ("Fe", 0.20, 2), ("Cu", 0.01, 2), ("Mg", 0.02, 2), ("Zn", 0.04, 2), ("Mn", 0.005, 3)),
            Raw(8, "Al99.6E", 99.60, 0.03, 2, 0.40, 2,
                ("Si", 0.10, 2), ("Fe", 0.30, 2), ("Cu", 0.01, 2), ("Mg", 0.02, 2), ("Zn", 0.04, 2), ("Mn", 0.007, 3)),

            // 铸造铝既有具体牌号 ×9（保留铝锭原有口径：ZL101/ZL104 拆 -S/-J；ZL101H 带别名 ZL101A；ZL201 为砂型）
            CreateCastingStandard(1, "ZL101-S", "ZL101-S(砂型)", null, 0.05, 2, 0.15, 2,
                [("Si", 6.50, 7.50, 2), ("Mg", 0.25, 0.45, 2), ("Ti", 0.08, 0.20, 2)],
                [("Fe", 0.5, 1), ("Mn", 0.35, 2), ("Zn", 0.30, 2), ("Cu", 0.20, 2)]),
            CreateCastingStandard(2, "ZL101-J", "ZL101-J(金属型)", null, 0.05, 2, 0.15, 2,
                [("Si", 6.50, 7.50, 2), ("Mg", 0.25, 0.45, 2), ("Ti", 0.08, 0.20, 2)],
                [("Fe", 0.9, 1), ("Mn", 0.35, 2), ("Zn", 0.30, 2), ("Cu", 0.20, 2)]),
            CreateCastingStandard(3, "ZL101H", "ZL101H(ZL101A)", "ZL101A", 0.05, 2, 0.15, 2,
                [("Si", 6.50, 7.50, 2), ("Mg", 0.25, 0.45, 2), ("Ti", 0.08, 0.20, 2)],
                [("Fe", 0.2, 1), ("Mn", 0.10, 2), ("Zn", 0.10, 2), ("Cu", 0.20, 2)]),
            CreateCastingStandard(4, "AlSi7Mg", "AlSi7Mg", null, 0.03, 2, 0.10, 2,
                [("Si", 6.50, 7.50, 2), ("Mg", 0.25, 0.45, 2), ("Ti", 0.08, 0.20, 2)],
                [("Fe", 0.18, 2), ("Mn", 0.10, 2), ("Zn", 0.07, 2), ("Cu", 0.05, 2)]),
            CreateCastingStandard(5, "AlSi7MgE", "AlSi7MgE", null, 0.01, 2, 0.03, 2,
                [("Si", 7.0, 7.5, 1), ("Mg", 0.3, 0.4, 1)],
                [("Fe", 0.15, 2), ("Mn", 0.015, 3), ("Zn", 0.07, 2), ("Cu", 0.01, 2), ("Ti", 0.01, 2)]),
            CreateCastingStandard(6, "AlSi10Mg", "AlSi10Mg", null, 0.05, 2, 0.15, 2,
                [("Si", 9.00, 11.00, 2), ("Mg", 0.20, 0.50, 2), ("Mn", 0.001, 0.40, 3)],
                [("Fe", 0.50, 2), ("Zn", 0.10, 2), ("Cu", 0.05, 2), ("Ti", 0.15, 2)]),
            CreateCastingStandard(7, "ZL104-S", "ZL104-S(砂型)", null, 0.05, 2, 0.15, 2,
                [("Si", 8.00, 10.50, 2), ("Mg", 0.17, 0.35, 2), ("Mn", 0.2, 0.5, 1)],
                [("Fe", 0.6, 1), ("Zn", 0.25, 2), ("Cu", 0.1, 1)]),
            CreateCastingStandard(8, "ZL104-J", "ZL104-J(金属型)", null, 0.05, 2, 0.15, 2,
                [("Si", 8.00, 10.50, 2), ("Mg", 0.17, 0.35, 2), ("Mn", 0.2, 0.5, 1)],
                [("Fe", 0.9, 1), ("Zn", 0.25, 2), ("Cu", 0.1, 1)]),
            CreateCastingStandard(9, "ZL201", "ZL201", null, 0.05, 2, 0.15, 2,
                [("Ti", 0.15, 0.35, 2), ("Mn", 0.6, 1.0, 1), ("Cu", 4.5, 5.3, 1)],
                [("Fe", 0.25, 2), ("Zn", 0.2, 1), ("Mg", 0.05, 2), ("Si", 0.3, 1)]),
        };
        list.AddRange(CreateGb1173SupplementStandards());
        return list;
    }

    /// <summary>
    /// 按现行国标 GB/T 1173-2013（表1/表2）补齐的 34 条铸造铝合金标准（对应缺失的 24 个国标代号 + ZL201-J）：
    /// 砂型(S)/金属型(J) 任一指标（Fe 或杂质总和）不同者拆分为 -S/-J，S=J 一致或单工艺保持单行；
    /// 仅覆盖 9 元素（Si/Fe/Cu/Mg/Zn/Mn/Ti/V/Ga）范围内的主元素与杂质上限及表2杂质总和。
    /// 供新库初始化与存量库 user_version 0→1 一次性幂等迁移共用。
    /// </summary>
    public static IReadOnlyList<GradingStandard> CreateGb1173SupplementStandards()
    {
        static GradingStandard Gb(
            int order, string code, string displayName, double total, int totalDec,
            (string El, double Min, double Max, int Dec)[] mainRanges,
            (string El, double Max, int Dec)[] impurities) =>
            CreateCastingStandard(order, code, displayName, null, null, 2, total, totalDec, mainRanges, impurities, "GB/T 1173-2013");

        return
        [
            // ---- Al-Si 合金（缺失 13 代号 → 18 行）----
            Gb(10, "ZL102-S", "ZL102-S(砂型)", 2.0, 1,
                [("Si", 10.0, 13.0, 1)],
                [("Fe", 0.7, 1), ("Cu", 0.30, 2), ("Mg", 0.10, 2), ("Zn", 0.1, 1), ("Mn", 0.5, 1), ("Ti", 0.2, 1)]),
            Gb(11, "ZL102-J", "ZL102-J(金属型)", 2.2, 1,
                [("Si", 10.0, 13.0, 1)],
                [("Fe", 1.0, 1), ("Cu", 0.30, 2), ("Mg", 0.10, 2), ("Zn", 0.1, 1), ("Mn", 0.5, 1), ("Ti", 0.2, 1)]),
            Gb(12, "ZL105-S", "ZL105-S(砂型)", 1.1, 1,
                [("Si", 4.5, 5.5, 1), ("Cu", 1.0, 1.5, 1), ("Mg", 0.4, 0.6, 1)],
                [("Fe", 0.6, 1), ("Zn", 0.3, 1), ("Mn", 0.5, 1)]),
            Gb(13, "ZL105-J", "ZL105-J(金属型)", 1.4, 1,
                [("Si", 4.5, 5.5, 1), ("Cu", 1.0, 1.5, 1), ("Mg", 0.4, 0.6, 1)],
                [("Fe", 1.0, 1), ("Zn", 0.3, 1), ("Mn", 0.5, 1)]),
            Gb(14, "ZL105A", "ZL105A", 0.5, 1,
                [("Si", 4.5, 5.5, 1), ("Cu", 1.0, 1.5, 1), ("Mg", 0.4, 0.55, 2)],
                [("Fe", 0.2, 1), ("Zn", 0.1, 1), ("Mn", 0.1, 1)]),
            Gb(15, "ZL106-S", "ZL106-S(砂型)", 0.9, 1,
                [("Si", 7.5, 8.5, 1), ("Cu", 1.0, 1.5, 1), ("Mg", 0.3, 0.5, 1), ("Mn", 0.3, 0.5, 1), ("Ti", 0.10, 0.25, 2)],
                [("Fe", 0.6, 1), ("Zn", 0.2, 1)]),
            Gb(16, "ZL106-J", "ZL106-J(金属型)", 1.0, 1,
                [("Si", 7.5, 8.5, 1), ("Cu", 1.0, 1.5, 1), ("Mg", 0.3, 0.5, 1), ("Mn", 0.3, 0.5, 1), ("Ti", 0.10, 0.25, 2)],
                [("Fe", 0.8, 1), ("Zn", 0.2, 1)]),
            Gb(17, "ZL107-S", "ZL107-S(砂型)", 1.0, 1,
                [("Si", 6.5, 7.5, 1), ("Cu", 3.5, 4.5, 1)],
                [("Fe", 0.5, 1), ("Mg", 0.1, 1), ("Zn", 0.3, 1), ("Mn", 0.5, 1)]),
            Gb(18, "ZL107-J", "ZL107-J(金属型)", 1.2, 1,
                [("Si", 6.5, 7.5, 1), ("Cu", 3.5, 4.5, 1)],
                [("Fe", 0.6, 1), ("Mg", 0.1, 1), ("Zn", 0.3, 1), ("Mn", 0.5, 1)]),
            Gb(19, "ZL108", "ZL108(金属型)", 1.2, 1,
                [("Si", 11.0, 13.0, 1), ("Cu", 1.0, 2.0, 1), ("Mg", 0.4, 1.0, 1), ("Mn", 0.3, 0.9, 1)],
                [("Fe", 0.7, 1), ("Zn", 0.2, 1), ("Ti", 0.20, 2)]),
            Gb(20, "ZL109", "ZL109(金属型)", 1.2, 1,
                [("Si", 11.0, 13.0, 1), ("Cu", 0.5, 1.5, 1), ("Mg", 0.8, 1.3, 1)],
                [("Fe", 0.7, 1), ("Zn", 0.2, 1), ("Mn", 0.2, 1), ("Ti", 0.20, 2)]),
            Gb(21, "ZL110", "ZL110(金属型)", 2.7, 1,
                [("Si", 4.0, 6.0, 1), ("Cu", 5.0, 8.0, 1), ("Mg", 0.2, 0.5, 1)],
                [("Fe", 0.8, 1), ("Zn", 0.6, 1), ("Mn", 0.5, 1)]),
            Gb(22, "ZL111", "ZL111", 1.2, 1,
                [("Si", 8.0, 10.0, 1), ("Cu", 1.3, 1.8, 1), ("Mg", 0.4, 0.6, 1), ("Mn", 0.10, 0.35, 2), ("Ti", 0.10, 0.35, 2)],
                [("Fe", 0.4, 1), ("Zn", 0.1, 1)]),
            Gb(23, "ZL114A", "ZL114A", 0.75, 2,
                [("Si", 6.5, 7.5, 1), ("Mg", 0.45, 0.75, 2), ("Ti", 0.10, 0.20, 2)],
                [("Fe", 0.2, 1), ("Cu", 0.2, 1), ("Zn", 0.1, 1), ("Mn", 0.1, 1)]),
            Gb(24, "ZL115", "ZL115", 1.0, 1,
                [("Si", 4.8, 6.2, 1), ("Mg", 0.4, 0.65, 2), ("Zn", 1.2, 1.8, 1)],
                [("Fe", 0.3, 1), ("Cu", 0.1, 1), ("Mn", 0.1, 1)]),
            Gb(25, "ZL116", "ZL116", 1.0, 1,
                [("Si", 6.5, 8.5, 1), ("Mg", 0.35, 0.55, 2), ("Ti", 0.10, 0.30, 2)],
                [("Fe", 0.60, 2), ("Cu", 0.3, 1), ("Zn", 0.3, 1), ("Mn", 0.1, 1)]),
            Gb(26, "ZL118-S", "ZL118-S(砂型)", 1.0, 1,
                [("Si", 6.0, 8.0, 1), ("Cu", 1.3, 1.8, 1), ("Mg", 0.2, 0.5, 1), ("Mn", 0.1, 0.3, 1), ("Ti", 0.10, 0.25, 2)],
                [("Fe", 0.3, 1), ("Zn", 0.1, 1)]),
            Gb(27, "ZL118-J", "ZL118-J(金属型)", 1.5, 1,
                [("Si", 6.0, 8.0, 1), ("Cu", 1.3, 1.8, 1), ("Mg", 0.2, 0.5, 1), ("Mn", 0.1, 0.3, 1), ("Ti", 0.10, 0.25, 2)],
                [("Fe", 0.3, 1), ("Zn", 0.1, 1)]),

            // ---- Al-Cu 合金（补 ZL201-J + 缺失 6 代号 → 9 行）----
            Gb(28, "ZL201-J", "ZL201-J(金属型)", 1.0, 1,
                [("Cu", 4.5, 5.3, 1), ("Mn", 0.6, 1.0, 1), ("Ti", 0.15, 0.35, 2)],
                [("Fe", 0.3, 1), ("Si", 0.3, 1), ("Mg", 0.05, 2), ("Zn", 0.2, 1)]),
            Gb(29, "ZL201A", "ZL201A(砂型)", 0.4, 1,
                [("Cu", 4.8, 5.3, 1), ("Mn", 0.6, 1.0, 1), ("Ti", 0.15, 0.35, 2)],
                [("Fe", 0.15, 2), ("Si", 0.1, 1), ("Mg", 0.05, 2), ("Zn", 0.1, 1)]),
            Gb(30, "ZL202-S", "ZL202-S(砂型)", 2.8, 1,
                [("Cu", 9.0, 11.0, 1)],
                [("Fe", 1.0, 1), ("Si", 1.2, 1), ("Mg", 0.3, 1), ("Zn", 0.8, 1), ("Mn", 0.5, 1)]),
            Gb(31, "ZL202-J", "ZL202-J(金属型)", 3.0, 1,
                [("Cu", 9.0, 11.0, 1)],
                [("Fe", 1.2, 1), ("Si", 1.2, 1), ("Mg", 0.3, 1), ("Zn", 0.8, 1), ("Mn", 0.5, 1)]),
            Gb(32, "ZL203", "ZL203", 2.1, 1,
                [("Cu", 4.0, 5.0, 1)],
                [("Fe", 0.8, 1), ("Si", 1.2, 1), ("Mg", 0.05, 2), ("Zn", 0.25, 2), ("Mn", 0.1, 1), ("Ti", 0.2, 1)]),
            Gb(33, "ZL204A", "ZL204A", 0.4, 1,
                [("Cu", 4.6, 5.3, 1), ("Mn", 0.6, 0.9, 1), ("Ti", 0.15, 0.35, 2)],
                [("Fe", 0.12, 2), ("Si", 0.06, 2), ("Mg", 0.05, 2), ("Zn", 0.1, 1)]),
            Gb(34, "ZL205A-S", "ZL205A-S(砂型)", 0.3, 1,
                [("Cu", 4.6, 5.3, 1), ("Mn", 0.3, 0.5, 1), ("Ti", 0.15, 0.35, 2), ("V", 0.05, 0.3, 2)],
                [("Fe", 0.15, 2), ("Si", 0.06, 2), ("Mg", 0.05, 2)]),
            Gb(35, "ZL205A-J", "ZL205A-J(金属型)", 0.3, 1,
                [("Cu", 4.6, 5.3, 1), ("Mn", 0.3, 0.5, 1), ("Ti", 0.15, 0.35, 2), ("V", 0.05, 0.3, 2)],
                [("Fe", 0.16, 2), ("Si", 0.06, 2), ("Mg", 0.05, 2)]),
            Gb(36, "ZL207", "ZL207", 0.8, 1,
                [("Si", 1.6, 2.0, 1), ("Cu", 3.0, 3.4, 1), ("Mg", 0.15, 0.25, 2), ("Mn", 0.9, 1.2, 1)],
                [("Fe", 0.6, 1), ("Zn", 0.2, 1)]),

            // ---- Al-Mg 合金（缺失 3 代号 → 3 行）----
            Gb(37, "ZL301", "ZL301", 1.0, 1,
                [("Mg", 9.5, 11.0, 1)],
                [("Fe", 0.3, 1), ("Si", 0.3, 1), ("Cu", 0.1, 1), ("Zn", 0.15, 2), ("Mn", 0.15, 2), ("Ti", 0.15, 2)]),
            Gb(38, "ZL303", "ZL303", 0.7, 1,
                [("Si", 0.8, 1.3, 1), ("Mg", 4.5, 5.5, 1), ("Mn", 0.1, 0.4, 1)],
                [("Fe", 0.5, 1), ("Cu", 0.1, 1), ("Zn", 0.2, 1), ("Ti", 0.2, 1)]),
            Gb(39, "ZL305", "ZL305(砂型)", 0.9, 1,
                [("Mg", 7.5, 9.0, 1), ("Zn", 1.0, 1.5, 1), ("Ti", 0.10, 0.20, 2)],
                [("Fe", 0.3, 1), ("Si", 0.2, 1), ("Cu", 0.1, 1), ("Mn", 0.1, 1)]),

            // ---- Al-Zn 合金（缺失 2 代号 → 4 行）----
            Gb(40, "ZL401-S", "ZL401-S(砂型)", 1.8, 1,
                [("Si", 6.0, 8.0, 1), ("Mg", 0.1, 0.3, 1), ("Zn", 9.0, 13.0, 1)],
                [("Fe", 0.7, 1), ("Cu", 0.6, 1), ("Mn", 0.5, 1)]),
            Gb(41, "ZL401-J", "ZL401-J(金属型)", 2.0, 1,
                [("Si", 6.0, 8.0, 1), ("Mg", 0.1, 0.3, 1), ("Zn", 9.0, 13.0, 1)],
                [("Fe", 1.2, 1), ("Cu", 0.6, 1), ("Mn", 0.5, 1)]),
            Gb(42, "ZL402-S", "ZL402-S(砂型)", 1.35, 2,
                [("Mg", 0.5, 0.65, 2), ("Zn", 5.0, 6.5, 1), ("Mn", 0.2, 0.5, 1), ("Ti", 0.15, 0.25, 2)],
                [("Fe", 0.5, 1), ("Si", 0.3, 1), ("Cu", 0.25, 2)]),
            Gb(43, "ZL402-J", "ZL402-J(金属型)", 1.65, 2,
                [("Mg", 0.5, 0.65, 2), ("Zn", 5.0, 6.5, 1), ("Mn", 0.2, 0.5, 1), ("Ti", 0.15, 0.25, 2)],
                [("Fe", 0.8, 1), ("Si", 0.3, 1), ("Cu", 0.25, 2)]),
        ];
    }

    private static StandardsSnapshot BuildSnapshot(IEnumerable<GradingStandard> standards)
    {
        var all = standards.OrderBy(s => s.SortOrder).ThenBy(s => s.StandardId).ToList();

        var rawList = new List<GradeLimits>();
        var rawChoices = new List<AlloyOption>();
        var castingDict = new Dictionary<string, CastingAlloyLimits>(StringComparer.OrdinalIgnoreCase);
        var castingChoices = new List<AlloyOption>();
        var wroughtCustom = new Dictionary<string, GradingStandard>(StringComparer.OrdinalIgnoreCase);
        var wroughtChoices = new List<AlloyOption>(DefaultWroughtAlloyGradeChoices);
        var wroughtSeen = new HashSet<string>(DefaultWroughtAlloyGradeChoices.Select(o => o.Code), StringComparer.OrdinalIgnoreCase);

        foreach (var s in all)
        {
            var display = string.IsNullOrWhiteSpace(s.DisplayName) ? s.Grade : s.DisplayName!;
            if (s.Category == RawAluminumAlloyPrefix)
            {
                var elemLimits = new Dictionary<string, LimitItem>();
                foreach (var (el, spec) in s.ElementLimits)
                {
                    if (spec.Max is not null)
                    {
                        elemLimits[el] = new LimitItem(spec.Max.Value, spec.Decimals);
                    }
                }

                rawList.Add(new GradeLimits(
                    s.Grade,
                    s.AlMin ?? 0,
                    elemLimits,
                    new LimitItem(s.OtherSingleMax ?? 0.05, s.OtherSingleDecimals),
                    new LimitItem(s.TotalImpurityMax ?? 1.00, s.TotalImpurityDecimals),
                    string.IsNullOrWhiteSpace(s.StandardCode) ? "GB/T 1196-2023" : s.StandardCode));
                rawChoices.Add(new AlloyOption(s.Grade, display));
            }
            else if (s.Category == CastingAlloyPrefix)
            {
                var mainRanges = new Dictionary<string, RangeItem>();
                var impurities = new Dictionary<string, LimitItem>();
                foreach (var (el, spec) in s.ElementLimits)
                {
                    if (spec.Min is not null && spec.Max is not null)
                    {
                        mainRanges[el] = new RangeItem(spec.Min.Value, spec.Max.Value, spec.Decimals);
                    }
                    else if (spec.Max is not null)
                    {
                        impurities[el] = new LimitItem(spec.Max.Value, spec.Decimals);
                    }
                }

                var limits = new CastingAlloyLimits
                {
                    Code = s.Grade,
                    StandardCode = string.IsNullOrWhiteSpace(s.StandardCode) ? "GB/T 1173" : s.StandardCode,
                    MainRanges = mainRanges,
                    ImpurityLimits = impurities,
                    OtherSingleLimit = new LimitItem(s.OtherSingleMax ?? 0.05, s.OtherSingleDecimals),
                    TotalImpurityLimit = new LimitItem(s.TotalImpurityMax ?? 0.15, s.TotalImpurityDecimals),
                };
                castingDict[s.Grade] = limits;
                if (s.Alias is { } alias && !string.IsNullOrWhiteSpace(alias))
                {
                    castingDict[alias.Trim()] = limits;
                }
                castingChoices.Add(new AlloyOption(s.Grade, display));
            }
            else if (s.Category == WroughtAlloyPrefix)
            {
                wroughtCustom[s.Grade] = s;
                if (wroughtSeen.Add(s.Grade))
                {
                    wroughtChoices.Add(new AlloyOption(s.Grade, display));
                }
            }
        }

        return new StandardsSnapshot
        {
            RawAluminumGrades = rawList,
            RawAluminumGradeChoices = rawChoices,
            CastingAlloys = castingDict,
            CastingAlloyChoices = castingChoices,
            WroughtAlloyGradeChoices = wroughtChoices,
            WroughtCustomStandards = wroughtCustom,
        };
    }

    /// <summary>GB/T 8170 修约比较（四舍六入五成双）：按限值位数修约后再与限值比较，不大于限值即达标。</summary>
    public static bool MeetsLimit(double measured, LimitItem limit) =>
        RoundHalfEven(measured, limit.Decimals) <= limit.Limit;

    /// <summary>GB/T 8170 修约：四舍六入五成双（恰好 5 时向最近偶数修约）；用十进制字符串截断法避免二进制浮点误差。</summary>
    public static double RoundHalfEven(double value, int decimals)
    {
        var scaled = value * Math.Pow(10, decimals);
        var floor = Math.Floor(scaled);
        var fraction = scaled - floor;
        // 十进制字面量比较（消除 0.5 附近的浮点噪声）：按 1e-9 容差判断恰为 0.5
        long rounded;
        if (Math.Abs(fraction - 0.5) < 1e-9)
        {
            rounded = (long)floor % 2 == 0 ? (long)floor : (long)floor + 1;
        }
        else
        {
            rounded = (long)Math.Round(scaled, MidpointRounding.ToEven);
        }

        return rounded / Math.Pow(10, decimals);
    }

    /// <summary>主元素区间（表3）：实测按位数修约后须落在 [Min, Max] 内。</summary>
    public sealed record RangeItem(double Min, double Max, int Decimals);

    /// <summary>铸造铝合金牌号限值（主元素区间 + 杂质上限）。
    /// Fe 砂型(S)/金属型(J)双档合金（ZL101/ZL104）拆分为 -S/-J 后缀牌号，注册时人工选定档别，按单档 Fe 上限判定。</summary>
    public sealed class CastingAlloyLimits
    {
        /// <summary>合金代号（规范名，如 "ZL101-S"；含铸造工艺档别后缀）。</summary>
        public string Code { get; init; } = string.Empty;

        /// <summary>依据标准号（默认 GB/T 1173）。</summary>
        public string StandardCode { get; init; } = "GB/T 1173";

        /// <summary>主元素区间（表3；"Al 余量"不录入——由杂质总和与区间共同约束）。</summary>
        public required IReadOnlyDictionary<string, RangeItem> MainRanges { get; init; }

        /// <summary>杂质上限（表4；null = 表中"—"不设限）。</summary>
        public required IReadOnlyDictionary<string, LimitItem> ImpurityLimits { get; init; }

        /// <summary>其它杂质分量上限（表4"其它杂质 分量"）。</summary>
        public LimitItem OtherSingleLimit { get; init; } = new(0.05, 2);

        /// <summary>其它杂质总量上限（表4"其它杂质 总量"）。</summary>
        public LimitItem TotalImpurityLimit { get; init; } = new(0.15, 2);
    }

    /// <summary>
    /// 从 AlloyType 解析铸造铝合金代号（约定"铸造铝-代号"或"铸造铝代号"；忽略大小写，支持 ZL101A 别名）。
    /// 解析成功返回 true 与规范代号；非铸造铝样或代号无法识别返回 false。
    /// </summary>
    public static bool TryParseCastingAlloyCode(string? alloyType, out string code)
    {
        code = string.Empty;
        if (alloyType is null || !alloyType.StartsWith(CastingAlloyPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = alloyType[CastingAlloyPrefix.Length..].TrimStart('-', '－', ' ');
        if (rest.Length == 0)
        {
            return false;
        }

        foreach (var key in CastingAlloys.Keys)
        {
            if (string.Equals(rest, key, StringComparison.OrdinalIgnoreCase))
            {
                code = CastingAlloys[key].Code;   // 规范代号（别名归一）
                return true;
            }
        }

        return false;
    }
}

/// <summary>铸造铝合金判定结果：IsPass=是否合格；AlloyCode=判定所用合金代号；FeClass=恒 null（档别由牌号 -S/-J 后缀显式表达，历史字段保留兼容）；FailedItems=超限项描述。</summary>
public sealed record CastingEvaluation(bool IsPass, string AlloyCode, string? FeClass, IReadOnlyList<string> FailedItems);

/// <summary>纯铝判定结果：IsPass=是否合格；Grade=自动定级牌号（不合格为 null）；FailedItems=最高纯度牌号口径下的超限项描述。</summary>
public sealed record RawAluminumEvaluation(bool IsPass, string? Grade, IReadOnlyList<string> FailedItems, double TotalImpurity);

/// <summary>纯铝成分标准判定器（GB/T 1196-2023 表1 + GB/T 8170 修约比较；自动定级：纯度从高到低首个全部达标牌号）。</summary>
public static class CompositionStandardEvaluator
{
    /// <summary>纯度从高到低的定级检查顺序（动态读取当前数据库快照）。</summary>
    private static IReadOnlyList<CompositionStandards.GradeLimits> OrderedGrades =>
        CompositionStandards.RawAluminumGrades;

    /// <summary>
    /// 纯铝自动定级判定：逐牌号检查各元素上限、其他单个上限、杂质总和上限与 Al 最低含量，
    /// 首个全部达标的牌号即为定级；全部不达标 → IsPass=false，FailedItems 列出最宽松牌号口径下的超限项。
    /// concentrations：元素 → 质量分数（%）；"Al" 键可省略（按 100% − 杂质总和推算）。
    /// </summary>
    public static RawAluminumEvaluation EvaluateRawAluminum(IReadOnlyDictionary<string, double> concentrations)
    {
        if (OrderedGrades.Count == 0)
        {
            return new RawAluminumEvaluation(false, null, new[] { "未配置纯铝判定标准，无法定级" }, TotalImpurity(concentrations));
        }

        foreach (var grade in OrderedGrades)
        {
            var failed = EvaluateGrade(concentrations, grade);
            if (failed.Count == 0)
            {
                return new RawAluminumEvaluation(true, grade.Grade, Array.Empty<string>(), TotalImpurity(concentrations));
            }
        }

        // 全部牌号不达标：按最宽松牌号（Al99.00，而非列表末位的 E 系牌号）口径给出超限项，便于定位原因
        var widest = CompositionStandards.GetWidestRawAluminumGrade() ?? OrderedGrades[^1];
        return new RawAluminumEvaluation(false, null, EvaluateGrade(concentrations, widest), TotalImpurity(concentrations));
    }

    /// <summary>
    /// 铸造铝合金判定（GB/T 1173 表3 主元素区间 + 表4 杂质上限）：
    /// 主元素按区间下/上限修约比较；杂质按上限判（Fe 双档合金由分析结果自动分档：≤S 记 S 类、≤J 记 J 类、超 J 不合格）；
    /// 未列入两表的元素按其它杂质分量判；杂质总和按总量限判。失败明细按该合金口径列出。
    /// </summary>
    public static CastingEvaluation EvaluateCastingAlloy(string code, IReadOnlyDictionary<string, double> concentrations)
    {
        var limits = CompositionStandards.CastingAlloys.FirstOrDefault(kv => kv.Value.Code == code).Value
                     ?? throw new ArgumentException($"未知铸造铝合金代号：{code}", nameof(code));
        var failed = new List<string>();

        // 主元素区间（表3）
        foreach (var (element, range) in limits.MainRanges)
        {
            if (!concentrations.TryGetValue(element, out var value))
            {
                failed.Add($"{element} 未检出（主元素区间 {range.Min:0.##}~{range.Max:0.##}%，{code}）");
                continue;
            }

            var rounded = CompositionStandards.RoundHalfEven(value, range.Decimals);
            if (rounded < range.Min || rounded > range.Max)
            {
                failed.Add($"{element} {value:0.###}% 超出主元素区间 {range.Min:0.##}~{range.Max:0.##}%（{code}）");
            }
        }

        // 杂质上限（表4）；Fe 档别由注册时选定的 -S/-J 牌号后缀决定（各键均为单档上限）
        foreach (var (element, limit) in limits.ImpurityLimits)
        {
            if (concentrations.TryGetValue(element, out var value)
                && !CompositionStandards.MeetsLimit(value, limit))
            {
                failed.Add($"{element} {value:0.###}% 超杂质上限 {limit.Limit:0.###}%（{code}）");
            }
        }

        // 其它杂质分量：未列入主元素表与杂质表的元素
        foreach (var (element, value) in concentrations)
        {
            if (limits.MainRanges.ContainsKey(element) || limits.ImpurityLimits.ContainsKey(element))
            {
                continue;
            }

            if (!CompositionStandards.MeetsLimit(value, limits.OtherSingleLimit))
            {
                failed.Add($"{element} {value:0.###}% 超其它杂质分量上限 {limits.OtherSingleLimit.Limit:0.###}%（{code}）");
            }
        }

        // 其它杂质总量：仅统计未列入该合金成分表（主元素区间/杂质表）的元素——主元素不计入"其它杂质"
        var total = CompositionStandards.RoundHalfEven(
            concentrations.Where(kv => kv.Key != "Al"
                                      && !limits.MainRanges.ContainsKey(kv.Key)
                                      && !limits.ImpurityLimits.ContainsKey(kv.Key)).Sum(kv => kv.Value),
            limits.TotalImpurityLimit.Decimals);
        if (total > limits.TotalImpurityLimit.Limit)
        {
            failed.Add($"其它杂质总量 {total:0.###}% 超上限 {limits.TotalImpurityLimit.Limit:0.###}%（{code}）");
        }

        return new CastingEvaluation(failed.Count == 0, code, FeClass: null, failed);   // Fe 档别由牌号 -S/-J 后缀显式表达，不再自动分档
    }

    /// <summary>单牌号检查：返回超限项描述（空列表 = 全部达标）。</summary>
    private static List<string> EvaluateGrade(IReadOnlyDictionary<string, double> c, CompositionStandards.GradeLimits grade)
    {
        var failed = new List<string>();

        // 杂质总和按表注 a 口径先修约至总和限位数（0.0X%）再参与判定与 Al 推算，避免浮点和噪声误判
        var total = CompositionStandards.RoundHalfEven(TotalImpurity(c), grade.TotalImpurityLimit.Decimals);

        // Al 最低含量（表注 a 口径：100% − 修约后杂质总和；实测含 Al 键时以实测为准）
        var al = c.TryGetValue("Al", out var measuredAl) ? measuredAl : 100 - total;
        if (al < grade.MinAl)
        {
            failed.Add($"Al {al:0.###}% 低于牌号下限 {grade.MinAl:0.00}%");
        }

        // 牌号元素表上限
        foreach (var (element, limit) in grade.ElementLimits)
        {
            if (c.TryGetValue(element, out var value) && !CompositionStandards.MeetsLimit(value, limit))
            {
                failed.Add($"{element} {value:0.###}% 超上限 {limit.Limit:0.###}%（{grade.Grade}）");
            }
        }

        // 其他单个：未列入牌号元素表的元素按其他单个上限判定
        foreach (var (element, value) in c)
        {
            if (element == "Al" || grade.ElementLimits.ContainsKey(element))
            {
                continue;
            }

            if (!CompositionStandards.MeetsLimit(value, grade.OtherSingleLimit))
            {
                failed.Add($"{element} {value:0.###}% 超其他单个上限 {grade.OtherSingleLimit.Limit:0.###}%（{grade.Grade}）");
            }
        }

        // 杂质总和（修约后比较）
        if (total > grade.TotalImpurityLimit.Limit)
        {
            failed.Add($"杂质总和 {total:0.###}% 超上限 {grade.TotalImpurityLimit.Limit:0.###}%（{grade.Grade}）");
        }

        return failed;
    }

    /// <summary>杂质总和 = 浓度表中除 Al 外全部实测值之和。</summary>
    private static double TotalImpurity(IReadOnlyDictionary<string, double> c) =>
        c.Where(kv => kv.Key != "Al").Sum(kv => kv.Value);
}
