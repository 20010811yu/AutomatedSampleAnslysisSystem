using System.Threading.Tasks;
using SpectroscopicAnalysis.Host.Compatibility;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace SpectroscopicAnalysis.Host.DeviceInterface;

/// <summary>
/// TCP 连通性测试实现：TcpClient 异步建连 + 超时取消；结果仅回传调用方（记录 Serilog 日志，不走报警链）。
/// </summary>
public sealed class ConnectionTester : IConnectionTester
{
    private readonly ILogger<ConnectionTester> _logger;

    public ConnectionTester(ILogger<ConnectionTester> logger) => _logger = logger;

    /// <inheritdoc />
    public async Task<ConnectionTestResult> TestTcpAsync(string host, int port, int timeoutMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var client = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            await client.ConnectAsync(host, port).WithCancellationNet48(timeoutCts.Token);
            sw.Stop();
            _logger.LogInformation("连接测试成功：{Host}:{Port}（{ElapsedMs}ms）", host, port, sw.ElapsedMilliseconds);
            return new ConnectionTestResult(true, $"连接成功（{sw.ElapsedMilliseconds}ms）", (int)sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            _logger.LogWarning("连接测试超时：{Host}:{Port}（上限 {TimeoutMs}ms）", host, port, timeoutMs);
            return new ConnectionTestResult(false, $"连接超时（上限 {timeoutMs}ms）", (int)sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogWarning(ex, "连接测试失败：{Host}:{Port}", host, port);
            return new ConnectionTestResult(false, $"连接失败：{ex.Message}", (int)sw.ElapsedMilliseconds);
        }
    }

    /// <inheritdoc />
    public async Task<ConnectionTestResult> TestTcpListenerAsync(int port, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            sw.Stop();
            _logger.LogInformation("监听探测成功：端口 {Port} 可绑定", port);
            return new ConnectionTestResult(true, $"端口 {port} 可监听（未被占用）", (int)sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogWarning(ex, "监听探测失败：端口 {Port}", port);
            return new ConnectionTestResult(false, $"端口 {port} 不可监听：{ex.Message}", (int)sw.ElapsedMilliseconds);
        }
        finally
        {
            listener?.Stop();
        }
    }
}
