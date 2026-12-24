using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpectroscopicAnalysis.Host.DeviceInterface.Gnr;

/// <summary>
/// GNR 协议统一 JSON 序列化配置：字段名与协议 v1.3 完全一致（ID_COMMAND/SAMPLECODE 等大写下划线风格），
/// 时间戳统一 yyyy-MM-dd HH:mm:ss 字符串（协议第 7 节），UTF-8，浮点数不带千位分隔符。
/// </summary>
public static class GnrJsonOptions
{
    /// <summary>序列化/反序列化共用配置（请求与响应同一套，收发对称）。</summary>
    public static readonly JsonSerializerOptions Serializer = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNameCaseInsensitive = true, // 兼容现场可能的 OverallStatus/overallstatus 大小写差异
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new GnrTimestampConverter() },
    };
}

/// <summary>yyyy-MM-dd HH:mm:ss 时间戳转换器（协议第 7 节：统一格式，无时区偏移）。</summary>
public sealed class GnrTimestampConverter : JsonConverter<DateTime>
{
    private const string Format = "yyyy-MM-dd HH:mm:ss";

    /// <inheritdoc />
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString()
            ?? throw new JsonException("GNR 时间戳字段为 null");
        return DateTime.ParseExact(text, Format, null);
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString(Format, null));
}

// ============ 100 STATUS_REQUEST ============

/// <summary>100 状态查询请求（上位机 → OES；固定周期轮询兼作心跳）。</summary>
public sealed record GnrStatusRequest
{
    /// <summary>固定值 100。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; } = GnrCommandIds.StatusRequest;

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; } = DateTime.Now;

    /// <summary>无分析流程时为空串；否则为已接收的样品代码。</summary>
    [JsonPropertyName("SAMPLECODE")]
    public string SampleCode { get; init; } = string.Empty;
}

/// <summary>100 状态查询响应（OES → 上位机；激发进度/心跳共用）。</summary>
public sealed record GnrStatusResponse
{
    /// <summary>固定值 100。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; }

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; }

    /// <summary>无分析流程时为空串；否则为当前样品代码。</summary>
    [JsonPropertyName("SAMPLECODE")]
    public string SampleCode { get; init; } = string.Empty;

    /// <summary>错误信息（协议表 1-3）。</summary>
    [JsonPropertyName("ERROR_INFO")]
    public GnrSparkErrorInfo ErrorInfo { get; init; }

    /// <summary>仪器状态（协议表 1-2）。</summary>
    [JsonPropertyName("ID_STATUS")]
    public GnrInstrumentStatus Status { get; init; }

    /// <summary>当前流程类型（协议表 1-1）。</summary>
    [JsonPropertyName("ID_CYCLE")]
    public GnrCycleType CycleType { get; init; }

    /// <summary>当前火花激发次数。</summary>
    [JsonPropertyName("N_SPARK")]
    public int SparkCount { get; init; }

    /// <summary>本样品所需火花激发总次数。</summary>
    [JsonPropertyName("TOT_SPARK")]
    public int TotalSparks { get; init; }

    /// <summary>当前样品序号。</summary>
    [JsonPropertyName("N_SAMPLE")]
    public int SampleIndex { get; init; }

    /// <summary>本流程所需样品总数。</summary>
    [JsonPropertyName("TOT_SAMPLES")]
    public int TotalSamples { get; init; }
}

// ============ 110 CYCLE_START_REQUEST ============

