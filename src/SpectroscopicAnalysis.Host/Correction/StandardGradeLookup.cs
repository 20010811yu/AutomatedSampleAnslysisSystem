namespace SpectroscopicAnalysis.Host.Correction;

/// <summary>
/// 牌号标准限值查询（生产样详情"标准详情"弹窗数据源）：按 AlloyType（"类别-牌号"）返回该牌号判定所依据的
/// 各项标准值（纯文本行，无 WPF 类型，供展示层绑定）。纯铝 GB/T 1196、铸造铝 GB/T 1173 限值已录入；
/// 变形铝（GB/T 3190）限值未录入，返回未录入提示。
/// </summary>
public static class StandardGradeLookup
{
    /// <summary>元素限值（数值口径，供展示层"实测/限值"红标判定）：Min/Max 双 null 表示不限；IsMinAl=Al 最小含量语义。</summary>
    public sealed record ElementLimit(double? Min, double? Max, int Decimals, bool IsMinAl = false);

    /// <summary>超标元素明细（供生产日志等视图展示超标元素标签与实测/限值 ToolTip）。</summary>
    public sealed record ExceededElementDetail(string Element, string Summary);

    /// <summary>检测元素判定顺序（Al + 9 合金/杂质元素，与样品档案分析结果表一致）。</summary>
    private static readonly string[] CheckedElements =
        { "Al", "Si", "Fe", "Cu", "Mg", "Zn", "Mn", "Ti", "V", "Ga" };

    /// <summary>
    /// 解析用于超标核查的有效牌号：当原铝全不达标仍为裸 "纯铝" 时，自动回落至最宽松纯铝档（Al99.00），
    /// 以便详情页与生产日志能清晰标红说明为何未达最低合格标准。
    /// </summary>
    public static string? ResolveLimitAlloy(string? alloyType, bool fallbackWidestRaw)
    {
        if (string.IsNullOrWhiteSpace(alloyType))
        {
            return null;
        }

        var trimmed = alloyType!.Trim();
        if (fallbackWidestRaw
            && string.Equals(trimmed, CompositionStandards.RawAluminumAlloyPrefix, StringComparison.Ordinal))
        {
            var widest = CompositionStandards.GetWidestRawAluminumGrade();
            return widest is null ? trimmed : $"{CompositionStandards.RawAluminumAlloyPrefix}-{widest.Grade}";
        }

        return trimmed;
    }

    /// <summary>
    /// 按牌号标准计算某条分析结果的全部超标项（与样品档案分析结果表红标逻辑同源）：
    /// 逐一核对 Al 下限、主元素区间与各元素上限；若单元素均合格且存在杂质总和超限时补充「杂质总和」。
    /// 若纯铝样为裸 "纯铝"（定级全不达标），自动按最宽松纯铝档（Al99.00）核查超标项。
    /// </summary>
    public static IReadOnlyList<ExceededElementDetail> EvaluateExceededElements(
        Data.Models.AnalysisResult result,
        string? alloyType)
    {
        var exceeded = new List<ExceededElementDetail>();
        var effectiveAlloy = ResolveLimitAlloy(alloyType, fallbackWidestRaw: true);
        if (string.IsNullOrWhiteSpace(effectiveAlloy))
        {
            return exceeded;
        }

        foreach (var element in CheckedElements)
        {
            var measured = result.CorrectedElements.GetValueOrDefault(element);
            if (measured is null || !TryGetElementLimit(effectiveAlloy, element, out var limit))
            {
                continue;
            }

            if (limit.IsMinAl && limit.Min is not null)
            {
                if (measured.Value < limit.Min.Value)
                {
                    exceeded.Add(new ExceededElementDetail(
                        element,
                        $"{element}：{Format(measured.Value, limit.Decimals)}%（限 ≥{Format(limit.Min.Value, limit.Decimals)}%）"));
                }
            }
            else if (limit.Min is not null && limit.Max is not null)
            {
                var rounded = CompositionStandards.RoundHalfEven(measured.Value, limit.Decimals);
                if (rounded < limit.Min.Value || rounded > limit.Max.Value)
                {
                    exceeded.Add(new ExceededElementDetail(
                        element,
                        $"{element}：{Format(measured.Value, limit.Decimals)}%（限 {Format(limit.Min.Value, limit.Decimals)}~{Format(limit.Max.Value, limit.Decimals)}%）"));
                }
            }
            else if (limit.Max is not null)
            {
                if (!CompositionStandards.MeetsLimit(measured.Value, new CompositionStandards.LimitItem(limit.Max.Value, limit.Decimals)))
                {
                    exceeded.Add(new ExceededElementDetail(
                        element,
                        $"{element}：{Format(measured.Value, limit.Decimals)}%（限 ≤{Format(limit.Max.Value, limit.Decimals)}%）"));
                }
            }
            else if (limit.Min is not null)
            {
                var rounded = CompositionStandards.RoundHalfEven(measured.Value, limit.Decimals);
                if (rounded < limit.Min.Value)
                {
                    exceeded.Add(new ExceededElementDetail(
                        element,
                        $"{element}：{Format(measured.Value, limit.Decimals)}%（限 ≥{Format(limit.Min.Value, limit.Decimals)}%）"));
                }
            }
        }

        // 杂质总和兜底核查（纯铝/变形铝；避免各单元素均达标但杂质总和超限时无超标说明）
        if (TryGetTotalImpurityLimit(effectiveAlloy!, out var totalLimit))
        {
            var impuritySum = CheckedElements
                .Where(e => e != "Al")
                .Sum(e => result.CorrectedElements.GetValueOrDefault(e) ?? 0.0);
            if (impuritySum > 0 && !CompositionStandards.MeetsLimit(impuritySum, totalLimit))
            {
                exceeded.Add(new ExceededElementDetail(
                    "杂质总和",
                    $"杂质总和：{Format(impuritySum, totalLimit.Decimals)}%（限 ≤{Format(totalLimit.Limit, totalLimit.Decimals)}%）"));
            }
        }

        return exceeded;
    }

