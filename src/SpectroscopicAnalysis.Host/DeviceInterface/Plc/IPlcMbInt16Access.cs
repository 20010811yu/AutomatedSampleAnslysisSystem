namespace SpectroscopicAnalysis.Host.DeviceInterface.Plc;

/// <summary>
/// PLC MB 区 INT16 读写抽象（EVO521 实测规则：协议寄存器 = MB 字节地址 ÷ 2）。
/// 供上层按 MB 字节地址下发 16 位整型（地址取 PlcAddressTable，如相机灯：1=亮 / 0=灭）。
/// MB 地址可奇可偶：奇地址的 INT16 跨协议字边界，实现方须按读-改-写处理、保留相邻字节。
/// </summary>
public interface IPlcMbInt16Access
{
    /// <summary>向指定 MB 字节地址写入 INT16；写入后回读验证，失败或不一致抛异常（消息面向界面展示）。</summary>
    Task WriteInt16Async(string mbAddress, short value, CancellationToken cancellationToken = default);

    /// <summary>读取指定 MB 字节地址的 INT16 值；读取失败抛异常。</summary>
    Task<short> ReadInt16Async(string mbAddress, CancellationToken cancellationToken = default);
}
