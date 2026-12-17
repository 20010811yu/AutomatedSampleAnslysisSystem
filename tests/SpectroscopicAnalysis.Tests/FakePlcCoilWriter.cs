using SpectroscopicAnalysis.Host.DeviceInterface.Plc;

namespace SpectroscopicAnalysis.Tests;

/// <summary>PLC 线圈写入假件（记录写入的地址与值，供相机灯控制等单测验证下发内容）。</summary>
internal sealed class FakePlcCoilWriter : IPlcCoilWriter
{
    public List<(string Address, bool Value)> Writes { get; } = new();

    /// <summary>非空时 WriteCoilAsync 抛此异常（模拟 PLC 未连接/写入失败/回读不一致）。</summary>
    public Exception? ThrowOnWrite { get; set; }

    public Task<bool> WriteCoilAsync(string mxAddress, bool value, CancellationToken cancellationToken = default)
    {
        if (ThrowOnWrite is not null)
        {
            throw ThrowOnWrite;
        }

        Writes.Add((mxAddress, value));
        return Task.FromResult(value);
    }
}