/// <summary>110 启动流程请求（上位机 → OES；方法 ID 随命令一并下发，无需单独方法切换命令）。</summary>
public sealed record GnrCycleStartRequest
{
    /// <summary>固定值 110。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; } = GnrCommandIds.CycleStartRequest;

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; } = DateTime.Now;

    /// <summary>样品代码。</summary>
    [JsonPropertyName("SAMPLECODE")]
    public string SampleCode { get; init; } = string.Empty;

    /// <summary>
    /// 方法 ID（可用 150 命令查询）。真机方法 ID 为数字（150 响应 "MethodID":335），按数字下发。
    /// 2026-12-24 真机实测：字符串（"335"）与数字（349）两种形式发送，110 应答均只含 ID_COMMAND 与 TIMESTAMP、
    /// 不含 RESPONSE——METHOD_ID 类型不是原因，110 应答缺 RESPONSE 的问题待与 GNR 确认。
    /// </summary>
    [JsonPropertyName("METHOD_ID")]
    public int MethodId { get; init; }

    /// <summary>偏移/类型标样 ID（可用 150 命令查询）。</summary>
    [JsonPropertyName("OFFSET_TYPE_ID")]
    public int OffsetTypeId { get; init; }

    /// <summary>重复次数，默认 0；若结果响应为 4（未知方法）则递增。</summary>
    [JsonPropertyName("N_CYCLE")]
    public int CycleCount { get; init; }

    /// <summary>流程类型（协议表 1-1：1 分析 / 2 标准化 / 3 控样检查）。</summary>
    [JsonPropertyName("ID_CYCLE")]
    public GnrCycleType CycleType { get; init; } = GnrCycleType.Analysis;
}

/// <summary>110 启动流程响应（OES → 上位机）。</summary>
public sealed record GnrCycleStartResponseMessage
{
    /// <summary>固定值 110。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; }

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; }

    /// <summary>无分析流程时为空串；否则为已接收的样品代码。</summary>
    [JsonPropertyName("SAMPLECODE")]
    public string SampleCode { get; init; } = string.Empty;

    /// <summary>方法 ID（数字——按 150 响应的数字 MethodID 推定；真机尚未返回过带此字段的 110/160/161 应答）。</summary>
    [JsonPropertyName("METHOD_ID")]
    public int MethodId { get; init; }

    /// <summary>偏移/类型标样 ID。</summary>
    [JsonPropertyName("OFFSET_TYPE_ID")]
    public int OffsetTypeId { get; init; }

    /// <summary>响应结果（0 无效 / 1 OK / 2 拒绝 / 3 未知样品 / 4 未知方法 / 5 未知标样）。</summary>
    [JsonPropertyName("RESPONSE")]
    public GnrCycleStartResponse Response { get; init; }

    /// <summary>所需火花激发次数。</summary>
    [JsonPropertyName("TOT_SPARKS")]
    public int TotalSparks { get; init; }

    /// <summary>所需样品数量。</summary>
    [JsonPropertyName("TOT_SAMPLES")]
    public int TotalSamples { get; init; }
}

// ============ 120 SAMPLE_POSITIONED ============

/// <summary>120 样品就位通知请求（上位机 → OES；仪器收到后开始火花激发）。</summary>
public sealed record GnrSamplePositionedRequest
{
    /// <summary>固定值 120。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; } = GnrCommandIds.SamplePositioned;

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; } = DateTime.Now;

    /// <summary>样品代码。</summary>
    [JsonPropertyName("SAMPLECODE")]
    public string SampleCode { get; init; } = string.Empty;

    /// <summary>当前火花激发序号。</summary>
    [JsonPropertyName("N_SPARK")]
    public int SparkIndex { get; init; }
}

/// <summary>120 样品就位通知响应（OES → 上位机）。</summary>
public sealed record GnrSamplePositionedResponse
{
    /// <summary>固定值 120。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; }

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; }

    /// <summary>样品代码。</summary>
    [JsonPropertyName("SAMPLECODE")]
    public string SampleCode { get; init; } = string.Empty;

    /// <summary>响应结果（0 无效 / 1 OK / 2 错误）。</summary>
    [JsonPropertyName("RESPONSE")]
    public GnrPositionedResponse Response { get; init; }
}

// ============ 140 HOME_REQUEST ============

/// <summary>140 复位请求（上位机 → OES；中止当前流程并准备接受新流程）。</summary>
public sealed record GnrHomeRequest
{
    /// <summary>固定值 140。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; } = GnrCommandIds.HomeRequest;

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; } = DateTime.Now;
}

