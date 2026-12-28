using System.Threading.Tasks;
using SpectroscopicAnalysis.Host.Compatibility;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Text;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Host.DeviceInterface.Gnr;

/// <summary>
/// GNR OES 协议 TCP 客户端（协议 v1.3：JSON over TCP，OES 为服务器）。
/// 每次「请求 → 响应」：序列化 JSON 写入 → 读取一帧 JSON → 按命令号反序列化。
/// - 帧定界：v1.3 文档未明确分帧方式，默认按【换行分隔 JSON】实现（写入附加 '\n'，按行读取），
///   现场联调若确认其他定界方式，仅需调整 <see cref="WriteFrameAsync"/>/<see cref="ReadFrameAsync"/>。
/// - 超时与重试：取 <see cref="GnrConnectionOptions"/> 集中配置；重试耗尽走 IErrorCollector 报警链路后抛业务异常。
/// - 错误码：连接失败 4010 / 请求超时重试耗尽 4011 / 响应解析失败 4012 / 命令被拒绝 4013（见 LoggingAlarm.ErrorCodes）。
/// - 通信报文经独立日志文件留痕（logs/gnr/，按天滚动保留 3 天，与 PLC 通信日志同基建）。
/// </summary>
public sealed class GnrOesClient : IGnrOesClient
{
    /// <summary>GNR 通信日志文件名前缀（logs/gnr/gnr-yyyyMMdd.log）。</summary>
    private const string LogFilePrefix = "gnr";

    private readonly GnrConnectionOptions _options;
    private readonly IErrorCollector _errorCollector;
    private readonly DeviceLogFileWriter _commLog;
    private readonly SemaphoreSlim _ioGate = new(1, 1); // 请求-响应成对交互串行化
    private TcpClient? _tcp;

    /// <summary>构造（DI 单例；报文日志目录随程序基目录）。</summary>
    public GnrOesClient(GnrConnectionOptions options, IErrorCollector errorCollector)
    {
        _options = options;
        _errorCollector = errorCollector;
        _commLog = new DeviceLogFileWriter(
            Path.Combine(AppContext.BaseDirectory, "logs", LogFilePrefix),
            filePrefix: LogFilePrefix,
            retainedDays: DeviceLogFileWriterDefaults.RetainedDays,
            maxLines: DeviceLogFileWriterDefaults.MaxLines);
    }

    /// <inheritdoc />
    public bool IsConnected => _tcp?.Connected == true;

