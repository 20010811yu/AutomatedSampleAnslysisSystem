using System.Collections.Concurrent;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;

namespace SpectroscopicAnalysis.Tests;

/// <summary>PLC MX 区位（BOOL）读取假件：按地址取 <see cref="ReadValues"/>（未设置则为 false），供地址监听等单测验证读取内容。</summary>
internal sealed class FakePlcMxBoolAccess : IPlcMxBoolAccess
{
    /// <summary>各地址的读取值（未设置的地址读为 false）。</summary>
    public ConcurrentDictionary<string, bool> ReadValues { get; } = new();

    /// <summary>已读取的地址快照（去重前，按读取顺序）。</summary>
    public ConcurrentQueue<string> Reads { get; } = new();

    /// <summary>非空时 ReadBoolAsync 抛此异常（模拟 PLC 未连接）。</summary>
    public Exception? ThrowOnRead { get; set; }

    public Task<bool> ReadBoolAsync(string mxAddress, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ThrowOnRead is not null)
        {
            throw ThrowOnRead;
        }

        Reads.Enqueue(mxAddress);
        return Task.FromResult(ReadValues.TryGetValue(mxAddress, out var v) && v);
    }
}