/// <summary>140 复位响应（OES → 上位机）。</summary>
public sealed record GnrHomeResponseMessage
{
    /// <summary>固定值 140。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; }

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; }

    /// <summary>响应结果（0 未定义 / 1 OK / 2 错误）。</summary>
    [JsonPropertyName("RESPONSE")]
    public GnrHomeResponse Response { get; init; }
}

// ============ 150 METHOD_INFO_REQUEST ============
// 字段名以 2026-12-24 现场真机报文为准（与协议 v1.3 文档示例有差异：
// MethodID 为数字、偏移标样字段名带斜杠 Offset/TypeSTD、标准化时间为 LastStd、元素 ID 字段名为 ID、
// 参考强度为 Ref_Int，且元素下多出文档未记载的 Coeff 漂移校正系数数组）。

/// <summary>150 方法信息请求（上位机 → OES）。</summary>
public sealed record GnrMethodInfoRequest
{
    /// <summary>固定值 150。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; } = GnrCommandIds.MethodInfoRequest;

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; } = DateTime.Now;
}

/// <summary>150 方法信息响应（OES → 上位机；含可用方法/标样/元素明细，漂移校正系数由 OES 内部计算后经本命令下发）。</summary>
public sealed record GnrMethodInfoResponse
{
    /// <summary>固定值 150。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; }

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; }

    /// <summary>可用方法数组（每方法含标样列表/标准化样品/元素明细）。</summary>
    [JsonPropertyName("AVAILABLEMETHODS")]
    public IReadOnlyList<GnrMethodInfo> AvailableMethods { get; init; } = [];
}

/// <summary>150 响应中的单个方法信息。</summary>
public sealed record GnrMethodInfo
{
    /// <summary>方法名称（如 "Cast Iron"）。</summary>
    [JsonPropertyName("MethodName")]
    public string MethodName { get; init; } = string.Empty;

    /// <summary>方法标识（真机为数字 ID，如 349；文档示例的 "FE00" 字符串与实际不符）。</summary>
    [JsonPropertyName("MethodID")]
    public int MethodId { get; init; }

    /// <summary>偏移/类型标样列表（真机字段名为 Offset/TypeSTD；至少一个，可为不影响结果的中性标样）。</summary>
    [JsonPropertyName("Offset/TypeSTD")]
    public IReadOnlyList<GnrOffsetTypeStd> OffsetTypeStds { get; init; } = [];

    /// <summary>最近一次标准化时间（真机字段名为 LastStd）。</summary>
    [JsonPropertyName("LastStd")]
    public DateTime? LastStandardization { get; init; }

    /// <summary>标准化样品列表（按 Order 顺序）。</summary>
    [JsonPropertyName("STDSamples")]
    public IReadOnlyList<GnrStdSample> StdSamples { get; init; } = [];

    /// <summary>元素明细（含各元素所用标准化样品与参考强度）。</summary>
    [JsonPropertyName("Elements")]
    public IReadOnlyList<GnrMethodElement> Elements { get; init; } = [];
}

/// <summary>150 响应中的偏移/类型标样条目。</summary>
public sealed record GnrOffsetTypeStd
{
    /// <summary>标样 ID。</summary>
    [JsonPropertyName("ID")]
    public int Id { get; init; }

    /// <summary>标样名称。</summary>
    [JsonPropertyName("Name")]
    public string Name { get; init; } = string.Empty;
}

/// <summary>150 响应中的标准化样品条目。</summary>
public sealed record GnrStdSample
{
    /// <summary>激发/测量顺序号。</summary>
    [JsonPropertyName("Order")]
    public int Order { get; init; }

    /// <summary>标准样品名称。</summary>
    [JsonPropertyName("Name")]
    public string Name { get; init; } = string.Empty;
}

/// <summary>150 响应中的元素明细。</summary>
public sealed record GnrMethodElement
{
    /// <summary>元素标识符（真机字段名为 ID，数字；文档示例的 ElementID 与实际不符）。</summary>
    [JsonPropertyName("ID")]
    public int ElementId { get; init; }