    /// <inheritdoc />
    public async Task ConnectAsync(CancellationToken ct)
    {
        if (IsConnected)
        {
            return;
        }

        // 建连也受重试上限约束（AGENTS 规则 5）；全部失败进错误链（4010）并抛业务异常
        for (var attempt = 1; attempt <= _options.RetryCount; attempt++)
        {
            ThrowIfCancellationRequested(ct);
            try
            {
                var client = new TcpClient();
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(_options.ConnectTimeoutMs);
                await client.ConnectAsync(_options.Host, _options.Port).WithCancellationNet48(timeoutCts.Token).ConfigureAwait(false);
                _tcp = client;
                LogComm("连接", $"{_options.Host}:{_options.Port} 建连成功");
                return;
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException
                                       && !(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                // 调用方主动取消不进入重试链（直接向上传播原始 OperationCanceledException）
                var isTimeout = ex is OperationCanceledException && !ct.IsCancellationRequested;
                if (attempt < _options.RetryCount)
                {
                    LogComm("连接", $"第 {attempt} 次建连失败（{(isTimeout ? "超时" : ex.Message)}），重试");
                    await Task.Delay(_options.ReconnectIntervalMs, ct).ConfigureAwait(false);
                }
                else
                {
                    var message = $"GNR 连接失败（{_options.Host}:{_options.Port}，重试 {_options.RetryCount} 次耗尽）：{ex.Message}";
                    _errorCollector.Collect(ErrorCodes.GnrConnectFailed, message, exception: ex);
                    throw new InvalidOperationException($"[{ErrorCodes.GnrConnectFailed}] {message}", ex);
                }
            }
        }
    }

    /// <inheritdoc />
    public Task<GnrStatusResponse> GetStatusAsync(CancellationToken ct) =>
        RequestAsync<GnrStatusRequest, GnrStatusResponse>(new GnrStatusRequest(), ct);

    /// <inheritdoc />
    public async Task<GnrCycleStartResponseMessage> StartCycleAsync(GnrCycleStartRequest request, CancellationToken ct)
    {
        var response = await RequestAsync<GnrCycleStartRequest, GnrCycleStartResponseMessage>(request, ct).ConfigureAwait(false);
        EnsureAccepted(response.Response, GnrCycleStartResponse.Ok, request.SampleCode, response.Response.ToString());
        return response;
    }

    /// <inheritdoc />
    public async Task<GnrSamplePositionedResponse> NotifySamplePositionedAsync(GnrSamplePositionedRequest request, CancellationToken ct)
    {
        var response = await RequestAsync<GnrSamplePositionedRequest, GnrSamplePositionedResponse>(request, ct).ConfigureAwait(false);
        EnsureAccepted(response.Response, GnrPositionedResponse.Ok, request.SampleCode, response.Response.ToString());
        return response;
    }

    /// <inheritdoc />
    public async Task<GnrHomeResponseMessage> HomeAsync(CancellationToken ct)
    {
        var response = await RequestAsync<GnrHomeRequest, GnrHomeResponseMessage>(new GnrHomeRequest(), ct).ConfigureAwait(false);
        EnsureAccepted(response.Response, GnrHomeResponse.Ok, null, response.Response.ToString());
        return response;
    }

    /// <inheritdoc />
    public Task<GnrMethodInfoResponse> GetMethodInfoAsync(CancellationToken ct) =>
        RequestAsync<GnrMethodInfoRequest, GnrMethodInfoResponse>(new GnrMethodInfoRequest(), ct);

    /// <inheritdoc />
    public Task<GnrAnalysisDataResponse> GetAnalysisResultAsync(string sampleCode, CancellationToken ct) =>
        RequestAsync<GnrAnalysisDataRequest, GnrAnalysisDataResponse>(new GnrAnalysisDataRequest { SampleCode = sampleCode }, ct);

    /// <inheritdoc />
    public Task<GnrStdDataResponse> GetStdResultAsync(string sampleCode, CancellationToken ct) =>
        RequestAsync<GnrStdDataRequest, GnrStdDataResponse>(new GnrStdDataRequest { SampleCode = sampleCode }, ct);

    /// <inheritdoc />
    public void Dispose()
    {
        _tcp?.Dispose();
        _tcp = null;
        _ioGate.Dispose();
    }

    /// <summary>
    /// 通用请求-响应：写请求 JSON → 读响应 JSON → 校验命令号一致。
    /// 单次尝试失败（连接断开/超时）自动重连并重试，重试耗尽进错误链（4011/4012）；
    /// 调用方主动取消不重试、不报警，但丢弃当前连接（见方法内注释）。
    /// </summary>
    private async Task<TResponse> RequestAsync<TRequest, TResponse>(TRequest request, CancellationToken ct)
        where TRequest : notnull
    {
        var payload = JsonSerializer.Serialize(request, GnrJsonOptions.Serializer);
        var expectedCommand = ExtractCommandId(payload);

        for (var attempt = 1; attempt <= _options.RetryCount; attempt++)
        {
            ThrowIfCancellationRequested(ct);
            try
            {
                await ConnectAsync(ct).ConfigureAwait(false);

                await _ioGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var stream = RequireStream();
                    await WriteFrameAsync(stream, payload, ct).ConfigureAwait(false);
                    LogComm("发送", payload);

                    var reply = await ReadFrameAsync(stream, ct).ConfigureAwait(false);
                    LogComm("接收", reply);

                    var response = DeserializeReply<TResponse>(reply);
                    EnsureCommandMatched(expectedCommand, reply);
                    return response;
                }
                finally
                {
                    _ioGate.Release();
                }
            }
            catch (GnrResponseFormatException)
            {
                // 响应不是合法 JSON/结构不符：重试无意义（服务器行为问题），直接进错误链
                var message = $"GNR 响应解析失败：期望命令 {expectedCommand} 的响应不是合法 JSON";
                _errorCollector.Collect(ErrorCodes.GnrResponseParseFailed, message);
                throw new InvalidOperationException($"[{ErrorCodes.GnrResponseParseFailed}] {message}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 调用方主动取消（心跳手动暂停 / 调试页停止流程）：net48 取消只是放弃等待（WithCancellationNet48
                // 不中止底层读），请求可能已写出而孤儿读仍挂在流上——下一次请求的响应会被孤儿读吞掉，读超时后误报 4011
                // 才由超时路径丢弃连接。故此处直接丢弃当前连接，下次请求重新建连；不进重试链、不报警
                DisposeConnection();
                throw;
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException
                                       && !(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                // 传输层故障：丢弃当前连接，按重试上限重连重发
                DisposeConnection();
                var isTimeout = ex is OperationCanceledException && !ct.IsCancellationRequested;
                if (attempt < _options.RetryCount)
                {
                    LogComm("通信", $"第 {attempt} 次请求失败（{(isTimeout ? "超时" : ex.Message)}），重连重试");
                    await Task.Delay(_options.ReconnectIntervalMs, ct).ConfigureAwait(false);
                }
                else
                {
                    var message = $"GNR 请求超时或重试耗尽（命令 {expectedCommand}，重试 {_options.RetryCount} 次耗尽）：{ex.Message}";
                    _errorCollector.Collect(ErrorCodes.GnrRequestTimeout, message, exception: ex);
                    throw new InvalidOperationException($"[{ErrorCodes.GnrRequestTimeout}] {message}", ex);
                }
            }
        }

        throw new UnreachableException("请求循环不可达出口");
    }

    /// <summary>命令响应拒绝（RESPONSE ≠ 1）进错误链（4013）并抛业务异常。</summary>
    private void EnsureAccepted<TEnum>(TEnum actual, TEnum expected, string? sampleCode, string detail)
        where TEnum : struct, Enum
    {
        if (EqualityComparer<TEnum>.Default.Equals(actual, expected))
        {
            return;
        }

        var message = $"GNR 命令被拒绝（响应 RESPONSE = {detail}，期望 {expected}）";
        _errorCollector.Collect(ErrorCodes.GnrCommandRejected, message, sampleCode);
        throw new InvalidOperationException($"[{ErrorCodes.GnrCommandRejected}] {message}");
    }

    /// <summary>响应反序列化（非法 JSON/空 JSON 归一为格式异常，进错误链 4012 且不重试）。</summary>
    private static TResponse DeserializeReply<TResponse>(string reply)
    {
        try
        {
            return JsonSerializer.Deserialize<TResponse>(reply, GnrJsonOptions.Serializer)
                ?? throw new GnrResponseFormatException("GNR 响应反序列化结果为 null（空 JSON）");
        }
        catch (JsonException ex)
        {
            throw new GnrResponseFormatException("响应 JSON 结构与协议不符", ex);
        }
    }

    /// <summary>响应命令号与请求不一致视为解析失败（错帧/串包）。</summary>
    private void EnsureCommandMatched(int expectedCommand, string reply)
    {
        if (ExtractCommandId(reply) != expectedCommand)
        {
            throw new GnrResponseFormatException($"响应命令号不匹配：期望 {expectedCommand}，实际 {reply}");
        }
    }

    /// <summary>从 JSON 文本提取 ID_COMMAND（写请求时已知值，读响应时用于校验）。</summary>
    private static int ExtractCommandId(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("ID_COMMAND", out var value) || value.ValueKind != JsonValueKind.Number)
            {
                throw new GnrResponseFormatException("JSON 缺少 ID_COMMAND 字段");
            }
            return value.GetInt32();
        }
        catch (JsonException ex)
        {
            // 非法 JSON 归一为格式异常（与命令号不匹配同路径：进错误链 4012，不重试）
            throw new GnrResponseFormatException("响应不是合法 JSON", ex);
        }
    }

