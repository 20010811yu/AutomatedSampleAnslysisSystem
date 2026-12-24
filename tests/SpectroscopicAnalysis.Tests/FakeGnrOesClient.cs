using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// GNR OES 协议客户端假件：不建 TCP 连接，记录各命令调用与入参，响应/异常可预设，
/// 供调试页 ViewModel 等上层消费方单测使用。
/// </summary>
public sealed class FakeGnrOesClient : IGnrOesClient
{
    /// <summary>各命令调用计数（键 = 命令号 100/110/120/140/150/160/161）。</summary>
    public Dictionary<int, int> CallCounts { get; } = [];

    /// <summary>最近一次 110 启动流程入参（null=未调用）。</summary>
    public GnrCycleStartRequest? LastCycleStart { get; private set; }

    /// <summary>最近一次 120 样品就位入参（null=未调用）。</summary>
    public GnrSamplePositionedRequest? LastPositioned { get; private set; }

    /// <summary>最近一次 160/161 取数据入参样品代码（null=未调用）。</summary>
    public string? LastResultSampleCode { get; private set; }

    /// <summary>预设异常：非 null 时所有命令调用一律抛出（错误红字路径用）。</summary>
    public Exception? ErrorToThrow { get; set; }

    /// <summary>预设 100 状态响应（null 时返回默认就绪响应）。</summary>
    public GnrStatusResponse? StatusResponse { get; set; }

    /// <summary>状态脚本队列：非空时每次 100 调用按序出队（耗尽后回落 StatusResponse/默认），供流程时序用例编排。</summary>
    public Queue<GnrStatusResponse>? StatusQueue { get; set; }

    /// <summary>预设 110 启动流程响应（null 时返回默认 OK / TOT_SPARKS=3）。</summary>
    public GnrCycleStartResponseMessage? CycleStartResponse { get; set; }

    /// <summary>便捷入队：按（状态, 激发计数）依次添加状态脚本。</summary>
    public void EnqueueStatus(GnrInstrumentStatus status, int sparkCount = 0)
    {
        StatusQueue ??= new Queue<GnrStatusResponse>();
        StatusQueue.Enqueue(new GnrStatusResponse
        {
            Status = status,
            ErrorInfo = GnrSparkErrorInfo.NoError,
            SparkCount = sparkCount,
        });
    }

    /// <summary>模拟连接状态（IsConnected 属性数据源）。</summary>
    public bool Connected { get; set; }

    public bool IsConnected => Connected;

    public Task ConnectAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<GnrStatusResponse> GetStatusAsync(CancellationToken ct)
    {
        Count(100);
        ThrowIfSet();
        if (StatusQueue is { Count: > 0 })
        {
            return Task.FromResult(StatusQueue.Dequeue());
        }
        return Task.FromResult(StatusResponse ?? new GnrStatusResponse
        {
            Status = GnrInstrumentStatus.ReadyNewCycle,
            ErrorInfo = GnrSparkErrorInfo.NoError,
        });
    }

    public Task<GnrCycleStartResponseMessage> StartCycleAsync(GnrCycleStartRequest request, CancellationToken ct)
    {
        Count(110);
        ThrowIfSet();
        LastCycleStart = request;
        return Task.FromResult(CycleStartResponse ?? new GnrCycleStartResponseMessage
        {
            Response = GnrCycleStartResponse.Ok,
            MethodId = request.MethodId,
            TotalSparks = 3,
            TotalSamples = 1,
        });
    }

    public Task<GnrSamplePositionedResponse> NotifySamplePositionedAsync(GnrSamplePositionedRequest request, CancellationToken ct)
    {
        Count(120);
        ThrowIfSet();
        LastPositioned = request;
        return Task.FromResult(new GnrSamplePositionedResponse { Response = GnrPositionedResponse.Ok });
    }

    public Task<GnrHomeResponseMessage> HomeAsync(CancellationToken ct)
    {
        Count(140);
        ThrowIfSet();
        return Task.FromResult(new GnrHomeResponseMessage { Response = GnrHomeResponse.Ok });
    }

    public Task<GnrMethodInfoResponse> GetMethodInfoAsync(CancellationToken ct)
    {
        Count(150);
        ThrowIfSet();
        // 按真机 150 报文结构构造（MethodID 数字 + Offset/TypeSTD + 元素 ID/Ref_Int/Coeff）
        return Task.FromResult(new GnrMethodInfoResponse
        {
            AvailableMethods =
            [
                new GnrMethodInfo
                {
                    MethodName = "Cast Iron",
                    MethodId = 349,
                    OffsetTypeStds = [new GnrOffsetTypeStd { Id = 895, Name = "Cast Iron" }],
                    Elements =
                    [
                        new GnrMethodElement
                        {
                            ElementId = 6948,
                            Name = "C",
                            Coefficients = [-0.000610546264107149, 1.033425920296474, 0],
                            Samples = [new GnrElementSampleRef { Name = "RE12/375", RefIntensity = 0.0155797644935178 }],
                        },
                    ],
                },
            ],
        });
    }

    public Task<GnrAnalysisDataResponse> GetAnalysisResultAsync(string sampleCode, CancellationToken ct)
    {
        Count(160);
        ThrowIfSet();
        LastResultSampleCode = sampleCode;
        return Task.FromResult(new GnrAnalysisDataResponse
        {
            SampleCode = sampleCode,
            MethodId = "FE00",
            ElementCount = 1,
            SparkPointCount = 1,
            Elements =
            [
                new GnrAnalysisElement
                {
                    Name = "Si",
                    Concentration = 0.12,
                    Intensity = 2.43,
                    SparkPoints = [new GnrSparkPoint { PointIndex = 1, Intensity = 2.43, Concentration = 0.12 }],
                },
            ],
        });
    }

    public Task<GnrStdDataResponse> GetStdResultAsync(string sampleCode, CancellationToken ct)
    {
        Count(161);
        ThrowIfSet();
        LastResultSampleCode = sampleCode;
        return Task.FromResult(new GnrStdDataResponse
        {
            SampleCode = sampleCode,
            MethodId = "FE00",
            ElementCount = 1,
            SparkPointCount = 1,
            Elements =
            [
                new GnrStdElement
                {
                    Name = "Si",
                    RefIntensity = 2.43,
                    Intensity = 2.40,
                    SparkPoints = [new GnrSparkPoint { PointIndex = 1, Intensity = 2.40 }],
                },
            ],
        });
    }

    public void Dispose()
    {
    }

    private void Count(int command)
    {
        CallCounts[command] = CallCounts.TryGetValue(command, out var n) ? n + 1 : 1;
    }

    private void ThrowIfSet()
    {
        if (ErrorToThrow is { } error)
        {
            throw error;
        }
    }
}