    /// <summary>元素符号（如 "Si"）。</summary>
    [JsonPropertyName("Name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>漂移校正多项式系数（真机报文新增，文档未记载；实测为方法级——同一方法所有元素共用同一组系数，OES 在每个元素下重复下发）。</summary>
    [JsonPropertyName("Coeff")]
    public IReadOnlyList<double> Coefficients { get; init; } = [];

    /// <summary>该元素所用标准化样品明细（含参考强度）。</summary>
    [JsonPropertyName("Samples")]
    public IReadOnlyList<GnrElementSampleRef> Samples { get; init; } = [];
}

/// <summary>150 响应中元素的标准化样品参考强度条目。</summary>
public sealed record GnrElementSampleRef
{
    /// <summary>标准样品名称。</summary>
    [JsonPropertyName("Name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>参考强度值（真机字段名为 Ref_Int；文档示例的 RefIntensity 与实际不符）。</summary>
    [JsonPropertyName("Ref_Int")]
    public double RefIntensity { get; init; }
}

// ============ 160 RESULT_ANALYSIS_DATA_REQUEST ============

/// <summary>160 详细分析数据请求（上位机 → OES；激发全部完成后调用）。</summary>
public sealed record GnrAnalysisDataRequest
{
    /// <summary>固定值 160。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; } = GnrCommandIds.AnalysisDataRequest;

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; } = DateTime.Now;

    /// <summary>样品代码。</summary>
    [JsonPropertyName("SAMPLECODE")]
    public string SampleCode { get; init; } = string.Empty;
}

/// <summary>160 详细分析数据响应（OES → 上位机；浓度已应用最近标准化系数，离群点检测由上位机负责）。</summary>
public sealed record GnrAnalysisDataResponse
{
    /// <summary>固定值 160。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; }

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; }

    /// <summary>样品代码。</summary>
    [JsonPropertyName("SAMPLECODE")]
    public string SampleCode { get; init; } = string.Empty;

    /// <summary>方法 ID（数字——按 150 响应的数字 MethodID 推定；真机尚未返回过带此字段的 110/160/161 应答）。</summary>
    [JsonPropertyName("METHOD_ID")]
    public int MethodId { get; init; }

    /// <summary>本结果中的元素数量（与 Elements 数组长度一致）。</summary>
    [JsonPropertyName("N_ELEMENTS")]
    public int ElementCount { get; init; }

    /// <summary>每个元素的火花点数量（所有元素相同，与 SparkPoints 长度一致）。</summary>
    [JsonPropertyName("N_SPARK_POINTS")]
    public int SparkPointCount { get; init; }

    /// <summary>总体状态（0 OK / 1 警告 / 2 失败）。</summary>
    [JsonPropertyName("OverallStatus")]
    public GnrResultOverallStatus OverallStatus { get; init; }

    /// <summary>各元素数据（最终浓度 + 平均强度 + 各火花点原始数据）。</summary>
    [JsonPropertyName("Elements")]
    public IReadOnlyList<GnrAnalysisElement> Elements { get; init; } = [];
}

/// <summary>160 响应中的单元素分析数据。</summary>
public sealed record GnrAnalysisElement
{
    /// <summary>元素标识符（具体取值格式待与 GNR 确认——协议附录 B）。</summary>
    [JsonPropertyName("ElementID")]
    public int ElementId { get; init; }

    /// <summary>元素符号（如 "Si"）。</summary>
    [JsonPropertyName("Name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>最终浓度值（已应用最近标准化系数校正）。</summary>
    [JsonPropertyName("Concentration")]
    public double Concentration { get; init; }

    /// <summary>平均/代表性强度。</summary>
    [JsonPropertyName("Intensity")]
    public double Intensity { get; init; }

    /// <summary>单位代码（0 = %，1 = ppm）。</summary>
    [JsonPropertyName("Unit")]
    public GnrConcentrationUnit Unit { get; init; }

    /// <summary>各火花点记录（共 N_SPARK_POINTS 条）。</summary>
    [JsonPropertyName("SparkPoints")]
    public IReadOnlyList<GnrSparkPoint> SparkPoints { get; init; } = [];
}

/// <summary>火花点记录（160 响应：强度 + 浓度；161 响应仅强度）。</summary>
public sealed record GnrSparkPoint
{
    /// <summary>火花点序号（从 1 开始）。</summary>
    [JsonPropertyName("PointIndex")]
    public int PointIndex { get; init; }

    /// <summary>该火花点的浓度值（仅 160 响应携带）。</summary>
    [JsonPropertyName("Concentration")]
    public double? Concentration { get; init; }

    /// <summary>该火花点的原始强度。</summary>
    [JsonPropertyName("Intensity")]
    public double Intensity { get; init; }
}

// ============ 161 RESULT_STD_DATA_REQUEST ============

/// <summary>161 详细标准化数据请求（上位机 → OES；标准化流程激发结束后调用）。</summary>
public sealed record GnrStdDataRequest
{
    /// <summary>固定值 161。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; } = GnrCommandIds.StdDataRequest;

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; } = DateTime.Now;

    /// <summary>样品代码。</summary>
    [JsonPropertyName("SAMPLECODE")]
    public string SampleCode { get; init; } = string.Empty;
}

/// <summary>161 详细标准化数据响应（OES → 上位机；供上位机对照证书值校验 RSD 和偏倚）。</summary>
public sealed record GnrStdDataResponse
{
    /// <summary>固定值 161。</summary>
    [JsonPropertyName("ID_COMMAND")]
    public int IdCommand { get; init; }

    /// <summary>时间戳。</summary>
    [JsonPropertyName("TIMESTAMP")]
    public DateTime Timestamp { get; init; }

    /// <summary>样品代码。</summary>
    [JsonPropertyName("SAMPLECODE")]
    public string SampleCode { get; init; } = string.Empty;

    /// <summary>方法 ID（数字——按 150 响应的数字 MethodID 推定；真机尚未返回过带此字段的 110/160/161 应答）。</summary>
    [JsonPropertyName("METHOD_ID")]
    public int MethodId { get; init; }

    /// <summary>本结果中的元素数量（与 Elements 数组长度一致）。</summary>
    [JsonPropertyName("N_ELEMENTS")]
    public int ElementCount { get; init; }

    /// <summary>每个元素的火花点数量（所有元素相同，与 SparkPoints 长度一致）。</summary>
    [JsonPropertyName("N_SPARK_POINTS")]
    public int SparkPointCount { get; init; }

    /// <summary>总体状态（0 OK / 1 警告 / 2 失败）。</summary>
    [JsonPropertyName("OverallStatus")]
    public GnrResultOverallStatus OverallStatus { get; init; }

    /// <summary>各元素数据（参考强度 + 实测强度 + 各火花点原始强度）。</summary>
    [JsonPropertyName("Elements")]
    public IReadOnlyList<GnrStdElement> Elements { get; init; } = [];
}

/// <summary>161 响应中的单元素标准化数据。</summary>
public sealed record GnrStdElement
{
    /// <summary>元素标识符（具体取值格式待与 GNR 确认——协议附录 B）。</summary>
    [JsonPropertyName("ElementID")]
    public int ElementId { get; init; }

    /// <summary>元素符号（如 "Si"）。</summary>
    [JsonPropertyName("Name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>参考强度值。</summary>
    [JsonPropertyName("RefIntensity")]
    public double RefIntensity { get; init; }

    /// <summary>平均/代表性强度。</summary>
    [JsonPropertyName("Intensity")]
    public double Intensity { get; init; }

    /// <summary>各火花点记录（共 N_SPARK_POINTS 条，仅含强度）。</summary>
    [JsonPropertyName("SparkPoints")]
    public IReadOnlyList<GnrSparkPoint> SparkPoints { get; init; } = [];
}
