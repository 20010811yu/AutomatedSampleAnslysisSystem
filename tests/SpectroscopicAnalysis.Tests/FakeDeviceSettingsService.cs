using SpectroscopicAnalysis.Host.DeviceInterface;
using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.DeviceInterface.Gnr;
using SpectroscopicAnalysis.Host.DeviceInterface.Settings;

namespace SpectroscopicAnalysis.Tests;

/// <summary>设备连接配置服务 Fake：内存保存，不落盘；记录最近一次保存入参供断言。</summary>
public sealed class FakeDeviceSettingsService : IDeviceSettingsService
{
    private readonly PlcConnectionOptions _plc = new();
    private readonly AbbConnectionOptions _abb = new();
    private readonly GnrConnectionOptions _gnr = new();

    /// <summary>最近一次 SaveAsync 的入参快照（null=未保存过）。</summary>
    public (PlcConnectionOptions Plc, AbbConnectionOptions Abb)? LastSaved { get; private set; }

    /// <summary>最近一次 SaveGnrAsync 的入参快照（null=未保存过）。</summary>
    public GnrConnectionOptions? LastSavedGnr { get; private set; }

    /// <summary>设置后 SaveAsync 一律抛此异常（校验失败路径用）；用工厂方式构造异常保证堆栈可读。</summary>
    public Func<Exception>? SaveError { get; set; }

    public PlcConnectionOptions GetPlcOptions()
    {
        var snapshot = new PlcConnectionOptions
        {
            Host = _plc.Host,
            Port = _plc.Port,
            ConnectTimeoutMs = _plc.ConnectTimeoutMs,
            ReadWriteTimeoutMs = _plc.ReadWriteTimeoutMs,
            RetryCount = _plc.RetryCount,
            ReconnectIntervalMs = _plc.ReconnectIntervalMs,
        };
        return snapshot;
    }

    public AbbConnectionOptions GetAbbOptions()
    {
        var snapshot = new AbbConnectionOptions
        {
            Host = _abb.Host,
            Port = _abb.Port,
            ConnectTimeoutMs = _abb.ConnectTimeoutMs,
            ReadWriteTimeoutMs = _abb.ReadWriteTimeoutMs,
            RetryCount = _abb.RetryCount,
            ReconnectIntervalMs = _abb.ReconnectIntervalMs,
            PollIntervalMs = _abb.PollIntervalMs,
        };
        return snapshot;
    }

    public Task SaveAsync(PlcConnectionOptions plc, AbbConnectionOptions abb, CancellationToken ct)
    {
        if (SaveError is { } factory)
        {
            throw factory();
        }

        LastSaved = (plc, abb);
        // 热更新模拟：同步内部值
        _plc.Host = plc.Host;
        _plc.Port = plc.Port;
        _abb.Host = abb.Host;
        _abb.Port = abb.Port;
        return Task.CompletedTask;
    }

    public GnrConnectionOptions GetGnrOptions()
    {
        var snapshot = new GnrConnectionOptions
        {
            Host = _gnr.Host,
            Port = _gnr.Port,
            ConnectTimeoutMs = _gnr.ConnectTimeoutMs,
            ReadWriteTimeoutMs = _gnr.ReadWriteTimeoutMs,
            RetryCount = _gnr.RetryCount,
            ReconnectIntervalMs = _gnr.ReconnectIntervalMs,
            PollIntervalMs = _gnr.PollIntervalMs,
            HeartbeatLostThreshold = _gnr.HeartbeatLostThreshold,
        };
        return snapshot;
    }

    public Task SaveGnrAsync(GnrConnectionOptions gnr, CancellationToken ct)
    {
        if (SaveError is { } factory)
        {
            throw factory();
        }

        LastSavedGnr = gnr;
        // 热更新模拟：同步内部值
        _gnr.Host = gnr.Host;
        _gnr.Port = gnr.Port;
        return Task.CompletedTask;
    }
}
