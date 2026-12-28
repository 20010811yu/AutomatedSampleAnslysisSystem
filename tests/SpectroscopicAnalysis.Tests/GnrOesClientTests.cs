using SpectroscopicAnalysis.Host.Compatibility;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// GNR TCP 客户端集成用例：内存内 TcpListener 模拟 GNR OES 服务器（协议 v1.3 JSON + 换行分帧），
/// 覆盖各命令往返、拒绝进错误链（4013）、非法响应（4012）、超时重试耗尽（4011）、调用方取消丢弃连接与通信日志留痕。
/// </summary>
public class GnrOesClientTests
{
    /// <summary>测试用快速配置（小超时/小重连间隔，重试上限按用例覆盖）。</summary>
    private static GnrConnectionOptions FastOptions(int retryCount = 1, int Port = 9000) => new()
    {
        Host = "127.0.0.1",
        Port = Port, // 模拟服务器实际监听端口
        ConnectTimeoutMs = 2_000,
        // 读超时 2s：模拟服务器回包走异步循环，全量并行负载下 500ms 偶发超时把正向用例打成 4011（2026-12-24）
        ReadWriteTimeoutMs = 2_000,
        RetryCount = retryCount,
        ReconnectIntervalMs = 10,
        PollIntervalMs = 100,
    };

    [Fact]
    public async Task 状态查询_往返成功()
    {
        using var server = await MockGnrServer.StartAsync();
        server.ReplyFor[100] = """
            {"ID_COMMAND":100,"TIMESTAMP":"2026-11-18 10:30:00","SAMPLECODE":"","ERROR_INFO":1,"ID_STATUS":4,"ID_CYCLE":0,"N_SPARK":0,"TOT_SPARK":0,"N_SAMPLE":0,"TOT_SAMPLES":0}
            """;
        using var client = new GnrOesClient(FastOptions(Port: server.Port), new FakeErrorCollector());

        var response = await client.GetStatusAsync(CancellationToken.None);

        Assert.True(client.IsConnected);
        Assert.Equal(GnrInstrumentStatus.ReadyNewCycle, response.Status);
        Assert.Equal(GnrSparkErrorInfo.NoError, response.ErrorInfo);
    }

    [Fact]
    public async Task 启动流程_OK响应往返()
    {
        using var server = await MockGnrServer.StartAsync();
        server.ReplyFor[110] = """
            {"ID_COMMAND":110,"TIMESTAMP":"2026-11-18 10:30:00","SAMPLECODE":"P001","METHOD_ID":349,"OFFSET_TYPE_ID":1,"RESPONSE":1,"TOT_SPARKS":3,"TOT_SAMPLES":1}
            """;
        using var client = new GnrOesClient(FastOptions(Port: server.Port), new FakeErrorCollector());

        var response = await client.StartCycleAsync(new GnrCycleStartRequest
        {
            SampleCode = "P001",
            MethodId = 349,
            OffsetTypeId = 1,
            CycleType = GnrCycleType.Analysis,
        }, CancellationToken.None);

        Assert.Equal(GnrCycleStartResponse.Ok, response.Response);
        Assert.Equal(3, response.TotalSparks);
        // 服务器收到了完整请求：方法 ID 随命令下发且为 JSON 数字（非字符串 "349"）
        Assert.Contains("\"METHOD_ID\":349,", server.LastRequest);
    }

    [Fact]
    public async Task 启动流程_被拒绝_进错误链4013并抛异常()
    {
        using var server = await MockGnrServer.StartAsync();
        server.ReplyFor[110] = """
            {"ID_COMMAND":110,"TIMESTAMP":"2026-11-18 10:30:00","SAMPLECODE":"P001","METHOD_ID":999,"OFFSET_TYPE_ID":1,"RESPONSE":4,"TOT_SPARKS":0,"TOT_SAMPLES":0}
            """;
        var errors = new FakeErrorCollector();
        using var client = new GnrOesClient(FastOptions(Port: server.Port), errors);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.StartCycleAsync(new GnrCycleStartRequest { SampleCode = "P001", MethodId = 999 }, CancellationToken.None));

