using System.Text.Json;
using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// GNR 协议消息序列化用例：字段名与协议 v1.3 完全一致（ID_COMMAND 等大写下划线风格）、
/// 时间戳 yyyy-MM-dd HH:mm:ss、协议文档中的 JSON 示例可原样反序列化（往返一致）。
/// </summary>
public class GnrMessageTests
{
    private static string Serialize<T>(T message) =>
        JsonSerializer.Serialize(message, GnrJsonOptions.Serializer);

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, GnrJsonOptions.Serializer)
        ?? throw new InvalidOperationException("反序列化结果为 null");

    [Fact]
    public void 状态请求_序列化字段名与协议一致()
    {
        var json = Serialize(new GnrStatusRequest { SampleCode = "P20261118001" });

        Assert.Contains("\"ID_COMMAND\":100", json);
        Assert.Contains("\"SAMPLECODE\":\"P20261118001\"", json);
        // 时间戳格式 yyyy-MM-dd HH:mm:ss（无 T 分隔符/时区）
        Assert.Matches(@"\""TIMESTAMP\"":\""\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\""", json);
    }

    [Fact]
    public void 状态响应_协议文档示例字段全部映射()
    {
        var json = """
            {"ID_COMMAND":100,"TIMESTAMP":"2026-11-18 10:30:00","SAMPLECODE":"P20261118001",
             "ERROR_INFO":1,"ID_STATUS":3,"ID_CYCLE":1,"N_SPARK":2,"TOT_SPARK":3,"N_SAMPLE":1,"TOT_SAMPLES":1}
            """;
        var response = Deserialize<GnrStatusResponse>(json);

        Assert.Equal(100, response.IdCommand);
        Assert.Equal(new DateTime(2026, 11, 18, 10, 30, 0), response.Timestamp);
        Assert.Equal("P20261118001", response.SampleCode);
        Assert.Equal(GnrSparkErrorInfo.NoError, response.ErrorInfo);
        Assert.Equal(GnrInstrumentStatus.Processing, response.Status);
        Assert.Equal(GnrCycleType.Analysis, response.CycleType);
        Assert.Equal(2, response.SparkCount);
        Assert.Equal(3, response.TotalSparks);
        Assert.Equal(1, response.SampleIndex);
        Assert.Equal(1, response.TotalSamples);
    }

    [Fact]
    public void 启动流程请求_方法与标样字段随命令下发()
    {
        var json = Serialize(new GnrCycleStartRequest
        {
            SampleCode = "P20261118001",
            MethodId = 335,
            OffsetTypeId = 1,
            CycleType = GnrCycleType.Analysis,
        });

        Assert.Contains("\"ID_COMMAND\":110", json);
        // 方法 ID 按数字下发（与真机 150 响应的数字 MethodID 一致）
        Assert.Contains("\"METHOD_ID\":335,", json);
        Assert.Contains("\"OFFSET_TYPE_ID\":1", json);
        Assert.Contains("\"N_CYCLE\":0", json);
        Assert.Contains("\"ID_CYCLE\":1", json);
    }

    [Fact]
    public void 启动流程响应_拒绝码映射()
    {
        var json = """
            {"ID_COMMAND":110,"TIMESTAMP":"2026-11-18 10:30:00","SAMPLECODE":"","METHOD_ID":335,
             "OFFSET_TYPE_ID":1,"RESPONSE":4,"TOT_SPARKS":3,"TOT_SAMPLES":1}
            """;
        var response = Deserialize<GnrCycleStartResponseMessage>(json);

        Assert.Equal(GnrCycleStartResponse.UnknownMethodId, response.Response);
        Assert.Equal(3, response.TotalSparks);
    }

    [Fact]
    public void 样品就位与复位_往返一致()
    {
        var positionedJson = """
            {"ID_COMMAND":120,"TIMESTAMP":"2026-11-18 10:30:00","SAMPLECODE":"P20261118001","RESPONSE":1}
            """;
        var positioned = Deserialize<GnrSamplePositionedResponse>(positionedJson);
        Assert.Equal(GnrPositionedResponse.Ok, positioned.Response);
        Assert.Equal("P20261118001", positioned.SampleCode);

        var homeJson = """{"ID_COMMAND":140,"TIMESTAMP":"2026-11-18 10:30:00","RESPONSE":2}""";
        var home = Deserialize<GnrHomeResponseMessage>(homeJson);
        Assert.Equal(GnrHomeResponse.Error, home.Response);

        // 请求侧序列化命令号
        Assert.Contains("\"ID_COMMAND\":120", Serialize(new GnrSamplePositionedRequest { SampleCode = "P20261118001", SparkIndex = 2 }));
        Assert.Contains("\"ID_COMMAND\":140", Serialize(new GnrHomeRequest()));
    }

    [Fact]
    public void 方法信息响应_真机报文字段完整映射()
    {
        // 2026-12-24 现场真机 150 响应节选（Cast Iron）：
        // MethodID 为数字、偏移标样字段名带斜杠 Offset/TypeSTD、标准化时间为 LastStd、
        // 元素 ID 字段名为 ID、参考强度为 Ref_Int、元素下含文档未记载的 Coeff 漂移校正系数
        var json = """
            {"ID_COMMAND":150,"TIMESTAMP":"2026-12-24 09:28:15","AVAILABLEMETHODS":[
              {"MethodName":"Cast Iron","MethodID":349,
               "Offset/TypeSTD":[{"ID":895,"Name":"Cast Iron"}],
               "LastStd":"2026-08-05 10:53:39",
               "STDSamples":[{"Order":0,"Name":"RE12/375"},{"Order":3,"Name":"RG13/1080"}],
               "Elements":[
                 {"ID":6948,"Name":"C","Coeff":[-0.000610546264107149,1.033425920296474,0],
                  "Samples":[{"Name":"RE12/375","Ref_Int":0.0155797644935178}]},
                 {"ID":6949,"Name":"Si","Coeff":[-0.000610546264107149,1.033425920296474,0],
                  "Samples":[{"Name":"RE12/375","Ref_Int":0.00454153773153533}]}]}]}
            """;
        var response = Deserialize<GnrMethodInfoResponse>(json);

        var method = Assert.Single(response.AvailableMethods);
        Assert.Equal("Cast Iron", method.MethodName);
        Assert.Equal(349, method.MethodId);
        Assert.Equal(new DateTime(2026, 8, 5, 10, 53, 39), method.LastStandardization);
        var stdSample = Assert.Single(method.OffsetTypeStds);
        Assert.Equal((895, "Cast Iron"), (stdSample.Id, stdSample.Name));
        Assert.Equal(2, method.StdSamples.Count);
        Assert.Equal(2, method.Elements.Count);

        var si = method.Elements[1];
        Assert.Equal(("Si", 6949), (si.Name, si.ElementId));
        Assert.Equal(-0.000610546264107149, si.Coefficients[0]);
        Assert.Equal(1.033425920296474, si.Coefficients[1]);
        Assert.Equal(0, si.Coefficients[2]);
        Assert.Equal(0.00454153773153533, si.Samples[0].RefIntensity);
        Assert.Equal("RE12/375", si.Samples[0].Name);
    }

    [Fact]
    public void 分析数据响应_协议文档示例160完整映射()
    {
        var json = """
            {"ID_COMMAND":160,"TIMESTAMP":"2026-11-18 14:30:23","SAMPLECODE":"P20261118001","METHOD_ID":335,
             "N_ELEMENTS":2,"N_SPARK_POINTS":2,"OverallStatus":0,
             "Elements":[
               {"ElementID":2,"Name":"Si","Concentration":0.452,"Intensity":12580.15,"Unit":0,
                "SparkPoints":[{"PointIndex":1,"Concentration":0.455,"Intensity":12610.20},
                               {"PointIndex":2,"Concentration":0.448,"Intensity":12550.10}]},
               {"ElementID":3,"Name":"C","Concentration":1.32,"Intensity":42594.62,"Unit":1,
                "SparkPoints":[{"PointIndex":1,"Concentration":1.33,"Intensity":42739.73},
                               {"PointIndex":2,"Concentration":1.31,"Intensity":42449.49}]}]}
            """;
        var response = Deserialize<GnrAnalysisDataResponse>(json);

        Assert.Equal(GnrCommandIds.AnalysisDataRequest, response.IdCommand);
        Assert.Equal(335, response.MethodId);
        Assert.Equal((2, 2), (response.ElementCount, response.SparkPointCount));
        Assert.Equal(GnrResultOverallStatus.Ok, response.OverallStatus);

        var si = response.Elements[0];
        Assert.Equal(0.452, si.Concentration);
        Assert.Equal(GnrConcentrationUnit.Percent, si.Unit);
        Assert.Equal(12550.10, si.SparkPoints[1].Intensity);
        Assert.Equal(0.448, si.SparkPoints[1].Concentration);
        // 160 响应的火花点带浓度
        Assert.NotNull(si.SparkPoints[0].Concentration);

        var c = response.Elements[1];
        Assert.Equal(GnrConcentrationUnit.Ppm, c.Unit);
        Assert.Equal(1.32, c.Concentration);
    }

    [Fact]
    public void 标准化数据响应_协议文档示例161完整映射()
    {
        var json = """
            {"ID_COMMAND":161,"TIMESTAMP":"2026-11-18 14:30:23","SAMPLECODE":"P20261118001","METHOD_ID":335,
             "N_ELEMENTS":2,"N_SPARK_POINTS":2,"OverallStatus":1,
             "Elements":[
               {"ElementID":2,"Name":"Si","RefIntensity":14310.21,"Intensity":12580.15,
                "SparkPoints":[{"PointIndex":1,"Intensity":12610.20},{"PointIndex":2,"Intensity":12550.10}]},
               {"ElementID":3,"Name":"C","RefIntensity":46484.12,"Intensity":42594.62,
                "SparkPoints":[{"PointIndex":1,"Intensity":42739.73},{"PointIndex":2,"Intensity":42449.49}]}]}
            """;
        var response = Deserialize<GnrStdDataResponse>(json);

        Assert.Equal(GnrCommandIds.StdDataRequest, response.IdCommand);
        Assert.Equal(GnrResultOverallStatus.Warning, response.OverallStatus);
        var si = response.Elements[0];
        Assert.Equal(14310.21, si.RefIntensity);
        // 161 响应的火花点不含浓度（反序列化为 null）
        Assert.Null(si.SparkPoints[0].Concentration);
    }

    [Fact]
    public void 序列化往返_请求对象序列化后可原样还原()
    {
        var request = new GnrCycleStartRequest
        {
            Timestamp = new DateTime(2026, 11, 18, 10, 30, 0), // 协议时间戳无毫秒位，须整秒保证往返相等
            SampleCode = "P20261118001",
            MethodId = 335,
            OffsetTypeId = 1,
            CycleCount = 1,
            CycleType = GnrCycleType.Standardization,
        };
        var roundTrip = Deserialize<GnrCycleStartRequest>(Serialize(request));

        Assert.Equal(request, roundTrip);
    }
}
