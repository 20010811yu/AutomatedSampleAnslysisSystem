using SpectroscopicAnalysis.Host.DeviceInterface.Plc;

namespace SpectroscopicAnalysis.Tests;

/// <summary>PLC MB 区 INT16 读写假件（记录写入的地址与值，供相机灯控制等单测验证下发内容）。</summary>
internal sealed class FakePlcMbInt16Access : IPlcMbInt16Access
{
    public List<(string Address, short Value)> Writes { get; } = new();

    /// <summary>非空时 WriteInt16Async 抛此异常（模拟 PLC 未连接/写入失败/回读不一致）。</summary>
    public Exception? ThrowOnWrite { get; set; }

    /// <summary>回读返回的值（默认等于最后写入值）。</summary>
    public short ReadValue { get; set; }

    public Task<short> ReadInt16Async(string mbAddress, CancellationToken cancellationToken = default)
        => Task.FromResult(ReadValue);

    public Task WriteInt16Async(string mbAddress, short value, CancellationToken cancellationToken = default)
    {
        if (ThrowOnWrite is not null)
        {
            throw ThrowOnWrite;
        }

        Writes.Add((mbAddress, value));
        ReadValue = value;
        return Task.CompletedTask;
    }
}