    private static bool TryGetTotalImpurityLimit(string alloyType, out CompositionStandards.LimitItem limit)
    {
        if (alloyType!.StartsWith(CompositionStandards.RawAluminumAlloyPrefix, StringComparison.Ordinal))
        {
            var grade = alloyType![CompositionStandards.RawAluminumAlloyPrefix.Length..].TrimStart('-', '－', ' ');
            var raw = CompositionStandards.RawAluminumGrades.FirstOrDefault(g => g.Grade == grade);
            if (raw is not null)
            {
                limit = raw.TotalImpurityLimit;
                return true;
            }
        }

        if (alloyType!.StartsWith(CompositionStandards.WroughtAlloyPrefix, StringComparison.Ordinal))
        {
            var grade = alloyType![CompositionStandards.WroughtAlloyPrefix.Length..].TrimStart('-', '－', ' ');
            if (CompositionStandards.WroughtCustomStandards.TryGetValue(grade, out var wrought)
                && wrought.TotalImpurityMax is not null)
            {
                limit = new CompositionStandards.LimitItem(wrought.TotalImpurityMax.Value, wrought.TotalImpurityDecimals);
                return true;
            }
        }

        limit = default!;
        return false;
    }

    /// <summary>
    /// 按牌号查询元素的数值限值："纯铝-Al99.70" → 元素上限（Max）或 Al 最小含量（Min）；"铸造铝-ZL104-S" →
    /// 主元素区间（Min+Max）或杂质上限（Max）；变形铝/未匹配 → false（展示为"—"）。
    /// </summary>
    public static bool TryGetElementLimit(string? alloyType, string element, out ElementLimit limit)
    {
        limit = new ElementLimit(null, null, 2);
        if (string.IsNullOrWhiteSpace(alloyType))
        {
            return false;
        }

        if (alloyType!.StartsWith(CompositionStandards.RawAluminumAlloyPrefix, StringComparison.Ordinal))
        {
            var grade = alloyType![CompositionStandards.RawAluminumAlloyPrefix.Length..].TrimStart('-', '－', ' ');
            var limits = CompositionStandards.RawAluminumGrades.FirstOrDefault(g => g.Grade == grade);
            if (limits is null)
            {
                return false;
            }

            if (element == "Al")
            {
                limit = new ElementLimit(limits.MinAl, null, 2, IsMinAl: true);
                return true;
            }

            limit = limits.ElementLimits.TryGetValue(element, out var item)
                ? new ElementLimit(null, item.Limit, item.Decimals)
                : new ElementLimit(null, null, 2);   // 标准表"—"不设限，显示但无红标依据
            return true;
        }

        if (CompositionStandards.TryParseCastingAlloyCode(alloyType, out var code)
            && CompositionStandards.CastingAlloys[code] is { } casting)
        {
            if (casting.MainRanges.TryGetValue(element, out var range))
            {
                limit = new ElementLimit(range.Min, range.Max, range.Decimals);
                return true;
            }

            limit = casting.ImpurityLimits.TryGetValue(element, out var imp)
                ? new ElementLimit(null, imp.Limit, imp.Decimals)
                : new ElementLimit(null, null, 2);
            return true;
        }

        // 变形铝：若数据库判定标准表已录入该牌号限值，按录入规格返回
        if (alloyType!.StartsWith(CompositionStandards.WroughtAlloyPrefix, StringComparison.Ordinal))
        {
            var grade = alloyType![CompositionStandards.WroughtAlloyPrefix.Length..].TrimStart('-', '－', ' ');
            if (CompositionStandards.WroughtCustomStandards.TryGetValue(grade, out var wrought))
            {
                if (element == "Al")
                {
                    limit = wrought.AlMin is not null
                        ? new ElementLimit(wrought.AlMin, null, 2, IsMinAl: true)
                        : new ElementLimit(null, null, 2);
                    return true;
                }

                limit = wrought.ElementLimits.TryGetValue(element, out var spec)
                    ? new ElementLimit(spec.Min, spec.Max, spec.Decimals)
                    : new ElementLimit(null, null, 2);
                return true;
            }
        }

        return false;
    }

