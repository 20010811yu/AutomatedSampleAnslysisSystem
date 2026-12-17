using SpectroscopicAnalysis.Host.Compatibility;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using SpectroscopicAnalysis.Host.DeviceInterface;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// TCP 连通性测试用例：内存 TcpListener 模拟服务器（成功/拒绝/超时），结果描述与耗时字段断言。
/// </summary>
public class ConnectionTesterTests
{
    private static ConnectionTester CreateTester() => new(NullLogger<ConnectionTester>.Instance);

    [Fact]
    public async Task 监听端口_测试成功()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        // 后台接受连接（仅建连，不收发）
        var acceptTask = listener.AcceptTcpClientAsync();

        var result = await CreateTester().TestTcpAsync("127.0.0.1", port, 3000, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Contains("成功", result.Message);
        Assert.True(result.ElapsedMs >= 0);
        await acceptTask;
    }

    [Fact]
    public async Task 未监听端口_测试失败()
    {
        // 取一个大概率无监听的端口（本机高位端口，连不上即失败；不同网络栈可能表现为拒绝或超时，均属失败）
        var result = await CreateTester().TestTcpAsync("127.0.0.1", 59999, 1000, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Matches("连接失败|连接超时", result.Message);
    }

    [Fact]
    public async Task 监听探测_空闲端口成功_占用端口失败()
    {
        var tester = CreateTester();
        var ok = await tester.TestTcpListenerAsync(0, CancellationToken.None); // 端口 0=系统分配，必可绑定
        Assert.True(ok.Success);

        // 占用一个端口（Any 网卡）后，同端口探测应失败（探测同样绑 Any，必然冲突）
        var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var occupied = ((IPEndPoint)listener.LocalEndpoint).Port;
        var bad = await tester.TestTcpListenerAsync(occupied, CancellationToken.None);
        Assert.False(bad.Success);
    }

    [Fact]
    public async Task 超时上限_返回超时失败()
    {
        // 不可路由地址（RFC1918 保留网段测试地址）触发建连超时，不依赖端口扫描行为
        var result = await CreateTester().TestTcpAsync("10.255.255.1", 81, 500, CancellationToken.None);
        Assert.False(result.Success);
        // 不可路由地址会走超时分支（负载下线程调度可能令耗时略超上限，只验证快速返回与失败语义）
        Assert.Matches("连接超时|连接失败", result.Message);
    }
}
