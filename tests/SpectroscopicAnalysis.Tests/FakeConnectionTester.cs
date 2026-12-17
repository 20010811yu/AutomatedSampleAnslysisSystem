using SpectroscopicAnalysis.Host.Compatibility;
using SpectroscopicAnalysis.Host.DeviceInterface;

namespace SpectroscopicAnalysis.Tests;

/// <summary>TCP 连通性测试 Fake：返回预设结果，记录最近一次探测目标供断言。</summary>
public sealed class FakeConnectionTester : IConnectionTester
{
    /// <summary>预设返回结果（缺省成功）。</summary>
    public ConnectionTestResult Result { get; set; } = new(true, "连接成功（0ms）", 0);

    /// <summary>最近一次 TestTcpAsync 入参。</summary>
    public (string Host, int Port, int TimeoutMs)? LastCall { get; private set; }

    public Task<ConnectionTestResult> TestTcpAsync(string host, int port, int timeoutMs, CancellationToken ct)
    {
        LastCall = (host, port, timeoutMs);
        return Task.FromResult(Result);
    }

    /// <summary>最近一次 TestTcpListenerAsync 入参。</summary>
    public int? LastListenerPort { get; private set; }

    public Task<ConnectionTestResult> TestTcpListenerAsync(int port, CancellationToken ct)
    {
        LastListenerPort = port;
        return Task.FromResult(new ConnectionTestResult(true, $"端口 {port} 可监听（未被占用）", 0));
    }
}