    /// <summary>标准限值展示行（项目 / 限值文本 / 备注）。</summary>
    public sealed record StandardLimitRow(string Item, string Limit, string? Note = null);

    /// <summary>牌号标准信息：标准号 + 未录入提示（null=已录入）+ 限值行集合。</summary>
    public sealed record StandardGradeInfo(string StandardName, string? NotEnteredHint, IReadOnlyList<StandardLimitRow> Rows);

    /// <summary>
    /// 按 AlloyType 查询牌号标准限值："纯铝-Al99.70" → GB/T 1196 表1 各元素上限/Al 最小/杂质总和；
    /// "铸造铝-ZL104" → GB/T 1173 表3 主元素区间 + 表4 杂质上限（Fe 双档备注砂型/金属型）；
    /// "变形铝-*" → 未录入提示；空值/历史遗留类别/无法识别的牌号 → null（调用方提示未找到）。
    /// </summary>
    public static StandardGradeInfo? GetGradeStandard(string? alloyType)
    {
        if (string.IsNullOrWhiteSpace(alloyType))
        {
            return null;
        }

        // 纯铝：裸 "纯铝"（未知牌号待定级）返回最低合格档（Al99.00）基准并附待定级提示；具体牌号精确匹配
        if (alloyType!.StartsWith(CompositionStandards.RawAluminumAlloyPrefix, StringComparison.Ordinal))
        {
            var grade = alloyType![CompositionStandards.RawAluminumAlloyPrefix.Length..].TrimStart('-', '－', ' ');
            if (string.IsNullOrEmpty(grade))
            {
                var widest = CompositionStandards.GetWidestRawAluminumGrade();
                if (widest is null)
                {
                    return new StandardGradeInfo(
                        CompositionStandards.CategoryStandardNames[CompositionStandards.RawAluminumAlloyPrefix],
                        "纯铝生产样牌号待分析定级（当前未配置纯铝判定标准）",
                        Array.Empty<StandardLimitRow>());
                }

                var baseInfo = BuildRawAluminumInfo(widest);
                return new StandardGradeInfo(
                    baseInfo.StandardName,
                    $"纯铝生产样牌号待分析定级（分析后按判定标准表自动定级；下表为最低合格档 {widest.Grade} 基准限值）",
                    baseInfo.Rows);
            }

            var limits = CompositionStandards.RawAluminumGrades.FirstOrDefault(g => g.Grade == grade);
            return limits is null ? null : BuildRawAluminumInfo(limits);
        }

        // 铸造铝：复用代号解析（含 ZL101A 别名归一）
        if (CompositionStandards.TryParseCastingAlloyCode(alloyType, out var code))
        {
            return BuildCastingInfo(CompositionStandards.CastingAlloys[code]);
        }

        // 变形铝：优先读取数据库已录入的自定义限值；未录入时返回未录入提示
        if (alloyType!.StartsWith(CompositionStandards.WroughtAlloyPrefix, StringComparison.Ordinal))
        {
            var grade = alloyType![CompositionStandards.WroughtAlloyPrefix.Length..].TrimStart('-', '－', ' ');
            if (CompositionStandards.WroughtCustomStandards.TryGetValue(grade, out var wrought))
            {
                return BuildWroughtInfo(wrought);
            }

            return new StandardGradeInfo(
                CompositionStandards.CategoryStandardNames[CompositionStandards.WroughtAlloyPrefix],
                "该牌号标准限值未录入，判级暂跳过",
                Array.Empty<StandardLimitRow>());
        }

        return null;
    }

