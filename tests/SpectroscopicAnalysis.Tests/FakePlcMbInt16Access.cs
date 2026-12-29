using System.Collections.Concurrent;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;

namespace SpectroscopicAnalysis.Tests;

/// <summary>PLC MB 区 INT16 读写假件（记录写入的地址与值，供相机灯/夹爪控制等单测验证下发内容）。
/// 读取按地址取 <see cref="ReadValues"/>（未设置则为 0），不回显写入值；线程安全（后台轮询与测试线程并发访问）。</summary>
internal sealed class FakePlcMbInt16Access : IPlcMbInt16Access
{
    private readonly object _gate = new();
    private readonly List<(string Address, short Value)> _writes = new();

    /// <summary>已写入的（地址, 值）快照，按写入顺序。</summary>
    public IReadOnlyList<(string Address, short Value)> Writes
    {
        get
        {
            lock (_gate)
            {
                return _writes.ToList();
            }
        }
    }

    /// <summary>各地址的读取值（未设置的地址读为 0）。</summary>
    public ConcurrentDictionary<string, short> ReadValues { get; } = new();

    /// <summary>非空时 ReadInt16Async 抛此异常（模拟 PLC 未连接）。</summary>
    public Exception? ThrowOnRead { get; set; }

    /// <summary>非空时 WriteInt16Async 一律抛此异常（模拟 PLC 未连接）。</summary>
    public Exception? ThrowOnWrite { get; set; }

    /// <summary>非空时读取前先等待该委托返回（测试控制反馈值翻转时机/阻塞轮询用，不影响写入）。</summary>
    public Func<string, Task>? ReadGate { get; set; }

    /// <summary>非空时向该地址写入抛 ThrowOnWriteAddress（模拟特定地址回读不一致）。</summary>
    public string? FailWriteAddress { get; set; }

    public Exception? ThrowOnWriteAddress { get; set; }

    public async Task<short> ReadInt16Async(string mbAddress, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ReadGate is { } gate)
        {
            await gate(mbAddress);
        }

        if (ThrowOnRead is not null)
        {
            throw ThrowOnRead;
        }

        return ReadValues.TryGetValue(mbAddress, out var v) ? v : (short)0;
    }

    public Task WriteInt16Async(string mbAddress, short value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ThrowOnWrite is not null)
        {
            throw ThrowOnWrite;
        }

        if (FailWriteAddress == mbAddress && ThrowOnWriteAddress is not null)
        {
            throw ThrowOnWriteAddress;
        }

        lock (_gate)
        {
            _writes.Add((mbAddress, value));
        }

        return Task.CompletedTask;
    }
}