    private NetworkStream RequireStream() =>
        _tcp?.Connected == true
            ? _tcp.GetStream()
            : throw new InvalidOperationException("GNR 连接不可用（流已关闭）");

    /// <summary>写入一帧（默认换行分隔：JSON + '\n'；待现场确认定界方式后可调整）。</summary>
    private async Task WriteFrameAsync(NetworkStream stream, string payload, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(payload + '\n');
        await stream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>读取一帧（默认按行读取；超时由 ReadWriteTimeoutMs 控制，超时抛 OperationCanceledException 走重试）。</summary>
    private async Task<string> ReadFrameAsync(NetworkStream stream, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_options.ReadWriteTimeoutMs);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        var line = await reader.ReadLineAsync().WithCancellationNet48(timeoutCts.Token).ConfigureAwait(false);
        // 空帧 = 对端关闭连接（传输层故障），抛 IOException 走可重试路径（区别于"非法 JSON"的解析失败）
        return line is { Length: > 0 } text
            ? text
            : throw new IOException("GNR 连接被对端关闭（读到空帧）");
    }

    private void DisposeConnection()
    {
        _tcp?.Dispose();
        _tcp = null;
    }

    /// <summary>通信报文留痕（独立 GNR 日志文件；写失败静默，不影响主流程）。</summary>
    private void LogComm(string direction, string content) =>
        _commLog.Write($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{direction}] {content}");

    private static void ThrowIfCancellationRequested(CancellationToken ct) =>
        ct.ThrowIfCancellationRequested();
}

/// <summary>GNR 响应格式异常（内部信号：区分"重试无意义的解析失败"与"传输层可重试故障"）。</summary>
internal sealed class GnrResponseFormatException : Exception
{
    /// <summary>构造（message 说明原因，inner 为可选底层异常）。</summary>
    public GnrResponseFormatException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}