    /// <summary>纯铝标准信息（Al 最小含量 + 各元素上限 + 其他单个 + 杂质总和）。</summary>
    private static StandardGradeInfo BuildRawAluminumInfo(CompositionStandards.GradeLimits limits)
    {
        var rows = new List<StandardLimitRow>
        {
            new($"Al（{limits.Grade}）", $">={Format(limits.MinAl, 2)}%", "Al 最小含量"),
        };
        rows.AddRange(limits.ElementLimits.Select(kv =>
            new StandardLimitRow(kv.Key, $"<={Format(kv.Value.Limit, kv.Value.Decimals)}%", "元素上限")));
        rows.Add(new StandardLimitRow("其他单个杂质", $"<={Format(limits.OtherSingleLimit.Limit, limits.OtherSingleLimit.Decimals)}%"));
        rows.Add(new StandardLimitRow("杂质总和", $"<={Format(limits.TotalImpurityLimit.Limit, limits.TotalImpurityLimit.Decimals)}%"));

        return new StandardGradeInfo(limits.StandardCode, null, rows);
    }

    /// <summary>铸造铝标准信息（主元素区间 + 杂质上限 + 其它杂质）。</summary>
    private static StandardGradeInfo BuildCastingInfo(CompositionStandards.CastingAlloyLimits limits)
    {
        var rows = new List<StandardLimitRow>();
        rows.AddRange(limits.MainRanges.Select(kv =>
            new StandardLimitRow(kv.Key, $"{Format(kv.Value.Min, kv.Value.Decimals)}%~{Format(kv.Value.Max, kv.Value.Decimals)}%", "主元素区间")));

        foreach (var (element, limit) in limits.ImpurityLimits)
        {
            rows.Add(new StandardLimitRow(element, $"<={Format(limit.Limit, limit.Decimals)}%", "杂质上限"));
        }

        rows.Add(new StandardLimitRow("其它杂质单个", $"<={Format(limits.OtherSingleLimit.Limit, limits.OtherSingleLimit.Decimals)}%"));
        rows.Add(new StandardLimitRow("其它杂质总量", $"<={Format(limits.TotalImpurityLimit.Limit, limits.TotalImpurityLimit.Decimals)}%"));

        return new StandardGradeInfo(limits.StandardCode, null, rows);
    }

    /// <summary>变形铝自定义标准信息（来自 Grading_Standard 表）。</summary>
    private static StandardGradeInfo BuildWroughtInfo(Data.Models.GradingStandard standard)
    {
        var rows = new List<StandardLimitRow>();
        if (standard.AlMin is not null)
        {
            rows.Add(new StandardLimitRow($"Al（{standard.Grade}）", $">={Format(standard.AlMin.Value, 2)}%", "Al 最小含量"));
        }

        foreach (var el in Data.Models.GradingStandard.ElementNames)
        {
            if (!standard.ElementLimits.TryGetValue(el, out var spec))
            {
                continue;
            }

            if (spec.Min is not null && spec.Max is not null)
            {
                rows.Add(new StandardLimitRow(el, $"{Format(spec.Min.Value, spec.Decimals)}%~{Format(spec.Max.Value, spec.Decimals)}%", "元素区间"));
            }
            else if (spec.Max is not null)
            {
                rows.Add(new StandardLimitRow(el, $"<={Format(spec.Max.Value, spec.Decimals)}%", "元素上限"));
            }
            else if (spec.Min is not null)
            {
                rows.Add(new StandardLimitRow(el, $">={Format(spec.Min.Value, spec.Decimals)}%", "元素下限"));
            }
        }

        if (standard.OtherSingleMax is not null)
        {
            rows.Add(new StandardLimitRow("其他单个杂质", $"<={Format(standard.OtherSingleMax.Value, standard.OtherSingleDecimals)}%"));
        }
        if (standard.TotalImpurityMax is not null)
        {
            rows.Add(new StandardLimitRow("杂质总和", $"<={Format(standard.TotalImpurityMax.Value, standard.TotalImpurityDecimals)}%"));
        }

        return new StandardGradeInfo(
            string.IsNullOrWhiteSpace(standard.StandardCode) ? "GB/T 3190" : standard.StandardCode,
            null,
            rows);
    }

    /// <summary>限值文本格式化（按标准表列位数固定小数，如 0.1 位 1 → "0.5"；含量单位统一为质量分数 %）。</summary>
    private static string Format(double value, int decimals) => value.ToString($"0.{new string('0', decimals)}");
}
