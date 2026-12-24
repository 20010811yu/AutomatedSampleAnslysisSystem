using Microsoft.Extensions.Configuration;
using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;
using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// GNR 连接配置封装用例：默认值合法、越界快速失败（错误码 4014）、appsettings "Gnr" 节 Bind 映射正确。
/// </summary>
public class GnrConnectionOptionsTests
{
    [Fact]
    public void 默认值_校验通过()
    {
        var options = new GnrConnectionOptions();
        options.Validate();
    }

    [Fact]
    public void 默认值_为GNR协议常规取值()
    {
        var options = new GnrConnectionOptions();
        Assert.Equal("127.0.0.1", options.Host);
        Assert.Equal(9000, options.Port);
        Assert.Equal(1000, options.PollIntervalMs);
        Assert.Equal(3, options.HeartbeatLostThreshold);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    [InlineData(-1)]
    public void 端口越界_校验抛出(int port)
    {
        var options = new GnrConnectionOptions { Port = port };
        var ex = Assert.Throws<InvalidOperationException>(options.Validate);
        Assert.Contains(((int)ErrorCodes.GnrConnectionConfigInvalid).ToString(), ex.Message);
    }

    [Fact]
    public void Host为空_校验抛出()
    {
        var options = new GnrConnectionOptions { Host = "  " };
        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void 心跳离线阈值越界_校验抛出(int threshold)
    {
        var options = new GnrConnectionOptions { HeartbeatLostThreshold = threshold };
        var ex = Assert.Throws<InvalidOperationException>(options.Validate);
        Assert.Contains(((int)ErrorCodes.GnrConnectionConfigInvalid).ToString(), ex.Message);
    }

    [Theory]
    [InlineData(0, 1, 1, 1)]
    [InlineData(1, 0, 1, 1)]
    [InlineData(1, 1, 0, 1)]
    [InlineData(1, 1, 1, 0)]
    public void 超时重试或轮询越界_校验抛出(int connectTimeoutMs, int readWriteTimeoutMs, int retryCount, int pollIntervalMs)
    {
        var options = new GnrConnectionOptions
        {
            ConnectTimeoutMs = connectTimeoutMs,
            ReadWriteTimeoutMs = readWriteTimeoutMs,
            RetryCount = retryCount,
            PollIntervalMs = pollIntervalMs,
        };
        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    [Fact]
    public void Gnr配置节_Bind映射正确()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gnr:Host"] = "10.0.0.15",
                ["Gnr:Port"] = "9100",
                ["Gnr:ConnectTimeoutMs"] = "5000",
                ["Gnr:ReadWriteTimeoutMs"] = "8000",
                ["Gnr:RetryCount"] = "2",
                ["Gnr:ReconnectIntervalMs"] = "8000",
                ["Gnr:PollIntervalMs"] = "2000",
                ["Gnr:HeartbeatLostThreshold"] = "5",
            })
            .Build();
        var options = new GnrConnectionOptions();
        config.GetSection("Gnr").Bind(options);

        Assert.Equal("10.0.0.15", options.Host);
        Assert.Equal(9100, options.Port);
        Assert.Equal(5000, options.ConnectTimeoutMs);
        Assert.Equal(8000, options.ReadWriteTimeoutMs);
        Assert.Equal(2, options.RetryCount);
        Assert.Equal(8000, options.ReconnectIntervalMs);
        Assert.Equal(2000, options.PollIntervalMs);
        Assert.Equal(5, options.HeartbeatLostThreshold);
        options.Validate();
    }
}
