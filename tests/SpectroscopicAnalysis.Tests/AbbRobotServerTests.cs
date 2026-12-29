using SpectroscopicAnalysis.Host.Compatibility;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// ABB 机器人 TCP 服务端用例（内存 TcpClient 模拟机器人接入）：
/// 收到原文行事件（纯文本，不做 JSON 解析）、下发帧（换行分帧原文逐字段断言）、断线后可重接、未接入下发抛 4016。
/// </summary>
public class AbbRobotServerTests
{
    private static AbbConnectionOptions CreateOptions(int port) => new()
    {
        Host = "127.0.0.1",
        Port = port,
        ReadWriteTimeoutMs = 2000,
        ReconnectIntervalMs = 200,
    };

    private static AbbRobotServer CreateServer(AbbConnectionOptions options, FakeErrorCollector errors) =>
        new(options, errors, new SystemLogCollector(), NullLogger<AbbRobotServer>.Instance);

    /// <summary>等待端口就绪（探测本地端口可建连即认为监听中）。</summary>
    private static async Task WaitForListeningAsync(int port, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                using var probe = new TcpClient();
                await probe.ConnectAsync(IPAddress.Loopback, port);
                return; // 能连上说明监听就绪（探测连接由服务端按"新接入替换旧连接"处理）
            }
            catch (SocketException)
            {
                await Task.Delay(20);
            }
        }
        Assert.Fail("服务端监听未就绪");
    }

    [Fact]
    public async Task 机器人接入_收到原文行触发事件_下发帧逐字段断言()
    {
        var port = GetFreePort();
        var errors = new FakeErrorCollector();
        var server = CreateServer(CreateOptions(port), errors);
        using var cts = new CancellationTokenSource();
        var runTask = server.StartAsync(cts.Token);

        string? received = null;
        var receivedSignal = new TaskCompletionSource<string>();
        server.RawLineReceived += (_, e) =>
        {
            received = e.Line;
            receivedSignal.TrySetResult(e.Line ?? string.Empty);
        };

        await WaitForListeningAsync(port);
        // 模拟机器人：建连 → 上报一行纯文本
        using var robot = new TcpClient();
        await robot.ConnectAsync(IPAddress.Loopback, port);
        var stream = robot.GetStream();
        var bytes = Encoding.UTF8.GetBytes("hello robot\n");
        await stream.WriteAsync(bytes, 0, bytes.Length);
        await stream.FlushAsync();

        await receivedSignal.Task.WithCancellationNet48(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        Assert.Equal("hello robot", received);
        Assert.Empty(errors.Collected); // 纯文本不做 JSON 解析，无解析错误

        // 下发：机器人侧应收到单行原文（换行结尾）
        var recvSignal = new TaskCompletionSource<string>();
        _ = Task.Run(async () =>
        {
            var buffer = new byte[1024];
            var n = await stream.ReadAsync(buffer, 0, buffer.Length);
            recvSignal.TrySetResult(Encoding.UTF8.GetString(buffer, 0, n));
        });
        await server.SendRawAsync("Server wrote-", CancellationToken.None);
        var sent = await recvSignal.Task.WithCancellationNet48(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        Assert.Equal("Server wrote-\n", sent);

        cts.Cancel();
        await Task.WhenAny(runTask, Task.Delay(2000));
    }

    [Fact]
    public async Task 机器人发送不带换行符_内容仍即时上报()
    {
        var port = GetFreePort();
        var errors = new FakeErrorCollector();
        var server = CreateServer(CreateOptions(port), errors);
        using var cts = new CancellationTokenSource();
        var runTask = server.StartAsync(cts.Token);

        var lines = new List<string>();
        var receivedSignal = new TaskCompletionSource<string>();
        server.RawLineReceived += (_, e) =>
        {
            lines.Add(e.Line);
            receivedSignal.TrySetResult(e.Line ?? string.Empty);
        };

        await WaitForListeningAsync(port);
        using var robot = new TcpClient();
        await robot.ConnectAsync(IPAddress.Loopback, port);
        var stream = robot.GetStream();
        // 模拟 RAPID SocketSend：发送 "hello" 后不加换行符
        await stream.WriteAsync(Encoding.UTF8.GetBytes("hello"), 0, 5);
        await stream.FlushAsync();

        await receivedSignal.Task.WithCancellationNet48(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        Assert.Equal(["hello"], lines);

        cts.Cancel();
        await Task.WhenAny(runTask, Task.Delay(2000));
    }

    [Fact]
    public async Task 机器人断开_服务端继续监听_可重接()
    {
        var port = GetFreePort();
        var errors = new FakeErrorCollector();
        var server = CreateServer(CreateOptions(port), errors);
        using var cts = new CancellationTokenSource();
        var runTask = server.StartAsync(cts.Token);

        var connected = 0;
        var twoConnections = new TaskCompletionSource<string>();
        server.ConnectionChanged += (_, e) =>
        {
            if (e.Connected)
            {
                connected++;
                if (connected == 2)
                {
                    twoConnections.TrySetResult(string.Empty);
                }
            }
        };

        await WaitForListeningAsync(port);
        // 第一次接入后断开
        var robot1 = new TcpClient();
        await robot1.ConnectAsync(IPAddress.Loopback, port);
        robot1.Dispose();
        // 第二次接入
        await WaitForListeningAsync(port);
        using var robot2 = new TcpClient();
        await robot2.ConnectAsync(IPAddress.Loopback, port);

        await twoConnections.Task.WithCancellationNet48(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);

        cts.Cancel();
        await Task.WhenAny(runTask, Task.Delay(2000));
    }

    [Fact]
    public async Task 机器人发PING_自动回PONG_并照常上报原文行()
    {
        var port = GetFreePort();
        var errors = new FakeErrorCollector();
        var server = CreateServer(CreateOptions(port), errors);
        using var cts = new CancellationTokenSource();
        var runTask = server.StartAsync(cts.Token);

        string? received = null;
        var receivedSignal = new TaskCompletionSource<string>();
        server.RawLineReceived += (_, e) =>
        {
            received = e.Line;
            receivedSignal.TrySetResult(e.Line ?? string.Empty);
        };

        await WaitForListeningAsync(port);
        // 模拟机器人：建连 → 周期心跳整行 PING（换行结尾）
        using var robot = new TcpClient();
        await robot.ConnectAsync(IPAddress.Loopback, port);
        var stream = robot.GetStream();
        var bytes = Encoding.UTF8.GetBytes("PING\n");
        await stream.WriteAsync(bytes, 0, bytes.Length);
        await stream.FlushAsync();

        // PING 行仍应照常触发原文行事件（报文可见性不因自动应答而丢失）
        await receivedSignal.Task.WithCancellationNet48(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        Assert.Equal("PING", received);

        // 机器人侧应收到自动应答的单行 PONG（换行结尾）
        var pong = await ReadLineAsync(stream);
        Assert.Equal("PONG\n", pong);
        Assert.Empty(errors.Collected); // 心跳应答成功不进错误链

        cts.Cancel();
        await Task.WhenAny(runTask, Task.Delay(2000));
    }

    [Fact]
    public async Task 机器人发PING不带换行_仍自动回PONG()
    {
        var port = GetFreePort();
        var errors = new FakeErrorCollector();
        var server = CreateServer(CreateOptions(port), errors);
        using var cts = new CancellationTokenSource();
        var runTask = server.StartAsync(cts.Token);

        await WaitForListeningAsync(port);
        using var robot = new TcpClient();
        await robot.ConnectAsync(IPAddress.Loopback, port);
        var stream = robot.GetStream();
        // 模拟 RAPID SocketSend：发送 PING 后不加换行符（服务端整段上报也能命中应答）
        await stream.WriteAsync(Encoding.UTF8.GetBytes("PING"), 0, 4);
        await stream.FlushAsync();

        var pong = await ReadLineAsync(stream);
        Assert.Equal("PONG\n", pong);
        Assert.Empty(errors.Collected);

        cts.Cancel();
        await Task.WhenAny(runTask, Task.Delay(2000));
    }

    [Fact]
    public async Task 未接入下发_抛4016异常()
    {
        var port = GetFreePort();
        var server = CreateServer(CreateOptions(port), new FakeErrorCollector());
        using var cts = new CancellationTokenSource();
        var runTask = server.StartAsync(cts.Token);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => server.SendAsync(new AbbMessage { IdCommand = AbbCommandIds.TaskDispatch }, CancellationToken.None));
        Assert.Contains(((int)ErrorCodes.AbbRobotCommFailed).ToString(), ex.Message);

        cts.Cancel();
        await Task.WhenAny(runTask, Task.Delay(2000));
    }

    /// <summary>机器人侧读取一行应答（读到换行返回整行含 '\n'；5 秒超时防挂死）。</summary>
    private static async Task<string> ReadLineAsync(NetworkStream stream)
    {
        var buffer = new byte[1024];
        var sb = new StringBuilder();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var n = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token);
            if (n <= 0)
            {
                Assert.Fail("连接被服务端关闭，未收到应答");
            }

            sb.Append(Encoding.UTF8.GetString(buffer, 0, n));
            if (sb[^1] == '\n')
            {
                return sb.ToString();
            }
        }
    }

    /// <summary>取一个空闲端口（绑定 0 由系统分配后读取）。</summary>
    private static int GetFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