        Assert.Contains(((int)ErrorCodes.GnrCommandRejected).ToString(), ex.Message);
        var record = Assert.Single(errors.Collected);
        Assert.Equal((ErrorCodes.GnrCommandRejected, "P001"), (record.Code, record.SampleId));
    }

    [Fact]
    public async Task 响应非合法JSON_进错误链4012不重试()
    {
        using var server = await MockGnrServer.StartAsync();
        server.ReplyFor[100] = "not-a-json";
        var errors = new FakeErrorCollector();
        using var client = new GnrOesClient(FastOptions(Port: server.Port), errors);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetStatusAsync(CancellationToken.None));

        Assert.Contains(((int)ErrorCodes.GnrResponseParseFailed).ToString(), ex.Message);
        Assert.Equal(ErrorCodes.GnrResponseParseFailed, Assert.Single(errors.Collected).Code);
    }

    [Fact]
    public async Task 响应命令号不匹配_按解析失败处理()
    {
        using var server = await MockGnrServer.StartAsync();
        // 请求 100 却回了 110 的响应（错帧/串包）
        server.ReplyFor[100] = """
            {"ID_COMMAND":110,"TIMESTAMP":"2026-11-18 10:30:00","RESPONSE":1}
            """;
        var errors = new FakeErrorCollector();
        using var client = new GnrOesClient(FastOptions(Port: server.Port), errors);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetStatusAsync(CancellationToken.None));

        Assert.Contains(((int)ErrorCodes.GnrResponseParseFailed).ToString(), ex.Message);
    }

    [Fact]
    public async Task 服务器不应答_超时重试耗尽_进错误链4011()
    {
        using var server = await MockGnrServer.StartAsync();
        server.Silence = true; // 收到请求后不响应
        var errors = new FakeErrorCollector();
        using var client = new GnrOesClient(FastOptions(retryCount: 2, Port: server.Port), errors);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetStatusAsync(CancellationToken.None));

        Assert.Contains(((int)ErrorCodes.GnrRequestTimeout).ToString(), ex.Message);
        Assert.Equal(ErrorCodes.GnrRequestTimeout, Assert.Single(errors.Collected).Code);
        // 重试上限 2 → 服务器应收到 2 次请求
        Assert.Equal(2, server.RequestCount);
    }

    [Fact]
    public async Task 传输中断_自动重连并成功重发()
    {
        using var server = await MockGnrServer.StartAsync();
        server.ReplyFor[100] = """
            {"ID_COMMAND":100,"TIMESTAMP":"2026-11-18 10:30:00","SAMPLECODE":"","ERROR_INFO":1,"ID_STATUS":2,"ID_CYCLE":0,"N_SPARK":0,"TOT_SPARK":0,"N_SAMPLE":0,"TOT_SAMPLES":0}
            """;
        server.DropFirstConnection = true; // 第一次连接建立后立即断开
        using var client = new GnrOesClient(FastOptions(retryCount: 2, Port: server.Port), new FakeErrorCollector());

        var response = await client.GetStatusAsync(CancellationToken.None);

        Assert.Equal(GnrInstrumentStatus.ReadyWaitingSample, response.Status);
    }

    [Fact]
    public async Task 通信报文_写入独立GNR日志文件()
    {
        using var server = await MockGnrServer.StartAsync();
        server.ReplyFor[100] = """
            {"ID_COMMAND":100,"TIMESTAMP":"2026-11-18 10:30:00","SAMPLECODE":"","ERROR_INFO":1,"ID_STATUS":4,"ID_CYCLE":0,"N_SPARK":0,"TOT_SPARK":0,"N_SAMPLE":0,"TOT_SAMPLES":0}
            """;
        using var client = new GnrOesClient(FastOptions(Port: server.Port), new FakeErrorCollector());
        await client.GetStatusAsync(CancellationToken.None);

        var logDir = Path.Combine(AppContext.BaseDirectory, "logs", "gnr");
        var logFile = Directory.GetFiles(logDir, "gnr-*.log").OrderByDescending(File.GetLastWriteTime).First();
        Assert.NotNull(logFile);
        var content = File.ReadAllText(logFile);
        Assert.Contains("[发送]", content);
        Assert.Contains("[接收]", content);
        Assert.Contains("\"ID_COMMAND\":100", content);
    }

    [Fact]
    public async Task 调用方取消在途读_丢弃连接不报警_下次请求重新建连成功()
    {
        using var server = await MockGnrServer.StartAsync();
        server.Silence = true; // 收到请求不回帧：读挂起直至调用方取消
        var errors = new FakeErrorCollector();
        using var client = new GnrOesClient(FastOptions(retryCount: 2, Port: server.Port), errors);

        using var cts = new CancellationTokenSource();
        var pending = client.GetStatusAsync(cts.Token);
        // 等服务器收到请求（请求已写出、客户端读挂起）再取消，复现「响应未读尽即取消」
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (server.RequestCount == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.False(client.IsConnected);   // 连接已丢弃：孤儿读不再挂在流上
        Assert.Empty(errors.Collected);     // 调用方取消不进错误链

        // 下次请求重新建连，不被残留孤儿读阻塞（否则并发读抛「流正被上一操作使用」且永不恢复）
        server.Silence = false;
        server.ReplyFor[100] = """
            {"ID_COMMAND":100,"TIMESTAMP":"2026-11-18 10:30:00","SAMPLECODE":"","ERROR_INFO":1,"ID_STATUS":4,"ID_CYCLE":0,"N_SPARK":0,"TOT_SPARK":0,"N_SAMPLE":0,"TOT_SAMPLES":0}
            """;
        var response = await client.GetStatusAsync(CancellationToken.None);

        Assert.True(client.IsConnected);
        Assert.Equal(GnrInstrumentStatus.ReadyNewCycle, response.Status);
    }

    /// <summary>
    /// 内存内 GNR OES 模拟服务器：按换行分帧读请求，回 ReplyFor[命令号] 预设响应；
    /// Silence 不回帧（验证超时重试）、DropFirstConnection 首连接即断（验证自动重连）。
    /// </summary>
    private sealed class MockGnrServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();

        /// <summary>命令号 → 预设响应 JSON（换行自动附加）。</summary>
        public Dictionary<int, string> ReplyFor { get; } = new();

        /// <summary>收到请求后不回帧（验证超时重试链）。</summary>
        public volatile bool Silence;

        /// <summary>首个连接接受后立即断开（验证传输中断自动重连）。</summary>
        public volatile bool DropFirstConnection;

        /// <summary>累计收到的请求数。</summary>
        public int RequestCount;

        /// <summary>最近一次收到的请求 JSON。</summary>
        public string LastRequest = string.Empty;

        /// <summary>实际监听端口。</summary>
        public int Port { get; }

        private MockGnrServer(TcpListener listener, int port)
        {
            _listener = listener;
            Port = port;
            _ = AcceptLoopAsync();
        }

        public static async Task<MockGnrServer> StartAsync()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return new MockGnrServer(listener, ((IPEndPoint)listener.LocalEndpoint).Port);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync().WithCancellationNet48(_cts.Token);
                    _ = HandleClientAsync(client);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (SocketException)
                {
                    return; // 监听器已关闭
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                if (DropFirstConnection && Interlocked.CompareExchange(ref RequestCount, 1, 0) == 0)
                {
                    Interlocked.Increment(ref RequestCount);
                    return; // 立即断开，触发客户端重连
                }

                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, true);
                while (!_cts.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync().WithCancellationNet48(_cts.Token);
                    if (line is null or { Length: 0 })
                    {
                        return;
                    }
                    LastRequest = line;
                    Interlocked.Increment(ref RequestCount);
                    if (Silence)
                    {
                        continue; // 不回帧
                    }
                    using var doc = System.Text.Json.JsonDocument.Parse(line);
                    var command = doc.RootElement.GetProperty("ID_COMMAND").GetInt32();
                    if (ReplyFor.TryGetValue(command, out var reply))
                    {
                        var bytes = Encoding.UTF8.GetBytes(reply + "\n");
                        await stream.WriteAsync(bytes, 0, bytes.Length, _cts.Token);
                    }
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }
}
